#version 450
// Terrain voxel : albédo tiré de la vraie texture du corps (lat/lon du point dans
// le repère du corps), grain procédural sous la résolution de la carte, roche
// nue sur les pentes, reflet du Soleil sur la mer et brume atmosphérique.
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec3 v_bodyPos;
layout(location = 2) in vec3 v_viewPos;
layout(location = 3) in float v_material;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius; // xyz : centre relatif caméra (km), w : rayon (km)
    vec4 color;
    vec4 tex;        // x : couche, y/z : cos/sin de la rotation propre, w : sommet de l'atmosphère (km)
    vec4 atmo;       // rgb : diffusion au sol (1/km), w : hauteur d'échelle (km)
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

layout(set = 1, binding = 0) uniform sampler2DArray u_planets; // vue globale, une couche par corps
layout(set = 1, binding = 1) uniform sampler2D u_surface;      // sol du corps survolé, pleine résolution

layout(push_constant) uniform Scene
{
    vec4 forward;
    vec4 up;
    vec4 misc;    // w : hauteur d'échelle de l'atmosphère (km)
    vec4 vessel;
    vec4 origin;
    vec4 center;
    vec4 body;    // x : rayon (km), y : couche, z : sol prêt, w : drapeaux (1 = mer)
    vec4 haze;    // rgb : diffusion au sol (1/km), a : 1 si atmosphère
} u;

const float PI = 3.14159265358979;

float hash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 p)
{
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x),
                   mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x),
                   mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

// Coordonnées équirectangulaires (u : -180° → +180°, v : +90° → -90°) et leurs
// dérivées écran. Les dérivées de u sautent de 1 à 0 au méridien 180° : on prend
// celles de u décalé d'un demi-tour quand elles sont plus petites (pas de couture).
void equirect(vec3 dir, out vec2 uv, out vec2 dx, out vec2 dy)
{
    float lon = atan(-dir.z, dir.x);
    float lat = asin(clamp(dir.y, -1.0, 1.0));
    uv = vec2(lon / (2.0 * PI) + 0.5, 0.5 - lat / PI);

    float alt = fract(uv.x + 0.5);
    dx = dFdx(uv);
    dy = dFdy(uv);
    float ax = dFdx(alt);
    float ay = dFdy(alt);
    if (abs(ax) < abs(dx.x)) dx.x = ax;
    if (abs(ay) < abs(dy.x)) dy.x = ay;
}

void main()
{
    vec3 n = normalize(v_normal);
    vec3 dirBody = normalize(v_bodyPos);

    vec2 uv, dx, dy;
    equirect(dirBody, uv, dx, dy);

    vec3 albedo;
    if (u.body.z > 0.5)
        albedo = textureGrad(u_surface, uv, dx, dy).rgb;
    else if (u.body.y >= 0.0)
        albedo = textureGrad(u_planets, vec3(uv, u.body.y), dx, dy).rgb;
    else
        albedo = vec3(0.45);

    // Verticale locale dans le repère inertiel (celui de la normale et du Soleil).
    float c = u.origin.w;
    float sn = u.center.w;
    vec3 upLocal = vec3(c * dirBody.x + sn * dirBody.z, dirBody.y, -sn * dirBody.x + c * dirBody.z);

    float dist = length(v_viewPos);
    bool water = v_material > 0.5;

    // Grain sous la résolution de la carte (km → mètres) : il s'efface avec la
    // distance pour ne pas scintiller.
    vec3 pm = v_bodyPos * 1000.0;
    float close = clamp(1.0 - dist / 40.0, 0.0, 1.0);
    if (!water)
    {
        float grain = noise(pm / 180.0) * 0.5 + noise(pm / 41.0) * 0.3 + noise(pm / 9.0) * 0.2;
        albedo *= mix(1.0, 0.72 + 0.56 * grain, close);

        // Pentes fortes : roche nue, plus sombre et moins saturée que la texture.
        float slope = 1.0 - clamp(dot(n, upLocal), 0.0, 1.0);
        float rock = smoothstep(0.18, 0.45, slope) * close;
        float luma = dot(albedo, vec3(0.299, 0.587, 0.114));
        vec3 stone = vec3(luma) * vec3(0.92, 0.9, 0.86) * 0.85;
        albedo = mix(albedo, stone, rock);
    }

    // Lumière du Soleil (première étoile de la liste des corps).
    vec3 sunPos = u_scene.bodies[0].pos_radius.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos - v_viewPos) : vec3(0.0, 1.0, 0.0);
    float ndl = max(dot(n, toSun), 0.0);

    // Terminateur adouci : la lumière décline quand le Soleil passe l'horizon local.
    float day = smoothstep(-0.08, 0.12, dot(upLocal, toSun));
    vec3 lit = albedo * (0.04 + 0.96 * ndl) * mix(0.25, 1.0, day);

    if (water)
    {
        vec3 view = normalize(-v_viewPos);
        vec3 h = normalize(toSun + view);
        float spec = pow(max(dot(n, h), 0.0), 180.0) * ndl;
        float fresnel = pow(1.0 - max(dot(n, view), 0.0), 5.0);
        lit += vec3(1.0, 0.95, 0.85) * spec * 1.6 + vec3(0.45, 0.62, 0.9) * fresnel * 0.35 * day;
    }

    // Brume : épaisseur optique d'une atmosphère exponentielle (hauteur
    // d'échelle H) le long du rayon, entre l'altitude de la caméra et celle du
    // point, avec la diffusion du corps canal par canal (Rayleigh : le lointain
    // bleuit ; Mars : il roussit). Vue d'orbite la verticale reste claire.
    if (u.haze.a > 0.0)
    {
        float H = u.misc.w;
        vec3 v = v_viewPos;
        vec3 camBody = v_bodyPos - vec3(v.x * c - v.z * sn, v.y, v.x * sn + v.z * c);
        float hc = max(length(camBody) - u.body.x, 0.0);
        float hp = max(length(v_bodyPos) - u.body.x, 0.0);
        float dh = hc - hp;
        float path = abs(dh) > 0.01
            ? dist * H * (exp(-hp / H) - exp(-hc / H)) / dh
            : dist * exp(-hp / H);
        vec3 trans = exp(-u.haze.rgb * path);
        vec3 skyTint = u.haze.rgb / max(max(u.haze.r, u.haze.g), u.haze.b);
        vec3 inscatter = skyTint * 0.85 * (0.06 + 0.94 * day);
        lit = lit * trans + inscatter * (1.0 - trans);
    }

    o_color = vec4(lit, 1.0);
}

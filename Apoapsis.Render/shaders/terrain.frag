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
    vec4 extra;      // x : couche des nuages (< 0 : aucune), y : couche de nuit, z : altitude des nuages (km)
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

// Projecteurs des colonies (emplacements 1021 et 1022 du tampon des corps, cinq lampes chacun :
// xyz en km relatifs à la caméra, w : puissance) ; lumière chaude atténuée sur ~80 m. Faisceaux en 1019 et 1020
// (beamAt : axe dont la longueur est la portée en km, w : cosinus du demi-angle ; nul : la lampe éclaire partout).
vec4 lampAt(int i)
{
    BodyGpu b = u_scene.bodies[1021 + i / 5];
    int k = i % 5;
    return k == 0 ? b.pos_radius : k == 1 ? b.color : k == 2 ? b.tex : k == 3 ? b.atmo : b.extra;
}

vec4 beamAt(int i)
{
    BodyGpu b = u_scene.bodies[1019 + i / 5];
    int k = i % 5;
    return k == 0 ? b.pos_radius : k == 1 ? b.color : k == 2 ? b.tex : k == 3 ? b.atmo : b.extra;
}

vec3 colonyLamps(vec3 p, vec3 n)
{
    vec3 sum = vec3(0.0);
    for (int i = 0; i < 10; i++)
    {
        vec4 l = lampAt(i);
        if (l.w <= 0.0)
            break;
        vec3 to = l.xyz - p;
        float meters = length(to) * 1000.0;
        if (meters > 600.0)
            continue;
        // Faisceau (projecteur) : cône autour de son axe, adouci sur le tiers extérieur, portée = longueur de l'axe.
        vec4 beam = beamAt(i);
        float spot = 1.0;
        float scale = 6400.0;
        if (dot(beam.xyz, beam.xyz) > 0.0)
        {
            float range = length(beam.xyz) * 1000.0;
            spot = smoothstep(beam.w, mix(beam.w, 1.0, 0.35), dot(-normalize(to), normalize(beam.xyz)));
            if (spot <= 0.0 || meters > range * 1.5)
                continue;
            scale = range * range * 0.25;
        }
        float fall = l.w * spot / (1.0 + meters * meters / scale);
        sum += vec3(1.0, 0.9, 0.72) * fall * (0.35 + 0.65 * max(dot(n, normalize(to)), 0.0));
    }
    return sum;
}

layout(set = 1, binding = 0) uniform sampler2DArray u_planets; // vue globale, une couche par corps
layout(set = 1, binding = 1) uniform sampler2D u_surface;      // sol du corps survolé, pleine résolution
layout(set = 1, binding = 4) uniform sampler2D u_shadow;       // carte d'ombre (profondeur vue du Soleil)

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


// Une carte : -1 si le point est hors de son cadre (ou carte éteinte), sinon la part éclairée (filtrage 3 × 3).
// Les deux cartes partagent la texture : proche à gauche (u 0 … 0,5), lointaine à droite (0,5 … 1).
float shadowMap(int slot, float half_, float bias, vec3 viewPos)
{
    BodyGpu s = u_scene.bodies[slot];
    if (s.atmo.w <= 0.0)
        return -1.0;
    vec3 p = viewPos - s.pos_radius.xyz;
    vec2 uv = vec2(dot(p, s.color.xyz), dot(p, s.tex.xyz)) / s.pos_radius.w * 0.5 + 0.5;
    float depth = 0.5 - dot(p, s.atmo.xyz) / (2.0 * s.color.w);
    if (any(lessThan(uv, vec2(0.002))) || any(greaterThan(uv, vec2(0.998))) || depth > 1.0)
        return -1.0;
    uv.x = uv.x * 0.5 + half_;
    float lit = 0.0;
    vec2 texel = 1.0 / vec2(textureSize(u_shadow, 0));
    for (int i = -1; i <= 1; i++)
        for (int j = -1; j <= 1; j++)
            lit += depth - bias <= texture(u_shadow, uv + vec2(i, j) * texel).r ? 1.0 : 0.0;
    return lit / 9.0;
}

// Part éclairée par le Soleil (1) ou dans l'ombre (0) : carte proche, sinon carte lointaine (relief et bâtiments
// à quelques kilomètres, biais plus faible car sa profondeur couvre davantage) ; -1.0 hors des deux.
float sunVisibility(vec3 viewPos)
{
    float near = shadowMap(1023, 0.0, 0.004, viewPos);
    if (near >= 0.0)
        return near;
    float far = shadowMap(1018, 0.5, 0.004 * 0.08, viewPos);
    return far >= 0.0 ? far : -1.0;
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

        // Matériaux de près, d'après l'altitude au-dessus du rayon moyen et la latitude :
        // sable au ras de la mer, neige en altitude et aux hautes latitudes, et une
        // végétation plus ou moins dense là où la carte est verte.
        float altitude = (length(v_bodyPos) - u.body.x) * 1000.0; // m
        float latitude = abs(dirBody.y);
        bool sea = mod(u.body.w, 2.0) > 0.5;
        if (sea && altitude < 25.0)
            albedo = mix(albedo, vec3(0.76, 0.7, 0.52) * (0.85 + 0.3 * grain), 0.7 * close);
        float snowLine = mix(4200.0, 300.0, smoothstep(0.55, 0.85, latitude));
        float snow = smoothstep(snowLine, snowLine + 600.0, altitude + noise(pm / 300.0) * 400.0);
        albedo = mix(albedo, vec3(0.92, 0.94, 0.97), snow * (1.0 - smoothstep(0.35, 0.6, 1.0 - clamp(dot(n, upLocal), 0.0, 1.0))));
        float green = clamp((albedo.g - max(albedo.r, albedo.b)) * 6.0, 0.0, 1.0);
        float patches = noise(pm / 25.0) * 0.6 + noise(pm / 6.0) * 0.4;
        albedo = mix(albedo, albedo * vec3(0.75 + 0.5 * patches, 0.85 + 0.35 * patches, 0.7 + 0.3 * patches), green * close);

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

    // Position de la caméra dans le repère du corps (km).
    vec3 v = v_viewPos;
    vec3 camBody = v_bodyPos - vec3(v.x * c - v.z * sn, v.y, v.x * sn + v.z * c);
    float cloudLayer = u.haze.a;
    float nightLayer = floor(u.body.w / 2.0) - 1.0;
    // Tempête de poussière où l'on se trouve : Soleil direct voilé, lumière diffuse ocre.
    float dust = u_scene.bodies[0].extra.w;
    // Ombres de la carte (vaisseaux, bâtiments, relief proche) sur la lumière directe ; ailleurs, l'ombre en
    // sphère du vaisseau ci-dessous.
    float visible = dist < 9.0 ? sunVisibility(v_viewPos) : -1.0;
    vec3 lit = albedo * (0.04 + 0.96 * ndl * (visible >= 0.0 ? visible : 1.0) * (1.0 - 0.65 * dust) + vec3(0.2, 0.13, 0.07) * dust) * mix(0.25, 1.0, day);

    // Ombre du vaisseau : sa sphère englobante (u.vessel, rayon négatif = ombre seule)
    // entre ce point du sol et le Soleil (hors de la carte d'ombre).
    if (u.vessel.w < 0.0 && visible < 0.0)
    {
        vec3 toVessel = u.vessel.xyz - v_viewPos;
        float along = dot(toVessel, toSun);
        if (along > 0.0)
        {
            float miss = length(toVessel - toSun * along);
            float r = -u.vessel.w;
            lit *= 1.0 - 0.65 * day * (1.0 - smoothstep(r * 0.45, r * 1.05, miss));
        }
    }

    // Ombre des nuages au sol (à la verticale), le jour.
    if (cloudLayer >= 0.0)
        lit *= 1.0 - 0.45 * day * smoothstep(0.15, 0.8, textureGrad(u_planets, vec3(uv, cloudLayer), dx, dy).r);

    // Projecteurs des colonies (au plus près du sol, la nuit surtout).
    if (dist < 1.0)
        lit += albedo * min(colonyLamps(v_viewPos, n) * 0.5, vec3(0.6));

    // Lumières des villes la nuit (émissives).
    if (nightLayer >= 0.0)
        lit += textureGrad(u_planets, vec3(uv, nightLayer), dx, dy).rgb * (1.0 - day) * 1.3;

    if (water)
    {
        // Vagues : la normale ondule sous deux bruits qui défilent (houle et clapot).
        vec3 pw = v_bodyPos * 1000.0;
        float time = u.misc.z;
        float e = 1.5;
        vec2 swell = vec2(noise(pw / 60.0 + vec3(time * 0.3, 0.0, 0.0)) - noise(pw / 60.0 + vec3(time * 0.3 + e, 0.0, 0.0)),
                          noise(pw / 60.0 + vec3(0.0, 0.0, time * 0.25)) - noise(pw / 60.0 + vec3(0.0, e, time * 0.25)));
        vec2 chop = vec2(noise(pw / 9.0 + vec3(time, 0.0, 0.0)) - 0.5, noise(pw / 9.0 + vec3(0.0, time, 0.0)) - 0.5);
        vec3 east = normalize(cross(vec3(0.0, 1.0, 0.0), upLocal) + vec3(1e-5));
        vec3 north = cross(upLocal, east);
        vec3 nw = normalize(n + (east * (swell.x * 0.35 + chop.x * 0.12) + north * (swell.y * 0.35 + chop.y * 0.12)) * close);

        vec3 view = normalize(-v_viewPos);
        vec3 h = normalize(toSun + view);
        float spec = pow(max(dot(nw, h), 0.0), 180.0) * ndl;
        float fresnel = pow(1.0 - max(dot(nw, view), 0.0), 5.0);
        lit += vec3(1.0, 0.95, 0.85) * spec * 1.6 + vec3(0.45, 0.62, 0.9) * fresnel * 0.35 * day;
    }

    // Brume : épaisseur optique d'une atmosphère exponentielle (hauteur
    // d'échelle H) le long du rayon, entre l'altitude de la caméra et celle du
    // point, avec la diffusion du corps canal par canal (Rayleigh : le lointain
    // bleuit ; Mars : il roussit). Vue d'orbite la verticale reste claire.
    if (dot(u.haze.rgb, vec3(1.0)) > 0.0)
    {
        float H = u.misc.w;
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

    // Nuages vus d'au-dessus de la couche (8 km) : premier passage du rayon dans la coque.
    if (cloudLayer >= 0.0)
    {
        float rc = u.body.x + 8.0;
        vec3 ray = v_bodyPos - camBody;
        float len = length(ray);
        vec3 rd = ray / len;
        float bb = -dot(camBody, rd);
        float hh = bb * bb - (dot(camBody, camBody) - rc * rc);
        if (length(camBody) > rc && hh > 0.0)
        {
            float tc = bb - sqrt(hh);
            if (tc > 0.0 && tc < len)
            {
                vec3 pc = normalize(camBody + rd * tc);
                float lon = atan(-pc.z, pc.x);
                float lat = asin(clamp(pc.y, -1.0, 1.0));
                vec2 cuv = vec2(lon / (2.0 * PI) + 0.5, 0.5 - lat / PI);
                float texel = 2.0 * PI * rc / 2048.0;              // km par texel de la couche
                float lod = log2(max(u.misc.y * tc / texel, 1.0)); // u.misc.y : angle d'un pixel
                float a = smoothstep(0.12, 0.85, textureLod(u_planets, vec3(cuv, cloudLayer), lod).r) * 0.95;
                vec3 pcI = vec3(c * pc.x + sn * pc.z, pc.y, -sn * pc.x + c * pc.z);
                float cl = max(dot(pcI, toSun), 0.0);
                lit = mix(lit, vec3(0.04 + 0.96 * cl), a);
            }
        }
    }

    o_color = vec4(lit, 1.0);
}

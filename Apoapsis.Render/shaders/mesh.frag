#version 450
// Vaisseau : Lambert + reflet spéculaire du Soleil, un peu d'ambiance pour que
// la face à l'ombre ne soit pas noire. Les faces arrière sont jetées (le
// maillage n'a pas d'enroulement garanti) : depuis le cockpit on voit à travers.
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec4 v_color;
layout(location = 2) in vec3 v_viewPos;
layout(location = 3) in vec3 v_local;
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

layout(push_constant) uniform Scene
{
    vec4 forward;
    vec4 up;
    vec4 misc;
    vec4 vessel;
    vec4 skyUp;      // xyz : verticale locale
    vec4 padLight;   // xyz : projecteurs du pas de tir (km, relatif caméra), w : puissance
    vec4 pad1;
    vec4 sky;        // rgb : lumière ambiante du ciel (0 dans le vide)
} u;

void main()
{
    vec3 n = normalize(v_normal);
    vec3 view = normalize(-v_viewPos);
    if (dot(n, view) < -0.02)
        discard;

    if (v_color.a < 0.5)
    {
        o_color = vec4(v_color.rgb, 1.0); // flamme : émissive
        return;
    }

    // Finition codée dans l'alpha : 1 peinture (jointures de panneaux), 0,85 métal
    // (reflet vif, pas de jointures), 0,66 mat, 0,55 verre (reflet très net).
    bool paint = v_color.a > 0.93;
    bool metal = !paint && v_color.a > 0.75;
    bool glass = v_color.a < 0.6;

    // Peinture : jointures de panneaux (tous les mètres en hauteur, tous les 45°
    // autour de l'axe) et légère variation de teinte d'un panneau à l'autre.
    vec3 baseColor = v_color.rgb;
    if (paint)
    {
        float ring = abs(fract(v_local.y + 0.5) - 0.5);
        float azimuth = atan(v_local.z, v_local.x) / (3.14159265 / 4.0);
        float seam = abs(fract(azimuth + 0.5) - 0.5) * length(v_local.xz) * 0.785;
        float line = 1.0 - smoothstep(0.004, 0.02, min(ring, seam));
        float tint = fract(sin(dot(floor(vec2(v_local.y, azimuth)), vec2(12.9898, 78.233))) * 43758.5453);
        baseColor *= (0.94 + 0.08 * tint) * (1.0 - 0.35 * line);
    }

    vec3 sunPos = u_scene.bodies[0].pos_radius.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos - v_viewPos) : vec3(0.0, 1.0, 0.0);
    float ndl = max(dot(n, toSun), 0.0);
    float shininess = glass ? 160.0 : metal ? 48.0 : paint ? 24.0 : 8.0;
    float strength = glass ? 1.2 : metal ? 0.7 : paint ? 0.35 : 0.08;
    float spec = pow(max(dot(reflect(-toSun, n), view), 0.0), shininess) * ndl * strength;
    vec3 specColor = metal ? mix(vec3(1.0), baseColor, 0.5) : vec3(1.0);
    // Métal : un peu d'environnement (ciel en haut, sol en bas) pour qu'il ne soit pas plat.
    vec3 env = metal ? baseColor * 0.12 * (0.6 + 0.4 * n.y) : vec3(0.0);
    // Ciel : éclairage d'hémisphère (bleu d'en haut, reflet du sol d'en bas).
    float hemi = 0.5 + 0.5 * dot(n, normalize(u.skyUp.xyz + vec3(1e-6)));
    vec3 skyLight = u.sky.rgb * mix(vec3(0.35, 0.3, 0.22), vec3(1.0), hemi);
    // Projecteurs du pas de tir (la nuit) : lumière chaude, atténuée sur ~80 m.
    vec3 flood = vec3(0.0);
    if (u.padLight.w > 0.0)
    {
        vec3 toLamp = u.padLight.xyz - v_viewPos;
        float meters = length(toLamp) * 1000.0;
        float fall = u.padLight.w / (1.0 + meters * meters / 6400.0);
        flood = vec3(1.0, 0.9, 0.72) * fall * (0.35 + 0.65 * max(dot(n, normalize(toLamp)), 0.0));
    }
    vec3 lit = baseColor * (0.06 + 0.9 * ndl + skyLight + flood) + env + specColor * spec;
    o_color = vec4(lit, 1.0);
}

#version 450
// Cockpit : éclairage de cabine chaud (lampes près de la tête et au-dessus de la
// planche), un peu de Soleil, et la toile de la planche de bord (écrans,
// cadrans) émissive : les instruments se lisent dans le noir.
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec2 v_uv;
layout(location = 2) in vec4 v_color;
layout(location = 3) in vec3 v_pos;
layout(location = 4) flat in float v_layer;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius;
    vec4 color;
    vec4 tex;
    vec4 atmo;
    vec4 extra;      // x : couche des nuages (< 0 : aucune), y : couche de nuit, z : altitude des nuages (km)
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

// Mêmes constantes que le vertex shader ; misc.xyz porte la direction du Soleil
// dans le repère des sommets (pièce autour de l'œil, ou monde).
layout(push_constant) uniform Scene
{
    vec4 forward;
    vec4 up;
    vec4 misc;
    vec4 vessel;
} u;

layout(set = 1, binding = 2) uniform sampler2D u_canvas;
layout(set = 1, binding = 3) uniform sampler2DArray u_models;

void main()
{
    vec3 view0 = normalize(-v_pos);
    // Vitre : sommet sans texture marqué par u = −2 (une paroi texturée peut avoir des
    // u négatifs : le test ne vaut que hors texture).
    if (v_layer < 0.0 && v_uv.x < -1.5)
    {
        // Vitre de hublot : teinte légère, reflet de Fresnel et de la lampe de cabine,
        // traces discrètes ; le monde extérieur reste visible au travers.
        vec3 n = normalize(v_normal);
        if (dot(n, view0) < 0.0)
            n = -n;
        float facing = max(dot(n, view0), 0.0);
        float fresnel = 0.04 + 0.96 * pow(1.0 - facing, 5.0);
        float glint = pow(facing, 60.0) * 0.35;
        vec3 p = v_pos * 9.0;
        float smudge = fract(sin(dot(floor(p.xy + p.z), vec2(12.9898, 78.233))) * 43758.5453);
        float alpha = clamp(0.11 + fresnel * 0.34 + glint + smudge * 0.02, 0.0, 0.75);
        vec3 tint = mix(vec3(0.60, 0.71, 0.74), vec3(1.0, 0.93, 0.82), glint * 2.0);
        o_color = vec4(tint, alpha);
        return;
    }
    // Poste modélisé : texture des modèles (panneaux, parois) modulant la couleur.
    vec3 base = v_color.rgb;
    if (v_layer >= 0.0)
        base *= texture(u_models, vec3(v_uv, v_layer)).rgb;
    else if (v_uv.x >= 0.0)
    {
        o_color = vec4(texture(u_canvas, v_uv).rgb, 1.0);
        return;
    }
    if (v_color.a < 0.5)
    {
        o_color = vec4(base, 1.0); // voyants, écrans, vitres de lampes
        return;
    }

    vec3 n = normalize(v_normal);
    vec3 view = normalize(-v_pos);
    if (dot(n, view) < 0.0)
        n = -n; // faces vues des deux côtés (coque, sièges)

    // Lampes de cabine : deux plafonniers ponctuels (repère vue, mètres) + rebond chaud.
    vec3 lamp = vec3(0.0);
    vec3 cabin = vec3(1.0, 0.86, 0.68);
    float d0 = length(v_pos);
    lamp += cabin * max(dot(n, view), 0.0) * 0.40 / (1.0 + d0 * d0 * 0.6);
    vec3 lampPos[3] = vec3[](vec3(0.0, 0.50, 0.05), vec3(0.0, 0.10, 0.85), vec3(0.0, 0.95, -0.25));
    float lampPow[3] = float[](0.90, 0.55, 0.75);
    for (int i = 0; i < 3; i++)
    {
        vec3 d = lampPos[i] - v_pos;
        float r2 = dot(d, d);
        vec3 l = d * inversesqrt(max(r2, 1e-4));
        lamp += cabin * lampPow[i] * max(dot(n, l), 0.0) / (1.0 + r2 * 2.0);
    }

    vec3 sunPos = u.misc.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos) : normalize(u_scene.bodies[0].pos_radius.xyz + vec3(0.0, 1e-6, 0.0));
    float sun = max(dot(n, toSun), 0.0) * 0.25;

    // Rebond diffus : sans lui le dessus de cabine reste noir (aucune source ne l'atteint).
    float bounce = 0.08 + 0.16 * clamp(-n.z, 0.0, 1.0);
    vec3 lit = base * (0.22 + bounce * cabin + lamp + sun);
    o_color = vec4(lit, 1.0);
}

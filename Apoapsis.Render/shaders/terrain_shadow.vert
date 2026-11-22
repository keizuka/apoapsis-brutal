#version 450
// Carte d'ombre, terrain : le relief proche du vaisseau vu du Soleil (une colline, le bord d'un cratère ombrent
// la base). Même position que terrain.vert, projetée comme shadow.vert dans le repère rangé au dernier
// emplacement du tampon des corps.
layout(location = 0) in vec3 in_pos;    // m, repère du corps, relatif au centre du tronçon
layout(location = 1) in vec4 in_packed; // inutilisé ici
layout(location = 2) in vec2 in_morph;  // inutilisé ici (tronçons proches : déjà à leur forme fine)

struct BodyGpu
{
    vec4 pos_radius;
    vec4 color;
    vec4 tex;
    vec4 atmo;
    vec4 extra;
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
    vec4 origin;  // xyz : centre du tronçon relatif caméra (km), w : cos(rotation)
    vec4 center;  // xyz : centre du tronçon, repère du corps (km), w : sin(rotation)
    vec4 body;
    vec4 haze;
} u;

const int SHADOW = 1023; // 1018 pour la carte lointaine (variante compilée par Renderer.Shadow)

void main()
{
    vec3 local = in_pos * 0.001;
    float c = u.origin.w;
    float s = u.center.w;
    vec3 world = u.origin.xyz + vec3(c * local.x + s * local.z, local.y, -s * local.x + c * local.z);
    BodyGpu sh = u_scene.bodies[SHADOW];
    vec3 p = world - sh.pos_radius.xyz;
    float extent = sh.pos_radius.w;
    float depth = sh.color.w;
    gl_Position = vec4(dot(p, sh.color.xyz) / extent, dot(p, sh.tex.xyz) / extent, 0.5 - dot(p, sh.atmo.xyz) / (2.0 * depth), 1.0);
}

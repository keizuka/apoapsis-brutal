#version 450
// Segment de ligne d'orbite : sommet en km relatifs à la caméra, projeté avec
// la même base caméra que le raytracer de scène (mêmes push constants).
layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec4 in_color; // RGBA8 déballé automatiquement en float4
layout(location = 0) out vec4 v_color;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : direction de visée, w : tan(fov/2)
    vec4 up;      // xyz : haut caméra, w : rapport largeur/hauteur
    vec4 misc;
    vec4 vessel;
} u;

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);
    float z = dot(in_pos, f);
    // Même convention que le raytracer : ndc.x vers +r, ndc.y vers -up.
    // z = 0 : pas de tampon de profondeur, les lignes se dessinent par-dessus.
    gl_Position = vec4(dot(in_pos, r) / (u.forward.w * u.up.w), -dot(in_pos, up) / u.forward.w, 0.0, z);
    v_color = in_color;
}

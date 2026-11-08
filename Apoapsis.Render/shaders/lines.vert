#version 450
// Segment de ligne d'orbite : sommet en km relatifs à la caméra, projeté avec
// la même base caméra que le raytracer de scène (mêmes push constants).
layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec4 in_color; // RGBA8 déballé automatiquement en float4
layout(location = 0) out vec4 v_color;

const float NEAR = 0.0005; // km, comme mesh.vert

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
    // Même convention que le raytracer : ndc.x vers +r, ndc.y vers -up. Profondeur
    // inversée comme les maillages (NEAR / z) : le pipeline « carte » l'ignore (lignes
    // par-dessus tout), celui des intérieurs (salle de contrôle) la teste.
    gl_Position = vec4(dot(in_pos, r) / (u.forward.w * u.up.w), -dot(in_pos, up) / u.forward.w, NEAR, z);
    v_color = in_color;
}

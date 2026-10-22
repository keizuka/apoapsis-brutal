#version 450
// Terrain : sommet en km relatifs à la caméra (pos + normale + couleur).
// Projection perspective avec la base caméra des push constants ; la profondeur
// est écrite dans [0, 1] (0 = caméra, 1 = infini) pour le tampon D32.
layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_color; // RGBA8 déballé en float4

layout(location = 0) out vec3 v_normal;
layout(location = 1) out vec4 v_color;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : visée, w : tan(fov/2)
    vec4 up;      // xyz : haut, w : rapport largeur/hauteur
    vec4 misc;
    vec4 vessel;
} u;

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);

    float z = dot(in_pos, f);
    float zc = max(z, 0.001);
    float depth = zc / (zc + 1.0);
    float tanHalf = u.forward.w;
    float aspect = u.up.w;

    gl_Position = vec4(
        dot(in_pos, r) / (tanHalf * aspect),
        -dot(in_pos, up) / tanHalf,
        depth * zc,
        zc);

    v_normal = in_normal;
    v_color = in_color;
}

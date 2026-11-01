#version 450
// Intérieur du cockpit : sommets en mètres relatifs à l'œil, plan proche à 2 cm.
// Dessiné en dernier après effacement de la profondeur : le monde ne se voit
// plus qu'à travers les hublots (trous de la coque).
layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec2 in_uv;
layout(location = 3) in vec4 in_color;
layout(location = 4) in float in_layer;

layout(location = 0) out vec3 v_normal;
layout(location = 1) out vec2 v_uv;
layout(location = 2) out vec4 v_color;
layout(location = 3) out vec3 v_pos;
layout(location = 4) flat out float v_layer;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : visée, w : tan(fov/2)
    vec4 up;      // xyz : haut, w : rapport largeur/hauteur
    vec4 misc;
    vec4 vessel;
} u;

const float NEAR = 0.02; // m

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);

    float z = dot(in_pos, f);
    gl_Position = vec4(
        dot(in_pos, r) / (u.forward.w * u.up.w),
        -dot(in_pos, up) / u.forward.w,
        NEAR,
        z);

    v_normal = in_normal;
    v_uv = in_uv;
    v_color = in_color;
    v_pos = in_pos;
    v_layer = in_layer;
}

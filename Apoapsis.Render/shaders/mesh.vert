#version 450
// Maillage simple (vaisseau, débris) : sommets en km relatifs à la caméra,
// reconstruits chaque frame. Même projection à profondeur inversée que le terrain.
layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_color; // RGBA8 ; alpha 0 = émissif
layout(location = 3) in vec3 in_local; // position dans la pièce (m)
layout(location = 4) in uint in_material;
layout(location = 5) in vec3 in_tex; // u, v, couche (−1 : pas de texture)

layout(location = 0) out vec3 v_normal;
layout(location = 1) out vec4 v_color;
layout(location = 2) out vec3 v_viewPos;
layout(location = 3) out vec3 v_local;
layout(location = 4) flat out uint v_material;
layout(location = 5) out vec3 v_tex;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : visée, w : tan(fov/2)
    vec4 up;      // xyz : haut, w : rapport largeur/hauteur
    vec4 misc;
    vec4 vessel;
} u;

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

// Maillage statique (instance > 0) : sommets en mètres dans le repère du modèle, transformés
// par l'emplacement 160 + instance − 1 du tampon des corps (origine en km, axes).
const int STATIC0 = 160;

const float NEAR = 0.0005; // km (50 cm)

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);

    vec3 pos = in_pos;
    vec3 normal = in_normal;
    if (gl_InstanceIndex > 0)
    {
        BodyGpu t = u_scene.bodies[STATIC0 + gl_InstanceIndex - 1];
        mat3 m = mat3(t.color.xyz, t.tex.xyz, t.atmo.xyz);
        pos = t.pos_radius.xyz + m * (in_pos * 0.001);
        normal = m * in_normal;
    }

    float z = dot(pos, f);
    gl_Position = vec4(
        dot(pos, r) / (u.forward.w * u.up.w),
        -dot(pos, up) / u.forward.w,
        NEAR,
        z);

    v_normal = normal;
    v_color = in_color;
    v_viewPos = pos;
    v_local = in_local;
    v_material = in_material;
    v_tex = in_tex;
}

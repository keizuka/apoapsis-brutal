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
// par l'emplacement 32 + instance − 1 du tampon des corps (origine en km, axes).
const int STATIC0 = 32;

// Peau déformée sur le GPU (extra.y > 0) : in_local porte les influences, quatre os (octets de
// x) et quatre poids (octets de y) ; matrices des os (lignes d'une 3 × 4) à partir de
// l'emplacement extra.x du tampon des corps, une par emplacement.
vec3 skinPoint(BodyGpu t, vec3 p, vec3 local, out mat3 rot)
{
    uint joints = floatBitsToUint(local.x);
    uint packed = floatBitsToUint(local.y);
    int base = int(t.extra.x);
    vec3 sum = vec3(0.0);
    mat3 r = mat3(0.0);
    float total = 0.0;
    for (int k = 0; k < 4; k++)
    {
        float w = float((packed >> (8 * k)) & 255u) / 255.0;
        if (w <= 0.0)
            continue;
        BodyGpu m = u_scene.bodies[base + int((joints >> (8 * k)) & 255u)];
        vec4 h = vec4(p, 1.0);
        sum += w * vec3(dot(m.pos_radius, h), dot(m.color, h), dot(m.tex, h));
        r += w * transpose(mat3(m.pos_radius.xyz, m.color.xyz, m.tex.xyz));
        total += w;
    }
    rot = total > 0.0 ? r / total : mat3(1.0);
    return total > 0.0 ? sum / total : p;
}

const float NEAR = 0.0005; // km (50 cm)

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);

    vec3 pos = in_pos;
    vec3 normal = in_normal;
    vec3 local = in_local;
    if (gl_InstanceIndex > 0)
    {
        BodyGpu t = u_scene.bodies[STATIC0 + gl_InstanceIndex - 1];
        mat3 m = mat3(t.color.xyz, t.tex.xyz, t.atmo.xyz);
        vec3 p = in_pos;
        vec3 n = in_normal;
        if (t.extra.y > 0.5)
        {
            mat3 rot;
            p = skinPoint(t, in_pos, in_local, rot);
            n = normalize(rot * in_normal);
            local = p;
        }
        pos = t.pos_radius.xyz + m * (p * 0.001);
        normal = m * n;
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
    v_local = local;
    v_material = in_material;
    v_tex = in_tex;
}

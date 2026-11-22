#version 450
// Carte d'ombre : projection orthographique des maillages vus du Soleil, dans le
// repère rangé au dernier emplacement du tampon des corps.
layout(location = 0) in vec3 in_pos; // km, relatif à la caméra
layout(location = 1) in vec3 in_local; // influences d'une peau statique (voir mesh.vert)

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

layout(push_constant) uniform Scene
{
    vec4 forward;
    vec4 up;
    vec4 misc;
    vec4 vessel;
    vec4 origin;
    vec4 center;
    vec4 body;
    vec4 haze; // w : carte proche (0) ou lointaine (1) pendant la passe d'ombre
} u;

const int SHADOW = 1023;
const int FAR_SHADOW = 1018;
const int STATIC0 = 32; // maillages statiques (voir mesh.vert)

void main()
{
    BodyGpu s = u_scene.bodies[u.haze.w > 0.5 ? FAR_SHADOW : SHADOW];
    vec3 world = in_pos;
    if (gl_InstanceIndex > 0)
    {
        BodyGpu t = u_scene.bodies[STATIC0 + gl_InstanceIndex - 1];
        vec3 p = in_pos;
        if (t.extra.y > 0.5)
        {
            mat3 rot;
            p = skinPoint(t, in_pos, in_local, rot);
        }
        world = t.pos_radius.xyz + mat3(t.color.xyz, t.tex.xyz, t.atmo.xyz) * (p * 0.001);
    }
    vec3 p = world - s.pos_radius.xyz;
    float extent = s.pos_radius.w;
    float depth = s.color.w;
    gl_Position = vec4(dot(p, s.color.xyz) / extent, dot(p, s.tex.xyz) / extent, 0.5 - dot(p, s.atmo.xyz) / (2.0 * depth), 1.0);
}

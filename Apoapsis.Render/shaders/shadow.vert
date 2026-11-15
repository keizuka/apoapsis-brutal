#version 450
// Carte d'ombre : projection orthographique des maillages vus du Soleil, dans le
// repère rangé au dernier emplacement du tampon des corps.
layout(location = 0) in vec3 in_pos; // km, relatif à la caméra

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

const int SHADOW = 255;
const int STATIC0 = 160; // maillages statiques (voir mesh.vert)

void main()
{
    BodyGpu s = u_scene.bodies[SHADOW];
    vec3 world = in_pos;
    if (gl_InstanceIndex > 0)
    {
        BodyGpu t = u_scene.bodies[STATIC0 + gl_InstanceIndex - 1];
        world = t.pos_radius.xyz + mat3(t.color.xyz, t.tex.xyz, t.atmo.xyz) * (in_pos * 0.001);
    }
    vec3 p = world - s.pos_radius.xyz;
    float extent = s.pos_radius.w;
    float depth = s.color.w;
    gl_Position = vec4(dot(p, s.color.xyz) / extent, dot(p, s.tex.xyz) / extent, 0.5 - dot(p, s.atmo.xyz) / (2.0 * depth), 1.0);
}

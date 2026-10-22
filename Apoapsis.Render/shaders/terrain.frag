#version 450
// Terrain : éclairage lambertien par le Soleil (première étoile de la liste des
// corps), plus une petite lumière ambiante bleutée côté nuit.
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec4 v_color;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius; // xyz : centre relatif caméra (km), w : rayon (km)
    vec4 color;
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

void main()
{
    vec3 n = normalize(v_normal);
    vec3 sunPos = u_scene.bodies[0].pos_radius.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos) : vec3(0.0, 1.0, 0.0);

    float ndl = max(dot(n, toSun), 0.0);
    vec3 albedo = v_color.rgb;
    vec3 lit = albedo * (0.14 + 0.92 * ndl);
    // Très légère diffusion atmosphérique pour éviter les noirs purs.
    lit += vec3(0.02, 0.03, 0.05) * (1.0 - ndl);

    // Alpha < 1 sur le bord du carré : fondu vers le fond spatial.
    o_color = vec4(lit, v_color.a);
}

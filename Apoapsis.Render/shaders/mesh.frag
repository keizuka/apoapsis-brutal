#version 450
// Vaisseau : Lambert + reflet spéculaire du Soleil, un peu d'ambiance pour que
// la face à l'ombre ne soit pas noire. Les faces arrière sont jetées (le
// maillage n'a pas d'enroulement garanti) : depuis le cockpit on voit à travers.
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec4 v_color;
layout(location = 2) in vec3 v_viewPos;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius; // xyz : centre relatif caméra (km), w : rayon (km)
    vec4 color;
    vec4 tex;        // x : couche, y/z : cos/sin de la rotation propre, w : sommet de l'atmosphère (km)
    vec4 atmo;       // rgb : diffusion au sol (1/km), w : hauteur d'échelle (km)
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

void main()
{
    vec3 n = normalize(v_normal);
    vec3 view = normalize(-v_viewPos);
    if (dot(n, view) < -0.02)
        discard;

    if (v_color.a < 0.5)
    {
        o_color = vec4(v_color.rgb, 1.0); // flamme : émissive
        return;
    }

    vec3 sunPos = u_scene.bodies[0].pos_radius.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos - v_viewPos) : vec3(0.0, 1.0, 0.0);
    float ndl = max(dot(n, toSun), 0.0);
    float spec = pow(max(dot(reflect(-toSun, n), view), 0.0), 24.0) * ndl;
    vec3 lit = v_color.rgb * (0.1 + 0.9 * ndl) + vec3(spec * 0.35);
    o_color = vec4(lit, 1.0);
}

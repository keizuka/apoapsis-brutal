#version 450
// Scène spatiale par lancer de rayons : fond étoilé + corps célestes sphériques.
// Distances en km, relatives à la caméra (la double précision reste côté CPU).
//
// Les corps viennent d'un storage buffer (set 0, binding 0) : le vieux port les
// passait en push constants et plafonnait à 4 ; là il y en a 10 et autant qu'on veut.
// Convention couleur : albédo RGB ; alpha du canal A = 1.0 → étoile (émissive).
layout(location = 0) in vec2 v_ndc;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius; // xyz : centre relatif caméra (km), w : rayon (km)
    vec4 color;      // rgb : albédo, a : 1.0 = étoile
    vec4 tex;        // x : couche de texture (< 0 : couleur unie), y/z : cos/sin de la rotation propre
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

// Une couche équirectangulaire 2048 × 1024 par corps (vraies cartes NASA/USGS).
layout(set = 1, binding = 0) uniform sampler2DArray u_planets;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : direction de visée, w : tan(fov/2)
    vec4 up;      // xyz : haut caméra, w : rapport largeur/hauteur
    vec4 misc;    // x : nombre de corps, y : taille d'un pixel (rad), z : temps (s)
    vec4 vessel;  // xyz : centre vaisseau relatif caméra (km), w : rayon (km), ≤ 0 = absent
} u;

const float PI = 3.14159265358979;

// Albédo d'un corps au point de normale n (repère inertiel). Le niveau de mip
// suit la taille d'un pixel au sol : pas de scintillement vu de loin.
vec3 surfaceColor(BodyGpu b, vec3 n, float t)
{
    if (b.tex.x < 0.0)
        return b.color.rgb;

    float c = b.tex.y;
    float s = b.tex.z;
    vec3 d = vec3(n.x * c - n.z * s, n.y, n.x * s + n.z * c); // repère du corps
    float lon = atan(-d.z, d.x);
    float lat = asin(clamp(d.y, -1.0, 1.0));
    vec2 uv = vec2(lon / (2.0 * PI) + 0.5, 0.5 - lat / PI);

    float texel = 2.0 * PI * b.pos_radius.w / 2048.0;     // km par texel à l'équateur
    float footprint = u.misc.y * t;                        // km par pixel à cette distance
    float lod = log2(max(footprint / texel, 1.0));
    return textureLod(u_planets, vec3(uv, b.tex.x), lod).rgb;
}

float hash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

vec3 stars(vec3 dir)
{
    vec3 cell = floor(dir * 300.0);
    float h = hash(cell);
    float star = smoothstep(0.9985, 1.0, h);
    float band = exp(-abs(dir.z) * 6.0) * 0.03; // voie lactée approximative (plan z ≈ 0)
    return vec3(star) * mix(vec3(0.7, 0.8, 1.0), vec3(1.0, 0.9, 0.7), hash(cell + 7.0)) + vec3(band * 0.8, band * 0.85, band);
}

void main()
{
    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);
    // Vulkan : y de l'écran vers le bas
    vec3 dir = normalize(f + r * v_ndc.x * u.forward.w * u.up.w - up * v_ndc.y * u.forward.w);

    vec3 color = stars(dir);
    float nearest = 1e30;
    int count = int(u.misc.x);

    // Soleil : première étoile de la liste
    vec3 sunPos = vec3(0.0);
    for (int i = 0; i < count; i++)
        if (u_scene.bodies[i].color.a > 0.5) { sunPos = u_scene.bodies[i].pos_radius.xyz; break; }

    for (int i = 0; i < count; i++)
    {
        vec3 c = u_scene.bodies[i].pos_radius.xyz;
        float rad = u_scene.bodies[i].pos_radius.w;
        vec4 albedo = u_scene.bodies[i].color;
        bool isStar = albedo.a > 0.5;
        float dist = length(c);
        float cosA = dot(dir, c / dist);
        float angle = acos(clamp(cosA, -1.0, 1.0));
        float angRad = asin(clamp(rad / dist, 0.0, 1.0));

        if (isStar)
        {
            // Halo visible même quand le disque est plus petit qu'un pixel
            float glow = exp(-max(angle - angRad, 0.0) / max(angRad * 2.0, u.misc.y * 3.0));
            color += albedo.rgb * glow * 0.6;
        }

        // Intersection rayon / sphère (caméra dans la sphère — au fond d'un
        // cratère sous le rayon moyen — : on ne voit pas la sphère de l'intérieur).
        float b = dot(dir, c);
        float h = b * b - (dist * dist - rad * rad);
        float t = b - sqrt(max(h, 0.0));
        if (h >= 0.0 && b > 0.0 && t > 0.0)
        {
            if (t < nearest)
            {
                nearest = t;
                vec3 p = dir * t;
                vec3 n = normalize(p - c);
                vec3 surface = surfaceColor(u_scene.bodies[i], n, t);
                if (isStar)
                    color = surface * 1.5;
                else
                {
                    float light = max(dot(n, normalize(sunPos - p)), 0.0);
                    float rim = pow(1.0 - max(dot(n, -dir), 0.0), 3.0) * light;
                    color = surface * (light + 0.02) + vec3(0.3, 0.5, 1.0) * rim * 0.5;
                }
            }
        }
        else if (!isStar && angle < u.misc.y * 1.5 && dist < nearest)
        {
            // Corps trop petit pour être résolu : point lumineux
            color = max(color, albedo.rgb);
        }
    }

    // Vaisseau : sphère minuscule, éclairée par le Soleil, réduite à un point
    // quand la caméra est trop loin pour le résoudre.
    if (u.vessel.w > 0.0)
    {
        vec3 c = u.vessel.xyz;
        float rad = u.vessel.w;
        float dist = length(c);
        float b = dot(dir, c);
        float h = b * b - (dist * dist - rad * rad);
        if (h >= 0.0 && b > 0.0)
        {
            float t = b - sqrt(h);
            if (t < nearest)
            {
                vec3 p = dir * t;
                vec3 n = normalize(p - c);
                vec3 L = normalize(sunPos - p);
                vec3 albedo = vec3(0.72, 0.74, 0.78);
                float diff = max(dot(n, L), 0.0);
                float spec = pow(max(dot(reflect(-L, n), -dir), 0.0), 32.0);
                float rim = pow(1.0 - max(dot(n, -dir), 0.0), 3.0);
                color = albedo * (diff + 0.03) + vec3(0.3, 0.5, 1.0) * rim * 0.4 + vec3(1.0) * spec * 0.5;
                nearest = t;
            }
        }
        else
        {
            float angle = acos(clamp(dot(dir, c / max(dist, 1e-6)), -1.0, 1.0));
            if (angle < u.misc.y * 1.2 && dist < nearest)
                color = max(color, vec3(0.72, 0.74, 0.78));
        }
    }

    o_color = vec4(color, 1.0);
}

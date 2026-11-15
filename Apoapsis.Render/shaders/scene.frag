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
    vec4 tex;        // x : couche de texture (< 0 : couleur unie), y/z : cos/sin de la rotation propre, w : sommet de l'atmosphère (km)
    vec4 atmo;       // rgb : diffusion au sol (1/km), w : hauteur d'échelle (km)
    vec4 extra;      // x : couche des nuages (< 0 : aucune), y : couche de nuit, z : altitude des nuages (km)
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
// Coordonnées de texture (équirectangulaires, repère du corps) d'une direction inertielle.
vec2 bodyUv(BodyGpu b, vec3 n)
{
    float c = b.tex.y;
    float s = b.tex.z;
    vec3 d = vec3(n.x * c - n.z * s, n.y, n.x * s + n.z * c); // repère du corps
    float lon = atan(-d.z, d.x);
    float lat = asin(clamp(d.y, -1.0, 1.0));
    return vec2(lon / (2.0 * PI) + 0.5, 0.5 - lat / PI);
}

// Niveau de mip suivant la taille d'un pixel au sol à la distance t.
float bodyLod(BodyGpu b, float t)
{
    float texel = 2.0 * PI * b.pos_radius.w / 2048.0;     // km par texel à l'équateur
    float footprint = u.misc.y * t;                        // km par pixel à cette distance
    return log2(max(footprint / texel, 1.0));
}

vec3 surfaceColor(BodyGpu b, vec3 n, float t)
{
    if (b.tex.x < 0.0)
        return b.color.rgb;
    return textureLod(u_planets, vec3(bodyUv(b, n), b.tex.x), bodyLod(b, t)).rgb;
}

// Lumières des villes, du côté nuit (émissives).
vec3 nightLights(BodyGpu b, vec3 n, float t, float light)
{
    if (b.extra.y < 0.0)
        return vec3(0.0);
    vec3 lights = textureLod(u_planets, vec3(bodyUv(b, n), b.extra.y), bodyLod(b, t)).rgb;
    return lights * (1.0 - smoothstep(0.0, 0.18, light)) * 1.3;
}

// Couche nuageuse : coque à R + h, vue d'en haut (entrée) ou d'en dessous (sortie).
// Renvoie la couleur des nuages éclairés et leur opacité au premier passage avant tMax.
vec4 clouds(BodyGpu b, vec3 dir, float tMax, vec3 sunPos)
{
    if (b.extra.x < 0.0)
        return vec4(0.0);
    vec3 c = b.pos_radius.xyz;
    float rc = b.pos_radius.w + b.extra.z;
    float bb = dot(dir, c);
    float h = bb * bb - (dot(c, c) - rc * rc);
    if (h < 0.0)
        return vec4(0.0);
    float sq = sqrt(h);
    float inside = length(c) < rc ? 1.0 : 0.0;
    float t = inside > 0.5 ? bb + sq : bb - sq;
    if (t <= 0.0 || t >= tMax)
        return vec4(0.0);

    vec3 p = dir * t;
    vec3 n = normalize(p - c);
    float alpha = textureLod(u_planets, vec3(bodyUv(b, n), b.extra.x), bodyLod(b, t)).r;
    alpha = smoothstep(0.12, 0.85, alpha) * 0.95;
    float light = max(dot(n, normalize(sunPos - p)), 0.0);
    return vec4(vec3(0.04 + 0.96 * light), alpha);
}

// Intensité du Soleil pour la diffusion (calée pour un ciel de midi ~ 0,8 en bleu).
const float SUN = 3.5;

// Diffusion simple dans l'atmosphère d'un corps le long du rayon [0, tMax] :
// 16 échantillons, densité exp(-h/H), ombre de la planète, transmission vers le
// Soleil par l'approximation de Chapman (H / cos z, plafonnée à l'horizon).
// Renvoie la lumière diffusée ; trans reçoit la transmission du rayon.
vec3 atmosphere(BodyGpu b, vec3 dir, float tMax, vec3 sunPos, out vec3 trans)
{
    trans = vec3(1.0);
    float top = b.tex.w;
    if (top <= 0.0)
        return vec3(0.0);

    vec3 c = b.pos_radius.xyz;
    float R = b.pos_radius.w;
    float Ra = R + top;
    float H = b.atmo.w;
    vec3 beta = b.atmo.rgb;

    float bb = dot(dir, c);
    float d2 = dot(c, c) - bb * bb;
    if (d2 > Ra * Ra)
        return vec3(0.0);
    float hl = sqrt(Ra * Ra - d2);
    float t0 = max(bb - hl, 0.0);
    float t1 = min(bb + hl, tMax);
    if (t1 <= t0)
        return vec3(0.0);

    const int N = 16;
    float ds = (t1 - t0) / float(N);
    vec3 sum = vec3(0.0);
    float depth = 0.0;
    for (int i = 0; i < N; i++)
    {
        float t = t0 + (float(i) + 0.5) * ds;
        vec3 p = dir * t;
        vec3 rel = p - c;
        float r = length(rel);
        float dens = exp(-max(r - R, 0.0) / H);
        depth += dens * ds * 0.5;

        vec3 up = rel / r;
        vec3 L = normalize(sunPos - p);
        float mu = dot(up, L);
        float horizon = -sqrt(max(1.0 - (R * R) / (r * r), 0.0));
        float lit = smoothstep(horizon - 0.015, horizon + 0.015, mu);
        float sunDepth = dens * min(H / max(mu, 1e-3), sqrt(1.5708 * r * H));

        sum += dens * exp(-beta * (depth + sunDepth)) * lit * ds;
        depth += dens * ds * 0.5;
    }

    trans = exp(-beta * depth);
    float cosTheta = dot(dir, normalize(sunPos));
    float phase = 0.75 * (1.0 + cosTheta * cosTheta);
    vec3 light = SUN * beta * sum * phase;
    vec3 sky = 1.0 - exp(-light); // compression douce : pas de blanc brûlé à l'horizon
    // Tempête de poussière : voile ocre (la poussière absorbe le bleu), Soleil et astres voilés.
    float dust = b.extra.w;
    if (dust > 0.0)
    {
        float l = max(max(sky.r, sky.g), sky.b);
        sky = mix(sky, vec3(0.62, 0.42, 0.25) * (0.25 + 1.1 * l), dust * 0.85);
        trans *= vec3(1.0 - 0.8 * dust);
    }
    return sky;
}

float hash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float vnoise(vec3 p)
{
    vec3 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

// Pôle nord et centre galactiques (J2000) dans le repère du jeu (écliptique, Y = nord).
const vec3 GAL_POLE = vec3(-0.86767, 0.49715, 0.00035);
const vec3 GAL_CENTER = vec3(-0.05488, -0.09648, 0.99382);

vec3 stars(vec3 dir)
{
    vec3 cell = floor(dir * 300.0);
    float h = hash(cell);

    // Voie lactée : bande sur le plan galactique, renflée et plus brillante vers le
    // centre (Sagittaire), grain d'étoiles et bandes de poussière sombres.
    float sinB = dot(dir, GAL_POLE);
    float cosL = dot(normalize(dir - GAL_POLE * sinB), GAL_CENTER);
    float bulge = 0.5 + 0.5 * cosL;
    float width = 0.09 + 0.12 * bulge * bulge;
    float band = exp(-sinB * sinB / (width * width));
    float grain = vnoise(dir * 40.0) * 0.6 + vnoise(dir * 140.0) * 0.4;
    float dust = smoothstep(0.35, 0.75, vnoise(dir * 18.0 + 3.0)) * exp(-sinB * sinB / 0.0025);
    float glow = band * (0.35 + 0.65 * bulge * bulge) * (0.55 + 0.45 * grain) * (1.0 - 0.75 * dust) * 0.1;
    vec3 milky = glow * mix(vec3(0.75, 0.82, 1.0), vec3(1.0, 0.88, 0.7), bulge);

    // Étoiles : plus nombreuses dans la bande.
    float star = smoothstep(0.9985 - 0.0012 * band, 1.0, h);
    return vec3(star) * mix(vec3(0.7, 0.8, 1.0), vec3(1.0, 0.9, 0.7), hash(cell + 7.0)) + milky;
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
                    color = surface * (light + 0.02) + vec3(0.3, 0.5, 1.0) * rim * 0.5
                          + nightLights(u_scene.bodies[i], n, t, light);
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

    // Nuages (Terre) : au-dessus du sol, sous l'atmosphère.
    for (int i = 0; i < count; i++)
    {
        vec4 cl = clouds(u_scene.bodies[i], dir, nearest, sunPos);
        color = mix(color, cl.rgb, cl.a);
    }

    // Atmosphères traversées par le rayon (jusqu'au premier corps touché) :
    // l'arrière-plan est atténué, la lumière diffusée s'ajoute ; un ciel de jour
    // éteint les étoiles.
    for (int i = 0; i < count; i++)
    {
        if (u_scene.bodies[i].tex.w <= 0.0)
            continue;
        vec3 trans;
        vec3 sky = atmosphere(u_scene.bodies[i], dir, nearest, sunPos, trans);
        float glare = nearest >= 1e29 ? exp(-dot(sky, vec3(0.3, 0.59, 0.11)) * 8.0) : 1.0;
        color = color * trans * glare + sky;
    }

    o_color = vec4(color, 1.0);
}

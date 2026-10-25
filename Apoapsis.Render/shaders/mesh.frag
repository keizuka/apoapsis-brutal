#version 450
// Vaisseaux et installations : Lambert + reflet spéculaire du Soleil, lumière du
// ciel en hémisphère, projecteurs du pas de tir, et matériaux procéduraux dans le
// repère de la pièce (v_local, en mètres) : panneaux rivetés et patinés, mousse
// isolante, tuiles et couvertures d'orbiteur, métal brossé, ablateur carbonisé,
// cellules solaires, tuyères à tubes de refroidissement, pneus, verrières.
// Les faces arrière sont jetées (le maillage n'a pas d'enroulement garanti).
layout(location = 0) in vec3 v_normal;
layout(location = 1) in vec4 v_color;
layout(location = 2) in vec3 v_viewPos;
layout(location = 3) in vec3 v_local;
layout(location = 4) flat in uint v_material;
layout(location = 5) in vec3 v_tex;
layout(location = 0) out vec4 o_color;

struct BodyGpu
{
    vec4 pos_radius; // xyz : centre relatif caméra (km), w : rayon (km)
    vec4 color;
    vec4 tex;        // x : couche, y/z : cos/sin de la rotation propre, w : sommet de l'atmosphère (km)
    vec4 atmo;       // rgb : diffusion au sol (1/km), w : hauteur d'échelle (km)
    vec4 extra;      // x : couche des nuages (< 0 : aucune), y : couche de nuit, z : altitude des nuages (km)
};

layout(set = 0, binding = 0, std430) readonly buffer Bodies
{
    BodyGpu bodies[];
} u_scene;

layout(set = 1, binding = 3) uniform sampler2DArray u_models;
layout(set = 1, binding = 4) uniform sampler2D u_shadow;

// Part éclairée par le Soleil (1) ou dans l'ombre d'un maillage (0), filtrage 3 × 3.
float sunVisibility(vec3 viewPos)
{
    BodyGpu s = u_scene.bodies[255];
    if (s.atmo.w <= 0.0)
        return 1.0;
    vec3 p = viewPos - s.pos_radius.xyz;
    vec2 uv = vec2(dot(p, s.color.xyz), dot(p, s.tex.xyz)) / s.pos_radius.w * 0.5 + 0.5;
    float depth = 0.5 - dot(p, s.atmo.xyz) / (2.0 * s.color.w);
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || depth > 1.0)
        return 1.0;
    float lit = 0.0;
    vec2 texel = vec2(1.0 / 2048.0);
    for (int i = -1; i <= 1; i++)
        for (int j = -1; j <= 1; j++)
            lit += depth - 0.0015 <= texture(u_shadow, uv + vec2(i, j) * texel).r ? 1.0 : 0.0;
    return lit / 9.0;
}

layout(push_constant) uniform Scene
{
    vec4 forward;
    vec4 up;
    vec4 misc;
    vec4 vessel;
    vec4 skyUp;      // xyz : verticale locale
    vec4 padLight;   // xyz : projecteurs du pas de tir (km, relatif caméra), w : puissance
    vec4 pad1;
    vec4 sky;        // rgb : lumière ambiante du ciel (0 dans le vide)
} u;

// Matériaux (MeshVertex.Material, PartModel.Mat).
const uint M_PLAIN = 0u, M_PANELS = 1u, M_FOAM = 2u, M_ORBITER = 3u, M_BRUSHED = 5u,
           M_ABLATOR = 6u, M_SOLAR = 7u, M_NOZZLE = 8u, M_TIRE = 9u, M_CANOPY = 10u, M_SMOKE = 11u,
           M_AIRFRAME = 12u, M_AIRFRAME_WING = 13u;

const float PI = 3.14159265;

float hash(vec3 p)
{
    p = fract(p * 0.3183099 + 0.1);
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 x)
{
    vec3 i = floor(x);
    vec3 f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i + vec3(0, 0, 0)), hash(i + vec3(1, 0, 0)), f.x),
                   mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x),
                   mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

float fbm(vec3 p)
{
    float a = 0.5, s = 0.0;
    for (int i = 0; i < 4; i++)
    {
        s += a * noise(p);
        p *= 2.03;
        a *= 0.5;
    }
    return s;
}

// Coordonnées « déroulées » d'une surface de révolution : arc (m) et hauteur (m).
vec2 unwrap(vec3 p)
{
    float r = length(p.xz);
    return vec2(atan(p.z, p.x) * max(r, 0.05), p.y);
}

void main()
{
    if ((v_material & 0xFFu) == M_SMOKE)
    {
        // Bouffée de fumée (panneau face à la caméra) : disque doux et grumeleux,
        // opacité dans l'alpha de la couleur ; éclairée par le Soleil et le ciel.
        vec2 q = v_tex.xy * 2.0 - 1.0;
        float d = length(q);
        float lumps = noise(vec3(v_tex.xy * 5.0, v_local.x));
        float a = v_color.a * smoothstep(1.0, 0.35, d + 0.25 * (lumps - 0.5));
        if (a < 0.003)
            discard;
        if (v_local.y > 0.5)
        {
            // Plasma : lumineux par lui-même, plus chaud au cœur.
            o_color = vec4(v_color.rgb * (1.2 + 0.8 * (1.0 - d)), a);
            return;
        }
        vec3 sp = u_scene.bodies[0].pos_radius.xyz;
        vec3 ts = length(sp) > 1e-6 ? normalize(sp - v_viewPos) : vec3(0.0, 1.0, 0.0);
        // Faux volume : le côté tourné vers le Soleil plus clair.
        float lit = (0.55 + 0.45 * dot(normalize(v_normal), ts)) * sunVisibility(v_viewPos);
        vec3 col = v_color.rgb * (u.sky.rgb * 1.2 + vec3(0.06) + vec3(1.0, 0.97, 0.92) * lit * 0.95);
        if (u.padLight.w > 0.0)
            col += v_color.rgb * vec3(1.0, 0.85, 0.65) * u.padLight.w / (1.0 + pow(length(u.padLight.xyz - v_viewPos) * 1000.0, 2.0) / 6400.0);
        o_color = vec4(col, a);
        return;
    }

    vec3 n = normalize(v_normal);
    vec3 view = normalize(-v_viewPos);
    if (dot(n, view) < -0.02)
        discard;

    if (v_color.a < 0.5)
    {
        o_color = vec4(v_color.rgb, 1.0); // flammes, feux : émissifs
        return;
    }

    // Finition codée dans l'alpha : 1 peinture, 0,85 métal, 0,66 mat, 0,55 verre.
    bool paint = v_color.a > 0.93;
    bool metal = !paint && v_color.a > 0.75;
    bool glass = v_color.a < 0.6;

    vec3 baseColor = v_color.rgb;
    // Modèle glTF texturé : la texture module la couleur de base du matériau.
    // Alpha : les décalques (drapeaux, inscriptions) laissent voir la couleur du matériau.
    if (v_tex.z >= 0.0)
    {
        vec4 t = texture(u_models, v_tex);
        baseColor = mix(baseColor, baseColor * t.rgb, t.a);
    }
    float shine = 1.0;   // module le reflet
    vec3 p = v_local;
    vec2 uv = unwrap(p);
    uint mat = v_material & 0xFFu;
    bool bellyFace = (v_material & 0x100u) != 0u;

    if (mat == M_PANELS || (mat == M_PLAIN && paint))
    {
        // Panneaux : jointures tous les mètres et tous les 45°, rivets le long des
        // jointures horizontales, teinte par panneau, coulures de crasse verticales.
        float ring = abs(fract(p.y + 0.5) - 0.5);
        float azimuth = atan(p.z, p.x) / (PI / 4.0);
        float seam = abs(fract(azimuth + 0.5) - 0.5) * length(p.xz) * 0.785;
        float line = 1.0 - smoothstep(0.004, 0.02, min(ring, seam));
        vec2 cell = floor(vec2(uv.x / 0.12, p.y * 4.0));
        float rivet = 0.0;
        if (ring < 0.05)
        {
            vec2 rv = vec2(fract(uv.x / 0.12) - 0.5, (ring - 0.03) / 0.12);
            rivet = 1.0 - smoothstep(0.08, 0.16, length(rv));
        }
        float tint = fract(sin(dot(floor(vec2(p.y, azimuth)), vec2(12.9898, 78.233))) * 43758.5453);
        float streak = fbm(vec3(uv.x * 3.0, p.y * 0.25, 0.0));
        baseColor *= (0.93 + 0.08 * tint) * (1.0 - 0.35 * line) * (0.9 + 0.12 * streak);
        baseColor = mix(baseColor, baseColor * 0.75, rivet * 0.6);
    }
    else if (mat == M_FOAM)
    {
        // Mousse isolante projetée : grain épais, plaques un peu plus sombres.
        float grain = fbm(p * 14.0);
        float patches = fbm(vec3(uv * 0.35, 3.0));
        baseColor *= 0.9 + 0.16 * grain;
        baseColor *= 0.94 + 0.1 * patches;
        shine = 0.15;
    }
    else if (mat == M_ORBITER)
    {
        // Orbiteur : ventre (faces tournées vers −Z du vaisseau) en tuiles noires de
        // 15 cm à joints clairs ; dessus en couvertures blanches matelassées.
        float belly = bellyFace ? 1.0 : 0.0;
        vec2 tile = vec2(p.x + p.z * 0.3, p.y) / 0.15;
        vec2 f = abs(fract(tile) - 0.5);
        float gap = 1.0 - smoothstep(0.43, 0.48, max(f.x, f.y));
        float tileTint = hash(vec3(floor(tile), 1.0));
        vec3 black = vec3(0.07, 0.07, 0.075) * (0.75 + 0.5 * tileTint);
        black = mix(vec3(0.32, 0.31, 0.3), black, gap);
        vec2 quilt = abs(fract(vec2(uv.x, p.y) / 0.6) - 0.5);
        float pillow = 1.0 - 0.18 * pow(max(quilt.x, quilt.y) * 2.0, 4.0);
        vec3 white = vec3(0.9, 0.9, 0.87) * pillow * (0.92 + 0.1 * fbm(p * 3.0));
        baseColor = mix(white, black, belly);
        shine = 0.2;
    }
    else if (mat == M_BRUSHED)
    {
        float brushed = noise(vec3(uv.x * 60.0, p.y * 0.8, 0.0));
        baseColor *= 0.85 + 0.25 * brushed;
        shine = 1.3;
    }
    else if (mat == M_ABLATOR)
    {
        // Ablateur en nid d'abeilles, noirci et craquelé.
        vec2 h = vec2(p.x, p.z) / 0.06;
        vec2 hex = abs(fract(h + vec2(0.5 * floor(h.y), 0.0)) - 0.5);
        float wall = smoothstep(0.38, 0.47, max(hex.x, hex.y));
        float char_ = fbm(p * 5.0);
        baseColor = mix(baseColor, vec3(0.06, 0.05, 0.045), 0.55 * char_);
        baseColor *= 1.0 - 0.25 * wall;
        shine = 0.05;
    }
    else if (mat == M_SOLAR)
    {
        // Cellules de 15 cm : bleu nuit, quadrillage argenté, reflet vif.
        vec2 c = abs(fract(vec2(p.x, p.y) / 0.15) - 0.5);
        float grid = smoothstep(0.42, 0.47, max(c.x, c.y));
        float fingers = smoothstep(0.46, 0.5, abs(fract(p.x / 0.0375) - 0.5) * 2.0 - 0.5) * 0.3;
        baseColor = mix(vec3(0.04, 0.07, 0.2), vec3(0.65, 0.66, 0.7), max(grid, fingers));
        shine = 2.0;
    }
    else if (mat == M_NOZZLE)
    {
        // Tuyère à tubes de refroidissement (≈ 2 cm) et teintes de chauffe : bleuie
        // au col, dorée plus bas.
        float tubes = abs(fract(atan(p.z, p.x) / (2.0 * PI) * 180.0) - 0.5) * 2.0;
        baseColor *= 0.82 + 0.25 * smoothstep(0.0, 0.6, tubes);
        float heat = clamp(0.5 + 0.5 * sin(p.y * 2.0 + 1.0), 0.0, 1.0);
        baseColor = mix(baseColor, baseColor * vec3(0.8, 0.85, 1.25), 0.35 * heat);
        baseColor = mix(baseColor, baseColor * vec3(1.25, 1.05, 0.7), 0.25 * (1.0 - heat));
        shine = 1.1;
    }
    else if (mat == M_AIRFRAME)
    {
        // Fuselage d'avion (axe Y, dos = +Z) : panneaux rectangulaires de 0,8 × 0,6 m,
        // rivets le long des jointures, teinte par panneau ; sur une peinture claire,
        // liseré bleu et filet rouge sur les flancs, ventre gris.
        float r = max(length(p.xz), 0.05);
        float arc = atan(p.x, p.z) * r;
        vec2 g = vec2(arc / 0.6, p.y / 0.8);
        vec2 f = abs(fract(g) - 0.5);
        float edge = max(f.x, f.y);
        float line = smoothstep(0.482, 0.497, edge);
        vec2 dots = fract(vec2(arc, p.y) / 0.045) - 0.5;
        float rivet = (1.0 - smoothstep(0.12, 0.28, length(dots))) * smoothstep(0.43, 0.46, edge) * (1.0 - line);
        float tint = hash(vec3(floor(g), 3.0));
        if (dot(baseColor, vec3(0.333)) > 0.6)
        {
            float zr = p.z / r;
            baseColor = mix(baseColor, vec3(0.6, 0.62, 0.65), smoothstep(-0.55, -0.68, zr));
            baseColor = mix(baseColor, vec3(0.1, 0.17, 0.38), 1.0 - smoothstep(0.06, 0.075, abs(zr - 0.02)));
            baseColor = mix(baseColor, vec3(0.72, 0.1, 0.08), 1.0 - smoothstep(0.012, 0.02, abs(zr - 0.13)));
        }
        baseColor *= (0.95 + 0.07 * tint) * (1.0 - 0.32 * line) * (1.0 - 0.12 * rivet);
        baseColor *= 0.94 + 0.08 * fbm(vec3(arc * 0.5, p.y * 0.3, 1.0));
        shine = 0.7;
    }
    else if (mat == M_AIRFRAME_WING)
    {
        // Voilure : bord d'attaque en métal nu, longerons (lignes de rivets), panneaux
        // tous les 0,9 m d'envergure, fente de la gouverne au bord de fuite.
        float chord = v_tex.x;
        float spanLine = smoothstep(0.482, 0.497, abs(fract(p.x / 0.9) - 0.5));
        float spar = 0.0;
        for (int k = 0; k < 3; k++)
            spar = max(spar, 1.0 - smoothstep(0.003, 0.007, abs(chord - (0.15 + 0.25 * float(k)))));
        float hinge = 1.0 - smoothstep(0.004, 0.012, abs(chord - 0.76));
        float dots = 1.0 - smoothstep(0.12, 0.28, length(fract(vec2(p.x / 0.045, chord * 60.0)) - 0.5));
        float rivet = dots * max(spar, smoothstep(0.43, 0.46, abs(fract(p.x / 0.9) - 0.5)));
        float tint = hash(vec3(floor(p.x / 0.9), floor(chord * 4.0), 5.0));
        baseColor *= (0.95 + 0.06 * tint) * (1.0 - 0.28 * spanLine) * (1.0 - 0.18 * spar) * (1.0 - 0.1 * rivet);
        baseColor *= 1.0 - 0.55 * hinge;
        float bare = 1.0 - smoothstep(0.06, 0.1, chord);
        baseColor = mix(baseColor, vec3(0.74, 0.75, 0.78), bare);
        shine = mix(0.7, 1.4, bare);
    }
    else if (mat == M_TIRE)
    {
        float tread = step(0.5, fract(atan(p.y, p.x) / (2.0 * PI) * 40.0));
        baseColor *= 0.8 + 0.3 * tread;
        shine = 0.1;
    }

    vec3 sunPos = u_scene.bodies[0].pos_radius.xyz;
    vec3 toSun = length(sunPos) > 1e-6 ? normalize(sunPos - v_viewPos) : vec3(0.0, 1.0, 0.0);
    float ndl = max(dot(n, toSun), 0.0) * sunVisibility(v_viewPos);
    float shininess = glass ? 160.0 : metal ? 48.0 : paint ? 24.0 : 8.0;
    float strength = (glass ? 1.2 : metal ? 0.7 : paint ? 0.35 : 0.08) * shine;
    float spec = pow(max(dot(reflect(-toSun, n), view), 0.0), shininess) * ndl * strength;
    vec3 specColor = metal ? mix(vec3(1.0), baseColor, 0.5) : vec3(1.0);

    // Ciel : éclairage d'hémisphère (couleur du ciel en haut, sol plus terne en bas).
    vec3 upDir = normalize(u.skyUp.xyz + vec3(1e-6));
    float hemi = 0.5 + 0.5 * dot(n, upDir);
    vec3 skyLight = u.sky.rgb * mix(vec3(0.35, 0.3, 0.22), vec3(1.0), hemi);

    // Reflet de l'environnement pour le métal et le verre : ciel au-dessus, sol en dessous.
    vec3 r = reflect(-view, n);
    float up_ = dot(r, upDir);
    vec3 envSky = max(u.sky.rgb * 1.6, vec3(0.04, 0.05, 0.07));
    vec3 envColor = mix(envSky * vec3(0.45, 0.4, 0.33), envSky, smoothstep(-0.2, 0.3, up_));
    float fresnel = pow(1.0 - max(dot(n, view), 0.0), 4.0);
    vec3 env = metal ? baseColor * envColor * 0.6 + envColor * fresnel * 0.25
             : glass ? envColor * (0.35 + 0.65 * fresnel)
             : paint ? envColor * fresnel * 0.15 : vec3(0.0);

    // Projecteurs du pas de tir (la nuit) : lumière chaude, atténuée sur ~80 m.
    vec3 flood = vec3(0.0);
    if (u.padLight.w > 0.0)
    {
        vec3 toLamp = u.padLight.xyz - v_viewPos;
        float meters = length(toLamp) * 1000.0;
        float fall = u.padLight.w / (1.0 + meters * meters / 6400.0);
        flood = vec3(1.0, 0.9, 0.72) * fall * (0.35 + 0.65 * max(dot(n, normalize(toLamp)), 0.0));
    }
    vec3 lit = baseColor * (0.06 + 0.9 * ndl + skyLight + flood) + env + specColor * spec;
    // Verrière (passe transparente) : on voit au travers, le reflet monte en incidence rasante.
    if (mat == M_CANOPY)
    {
        o_color = vec4(lit, clamp(0.22 + 0.7 * fresnel + spec * 0.5, 0.0, 0.95));
        return;
    }
    o_color = vec4(lit, 1.0);
}

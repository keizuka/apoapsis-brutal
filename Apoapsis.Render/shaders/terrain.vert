#version 450
// Terrain voxel : un tronçon par draw. Sommet en mètres dans le repère du corps,
// relatif au centre du tronçon ; le push constant donne ce centre relatif à la
// caméra (km, repère inertiel) et la rotation propre du corps. Rien de grand
// ne passe en float : la précision reste au mètre à l'échelle planétaire.
//
// Profondeur inversée à plan lointain infini : z_ndc = near / z (1 au plan
// proche, 0 à l'infini) — le D32 garde sa précision jusqu'à l'horizon.
layout(location = 0) in vec3 in_pos;    // m, repère du corps, relatif au centre du tronçon
layout(location = 1) in vec4 in_packed; // normale (SNORM8 ×3) + matière (0 roche, 1 eau)
layout(location = 2) in vec2 in_morph;  // x : écart radial au relief du niveau parent (m), y : taille du tronçon (m)

layout(location = 0) out vec3 v_normal;   // repère inertiel
layout(location = 1) out vec3 v_bodyPos;  // km, repère du corps (texture, détail)
layout(location = 2) out vec3 v_viewPos;  // km, relatif à la caméra
layout(location = 3) out float v_material;

layout(push_constant) uniform Scene
{
    vec4 forward; // xyz : visée, w : tan(fov/2)
    vec4 up;      // xyz : haut, w : rapport largeur/hauteur
    vec4 misc;    // w : hauteur d'échelle de l'atmosphère (km)
    vec4 vessel;
    vec4 origin;  // xyz : centre du tronçon relatif caméra (km), w : cos(rotation)
    vec4 center;  // xyz : centre du tronçon, repère du corps (km), w : sin(rotation)
    vec4 body;    // x : rayon (km), y : couche, z : sol prêt, w : drapeaux
    vec4 haze;    // rgb : diffusion au sol (1/km), a : 1 si atmosphère
} u;

const float NEAR = 0.0005; // km (50 cm)

vec3 toInertial(vec3 v)
{
    float c = u.origin.w;
    float s = u.center.w;
    return vec3(c * v.x + s * v.z, v.y, -s * v.x + c * v.z);
}

void main()
{
    vec3 local = in_pos * 0.001;
    // Géomorphing : le parent remplace l'enfant quand la caméra est à 2 × facteur de subdivision tailles
    // d'enfant (u.misc.x) ; à l'approche, le sommet glisse vers la forme du parent, sans saut.
    if (in_morph.y > 0.0 && u.misc.x > 0.0 && abs(in_morph.x) <= in_morph.y * 0.25)
    {
        float d = length(u.origin.xyz + toInertial(local)) / (in_morph.y * 0.001);
        float swap = 2.0 * max(u.misc.x, 1.0);
        float t = clamp((d - 0.6 * swap) / (0.4 * swap), 0.0, 1.0);
        local -= normalize(u.center.xyz + local) * (in_morph.x * 0.001 * t);
    }
    vec3 p = u.origin.xyz + toInertial(local);

    vec3 f = normalize(u.forward.xyz);
    vec3 r = normalize(cross(f, u.up.xyz));
    vec3 up = cross(r, f);

    float z = dot(p, f);
    float tanHalf = u.forward.w;
    float aspect = u.up.w;

    gl_Position = vec4(
        dot(p, r) / (tanHalf * aspect),
        -dot(p, up) / tanHalf,
        NEAR,
        z);

    v_normal = toInertial(in_packed.xyz);
    v_bodyPos = u.center.xyz + local;
    v_viewPos = p;
    v_material = in_packed.w * 127.0; // octet de matière brut
}

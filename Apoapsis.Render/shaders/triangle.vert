#version 450
// Triangle de démonstration : les positions sont générées par gl_VertexIndex,
// aucun buffer de vertices n'est nécessaire pour valider la chaîne de rendu.
layout(location = 0) out vec3 v_color;

vec2 positions[3] = vec2[](
    vec2( 0.00, -0.65),
    vec2( 0.65,  0.55),
    vec2(-0.65,  0.55)
);
vec3 colors[3] = vec3[](
    vec3(0.95, 0.35, 0.25),
    vec3(0.30, 0.85, 0.45),
    vec3(0.30, 0.55, 0.95)
);

void main()
{
    gl_Position = vec4(positions[gl_VertexIndex], 0.0, 1.0);
    v_color = colors[gl_VertexIndex];
}

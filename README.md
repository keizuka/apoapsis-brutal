# apoapsis-brutal

Port du jeu *apoapsis* (simulation spatiale type KSP) sous Linux, en C#/.NET,
avec le framework [BRUTAL](https://github.com/ahwootech/BRUTAL) — et **uniquement**
ses APIs officielles (enveloppes `Glfw`/`Vulkan`/`ShaderC`/`ImGui`, zéro P/Invoke).

Le projet Godot d'origine reste la référence pour la logique du jeu :
`~/Projects/apoapsis`.

## Étapes

- **Étape 1 (faite)** — socle officiel BRUTAL : fenêtre Glfw → instance/device
  Vulkan → swapchain + render pass (écrits maison dans le style du
  `VulkanBackend` officiel) → pipeline compilé au lancement par shaderc →
  backends ImGui officiels (`GlfwBackend` + `VulkanBackend`).
- **Étape 2 (faite)** — développement du jeu : système solaire képlérien
  J2000 (10 corps, storage buffer), moteur d'orbites, vaisseau on-rails,
  warp ×1 à ×1 000 000, caméra carte, UI ImGui (télémétrie, rails de
  warp, liste des corps).
- **Étape 3 (à venir)** — cockpit / vue vol, VAB, systèmes de vaisseau.

## Organisation

| Dossier | Rôle |
| --- | --- |
| `Apoapsis.Core` | Maths du vol orbital : `DVec3`, `Orbit` (port de `orbit.gd`), `CelestialBody`, `SolarSystem` (éléments J2000, SOI), `Vessel` |
| `Apoapsis.Tests` | xunit : réplique de `test_orbit.gd` + tests du système solaire (12/12 verts) |
| `Apoapsis.Render` | Chaîne de rendu : fenêtre, Vulkan, swapchain, shaders (raytracer SSBO + lignes d'orbite), backends ImGui |
| `Apoapsis.Game` | Boucle de jeu : système solaire, vaisseau on-rails, warp, SOI, `BuildScene` |
| `Apoapsis.Editor` | Point d'entrée, caméra carte, UI ImGui |

## Construction

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"

dotnet build apoapsis.sln
dotnet test Apoapsis.Tests
dotnet run --project Apoapsis.Editor
```

Les shaders GLSL sont compilés en SPIR-V au lancement (`ShaderCompiler`, via
`Ahwoo.Brutal.ShaderC`), pas de glslangValidator à installer.

Raccourcis clavier : clic droit + glisser = caméra, molette = zoom,
**Z** / **X** = réduire / augmenter l'accélération du temps (rails
×1 → ×1 000 000).

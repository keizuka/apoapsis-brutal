# apoapsis-brutal

Port du jeu *apoapsis* (simulation spatiale type KSP) sous Linux, en C#/.NET,
avec le framework [BRUTAL](https://github.com/ahwootech/BRUTAL) — et **uniquement**
ses APIs officielles (enveloppes `Glfw`/`Vulkan`/`ShaderC`/`ImGui`, zéro P/Invoke).

Le projet Godot d'origine reste la référence pour la logique du jeu :
`~/Projects/apoapsis`.

## Étapes

- **Étape 1 (fait ici)** — socle officiel BRUTAL : fenêtre Glfw → instance/device
  Vulkan → swapchain + render pass (écrits maison dans le style du
  `VulkanBackend` officiel) → pipeline compilé au lancement par shaderc →
  backends ImGui officiels (`GlfwBackend` + `VulkanBackend`).
- **Étape 2** — développement du jeu : système solaire complet (storage buffer),
  moteur d'orbites, cockpit, VAB, etc. La logique sera portée depuis Godot et
  l'ancien port (`apoapsis-brutal-old`).

## Organisation

| Dossier | Rôle |
| --- | --- |
| `Apoapsis.Render` | Chaîne de rendu : fenêtre, Vulkan, swapchain, pipeline, shaders, backends ImGui |
| `Apoapsis.Editor` | Point d'entrée + UI ImGui de l'éditeur |

## Construction

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"

dotnet build apoapsis.sln
dotnet run --project Apoapsis.Editor
```

Les shaders GLSL sont compilés en SPIR-V au lancement (`ShaderCompiler`, via
`Ahwoo.Brutal.ShaderC`), pas de glslangValidator à installer.

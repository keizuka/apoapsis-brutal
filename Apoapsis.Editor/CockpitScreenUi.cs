using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Contenu des écrans de planche, dessiné dans la toile hors écran du cockpit :
/// fond vert sombre, titre de page et barre de remplissage. Les valeurs
/// numériques restent en géométrie 3D (CockpitInterior.DrawScreens), donc un
/// écran reste lisible même si la toile n'est pas rendue.
/// </summary>
public static class CockpitScreenUi
{
    public static void Build(Apoapsis.Game.Game game)
    {
        if (game.Cockpit is not { HasScreens: true } cockpit)
            return;

        var vessel = game.Vessel;
        var tanks = vessel.Parts.SelectMany(p => p.Modules).OfType<TankModule>().ToList();
        var fuel = tanks.Sum(t => t.Capacity) > 0.0 ? tanks.Sum(t => t.Amount) / tanks.Sum(t => t.Capacity) : 0.0;

        for (var i = 0; i < cockpit.Screens.Count; i++)
        {
            var screen = cockpit.Screens[i];
            var (x, y, w, h) = CockpitInterior.ScreenTile(i);
            ImGui.SetNextWindowPos(new float2(x, y));
            ImGui.SetNextWindowSize(new float2(w, h));
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground;
            if (!ImGui.Begin($"##ecran{i}", flags))
            {
                ImGui.End();
                continue;
            }

            var origin = new float2(x, y);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(origin, origin + new float2(w, h), new ImColor8(3, 12, 6, 255));
            dl.AddRect(origin, origin + new float2(w, h), new ImColor8(40, 140, 80, 255), 2f);
            dl.AddText(ImGui.GetFont(), 20f, origin + new float2(12f, 8f),
                new ImColor8(120, 255, 160, 255), screen.Arg.ToUpperInvariant());

            // Barre : carburant sur SYS, sinon poussée.
            var fraction = screen.Arg.ToUpperInvariant() == "SYS" ? fuel : vessel.Throttle;
            fraction = Math.Clamp(fraction, 0.0, 1.0);
            var bar = new float2(12f, h - 44f);
            dl.AddRectFilled(origin + bar, origin + new float2(w - 12f, h - 26f), new ImColor8(12, 40, 22, 255), 2f);
            dl.AddRectFilled(origin + bar, origin + new float2(12f + (float)((w - 24) * fraction), h - 26f),
                new ImColor8(60, 220, 120, 255), 2f);

            ImGui.End();
        }
    }
}

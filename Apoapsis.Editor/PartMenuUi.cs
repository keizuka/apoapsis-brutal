using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Menu d'une pièce (clic droit, comme KSP), en vol et à l'atelier : état des modules,
/// réglages (curseurs, cases) appliqués à la pièce et à ses symétriques, et actions
/// (larguer, parachute, mesurer, désamarrer) en vol.
/// </summary>
public static class PartMenuUi
{
    private static Part? _part;
    private static List<Part> _group = [];
    private static bool _flight;
    private static string _status = "";

    public static void Open(Part part, IEnumerable<Part> group, bool flight)
    {
        _part = part;
        _group = [.. group];
        if (!_group.Contains(part))
            _group.Insert(0, part);
        _flight = flight;
        _status = "";
    }

    public static void Close() => _part = null;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (_part is not { } p)
            return;
        // Un menu d'atelier ne survit pas au vol, et inversement.
        if (_flight == (game.View == ViewMode.Vab))
        {
            _part = null;
            return;
        }
        // En vol, la pièce a pu partir (largage, destruction).
        if (_flight && !game.Vessel.Parts.Contains(p))
        {
            _part = null;
            return;
        }
        var open = true;
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.Appearing);
        if (!ImGui.Begin($"{p.Name}{(_group.Count > 1 ? $"  (x{_group.Count})" : "")}###menu_piece", ref open))
        {
            ImGui.End();
            if (!open)
                _part = null;
            return;
        }

        foreach (var m in p.Modules)
            if (m.Status() is { Length: > 0 } status)
                Safe.TextDisabled($"{Label(m)} : {status}");
        if (p.Crew > 0 || p.CrewCapacity > 0)
            Safe.TextDisabled($"Équipage : {p.Crew} / {p.CrewCapacity}");

        var tweaks = Tweaks.For(p).ToList();
        if (tweaks.Count > 0)
            ImGui.Separator();
        foreach (var t in tweaks)
        {
            // Le remplissage des réservoirs ne se règle qu'à l'atelier ; l'allumage, qu'en vol.
            if ((t.Key == "tank.fill" && _flight) || (t.Key == "engine.on" && !_flight))
                continue;
            var value = Tweaks.Get(p, t.Key);
            if (t.Toggle)
            {
                var on = value >= 0.5;
                if (ImGui.Checkbox($"{t.Label}##{t.Key}", ref on))
                    Apply(t.Key, on ? 1.0 : 0.0);
            }
            else
            {
                var f = (float)value;
                ImGui.SetNextItemWidth(170f);
                if (ImGui.SliderFloat($"{t.Label} ({t.Unit})##{t.Key}", ref f, (float)t.Min, (float)t.Max, "%.0f"u8))
                    Apply(t.Key, f);
            }
        }

        if (_flight)
        {
            ImGui.Separator();
            if (p.Module<DecouplerModule>() is { Fired: false } || p.Module<FairingModule>() is { Deployed: false, Half: 0 })
            {
                if (ImGui.Button("Larguer"u8))
                    _status = game.FirePart(p);
            }
            if (p.Module<ParachuteModule>() is { State: ParachuteState.Stowed } && ImGui.Button("Déployer le parachute"u8))
                _status = game.FirePart(p);
            foreach (var (s, i) in p.Modules.OfType<ScienceModule>().Select((s, i) => (s, i)))
                if (ImGui.Button($"Mesurer : {Science.Label(s.Instrument)}##sci{i}"))
                    _status = game.Measure(s);
            // Plusieurs postes (CSM et LM amarrés) : l'équipage passe de l'un à l'autre.
            if (p.Module<CockpitModule>() is not null && p.Crew > 0 && game.Vessel.Parts.Contains(p) && game.Cockpit?.Part != p
                && ImGui.Button("S'installer à ce poste"u8))
                _status = game.SitAt(p) ? $"Installé : {p.Name}" : "Impossible";
            if (p.Module<DockingPortModule>() is { DockedTo: not null } && ImGui.Button("Désamarrer"u8))
            {
                game.UndockActive();
                _status = "Désamarré";
            }
        }
        if (_status.Length > 0)
            Safe.TextColored(new float4(0.6f, 0.9f, 1f, 1f), _status);
        ImGui.End();
        if (!open)
            _part = null;
    }

    private static void Apply(string key, double value)
    {
        foreach (var q in _group)
            Tweaks.Set(q, key, value);
    }

    private static string Label(PartModule m) => m switch
    {
        EngineModule => "Moteur",
        TankModule => "Réservoir",
        RcsModule => "RCS",
        BatteryModule => "Batterie",
        LifeSupportModule => "Vie",
        ParachuteModule => "Parachute",
        DecouplerModule => "Découpleur",
        WheelModule => "Roue",
        _ => m.Type,
    };

    /// <summary>
    /// Pièce du vaisseau sous un rayon (repère racine) : sphères englobantes des pièces,
    /// la plus proche le long du rayon.
    /// </summary>
    public static Part? Pick(Vessel v, DVec3 vesselAbs, DVec3 camPos, DVec3 ray) => PickHit(v, vesselAbs, camPos, ray)?.Part;

    /// <summary>Comme <see cref="Pick"/>, avec la distance le long du rayon (choix entre plusieurs vaisseaux).</summary>
    public static (Part Part, double Distance)? PickHit(Vessel v, DVec3 vesselAbs, DVec3 camPos, DVec3 ray)
    {
        Part? best = null;
        var bestT = double.PositiveInfinity;
        foreach (var part in v.Parts)
        {
            if (part.Hidden && part.Module<AeroSurfaceModule>() is null && part.Module<EngineModule>() is null)
                continue;
            var center = vesselAbs + v.Attitude.Rotate(part.Position - v.CenterOfMassLocal) - camPos;
            var r = Math.Max(part.Shape == "box" ? Math.Max(Math.Max(part.SizeX, part.SizeY), part.SizeZ) * 0.5 : Math.Max(part.Radius, part.Height * 0.5) * 0.85, 0.3);
            // Module posé seul : tout son bâtiment se clique (il déborde largement de la pièce).
            if (PartModel.BuildingOf(v, part) is { } building)
                r = Math.Max(r, building.Extent() * 0.6);
            var t = center.Dot(ray);
            if (t <= 0.0)
                continue;
            var miss = (center - ray * t).Length();
            if (miss < r && t < bestT)
                (best, bestT) = (part, t);
        }
        return best is null ? null : (best, bestT);
    }
}

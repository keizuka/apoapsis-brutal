using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Nœud de manœuvre : une impulsion Δv (prograde, normale, radiale) à un instant
/// de l'orbite courante.
/// </summary>
public sealed class ManeuverNode
{
    public double Ut;

    /// <summary>Δv (m/s) : X prograde, Y normale (h = r × v), Z radiale (vers l'extérieur).</summary>
    public DVec3 Dv;

    public double Total => Dv.Length();
}

/// <summary>
/// Planificateur de manœuvres (page MAN du MFD, port de <c>maneuvers.gd</c>) :
/// nœuds à l'apoapse ou au périapse, réglage par axe, circularisation et
/// exécution automatique — le SAS vise la poussée, les moteurs s'allument à
/// mi-durée de combustion avant le nœud et s'éteignent quand le Δv restant est
/// consommé.
/// </summary>
public sealed partial class ManeuverPlanner
{
    public List<ManeuverNode> Nodes { get; } = [];

    public int Selected { get; private set; }

    /// <summary>Exécution automatique en cours.</summary>
    public bool Executing { get; private set; }

    private bool _lit;

    /// <summary>Δv restant de l'exécution en cours (repère inertiel).</summary>
    public DVec3 Remaining { get; private set; }

    public ManeuverNode? Current => Selected >= 0 && Selected < Nodes.Count ? Nodes[Selected] : null;

    /// <summary>Base locale (prograde, normale, radiale) au point du nœud.</summary>
    public static (DVec3 Pro, DVec3 Nrm, DVec3 Rad) Frame(DVec3 r, DVec3 v)
    {
        var pro = v.Normalized();
        var h = r.Cross(v);
        var nrm = h.LengthSquared() > 1e-12 ? h.Normalized() : DVec3.UnitY;
        var rad = pro.Cross(nrm); // ⊥ vitesse, vers l'extérieur
        return (pro, nrm, rad);
    }

    /// <summary>Vecteur Δv du nœud dans le repère inertiel.</summary>
    public static DVec3 WorldDv(Orbit orbit, ManeuverNode node)
    {
        var r = orbit.PositionAt(node.Ut);
        var v = orbit.VelocityAt(node.Ut);
        var (pro, nrm, rad) = Frame(r, v);
        return pro * node.Dv.X + nrm * node.Dv.Y + rad * node.Dv.Z;
    }

    /// <summary>Orbite après l'impulsion du nœud.</summary>
    public static Orbit OrbitAfter(Orbit orbit, ManeuverNode node)
    {
        var r = orbit.PositionAt(node.Ut);
        var v = orbit.VelocityAt(node.Ut);
        return Orbit.FromState(r, v + WorldDv(orbit, node), orbit.Mu, node.Ut);
    }

    /// <summary>Ajoute un nœud vide au prochain passage à l'apoapse (ou au périapse).</summary>
    public ManeuverNode? AddAtApsis(Vessel vessel, bool apoapsis)
    {
        var orbit = vessel.OsculatingOrbit;
        if (apoapsis && orbit.E >= 1.0)
            return null;
        var node = new ManeuverNode { Ut = orbit.NextTimeAtTrue(apoapsis ? Math.PI : 0.0, vessel.Ut) };
        Nodes.Add(node);
        Nodes.Sort((a, b) => a.Ut.CompareTo(b.Ut));
        Selected = Nodes.IndexOf(node);
        return node;
    }

    /// <summary>Ajoute un nœud vide à l'instant donné (clic sur l'orbite dans la carte).</summary>
    public ManeuverNode AddAt(double ut)
    {
        var node = new ManeuverNode { Ut = ut };
        Nodes.Add(node);
        Nodes.Sort((a, b) => a.Ut.CompareTo(b.Ut));
        Selected = Nodes.IndexOf(node);
        return node;
    }

    /// <summary>Nœud de circularisation à l'apoapse (ou au périapse) : Δv prograde exact.</summary>
    public ManeuverNode? Circularize(Vessel vessel, bool apoapsis)
    {
        var node = AddAtApsis(vessel, apoapsis);
        if (node is null)
            return null;
        var orbit = vessel.OsculatingOrbit;
        var r = orbit.PositionAt(node.Ut);
        var v = orbit.VelocityAt(node.Ut);
        var circular = Math.Sqrt(orbit.Mu / r.Length());
        node.Dv = new DVec3(circular - v.Length(), 0.0, 0.0);
        return node;
    }

    public void Adjust(DVec3 dv)
    {
        if (Current is { } node)
            node.Dv += dv;
    }

    public void Remove()
    {
        if (Current is null)
            return;
        Nodes.RemoveAt(Selected);
        Selected = Math.Clamp(Selected, 0, Math.Max(Nodes.Count - 1, 0));
        Executing = false;
    }

    /// <summary>Sélectionne le premier nœud (le plus proche).</summary>
    public void SelectFirst() => Selected = 0;

    public void SelectNext() => Selected = Nodes.Count == 0 ? 0 : (Selected + 1) % Nodes.Count;

    /// <summary>Durée de combustion (s) pour <paramref name="dv"/> à poussée pleine (équation de Tsiolkovski).</summary>
    public static double BurnTime(Vessel vessel, double dv)
    {
        var thrust = vessel.AvailableThrust();
        if (thrust <= 0.0)
            return double.PositiveInfinity;
        var isp = vessel.ActiveEngines.Select(e => e.IspAt(vessel.PressureAtm)).DefaultIfEmpty(300.0).Average();
        var ve = isp * 9.80665;
        return vessel.Mass * ve / thrust * (1.0 - Math.Exp(-dv / ve));
    }

    /// <summary>Lance l'exécution automatique du nœud courant.</summary>
    public void Execute(Vessel vessel)
    {
        if (Current is not { } node)
            return;
        Remaining = WorldDv(vessel.OsculatingOrbit, node);
        Executing = true;
        _lit = false;
        vessel.SetSas(SasMode.Maneuver);
    }

    /// <summary>Pilote l'exécution : visée, allumage à mi-combustion, extinction au Δv atteint.</summary>
    public void Update(Vessel vessel, double dt)
    {
        if (!Executing || Current is not { } node)
        {
            Executing = false;
            // Visée du nœud courant (sans nœud, la visée posée par ailleurs — cible — reste).
            if (vessel.SasMode == SasMode.Maneuver && Current is { } n)
                vessel.ManeuverTarget = WorldDv(vessel.OsculatingOrbit, n);
            return;
        }

        // Δv consommé : l'accélération des moteurs le long du nez.
        var thrust = vessel.ActiveEngines.Sum(e => e.CurrentThrust);
        if (thrust > 0.0)
            Remaining -= vessel.Nose * (thrust / vessel.Mass * dt);

        vessel.ManeuverTarget = Remaining;
        var aligned = vessel.Nose.Dot(Remaining.Normalized()) > Math.Cos(5.0 * Math.PI / 180.0);
        var start = node.Ut - BurnTime(vessel, Remaining.Length()) * 0.5;

        // Dépassement (Δv restant derrière le nez) : seulement une fois la poussée commandée, pas d'une poussée
        // résiduelle d'avant l'alignement.
        if (Remaining.Length() < 0.1 || (_lit && Remaining.Dot(vessel.Nose) < 0.0 && thrust > 0.0))
        {
            vessel.Throttle = 0.0;
            Executing = false;
            Nodes.Remove(node);
            Selected = Math.Clamp(Selected, 0, Math.Max(Nodes.Count - 1, 0));
            vessel.SetSas(SasMode.Stability);
            vessel.ManeuverTarget = null;
            return;
        }

        // Fin de combustion en douceur : la poussée suit le Δv restant.
        var full = vessel.AvailableThrust();
        var needed = full > 0.0 ? Remaining.Length() * vessel.Mass / (full * Math.Max(dt, 1e-3)) : 0.0;
        vessel.Throttle = vessel.Ut >= start && aligned ? Math.Clamp(needed, 0.05, 1.0) : 0.0;
        _lit |= vessel.Throttle > 0.0;
    }
}

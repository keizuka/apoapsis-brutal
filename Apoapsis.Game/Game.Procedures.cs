using System.Globalization;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Procédures de mission (Data/checklists/apollo_mission.json) : étapes validées par l'état du vol
/// (<see cref="ProcedureCondition"/>), étapes de préparation que le jeu exécute (<see cref="RunProcedurePlan"/>), et
/// poste choisi par l'équipage dans un vaisseau qui en a plusieurs (CSM et LM amarrés).
/// </summary>
public sealed partial class Game
{
    /// <summary>Poste où l'équipage s'est installé (« S'installer à ce poste ») ; null : celui par défaut.</summary>
    public Part? PreferredCockpit { get; private set; }

    /// <summary>S'installe au poste de <paramref name="part"/> (une pièce habitée du vaisseau piloté) ; l'ordinateur suit.</summary>
    public bool SitAt(Part part)
    {
        if (!Vessel.Parts.Contains(part) || part.Module<CockpitModule>() is null)
            return false;
        PreferredCockpit = part;
        _cockpit = null;
        SelectRope();
        Log($"Installé au poste : {part.Name}");
        return true;
    }

    /// <summary>
    /// État du vol attendu par une étape : un ou plusieurs tests « nom:argument » joints par « | » (l'un suffit) ou
    /// « &amp; » (tous). Noms : liftoff, absent, present, alt et below (km), orbit (corps:périapse km), soi, encounter, landed,
    /// autopilot, executing, node, nonode, nodein (s avant l'allumage), docked, undocked, cockpit, target, prog, uplink.
    /// </summary>
    public bool ProcedureCondition(string condition) =>
        condition.Split('|').Any(any => any.Split('&').All(all => One(all.Trim())));

    private bool One(string test)
    {
        var colon = test.IndexOf(':');
        var (name, arg) = colon < 0 ? (test, "") : (test[..colon], test[(colon + 1)..]);
        var v = Vessel;
        double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        bool Has(string id) => v.Parts.Any(p => p.Id == id);
        switch (name)
        {
            case "liftoff":
                return MissionStart >= 0.0 && !v.Landed && RadarAltitude > 30.0;
            case "absent":
                return !Has(arg);
            case "present":
                return Has(arg);
            // Altitude tirée de la position (en accéléré, sur rails, l'environnement du vaisseau n'est pas recalculé).
            case "alt":
                return v.Position.Length() - v.RefBody.Radius > Num(arg) * 1000.0;
            case "below":
                return v.Position.Length() - v.RefBody.Radius < Num(arg) * 1000.0;
            case "orbit":
            {
                var parts = arg.Split(':');
                var o = v.OsculatingOrbit;
                return v.RefBody.Id == parts[0] && !v.Landed && o.E < 1.0
                       && o.Periapsis() - v.RefBody.Radius > (parts.Length > 1 ? Num(parts[1]) : 0.0) * 1000.0;
            }
            case "soi":
                return v.RefBody.Id == arg;
            case "encounter":
                return v.RefBody.Id == arg || Navigation.NextEncounter(System, v, System.Ut) is { } e && e.Body.Id == arg;
            case "landed":
                return v.Landed && v.RefBody.Id == arg;
            case "autopilot":
                return string.Equals(Autopilot.Mode.ToString(), arg, StringComparison.OrdinalIgnoreCase);
            case "executing":
                return Maneuvers.Executing;
            case "node":
                return Maneuvers.Nodes.Count > 0;
            case "nonode":
                return Maneuvers.Nodes.Count == 0;
            case "nodein":
                return Maneuvers.Current is { } next && next.Ut - System.Ut < Num(arg);
            case "docked":
                return v.Ports.Any(p => p.DockedTo is not null);
            case "undocked":
                return !v.Ports.Any(p => p.DockedTo is not null);
            case "cockpit":
                return Cockpit?.Part.Id == arg;
            case "target":
                return LiveTarget is { } t && t.Parts.Any(p => p.Id == arg);
            case "prog":
                return Apollo?.Computer.Dsky.Prog == arg;
            case "uplink":
                return Apollo is { UplinkedUt: not null };
            default:
                return false;
        }
    }

    /// <summary>
    /// Étape de préparation d'une procédure : « node:&lt;manœuvre&gt;[:valeur] » calcule les nœuds (menu des manœuvres de
    /// la planchette), « burn:&lt;manœuvre&gt;[:valeur] » y ajoute la poussée guidée pas à pas (P30, P40…) insérée à la
    /// suite, « checklist:&lt;id&gt; » insère une procédure de la bibliothèque. Renvoie le compte rendu (journal).
    /// </summary>
    public string RunProcedurePlan(string plan)
    {
        var parts = plan.Split(':');
        switch (parts[0])
        {
            case "node" or "burn":
            {
                if (ManeuverGuide.All.FirstOrDefault(k => k.Id == parts[1]) is not { } kind)
                    return $"Manœuvre inconnue : {parts[1]}";
                if (!kind.Available(this))
                    return $"{kind.Title} : impossible ici ({kind.When})";
                var value = parts.Length > 2 ? double.Parse(parts[2], CultureInfo.InvariantCulture) : kind.Default;
                var report = kind.Plan(this, value);
                if (parts[0] == "burn" && ManeuverGuide.Procedure(this) is { } burn)
                    Checklist.InsertAfterCurrent([.. burn.Steps]);
                return $"{kind.Title} : {report}";
            }
            case "checklist":
                if (ChecklistRunner.Library.FirstOrDefault(c => c.Id == parts[1]) is not { } list)
                    return $"Procédure inconnue : {parts[1]}";
                Checklist.InsertAfterCurrent([.. list.Steps]);
                return list.Title;
            default:
                return $"Préparation inconnue : {plan}";
        }
    }

    /// <summary>Exécute l'étape de préparation en cours, s'il y en a une, et passe à la suivante.</summary>
    private void UpdateProcedurePlan()
    {
        if (Checklist.Step is not { Plan: { } plan })
            return;
        Log(RunProcedurePlan(plan));
        Checklist.Next();
    }
}

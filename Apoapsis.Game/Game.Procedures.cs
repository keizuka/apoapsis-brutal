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
    /// autopilot, executing, node, nonode, nodein (s avant l'allumage), docked, undocked, cockpit, target, prog, uplink,
    /// eva (à pied), aboard (à bord), flag (drapeau planté sur l'astre), samples (au moins n échantillons à bord ou en poche),
    /// sas (mode du SAS), recovered (vaisseau récupéré), ops (mode majeur des GPC de la navette, à l'un des claviers), phase (phase du pilote automatique), stopped (arrêté au sol), blackout / contact (coupure radio du plasma), elapsed (s depuis le lancement), perigee (périgée sous n km).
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
            case "eva":
                return IsEva;
            case "aboard":
                return !IsEva;
            case "flag":
                return Missions.Flags.Contains(arg);
            case "samples":
                return v.Samples.Count >= Num(arg);
            case "sas":
                return v.SasOn && string.Equals(v.SasMode.ToString(), arg, StringComparison.OrdinalIgnoreCase);
            case "recovered":
                return _recovered is not null;
            case "elapsed":
                return MissionStart >= 0.0 && System.Ut - MissionStart >= Num(arg);
            case "perigee":
                return !v.Landed && v.OsculatingOrbit.Periapsis() - v.RefBody.Radius < Num(arg) * 1000.0;
            case "blackout":
                return v.RadioBlackout;
            case "contact":
                return !v.RadioBlackout;
            case "phase":
                return Autopilot.Phase.StartsWith(arg, StringComparison.OrdinalIgnoreCase);
            case "stopped":
                return v.Landed || (v.GroundedWheels > 0 && (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length() < 1.0);
            case "ops":
                return Cockpit?.Meds is { } meds && (meds.Cdr.Ops == (int)Num(arg) || meds.Plt.Ops == (int)Num(arg));
            case "loin":
                // Astronaute à plus de n mètres du vaisseau qu'il a quitté.
                return IsEva && Target is { } left && (left.Position - v.Position).Length() > Num(arg);
            case "soute_ouverte":
                return v.BayDoors >= 0.99;
            case "rms" when arg == "arrive":
                // Chaque articulation a rejoint sa consigne.
                return Rms is { } moving && moving.Angles.Zip(moving.Commands).All(a => Math.Abs(a.First - a.Second) < 1e-3);
            case "rms" when arg == "saisi":
                return Rms?.Payload is not null;
            case "rms" when arg == "libre":
                // La charge de la soute a quitté les verrous et le bras l'a lâchée.
                return Rms is { Payload: null } && BayCargo is null;
            default:
                return false;
        }
    }

    /// <summary>
    /// Date (UT) à laquelle l'orbite actuelle amènera l'état attendu par l'étape, quand le temps seul y mène : altitude
    /// franchie (alt, below), sphère d'influence quittée ou atteinte (soi, encounter), allumage proche (nodein). Null
    /// sinon (commande à manœuvrer, poussée à faire, état déjà là) : « Accélérer jusqu'à l'étape » de la procédure.
    /// </summary>
    public double? ProcedureEta(string condition)
    {
        if (ProcedureCondition(condition))
            return null;
        foreach (var test in condition.Split('|', '&').Select(t => t.Trim()))
            if (Eta(test) is { } ut)
                return ut;
        return null;
    }

    private double? Eta(string test)
    {
        var colon = test.IndexOf(':');
        var (name, arg) = colon < 0 ? (test, "") : (test[..colon], test[(colon + 1)..]);
        var v = Vessel;
        if (v.Landed || One(test))
            return null;
        var o = v.OsculatingOrbit;
        var now = System.Ut;
        // Premier instant où la distance au centre franchit r (vers le bas ou vers le haut), sur une orbite au plus ou dix jours.
        double? Crossing(double r, bool down)
        {
            var span = o.E < 1.0 ? Math.Min(o.Period(), 10 * 86400.0) : 10 * 86400.0;
            var step = Math.Clamp(span / 2000.0, 1.0, 600.0);
            bool Past(double ut) => down ? o.PositionAt(ut).Length() < r : o.PositionAt(ut).Length() > r;
            for (var t = now + step; t <= now + span; t += step)
                if (Past(t))
                {
                    var (lo, hi) = (t - step, t);
                    for (var k = 0; k < 40; k++)
                        (lo, hi) = Past((lo + hi) * 0.5) ? (lo, (lo + hi) * 0.5) : ((lo + hi) * 0.5, hi);
                    return hi;
                }
            return null;
        }
        double Num(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        switch (name)
        {
            case "below":
                return Crossing(v.RefBody.Radius + Num(arg) * 1000.0, down: true);
            case "alt":
                return Crossing(v.RefBody.Radius + Num(arg) * 1000.0, down: false);
            case "soi" or "encounter" when Navigation.NextEncounter(System, v, now) is { } e && e.Body.Id == arg:
                return e.Ut + 1.0;
            case "soi" when v.RefBody.Parent?.Id == arg && double.IsFinite(v.RefBody.Soi):
                return Crossing(v.RefBody.Soi, down: false) + 1.0;
            case "nodein" when Maneuvers.Current is { } node:
                return node.Ut - Num(arg);
            case "elapsed" when MissionStart >= 0.0:
                return MissionStart + Num(arg);
            default:
                return null;
        }
    }

    /// <summary>Accélère le temps jusqu'à l'état attendu par l'étape en cours (voir <see cref="ProcedureEta"/>).</summary>
    public bool WarpToStep()
    {
        if (Checklist.Step is not { Condition: { } condition } || ProcedureEta(condition) is not { } ut)
            return false;
        WarpTo(ut, "étape suivante de la procédure");
        return WarpTarget is not null;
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
            case "agena" or "station":
            {
                // Cible : l'Agena (Gemini) ou une station (« station:station_iss:400 ») sur une orbite ronde à n km
                // d'altitude, dans notre plan, 10° devant.
                var craftId = parts[0] == "agena" ? "agena_cible" : parts[1];
                if (parts[0] == "station")
                    parts = [parts[0], parts[2]];
                if (SpawnStation(craftId, 1000.0) is not { } agena)
                    return $"Pas de {craftId}";
                var v = Vessel;
                var n = v.Position.Cross(v.Velocity).Normalized();
                var r = v.RefBody.Radius + double.Parse(parts[1], CultureInfo.InvariantCulture) * 1000.0;
                var dir = DQuat.FromAxisAngle(n, 10.0 * Math.PI / 180.0).Rotate(v.Position.Normalized());
                agena.Position = dir * r;
                agena.Velocity = n.Cross(dir) * Math.Sqrt(v.RefBody.Mu / r);
                agena.Attitude = DQuat.FromTo(DVec3.UnitY, -agena.Velocity.Normalized());
                return $"{agena.Name} sur une orbite de {parts[1]} km, 10° devant : choisie pour cible";
            }
            case "panne" when parts[1] == "o2":
            {
                // Apollo 13 : le réservoir d'oxygène n° 2 explose ; les piles à combustible du module de service meurent,
                // son moteur (SPS) est jugé inutilisable (ergols verrouillés, moteur coupé). Il reste le LM.
                if (Vessel.Parts.FirstOrDefault(p => p.Id == "apollo_sm") is not { } sm)
                    return "Pas de module de service";
                if (sm.Module<TankModule>() is { } tank)
                    tank.Locked = true;
                if (sm.Module<EngineModule>() is { } sps)
                    sps.Active = false;
                if (sm.Module<SolarModule>() is { } cells)
                    cells.Power = 0.0;
                if (sm.Module<BatteryModule>() is { } battery)
                    battery.Stored = 0.0;
                Log("Explosion du réservoir d'oxygène n° 2 : module de service hors d'usage");
                return "Module de service perdu : piles à combustible, oxygène et moteur SPS";
            }
            case "soute":
            {
                // Charge arrimée dans la soute depuis le lancement (STS-31 : Hubble) ; elle suit l'orbiteur.
                if (SpawnStation(parts[1], 1000.0) is not { } cargo)
                    return $"Pas de {parts[1]}";
                StowInBay(cargo);
                return $"{cargo.Name} arrimé dans la soute";
            }
            case "rms":
            {
                // Bras : « prendre » amène la pince sur l'attache de la charge de la soute ; « lever » la sort, 9 m au-dessus.
                if (Rms is null)
                    return "Pas de bras robotique";
                return parts[1] == "prendre"
                    ? RmsToCargo() ? "Bras vers l'attache" : "Pas de charge à portée"
                    : RmsLift() ? "Bras : charge levée hors de la soute" : "Hors de portée du bras";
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

    /// <summary>Récapitulatif de la dernière mission guidée menée au bout (fenêtre de fin), null s'il n'y en a pas à montrer.</summary>
    public string? MissionSummary { get; set; }

    private string? _missionId;
    private (string, int) _spokenAt;
    private double _missionStartUt, _missionDv, _missionMaxG;

    /// <summary>
    /// Mesures d'une procédure de mission (phase « Mission ») : durée, Δv dépensé (poussée des moteurs), accélération
    /// la plus forte en vol ; à la fin de la procédure, le récapitulatif avec la précision du posé.
    /// </summary>
    private void UpdateMissionStats(double dt)
    {
        var v = Vessel;
        if (Checklist.Active is { Phase: "Mission" } mission)
        {
            if (_missionId != mission.Id)
                (_missionId, _missionStartUt, _missionDv, _missionMaxG) = (mission.Id, System.Ut, 0.0, 0.0);
            if (v.Mass > 0.0)
                _missionDv += v.ActiveEngines.Sum(e => e.CurrentThrust) / v.Mass * dt;
            if (!v.Landed && v.GroundedWheels == 0 && RadarAltitude > 100.0)
                _missionMaxG = Math.Max(_missionMaxG, v.ProperAcceleration.Length() / 9.81);
            return;
        }
        if (_missionId is not { } id)
            return;
        _missionId = null;
        if (Checklist.Completed != id || ChecklistRunner.Library.FirstOrDefault(c => c.Id == id) is not { } done)
            return;
        var duration = TimeSpan.FromSeconds(System.Ut - _missionStartUt);
        var lines = new List<string>
        {
            $"{done.Title} : mission accomplie.",
            $"Durée : {(int)duration.TotalDays} j {duration.Hours} h {duration.Minutes:00} min",
            $"Δv dépensé : {_missionDv:0} m/s",
            $"Accélération la plus forte : {_missionMaxG:0.0} g",
        };
        // Précision du posé : piste la plus proche (avion, navette) ou site le plus proche.
        if (v.Landed || v.GroundedWheels > 0)
        {
            var here = BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position).Normalized();
            // Rentrée guidée (Apollo) : écart au point d'amerrissage visé.
            if (Autopilot.SplashTarget is { } aim && v.RefBody.Id == "earth"
                && !(NearestRunway(v) is { } nr && (nr.Threshold - v.Position).Length() < 20_000.0))
                lines.Add($"Amerri à {Math.Acos(Math.Clamp(here.Dot(aim.Normalized()), -1.0, 1.0)) * v.RefBody.Radius / 1000:0.0} km du point visé");
            if (NearestRunway(v) is { } rw && (rw.Threshold - v.Position).Length() < 20_000.0)
                lines.Add($"Posé à {(rw.Threshold - v.Position).Length():0} m du seuil de {rw.Name}");
            else if (LaunchSite.Everywhere.Where(s => s.BodyId == v.RefBody.Id)
                         .MinBy(s => Math.Acos(Math.Clamp(here.Dot(s.BodyDirection()), -1.0, 1.0))) is { } site)
                lines.Add($"Posé à {Math.Acos(Math.Clamp(here.Dot(site.BodyDirection()), -1.0, 1.0)) * v.RefBody.Radius / 1000:0} km de {site.Name}");
        }
        MissionSummary = string.Join("\n", lines);
        MissionLog.Add(done.Title, MissionSummary);
        Log($"{done.Title} : mission accomplie");
    }

    /// <summary>Chapitre de la procédure en cours à la dernière frame (sauvegarde automatique à chaque nouveau chapitre).</summary>
    private string? _procedureChapter;

    /// <summary>
    /// Exécute l'étape de préparation en cours, s'il y en a une, et passe à la suivante. Chaque chapitre qui s'ouvre
    /// (lancement, descente, remontée, rentrée…) commence par une sauvegarde automatique : on peut reprendre là.
    /// </summary>
    private void UpdateProcedurePlan(double dt)
    {
        UpdateMissionStats(dt);
        // Voix du contrôle de mission attachée à l'étape qui commence (« Go for TLI », « The Eagle has landed »).
        if (Checklist.Active is { } running && (running.Id, Checklist.Index) != _spokenAt)
        {
            _spokenAt = (running.Id, Checklist.Index);
            if (Checklist.Step?.Say is { } line)
                Say(line);
        }
        var chapter = Checklist.Chapter;
        if (chapter != _procedureChapter)
        {
            if (chapter is not null && _procedureChapter is not null)
                SaveBeforeRisk($"« {chapter} »");
            _procedureChapter = chapter;
        }
        if (Checklist.Step is not { Plan: { } plan })
            return;
        Log(RunProcedurePlan(plan));
        Checklist.Next();
    }
}

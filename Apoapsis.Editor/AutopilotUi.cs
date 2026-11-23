using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre du pilote automatique façon MechJeb (F6), en onglets : ascension et
/// atterrissages, planificateur de manœuvres, rendez-vous et amarrage, Smart A.S.S.,
/// pilote d'avion et atterrissage sur piste, Translatron, accéléré et informations
/// (orbite, surface, vaisseau, cible). Étagement automatique en tête.
/// </summary>
public static class AutopilotUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_MECHJEB") == "1";

    private static int _orbitKm = 200, _apoKm = 500, _periKm = 200, _incDeg, _heading = 90, _pitch, _altitude = 2000, _speed = 120, _vs;
    private static string _status = "";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(430f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Pilote automatique - MechJeb (F6)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Vol).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        var pilot = game.Autopilot;
        var v = game.Vessel;

        // État et commandes communes.
        if (pilot.Mode != AutopilotMode.Off)
        {
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"{Name(pilot.Mode)} : {pilot.Phase}");
            if (ImGui.Button("Désengager"u8))
                pilot.Stop(v);
        }
        else
            Safe.TextDisabled("Pilote automatique désengagé"u8);
        var autoStage = pilot.AutoStage;
        if (ImGui.Checkbox("Étagement automatique"u8, ref autoStage))
            pilot.AutoStage = autoStage;
        ImGui.Separator();

        if (ImGui.BeginTabBar("##mechjeb"u8))
        {
            if (ImGui.BeginTabItem("Ascension"u8))
            {
                IntField("Orbite visée (km)", ref _orbitKm, 10, 100_000);
                if (ImGui.Button("Mise en orbite"u8))
                    pilot.StartAscent(_orbitKm * 1000.0);
                ImGui.Separator();
                if (ImGui.Button("Atterrissage (freinage au dernier moment)"u8))
                    pilot.StartLanding();
                if (v.RefBody.Atmosphere is null && !v.Landed && ImGui.Button("Alunissage guidé Apollo (P63 / P64 / P66)"u8))
                    pilot.StartLunarLanding(game);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Manoeuvres"u8))
            {
                var planner = game.Maneuvers;
                if (ImGui.Button("Circulariser à l'apoapse"u8))
                    Done(planner.Circularize(v, apoapsis: true), "circularisation");
                Flow.Next("au périapse"u8);
                if (ImGui.Button("au périapse"u8))
                    Done(planner.Circularize(v, apoapsis: false), "circularisation");
                IntField("Nouvelle apoapse (km)", ref _apoKm, 1, 10_000_000);
                Flow.Next("Poser##apo"u8);
                if (ImGui.Button("Poser##apo"u8))
                    Done(planner.ChangeApoapsis(v, _apoKm * 1000.0), "apoapse");
                IntField("Nouveau périapse (km)", ref _periKm, -1000, 10_000_000);
                Flow.Next("Poser##peri"u8);
                if (ImGui.Button("Poser##peri"u8))
                    Done(planner.ChangePeriapsis(v, _periKm * 1000.0), "périapse");
                IntField("Inclinaison (°)", ref _incDeg, 0, 180);
                Flow.Next("Poser##inc"u8);
                if (ImGui.Button("Poser##inc"u8))
                    Done(planner.ChangeInclination(v, _incDeg), "inclinaison");
                if (game.Target is { } target && target.RefBody == v.RefBody)
                {
                    ImGui.Separator();
                    Safe.TextWrapped($"Cible : {target.Name}");
                    if (ImGui.Button("Transfert de Hohmann vers la cible"u8))
                        Done(planner.HohmannTo(v, target, game.System.Ut), "transfert");
                    if (ImGui.Button("Égaliser les vitesses au plus proche"u8))
                        Done(planner.MatchVelocities(v, target, game.System.Ut), "égalisation");
                }
                ImGui.Separator();
                Safe.TextWrapped($"{planner.Nodes.Count} nœud(s)");
                if (planner.Current is { } node)
                {
                    Safe.TextWrapped($"Prochain : Δv {node.Total:0.0} m/s dans {Clock(node.Ut - game.System.Ut)}");
                    if (ImGui.Button(planner.Executing ? "Exécution en cours..."u8 : "Exécuter le nœud"u8) && !planner.Executing)
                        planner.Execute(v);
                    Flow.Next("Supprimer"u8);
                    if (ImGui.Button("Supprimer"u8))
                        planner.Remove();
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Rendez-vous"u8))
            {
                if (game.Target is { } target && target.RefBody == v.RefBody)
                {
                    var (offset, rel) = (game.AbsoluteOf(target) - game.AbsoluteOf(v), target.Velocity - v.Velocity);
                    Safe.TextWrapped($"{target.Name} : {Distance(offset.Length())}, vitesse relative {rel.Length():0.0} m/s");
                    var (when, dist) = game.Maneuvers.ClosestApproach(v, target, game.System.Ut);
                    Safe.TextWrapped($"Au plus près : {Distance(dist)} dans {Clock(when - game.System.Ut)}");
                    if (ImGui.Button("Rendez-vous final et amarrage automatique"u8))
                        pilot.StartRendezvous(game);
                }
                else
                    Safe.TextDisabled("Choisir une cible sur le même corps (carte)."u8);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Smart A.S.S."u8))
            {
                var modes = new[]
                {
                    (AttitudeMode.Prograde, "Prograde"), (AttitudeMode.Retrograde, "Rétrograde"), (AttitudeMode.Normal, "Normale +"),
                    (AttitudeMode.AntiNormal, "Normale -"), (AttitudeMode.RadialOut, "Radiale +"), (AttitudeMode.RadialIn, "Radiale -"),
                    (AttitudeMode.SurfacePrograde, "Prograde sol"), (AttitudeMode.SurfaceRetrograde, "Rétrograde sol"), (AttitudeMode.Up, "Vertical"),
                    (AttitudeMode.TargetPlus, "Vers la cible"), (AttitudeMode.TargetMinus, "Dos à la cible"), (AttitudeMode.RelativePlus, "Vit. relative +"),
                    (AttitudeMode.RelativeMinus, "Vit. relative -"), (AttitudeMode.Entry, "Rentrée (portance)"),
                };
                for (var i = 0; i < modes.Length; i++)
                {
                    if (i % 3 != 0)
                        ImGui.SameLine();
                    var active = pilot.Mode == AutopilotMode.Attitude && pilot.AttitudeTarget == modes[i].Item1;
                    if (ImGui.Button(active ? $"[{modes[i].Item2}]" : modes[i].Item2, new float2(130f, 0f)))
                        pilot.StartAttitude(modes[i].Item1);
                }
                // Rentrée guidée : point d'amerrissage visé et écart prévu.
                if (pilot.Mode == AutopilotMode.Attitude && pilot.AttitudeTarget == AttitudeMode.Entry && pilot.SplashTarget is { } aim)
                {
                    var lat = Math.Asin(Math.Clamp(aim.Normalized().Y, -1.0, 1.0)) * 180.0 / Math.PI;
                    var lon = Math.Atan2(-aim.Z, aim.X) * 180.0 / Math.PI;
                    Safe.TextWrapped($"Amerrissage visé : {Math.Abs(lat):0.0}° {(lat >= 0 ? "N" : "S")}, {Math.Abs(lon):0.0}° {(lon >= 0 ? "E" : "O")}");
                    if (pilot.SplashPredicted is { } predicted)
                        Safe.TextWrapped($"Écart prévu : {(aim - predicted).Length() / 1000.0:0.0} km");
                }
                ImGui.Separator();
                IntField("Cap (°)", ref _heading, 0, 359);
                IntField("Assiette (°)", ref _pitch, -90, 90);
                if (ImGui.Button("Tenir cap et assiette"u8))
                {
                    pilot.Heading = _heading;
                    pilot.Pitch = _pitch;
                    pilot.StartAttitude(AttitudeMode.Heading);
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Avion"u8))
            {
                IntField("Cap (°)##av", ref _heading, 0, 359);
                IntField("Altitude (m)", ref _altitude, 0, 30_000);
                IntField("Vitesse (m/s)", ref _speed, 30, 1500);
                if (ImGui.Button("Engager la tenue cap / altitude / vitesse"u8))
                {
                    pilot.StartAircraft(v);
                    (pilot.HoldHeading, pilot.HoldAltitude, pilot.HoldSpeed) = (_heading, _altitude, _speed);
                }
                // Ralliement de la cible (vaisseau, colonie, station sur le même astre).
                if (game.LiveTarget is { } goal && goal.RefBody == v.RefBody && v.IsAircraft)
                {
                    if (ImGui.Button($"Rallier la cible ({goal.Name})"))
                    {
                        if (pilot.Mode != AutopilotMode.Aircraft)
                        {
                            pilot.StartAircraft(v);
                            (pilot.HoldAltitude, pilot.HoldSpeed) = (Math.Max(_altitude, 1500), _speed);
                        }
                        pilot.Destination = goal;
                    }
                    Safe.TextDisabled("Cap au plus court, à l'altitude et la vitesse ci-dessus ; survol à 2 km."u8);
                }
                if (pilot.Mode == AutopilotMode.Aircraft && pilot.Destination is not null)
                    _heading = (int)pilot.HoldHeading; // le ralliement mène le cap
                if (pilot.Mode == AutopilotMode.Aircraft)
                {
                    pilot.HoldHeading = _heading;
                    pilot.HoldAltitude = _altitude;
                    pilot.HoldSpeed = _speed;
                }
                ImGui.Separator();
                var runway = game.NearestRunway(v);
                if (runway is { } rw && ImGui.Button($"Atterrir sur la piste ({rw.Name})"))
                    pilot.StartRunwayLanding(game, v);
                Safe.TextDisabled("Ralliement à 8 km dans l'axe, plan de 3°, arrondi, freins."u8);
                ImGui.EndTabItem();
            }
            if (v.Parts.Any(p => p.Id == "navette_nez") && ImGui.BeginTabItem("Navette"u8))
            {
                // Retour de l'orbiteur : désorbitation vers Kennedy ou Edwards, puis rentrée guidée jusqu'à l'arrêt.
                if (v.Parts.Any(p => p.Id == "navette_reservoir"))
                    Safe.TextDisabled("Larguer d'abord le réservoir externe."u8);
                else
                {
                    if (ImGui.Button("Calculer la désorbitation vers une piste"u8))
                        game.Log(game.RunProcedurePlan("node:desorbitation_piste"));
                    Safe.TextDisabled("Poussée OMS rétrograde au passage qui amène Kennedy ou Edwards à portée."u8);
                    if (ImGui.Button("Retour navette : rentrée, approche et atterrissage"u8))
                        pilot.StartShuttleEntry(game);
                    Safe.TextDisabled("Incidence 40°, virages en S, alignement, pente de 20°, arrondi, parachute et freins."u8);
                    if (pilot.Mode == AutopilotMode.ShuttleEntry)
                        Safe.TextWrapped($"Piste : {pilot.ShuttleRunwayName}");
                }
                // Bras robotique (RMS) : soute ouverte seulement.
                if (game.Rms is { } arm)
                {
                    ImGui.Separator();
                    Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), "Bras robotique (Canadarm)");
                    if (game.Cockpit is { } deck)
                    {
                        var aft = deck.AftStation;
                        if (ImGui.Checkbox("Vue du poste arrière (A8U, hublots sur la soute)"u8, ref aft))
                            deck.AftStation = aft;
                    }
                    if (v.BayDoors < 0.9)
                        Safe.TextDisabled("Ouvrir les portes de soute (R13L ou touche O)."u8);
                    else
                    {
                        string[] names = ["Épaule, lacet", "Épaule, tangage", "Coude", "Poignet, tangage", "Poignet, lacet", "Poignet, roulis"];
                        for (var i = 0; i < 6; i++)
                        {
                            var deg = (float)(arm.Commands[i] * 180.0 / Math.PI);
                            if (ImGui.SliderFloat($"{names[i]}##rms{i}", ref deg, -180f, 180f, "%.0f°"))
                                arm.Commands[i] = deg * Math.PI / 180.0;
                        }
                        if (game.LiveTarget is { } goal && ImGui.Button($"Pince vers {goal.Name}"))
                        {
                            var local = v.CenterOfMassLocal + v.Attitude.RotateInverse(goal.Position - v.Position);
                            if (!game.RmsReach(local))
                                game.Log("Bras : cible hors de portée (15 m)");
                        }
                        if (arm.Payload is null && ImGui.Button("Saisir"u8) && game.RmsGrab() is { Length: > 0 } why)
                            game.Log(why);
                        if (arm.Payload is { } held)
                        {
                            Safe.TextWrapped($"Charge : {held.Name}");
                            if (ImGui.Button("Libérer"u8))
                                game.RmsRelease();
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("Ranger"u8))
                            game.RmsStow();
                        Safe.TextDisabled("Articulations à 4°/s au plus, comme le vrai bras."u8);
                    }
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Translatron"u8))
            {
                IntField("Vitesse verticale (m/s)", ref _vs, -100, 100);
                if (ImGui.Button("Tenir la vitesse verticale"u8))
                    pilot.StartTranslatron(_vs);
                Flow.Next("Vol stationnaire"u8);
                if (ImGui.Button("Vol stationnaire"u8))
                    pilot.StartTranslatron(0.0);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Accéléré"u8))
            {
                var orbit = v.OsculatingOrbit;
                var ut = game.System.Ut;
                if (orbit.E < 1.0 && ImGui.Button("Jusqu'à l'apoapse (-30 s)"u8))
                    game.WarpTo(orbit.NextTimeAtTrue(Math.PI, ut) - 30.0, "apoapse");
                if (ImGui.Button("Jusqu'au périapse (-30 s)"u8))
                    game.WarpTo(orbit.NextTimeAtTrue(0.0, ut) - 30.0, "périapse");
                if (game.Maneuvers.Current is { } next && ImGui.Button("Jusqu'au nœud (-1 min et la demi-combustion)"u8))
                    game.WarpTo(next.Ut - 60.0 - ManeuverPlanner.BurnTime(v, next.Total) * 0.5, "nœud");
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Infos"u8))
            {
                Infos(game, v);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        if (_status.Length > 0)
            Safe.TextColored(new float4(0.6f, 0.9f, 1f, 1f), _status);
    }

    private static void Done(ManeuverNode? node, string what) =>
        _status = node is null ? $"Impossible : {what}" : $"Nœud posé ({what}) : Δv {node.Total:0.0} m/s";

    private static void IntField(string label, ref int value, int min, int max)
    {
        ImGui.SetNextItemWidth(130f);
        ImGui.InputInt(label, ref value);
        value = Math.Clamp(value, min, max);
    }

    private static void Infos(Apoapsis.Game.Game game, Vessel v)
    {
        var body = v.RefBody;
        var orbit = v.OsculatingOrbit;
        var ut = game.System.Ut;
        Safe.TextColored(new float4(0.7f, 0.85f, 1f, 1f), "Orbite"u8);
        Safe.TextWrapped($"Apoapse {Distance(orbit.Apoapsis() - body.Radius)}   périapse {Distance(orbit.Periapsis() - body.Radius)}");
        Safe.TextWrapped($"Inclinaison {orbit.Inclination() * 180.0 / Math.PI:0.00}°   excentricité {orbit.E:0.0000}");
        if (orbit.E < 1.0)
            Safe.TextWrapped($"Période {Clock(orbit.Period())}   apoapse dans {Clock(orbit.NextTimeAtTrue(Math.PI, ut) - ut)}   périapse dans {Clock(orbit.NextTimeAtTrue(0.0, ut) - ut)}");
        Safe.TextColored(new float4(0.7f, 0.85f, 1f, 1f), "Surface"u8);
        var (up, _, _) = Autopilot.Local(v);
        var surface = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var d = Apoapsis.Game.BodyFrame.At(body, ut).ToBody(v.Position.Normalized());
        var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        var lon = Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI;
        var (heading, pitch, bank) = Autopilot.Angles(v);
        Safe.TextWrapped($"Altitude {Distance(v.Position.Length() - body.Radius)}   radar {Distance(game.RadarAltitude)}");
        Safe.TextWrapped($"Vitesse sol {surface.Length():0.0} m/s (horiz. {(surface - up * surface.Dot(up)).Length():0.0}, vert. {surface.Dot(up):+0.0;-0.0})");
        Safe.TextWrapped($"Lat {lat:0.000}°  Lon {lon:0.000}°   cap {heading:000}°  assiette {pitch:+0;-0}°  incl. {bank:+0;-0}°");
        Safe.TextColored(new float4(0.7f, 0.85f, 1f, 1f), "Vaisseau"u8);
        var g = body.Mu / v.Position.LengthSquared();
        var twrMax = v.AvailableThrust() / (v.Mass * g);
        Safe.TextWrapped($"Masse {v.Mass / 1000.0:0.00} t   TWR {twrMax * v.Throttle:0.00} (max {twrMax:0.00})");
        Safe.TextWrapped($"Poussée {v.AvailableThrust() / 1000.0:0} kN   ergols {v.RemainingFuel / 1000.0:0.0} t   étage {v.CurrentStage}");
        if (game.Target is { } target)
        {
            Safe.TextColored(new float4(0.7f, 0.85f, 1f, 1f), "Cible"u8);
            var offset = game.AbsoluteOf(target) - game.AbsoluteOf(v);
            Safe.TextWrapped($"{target.Name} : {Distance(offset.Length())}, vitesse relative {(target.Velocity - v.Velocity).Length():0.0} m/s");
            if (target.RefBody == body)
            {
                var (when, dist) = game.Maneuvers.ClosestApproach(v, target, ut);
                Safe.TextWrapped($"Au plus près {Distance(dist)} dans {Clock(when - ut)}");
            }
        }
    }

    private static string Name(AutopilotMode mode) => mode switch
    {
        AutopilotMode.Ascent => "Mise en orbite",
        AutopilotMode.Landing => "Atterrissage",
        AutopilotMode.LunarLanding => "Alunissage guidé",
        AutopilotMode.Rendezvous => "Rendez-vous",
        AutopilotMode.Docking => "Amarrage",
        AutopilotMode.Attitude => "Smart A.S.S.",
        AutopilotMode.Aircraft => "Avion",
        AutopilotMode.RunwayLanding => "Atterrissage sur piste",
        AutopilotMode.Translatron => "Translatron",
        _ => "",
    };

    private static string Distance(double m) =>
        double.IsInfinity(m) ? "infini" : Math.Abs(m) >= 10_000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    private static string Clock(double s)
    {
        if (double.IsInfinity(s) || double.IsNaN(s))
            return "-";
        var t = TimeSpan.FromSeconds(Math.Max(s, 0.0));
        return t.TotalHours >= 1.0 ? $"{(int)t.TotalHours}h{t.Minutes:00}m" : $"{t.Minutes}m{t.Seconds:00}s";
    }
}

using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Fenêtre Colonie : gares, voies (à la souris, jalons, évitements), trains (conduite, navette, horaires, chargements).</summary>
public static partial class ColonyUi
{
    /// <summary>Heure du jour (temps universel) : « J12 08:45 ».</summary>
    private static string Clock(double ut)
    {
        var day = Math.Floor(ut / 86400.0);
        var rest = ut - day * 86400.0;
        return $"J{day:0} {Math.Floor(rest / 3600.0):00}:{Math.Floor(rest % 3600.0 / 60.0):00}";
    }

    /// <summary>Pose d'une voie à la souris en cours : gare de départ (identifiant du vaisseau).</summary>
    public static string? PickingTrackFrom;

    /// <summary>Pose d'une voie d'évitement à la souris en cours, et sa longueur (m).</summary>
    public static bool PickingLoop;
    private static float _loopLength = 400f;

    /// <summary>Clic sur une voie pendant la pose d'une voie d'évitement : centrée au point visé.</summary>
    /// <summary>Retouche du tracé à la souris : tronçon choisi, et jalon ou aiguillage en cours de déplacement.</summary>
    public static bool PickingEdit;
    private static string? _editTrack;
    private static string? _movingJunction;

    /// <summary>Clic pendant la retouche : une voie la choisit ; le sol y déplace le jalon choisi.</summary>
    public static void PickEdit(Apoapsis.Game.Game game, (Track Track, double S)? onTrack, DVec3? ground)
    {
        if (_movingJunction is { } moving && ground is { } g)
        {
            _status = game.MoveJunction(moving, g);
            if (_status.Length == 0)
                _movingJunction = null;
            return;
        }
        if (onTrack is { } hit)
            (_editTrack, _movingJunction, _status) = (hit.Track.Id, null, "");
    }

    /// <summary>Fenêtre de retouche : le tronçon choisi, le démonter, déplacer un de ses jalons.</summary>
    private static void BuildEdit(Apoapsis.Game.Game game)
    {
        if (!PickingEdit)
            return;
        var screen = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(screen.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.Begin("Retoucher les voies##retouche"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
        if (_editTrack is { } id && game.TrackById(id) is { } t)
        {
            ImGui.Text($"Tronçon {game.NodeName(t.A)} - {game.NodeName(t.B)} ({Km(t.Length)})");
            if (ImGui.SmallButton("Démonter ce tronçon"u8))
            {
                game.RemoveTrack(t);
                _editTrack = null;
            }
            foreach (var node in new[] { t.A, t.B }.Where(Apoapsis.Game.Game.IsJunction))
            {
                Flow.Next($"Déplacer {game.NodeName(node)}##deplacer{node}");
                if (ImGui.SmallButton($"Déplacer {game.NodeName(node)}##deplacer{node}"))
                    _movingJunction = node;
            }
            if (_movingJunction is { } m)
                ImGui.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"Clique sur le sol où mettre {game.NodeName(m)}.");
        }
        else
            ImGui.Text("Clique sur un tronçon de voie."u8);
        if (_status.Length > 0)
            ImGui.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
        if (ImGui.Button("Terminer##retouche"u8))
            (PickingEdit, _editTrack, _movingJunction, _status) = (false, null, null, "");
        ImGui.End();
    }

    public static void PickLoop(Apoapsis.Game.Game game, (Track Track, double S)? onTrack)
    {
        if (!PickingLoop || onTrack is not { } hit)
            return;
        _status = game.AddPassingLoop(hit.Track, hit.S, _loopLength);
        if (_status.Length == 0)
            PickingLoop = false;
    }

    /// <summary>Jalons du tracé en cours (points du sol, repère du corps).</summary>
    private static readonly List<DVec3> RailPoints = [];

    /// <summary>
    /// Clic dans la scène pendant la pose d'une voie : sur le sol, un jalon de plus ; sur une gare,
    /// la voie jusqu'à elle (par les jalons) ; sur une voie, un aiguillage à cet endroit.
    /// </summary>
    public static void PickRail(Apoapsis.Game.Game game, Vessel? station, (Track Track, double S)? onTrack, DVec3? ground)
    {
        // À pied : le premier clic choisit la gare de départ.
        if (PickingTrackFrom == "")
        {
            if (station is not null && Apoapsis.Game.Game.StationPart(station) is not null)
                (PickingTrackFrom, _status) = (station.Id, "");
            else if (station is not null)
                _status = $"{station.Name} n'a pas de gare.";
            return;
        }
        if (PickingTrackFrom is null || game.VesselById(PickingTrackFrom) is not { } from)
        {
            (PickingTrackFrom, _status) = (null, "");
            RailPoints.Clear();
            return;
        }
        if (station is not null && station != from && Apoapsis.Game.Game.StationPart(station) is null)
            _status = $"{station.Name} n'a pas de gare.";
        else if (station is not null && (station != from || RailPoints.Count > 0))
            _status = game.LayTrackVia(from, RailPoints, station, null);
        else if (onTrack is { } hit)
            _status = game.LayTrackVia(from, RailPoints, null, (hit.Track, hit.S));
        else if (ground is { } g)
        {
            RailPoints.Add(g);
            _status = "";
            return;
        }
        else
            return;
        if (_status.Length == 0)
        {
            PickingTrackFrom = null;
            RailPoints.Clear();
        }
    }

    private static string Km(double m) => m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    /// <summary>Gare : voies qui en partent, gares à portée pour en poser une.</summary>
    private static void DrawStation(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.StationPart(v) is null)
            return;
        if (Apoapsis.Game.Game.IsDepot(v))
            DrawDepot(game, v);
        ImGui.Separator();
        if (ImGui.SmallButton("Carte du réseau"u8))
            SurfaceUi.Show(SurfaceUi.Tab.Map);
        ImGui.SameLine();
        ImGui.TextWrapped("Gare"u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(170f);
        if (_renaming != v.Id)
        {
            _renaming = v.Id;
            StationName.SetValue(v.Name);
        }
        if (ImGui.InputText("##nomgare"u8, StationName.Buffer, ImGuiInputTextFlags.None))
            StationName.EvaluateLength();
        Flow.Next("Renommer"u8);
        if (ImGui.SmallButton("Renommer"u8))
        {
            var name = System.Text.Encoding.UTF8.GetString(StationName.ValueSpan).Trim();
            if (name.Length > 0)
                (v.Name, _status) = (name, $"Gare renommée : {name}");
        }
        foreach (var t in game.Tracks.Where(t => t.A == v.Id || t.B == v.Id).ToList())
        {
            // Ligne tracée par jalons : la gare du bout et toute sa longueur, pas le premier jalon.
            var (end, length, jalons) = game.LineEnd(t, v.Id);
            var via = jalons > 0 ? $", {jalons} jalon{(jalons > 1 ? "s" : "")}" : "";
            ImGui.TextDisabled($"Voie vers {game.NodeName(end)} ({Km(length)}{via}){(game.BlockedFrom(t, t.A == v.Id) ? "  [signal fermé]" : "")}");
            Flow.Next(jalons > 0 ? $"Démonter le 1er tronçon##voie{t.Id}" : $"Démonter##voie{t.Id}");
            if (ImGui.SmallButton(jalons > 0 ? $"Démonter le 1er tronçon##voie{t.Id}" : $"Démonter##voie{t.Id}"))
                game.RemoveTrack(t);
            // Caténaire jusqu'à la gare du bout (voies à quai comprises).
            if (game.VesselById(end) is { } other && !t.Electrified)
            {
                Flow.Next($"Électrifier##elec{t.Id}");
                if (ImGui.SmallButton($"Électrifier##elec{t.Id}"))
                    _status = game.Electrify(game.LineTracks(v, other));
            }
            else if (t.Electrified)
            {
                ImGui.SameLine();
                ImGui.TextColored(new float4(0.55f, 0.85f, 1f, 1f), "caténaire"u8);
            }
        }
        if (v.Parts.Count == 1 && ImGui.SmallButton(Apoapsis.Game.Game.IsDepot(v) ? "Déplacer le dépôt"u8 : "Déplacer la gare"u8))
            StationUi.StartMove(game, v);
        if (LinkList(game, v) is { } linked)
            _status = linked;
        if (ImGui.SmallButton("Voie à la souris"u8))
            (PickingTrackFrom, Picking, PickingLoop, _status) = (v.Id, null, false, "");
        Flow.Next("Retoucher"u8);
        if (ImGui.SmallButton("Retoucher"u8))
            (PickingEdit, PickingLoop, PickingTrackFrom, Picking, _status) = (true, false, null, null, "");
        Flow.Next("Évitement à la souris"u8);
        if (ImGui.SmallButton("Évitement à la souris"u8))
            (PickingLoop, PickingTrackFrom, Picking, _status) = (true, null, null, "");
        ImGui.SameLine();
        ImGui.TextDisabled("(clic sur une gare ou une voie)"u8);

        // Embranchement : un aiguillage sur une voie proche, et une voie de lui à cette gare.
        foreach (var (track, at, distance) in game.BranchCandidates(v).ToList())
        {
            ImGui.TextWrapped($"Voie {game.NodeName(track.A)} - {game.NodeName(track.B)} à {Km(distance)}");
            ImGui.SameLine();
            var cost = game.PaysColonies ? $" ({distance * RailNetwork.CostPerMeter / 1000.0:0.0} t)" : "";
            if (ImGui.SmallButton($"Embranchement{cost}##emb{track.Id}"))
                _status = game.Branch(v, track, at);
        }
    }

    /// <summary>
    /// Gares à relier à <paramref name="v"/>, à n'importe quelle distance (même hors de vue) : tracé
    /// automatique sur le relief, ou voie directe en une courbe quand elles sont assez proches.
    /// </summary>
    internal static string? LinkList(Apoapsis.Game.Game game, Vessel v)
    {
        string? status = null;
        var candidates = game.StationsToLink(v).OrderBy(c => c.Distance).ToList();
        if (candidates.Count == 0 && !game.Tracks.Any(t => t.A == v.Id || t.B == v.Id))
            ImGui.TextDisabled("Aucune autre gare posée sur cet astre : construis-en une ailleurs, puis relie-les d'ici."u8);
        foreach (var (other, distance) in candidates)
        {
            ImGui.TextWrapped($"{other.Name,-22} {Km(distance)}");
            Flow.Next($"Tracé auto...##relier{v.Id}{other.Id}");
            if (ImGui.SmallButton($"Tracé auto...##relier{v.Id}{other.Id}"))
                status = PlanLink(game, v, other);
            if (distance <= RailNetwork.MaxLength)
            {
                Flow.Next($"Voie directe##pose{v.Id}{other.Id}");
                if (ImGui.SmallButton($"Voie directe##pose{v.Id}{other.Id}"))
                    status = game.LayTrack(v, other);
            }
            if (game.PlannedLink is { } plan && ((plan.From == v.Id && plan.To == other.Id) || (plan.From == other.Id && plan.To == v.Id)))
            {
                ImGui.Indent();
                status = PlanControls(game, plan) ?? status;
                ImGui.Unindent();
            }
        }
        return status;
    }

    /// <summary>Calcule l'aperçu du tracé automatique (dessiné dans la scène et sur la carte) ; renvoie la raison d'un refus.</summary>
    internal static string? PlanLink(Apoapsis.Game.Game game, Vessel from, Vessel to, bool highSpeed = false)
    {
        game.PlannedLink = game.PlanLink(from, to, out var why, highSpeed);
        return game.PlannedLink is null ? why : null;
    }

    /// <summary>Aperçu prévu : longueur, pente, coût ; construire ou abandonner. Renvoie le résultat de la construction.</summary>
    internal static string? PlanControls(Apoapsis.Game.Game game, Apoapsis.Game.Game.LinkPlan plan)
    {
        var steep = plan.MaxGrade > Apoapsis.Game.Game.RouteMaxGrade;
        ImGui.TextColored(steep ? new float4(1f, 0.6f, 0.4f, 1f) : new float4(0.6f, 0.9f, 0.65f, 1f),
            $"{(plan.HighSpeed ? "Ligne à grande vitesse" : "Tracé")} prévu : {Km(plan.Length)}, {plan.Waypoints.Count} jalon{(plan.Waypoints.Count > 1 ? "s" : "")}, pente maxi {plan.MaxGrade * 100.0:0.0} %"
            + (plan.Cost > 0.0 ? $", {plan.Cost / 1000.0:0.0} t de matériaux" : ""));
        string? status = null;
        if (ImGui.SmallButton("Construire ce tracé"u8))
        {
            SurfaceUi.Checkpoint(game);
            status = game.BuildLink(plan);
        }
        Flow.Next("Abandonner"u8);
        if (ImGui.SmallButton("Abandonner"u8))
            game.PlannedLink = null;
        ImGui.SameLine();
        ImGui.TextDisabled("(aperçu dans la scène et sur la carte du réseau)"u8);
        return status;
    }

    private static string _trainCraft = "";
    private static readonly List<string> _compose = [];
    private static string _locomotive = "locomotive_l1";

    /// <summary>Dépôt : fabrication d'un train d'après un plan, posé sur la voie du dépôt ; état des locomotives.</summary>
    private static void DrawDepot(Apoapsis.Game.Game game, Vessel depot)
    {
        ImGui.Separator();
        ImGui.TextColored(new float4(0.95f, 0.75f, 0.4f, 1f), $"Dépôt {depot.Name}");
        var crafts = game.TrainCrafts();
        if (crafts.Count == 0)
        {
            ImGui.TextDisabled("Aucun plan de train (un plan avec une locomotive, fait à l'atelier)."u8);
            return;
        }
        if (!crafts.Any(c => c.Id == _trainCraft))
            _trainCraft = crafts[0].Id;
        var chosen = crafts.First(c => c.Id == _trainCraft);
        ImGui.SetNextItemWidth(220f);
        if (ImGui.BeginCombo("##plantrain"u8, chosen.Name))
        {
            foreach (var c in crafts)
                if (ImGui.Selectable($"{c.Name}  ({c.Mass / 1000.0:0.0} t)##{c.Id}", c.Id == _trainCraft))
                    _trainCraft = c.Id;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        var cost = game.PaysColonies ? $" ({chosen.Mass / 1000.0:0.0} t de matériaux)" : "";
        if (ImGui.Button($"Construire le train{cost}"))
            _status = game.BuildTrain(depot, _trainCraft);
        // Composer une rame : la locomotive puis les voitures choisies.
        ImGui.TextWrapped("Composer :"u8);
        foreach (var car in game.RollingStock())
        {
            Flow.Next($"+ {car.Name}##ajout{car.Id}");
            if (ImGui.SmallButton($"+ {car.Name}##ajout{car.Id}") && _compose.Count < 12)
                _compose.Add(car.Id);
        }
        // Motrice : régionale (120 km/h) ou grande vitesse (500 km/h sur ligne à grande vitesse).
        foreach (var motor in game.Locomotives())
        {
            if (ImGui.RadioButton($"{motor.Name}##motrice{motor.Id}", _locomotive == motor.Id))
                _locomotive = motor.Id;
            ImGui.SameLine();
        }
        ImGui.NewLine();
        for (var i = 0; i < _compose.Count; i++)
        {
            ImGui.SameLine();
            var name = game.Catalog.Templates.GetValueOrDefault(_compose[i])?.Name ?? _compose[i];
            if (ImGui.SmallButton($"{name} ×##retrait{i}"))
            {
                _compose.RemoveAt(i);
                break;
            }
        }
        var rake = game.ComposeTrain(_compose, game.Catalog.Templates.ContainsKey(_locomotive) ? _locomotive : "locomotive_l1");
        var rakeMass = rake.Parts.Sum(p => game.Catalog.Templates.GetValueOrDefault(p.PartId)?.DryMass ?? 0.0);
        if (ImGui.Button(game.PaysColonies ? $"Construire cette rame ({rakeMass / 1000.0:0.0} t de matériaux)" : "Construire cette rame"))
            _status = game.BuildTrain(depot, rake);

        // Locomotives du réseau : usure et passage au dépôt.
        foreach (var (id, _) in game.Trains)
        {
            if (game.VesselById(id) is not { } t || Apoapsis.Game.Game.Locomotive(t) is not { } loco)
                continue;
            var worn = loco.Wear > TrainModule.ServiceHours;
            var text = $"{t.Name} : {loco.Wear:0} h / {TrainModule.ServiceHours:0} h{(worn ? "  usée : passer au dépôt" : "")}";
            if (worn)
                ImGui.TextColored(new float4(1f, 0.55f, 0.35f, 1f), text);
            else
                ImGui.TextDisabled(text);
        }
        ImGui.TextDisabled("Un train arrêté au quai du dépôt y est révisé et rechargé."u8);
    }

    /// <summary>Train : mise sur la voie, conduite à la main ou navette automatique entre gares.</summary>
    private static void DrawTrain(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.Locomotive(v) is null)
            return;
        ImGui.Separator();
        if (!game.Trains.TryGetValue(v.Id, out var train))
        {
            ImGui.TextWrapped("Train : hors de la voie"u8);
            if (game.NearestTrackEnd(v) is { } end)
            {
                Flow.Next($"Mettre sur la voie ({Km(end.Distance)})");
                if (ImGui.Button($"Mettre sur la voie ({Km(end.Distance)})"))
                    _status = game.PutOnTrack(v);
            }
            else
                ImGui.TextDisabled("Approche-toi à moins de 80 m d'une gare reliée par une voie."u8);
            return;
        }

        ImGui.TextWrapped($"Train : {train.State}");
        Flow.Next("Carte du réseau##train"u8);
        if (ImGui.SmallButton("Carte du réseau##train"u8))
            SurfaceUi.Show(SurfaceUi.Tab.Map);
        if (ImGui.RadioButton("Conduite (Z / S, B)"u8, !train.Auto))
            train.Auto = false;
        Flow.Next("Navette automatique"u8, box: true);
        if (ImGui.RadioButton("Navette automatique"u8, train.Auto))
            train.Auto = true;
        Flow.Next("Rentrer au dépôt"u8);
        if (ImGui.SmallButton("Rentrer au dépôt"u8))
            _status = game.SendToDepot(v);
        Flow.Next("Quitter la voie"u8);
        if (ImGui.SmallButton("Quitter la voie"u8))
        {
            game.LeaveTrack(v);
            return;
        }

        // Composition : dételer le dernier wagon, atteler une rame garée tout près.
        if (!train.Auto)
        {
            if (Apoapsis.Game.Game.Cars(v).Count > 1 && ImGui.SmallButton("Dételer le dernier wagon"u8))
                _status = game.Uncouple(v);
            if (game.RakeNear(v) is { } rake)
            {
                Flow.Next($"Atteler {rake.Rake.Name} ({rake.Gap:0} m)");
                if (ImGui.SmallButton($"Atteler {rake.Rake.Name} ({rake.Gap:0} m)"))
                    _status = game.Couple(v);
            }
        }

        // Prochain aiguillage dans le sens de marche : où il envoie le train, et le basculer.
        if (!train.Auto && game.NextSwitch(v) is { } sw && game.TrackById(train.Track) is { } on)
        {
            var toward = sw.Route is { } r ? game.NodeName(r.Other(sw.Junction)) : "bout de ligne";
            ImGui.TextWrapped($"{game.NodeName(sw.Junction)} : vers {toward}");
            Flow.Next("Basculer"u8);
            if (ImGui.SmallButton("Basculer"u8))
                game.ToggleSwitch(sw.Junction, on);
        }

        var here = game.StationAt(v);
        if (!train.Auto && here is not null)
        {
            if (ImGui.SmallButton($"Échanger le chargement avec {here.Name}"))
                _status = game.Exchange(v, here);
            foreach (var t in game.Tracks.Where(t => t.A == here.Id || t.B == here.Id))
            {
                var current = t.Id == train.Track && (t.A == here.Id ? train.Facing > 0 : train.Facing < 0);
                if (current)
                    continue;
                if (ImGui.SmallButton($"Prendre la voie vers {game.NodeName(t.Other(here.Id))}##prendre{t.Id}"))
                    _status = game.TakeTrack(v, t);
            }
        }

        if (train.Auto)
        {
            // Horaires.
            ImGui.Checkbox("Attendre le plein (90 %, 2 h au plus)"u8, ref train.WaitFull);
            var interval = (float)train.Interval;
            ImGui.SetNextItemWidth(160f);
            if (ImGui.SliderFloat("Départ de la 1re gare toutes les"u8, ref interval, 0f, 240f, interval < 1f ? "dès que prêt" : "%.0f min"))
                train.Interval = Math.Round(interval);
            ImGui.Checkbox("Attendre les correspondances (3 min, 5 au plus)"u8, ref train.WaitConnections);
            ImGui.Checkbox("Entretien automatique (passe au dépôt quand il est usé)"u8, ref train.AutoService);
            // Horaire du tour en cours : prévu, estimé, retard.
            if (game.Timetable(v) is { Count: > 0 } rows && ImGui.BeginTable("horaire"u8, 4, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Arrêt"u8);
                ImGui.TableSetupColumn("Prévu"u8);
                ImGui.TableSetupColumn("Estimé"u8);
                ImGui.TableSetupColumn("Retard"u8);
                ImGui.TableHeadersRow();
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(row.Passed ? $"{row.Stop} (passé)" : row.Stop);
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(Clock(row.Planned));
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(Clock(row.Expected));
                    ImGui.TableNextColumn();
                    var late = row.DelayMinutes;
                    ImGui.TextColored(late > 2.0 ? new float4(1f, 0.55f, 0.35f, 1f) : new float4(0.5f, 0.95f, 0.6f, 1f),
                        late > 0.5 ? $"+{late:0} min" : late < -0.5 ? $"{late:0} min" : "à l'heure");
                }
                ImGui.EndTable();
            }
            else
                ImGui.TextDisabled("Horaire calculé au prochain départ de la première gare."u8);

            ImGui.TextDisabled("Arrêts (en boucle). Auto : décharge ce que la gare consomme, charge ce qu'elle produit."u8);
            for (var k = 0; k < train.Stops.Count; k++)
            {
                var stopId = train.Stops[k];
                var name = game.VesselById(stopId)?.Name ?? "?";
                ImGui.TextWrapped($"{(k == train.NextStop % Math.Max(train.Stops.Count, 1) ? ">" : " ")} {k + 1}. {name}");
                Flow.Next($"Retirer##arret{k}");
                if (ImGui.SmallButton($"Retirer##arret{k}"))
                {
                    train.Stops.RemoveAt(k);
                    break;
                }
                // Passagers à cet arrêt.
                ImGui.SameLine();
                var mode = train.Passengers.GetValueOrDefault(stopId);
                string[] modes = ["passagers : -", "montée", "descente"];
                if (ImGui.SmallButton($"{modes[mode]}##pass{k}"))
                    train.Passengers[stopId] = (mode + 1) % 3;
                // Quai de cet arrêt (gare à plusieurs quais) : au choix (le premier libre) ou imposé.
                if (game.VesselById(stopId) is { } stopStation && Apoapsis.Game.Game.Platforms(stopStation) is var count and > 1)
                {
                    ImGui.SameLine();
                    var pinned = train.Platform.TryGetValue(stopId, out var q);
                    if (ImGui.SmallButton(pinned ? $"quai {q + 1}##quai{k}" : $"quai : au choix##quai{k}"))
                    {
                        if (!pinned)
                            train.Platform[stopId] = 0;
                        else if (q + 1 < count)
                            train.Platform[stopId] = q + 1;
                        else
                            train.Platform.Remove(stopId);
                        train.Route.Clear();
                    }
                }
                // Chargement de cet arrêt : automatique ou choisi ressource par ressource.
                ImGui.SameLine();
                var chosen = train.Rules.TryGetValue(stopId, out var rule);
                if (ImGui.SmallButton(chosen ? $"Auto##regle{k}" : $"Choisir##regle{k}"))
                {
                    if (chosen)
                        train.Rules.Remove(stopId);
                    else if (game.VesselById(stopId) is { } st)
                    {
                        var (unload, load) = game.StationRoles(st, null);
                        train.Rules[stopId] = new Apoapsis.Game.Game.StopRule { Unload = [.. unload], Load = [.. load] };
                    }
                }
                if (chosen && rule is not null)
                {
                    ImGui.Indent();
                    foreach (var r in Resources.All)
                    {
                        var down = rule.Unload.Contains(r);
                        var up = rule.Load.Contains(r);
                        if (ImGui.Checkbox($"##dech{k}{r}", ref down))
                            _ = down ? rule.Unload.Add(r) : rule.Unload.Remove(r);
                        Flow.Next($"##char{k}{r}", box: true);
                        if (ImGui.Checkbox($"##char{k}{r}", ref up))
                            _ = up ? rule.Load.Add(r) : rule.Load.Remove(r);
                        ImGui.SameLine();
                        ImGui.TextWrapped($"{Resources.Label(r)}");
                    }
                    ImGui.TextDisabled("(1re case : décharger ici ; 2e case : charger ici)"u8);
                    ImGui.Unindent();
                }
            }
            var stations = new[] { game.Vessel }.Concat(game.Others)
                .Where(o => Apoapsis.Game.Game.StationPart(o) is not null && game.Tracks.Any(t => t.A == o.Id || t.B == o.Id)).ToList();
            foreach (var st in stations)
            {
                if (ImGui.SmallButton($"+ {st.Name}##ajout{st.Id}"))
                    train.Stops.Add(st.Id);
                ImGui.SameLine();
            }
            ImGui.NewLine();
        }
    }
}

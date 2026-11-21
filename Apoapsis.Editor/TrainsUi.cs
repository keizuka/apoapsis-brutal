using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Gares et trains » : toutes les locomotives de l'astre (état, vitesse, où elles sont, usure ;
/// commandes, navette, dépôt, voie, démantèlement, nom) et toutes les gares (déplacer, relier à
/// n'importe quelle autre par un tracé automatique), où que soit le joueur.
/// </summary>
public static class TrainsUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_TRAINS") == "1";

    private static string _status = "";
    private static string? _renaming;
    private static string? _scrapping;
    private static readonly ImInputString Name = new(48);

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(720f, 460f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Gares et trains"u8, ref Open, ImGuiWindowFlags.HorizontalScrollbar))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Surface).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        if (ImGui.BeginTabBar("##garestrains"u8))
        {
            if (ImGui.BeginTabItem("Trains"u8))
            {
                Trains(game);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Lignes"u8))
            {
                Lines(game);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Gares"u8))
            {
                Stations(game);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        if (_status.Length > 0)
            ImGui.TextColored(new float4(1f, 0.8f, 0.45f, 1f), _status);
    }

    private static IEnumerable<Vessel> OnBody(Apoapsis.Game.Game game) =>
        new[] { game.Vessel }.Concat(game.Others).Where(o => !o.IsDebris && o.RefBody == game.Vessel.RefBody);

    private static string Km(double m) => m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    /// <summary>Champ de saisie du nouveau nom, sous la ligne du vaisseau qu'on renomme.</summary>
    private static void Rename(Vessel v)
    {
        if (_renaming != v.Id)
            return;
        ImGui.SetNextItemWidth(200f);
        if (ImGui.InputText($"##nom{v.Id}", Name.Buffer, ImGuiInputTextFlags.None))
            Name.EvaluateLength();
        Flow.Next($"OK##nom{v.Id}");
        if (ImGui.SmallButton($"OK##nom{v.Id}"))
        {
            var name = System.Text.Encoding.UTF8.GetString(Name.ValueSpan).Trim();
            if (name.Length > 0)
                v.Name = name;
            _renaming = null;
        }
    }

    private static void StartRename(Vessel v)
    {
        _renaming = v.Id;
        Name.SetValue(v.Name);
    }

    /// <summary>Locomotives de l'astre : une ligne chacune, et ses commandes.</summary>
    private static void Trains(Apoapsis.Game.Game game)
    {
        var trains = OnBody(game).Where(v => Apoapsis.Game.Game.Locomotive(v) is not null).OrderBy(v => v.Name).ToList();
        if (trains.Count == 0)
        {
            ImGui.TextDisabled("Aucune locomotive sur cet astre : construis un train dans un dépôt (fenêtre Colonie, F3)."u8);
            return;
        }
        var moving = trains.Count(v => game.Trains.TryGetValue(v.Id, out var s) && Math.Abs(s.Speed) > 0.1);
        ImGui.TextDisabled($"{trains.Count} train{(trains.Count > 1 ? "s" : "")}, {moving} en marche");
        foreach (var v in trains)
        {
            var loco = Apoapsis.Game.Game.Locomotive(v)!;
            game.Trains.TryGetValue(v.Id, out var s);
            ImGui.Separator();
            ImGui.TextColored(new float4(0.95f, 0.8f, 0.5f, 1f), v == game.Vessel ? $"{v.Name} (aux commandes)" : v.Name);
            ImGui.SameLine();
            if (loco.Broken)
                ImGui.TextColored(new float4(1f, 0.45f, 0.35f, 1f), "en panne"u8);
            else
                ImGui.TextWrapped(s is null ? "hors de la voie" : $"{(s.Auto ? "navette" : "à la main")}, {s.State}, {Math.Abs(s.Speed) * 3.6:0} km/h");
            if (s is not null && game.TrackById(s.Track) is { } t && game.StationAt(v) is null)
            {
                ImGui.SameLine();
                // Entre les gares (ou aiguillages) des deux bouts de la ligne, jalons sautés.
                ImGui.TextDisabled($"entre {game.NodeName(game.LineEnd(t, t.B).Node)} et {game.NodeName(game.LineEnd(t, t.A).Node)}");
            }
            if (game.UnderCatenary(v))
            {
                ImGui.SameLine();
                ImGui.TextColored(new float4(0.55f, 0.85f, 1f, 1f), "sous caténaire"u8);
            }
            ImGui.SameLine();
            var worn = loco.Wear > TrainModule.ServiceHours;
            ImGui.TextColored(worn ? new float4(1f, 0.55f, 0.35f, 1f) : new float4(0.6f, 0.65f, 0.7f, 1f),
                $"usure {loco.Wear:0} / {TrainModule.ServiceHours:0} h");
            Rename(v);
            ImGui.Indent();
            if (s is not null)
                Stats(s);
            Actions(game, v, s);
            ImGui.Unindent();
        }
    }

    /// <summary>Bilan du train : arrêts, tonnage, passagers, distance, heures de marche, valeur livrée.</summary>
    private static void Stats(Apoapsis.Game.Game.TrainState s)
    {
        ImGui.TextDisabled($"{s.Trips} arrêt{(s.Trips > 1 ? "s" : "")}, {s.Moved / 1000.0:0.0} t échangées, {s.Riders} passager{(s.Riders > 1 ? "s" : "")}, "
                           + $"{Km(s.Odometer)} en {s.Hours:0.0} h de marche, livraisons {s.Value:N0} cr");
        if (s.Service is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(new float4(1f, 0.75f, 0.4f, 1f), "(passe au dépôt)"u8);
        }
    }

    private static readonly Dictionary<string, float> Headways = [];

    /// <summary>Lignes : trains qui font la même navette, ajout d'un train, espacement des départs.</summary>
    private static void Lines(Apoapsis.Game.Game game)
    {
        var lines = game.Lines();
        if (lines.Count == 0)
        {
            ImGui.TextDisabled("Aucune ligne : donne au moins deux arrêts à la navette d'un train (fenêtre Colonie, à ses commandes)."u8);
            return;
        }
        ImGui.TextDisabled("Une ligne : les trains qui font la même navette. Espacer : départs de la 1re gare à tour de rôle."u8);
        var free = game.Trains.Keys.Select(game.VesselById).OfType<Vessel>().Where(v => v.RefBody == game.Vessel.RefBody).OrderBy(v => v.Name).ToList();
        foreach (var (stops, trains) in lines)
        {
            var key = string.Join(">", stops);
            ImGui.Separator();
            ImGui.TextColored(new float4(0.6f, 0.85f, 1f, 1f), string.Join(" → ", stops.Select(game.NodeName)) + " → " + game.NodeName(stops[0]));
            ImGui.SameLine();
            ImGui.TextDisabled($"{trains.Count} train{(trains.Count > 1 ? "s" : "")}");
            ImGui.Indent();
            ImGui.TextWrapped(string.Join(", ", trains.Select(t => t.Name)));
            var headway = Headways.GetValueOrDefault(key, 30f);
            ImGui.SetNextItemWidth(160f);
            if (ImGui.SliderFloat($"##intervalle{key}", ref headway, 5f, 240f, "un départ toutes les %.0f min"))
                Headways[key] = headway;
            Flow.Next($"Espacer##espacer{key}");
            if (ImGui.SmallButton($"Espacer##espacer{key}"))
                _status = game.SpaceLine(trains, Math.Round(headway));
            // Caténaire sur toutes les voies de la ligne (d'arrêt en arrêt, quais compris).
            var line = stops.Select((id, k) => (game.VesselById(id), game.VesselById(stops[(k + 1) % stops.Count])))
                .Where(p => p.Item1 is not null && p.Item2 is not null && p.Item1 != p.Item2)
                .SelectMany(p => game.LineTracks(p.Item1!, p.Item2!)).Distinct().ToList();
            var bare = line.Where(t => !t.Electrified).Sum(t => t.Length);
            if (bare > 0.0)
            {
                var cost = game.PaysColonies ? $" ({bare * Apoapsis.Game.Game.CatenaryCostPerMeter / 1000.0:0.0} t)" : "";
                if (ImGui.SmallButton($"Électrifier la ligne : {Km(bare)}{cost}##elec{key}"))
                    _status = game.Electrify(line);
                ImGui.SameLine();
            }
            else
            {
                ImGui.TextColored(new float4(0.55f, 0.85f, 1f, 1f), "Ligne électrifiée"u8);
                ImGui.SameLine();
            }
            ImGui.SetNextItemWidth(200f);
            if (ImGui.BeginCombo($"##ajouter{key}", "Ajouter un train à la ligne..."u8))
            {
                foreach (var t in free.Where(t => !trains.Contains(t)))
                    if (ImGui.Selectable($"{t.Name}##ajout{key}{t.Id}"))
                        _status = game.CopyMission(trains[0], t);
                ImGui.EndCombo();
            }
            ImGui.Unindent();
        }
    }

    private static void Actions(Apoapsis.Game.Game game, Vessel v, Apoapsis.Game.Game.TrainState? s)
    {
        if (v != game.Vessel && ImGui.SmallButton($"Commandes##cmd{v.Id}"))
            game.SwitchTo(v);
        if (s is not null)
        {
            if (v != game.Vessel)
                Flow.Next(s.Auto ? $"Arrêter la navette##auto{v.Id}" : $"Navette##auto{v.Id}");
            if (ImGui.SmallButton(s.Auto ? $"Arrêter la navette##auto{v.Id}" : $"Navette##auto{v.Id}"))
            {
                if (!s.Auto && s.Stops.Count == 0)
                    _status = $"{v.Name} n'a pas d'arrêts : choisis-les dans sa fenêtre Colonie (prends les commandes).";
                else
                    s.Auto = !s.Auto;
            }
            Flow.Next($"Au dépôt##depot{v.Id}");
            if (ImGui.SmallButton($"Au dépôt##depot{v.Id}"))
                _status = game.SendToDepot(v);
            Flow.Next($"Quitter la voie##quitter{v.Id}");
            if (ImGui.SmallButton($"Quitter la voie##quitter{v.Id}"))
                game.LeaveTrack(v);
        }
        else if (game.NearestTrackEnd(v) is not null)
        {
            Flow.Next($"Sur la voie##voie{v.Id}");
            if (ImGui.SmallButton($"Sur la voie##voie{v.Id}"))
                _status = game.PutOnTrack(v);
        }
        if (s is not null)
        {
            ImGui.SameLine();
            ImGui.Checkbox($"Entretien auto##entretien{v.Id}", ref s.AutoService);
        }
        Flow.Next($"Renommer##ren{v.Id}");
        if (ImGui.SmallButton($"Renommer##ren{v.Id}"))
            StartRename(v);
        ImGui.SameLine();
        if (_scrapping != v.Id)
        {
            if (ImGui.SmallButton($"Démanteler##dem{v.Id}"))
                _scrapping = v.Id;
        }
        else
        {
            if (ImGui.SmallButton($"Confirmer##dem{v.Id}"))
                (_status, _scrapping) = (game.ScrapTrain(v), null);
            Flow.Next($"Annuler##dem{v.Id}");
            if (ImGui.SmallButton($"Annuler##dem{v.Id}"))
                _scrapping = null;
        }
    }

    /// <summary>Tableau des départs de la gare : heure, train, destination, quai, retard, état.</summary>
    private static void DepartureTable(Apoapsis.Game.Game game, Vessel station)
    {
        var rows = game.Board(station, 8);
        if (rows.Count == 0)
        {
            ImGui.TextDisabled("Aucun départ prévu (aucune navette ne dessert cette gare)."u8);
            return;
        }
        if (!ImGui.BeginTable($"##depart{station.Id}", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        foreach (var title in new[] { "Départ", "Train", "Destination", "Quai", "Retard", "État" })
            ImGui.TableSetupColumn(title);
        ImGui.TableHeadersRow();
        foreach (var row in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextWrapped(double.IsInfinity(row.Departure) ? "-" : $"{SolarSystem.UtcDate(row.Departure):HH:mm}");
            ImGui.TableNextColumn();
            ImGui.TextWrapped(row.Train.Name);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(row.Destination.Length > 0 ? row.Destination : "-");
            ImGui.TableNextColumn();
            ImGui.TextWrapped(row.Platform > 0 ? $"{row.Platform}" : "-");
            ImGui.TableNextColumn();
            if (row.Delay >= 2.0)
                ImGui.TextColored(new float4(1f, 0.55f, 0.35f, 1f), $"+{row.Delay:0} min");
            else
                ImGui.TextColored(new float4(0.5f, 0.95f, 0.6f, 1f), "à l'heure"u8);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(row.Status);
        }
        ImGui.EndTable();
    }

    /// <summary>Gares de l'astre : voies, trains à quai, déplacer, relier.</summary>
    private static void Stations(Apoapsis.Game.Game game)
    {
        var stations = OnBody(game).Where(v => v.Landed && Apoapsis.Game.Game.StationPart(v) is not null).OrderBy(v => v.Name).ToList();
        if (stations.Count == 0)
        {
            ImGui.TextDisabled("Aucune gare sur cet astre : « Construire une gare... » dans la fenêtre Colonie (F3)."u8);
            return;
        }
        ImGui.TextDisabled("Relier : la voie se trace toute seule sur le relief, même vers une gare hors de vue."u8);
        foreach (var v in stations)
        {
            var tracks = game.Tracks.Count(t => t.A == v.Id || t.B == v.Id);
            var docked = game.Trains.Keys.Count(id => game.VesselById(id) is { } t && game.StationAt(t) == v);
            var kind = Apoapsis.Game.Game.IsDepot(v) ? "dépôt" : $"gare, {Apoapsis.Game.Game.Platforms(v)} quai{(Apoapsis.Game.Game.Platforms(v) > 1 ? "s" : "")}";
            var open = ImGui.TreeNode($"{v.Name}  ({kind}, {tracks} voie{(tracks > 1 ? "s" : "")}, {docked} train{(docked > 1 ? "s" : "")} à quai)##gare{v.Id}");
            ImGui.SameLine();
            if (v.Parts.Count == 1 && ImGui.SmallButton($"Déplacer##dep{v.Id}"))
                StationUi.StartMove(game, v);
            Flow.Next($"Renommer##rengare{v.Id}");
            if (ImGui.SmallButton($"Renommer##rengare{v.Id}"))
                StartRename(v);
            Rename(v);
            if (!open)
                continue;
            DepartureTable(game, v);
            if (ColonyUi.LinkList(game, v) is { } linked)
                _status = linked;
            ImGui.TreePop();
        }
    }
}

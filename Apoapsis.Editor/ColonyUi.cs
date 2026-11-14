using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre Colonie (F3) : gisement sous le vaisseau, stocks, foreuses et
/// convertisseurs (marche / arrêt), fondation, chantier, et carte des gisements du
/// corps au fur et à mesure qu'un spectromètre en orbite le balaie : gisements
/// remarquables, cible d'atterrissage.
/// </summary>
public static class ColonyUi
{
    /// <summary>Ouverte au départ avec APOAPSIS_COLONIE=1 (mise au point).</summary>
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_COLONIE") == "1";

    private static readonly ImInputString Name = new(48);
    private static readonly ImInputString StationName = new(48);
    private static string _renaming = "";
    private static string _status = "";
    private static string _mapResource = Resources.Ice;
    private const int MapW = ResourceSurvey.W, MapH = ResourceSurvey.H;

    /// <summary>Pose à la souris en cours : nature de la liaison et premier module choisi.</summary>
    public static LinkKind? Picking;
    private static string? _pickFirst;

    /// <summary>Module cliqué dans la scène pendant une pose à la souris.</summary>
    public static void PickVessel(Apoapsis.Game.Game game, Vessel v)
    {
        if (Picking is not { } kind)
            return;
        if (_pickFirst is null || game.VesselById(_pickFirst) is not { } first)
        {
            _pickFirst = v.Id;
            return;
        }
        if (first == v)
            return;
        _status = game.Link(first, v, kind);
        if (_status.Length == 0)
            (Picking, _pickFirst) = (null, null);
    }

    /// <summary>Pose d'une voie à la souris en cours : gare de départ (identifiant du vaisseau).</summary>
    public static string? PickingTrackFrom;

    /// <summary>
    /// Clic dans la scène pendant la pose d'une voie : sur une gare, voie de gare à gare ; sur une
    /// voie, aiguillage à cet endroit et embranchement vers la gare de départ.
    /// </summary>
    public static void PickRail(Apoapsis.Game.Game game, Vessel? station, (Track Track, double S)? onTrack)
    {
        if (PickingTrackFrom is null || game.VesselById(PickingTrackFrom) is not { } from)
        {
            PickingTrackFrom = null;
            return;
        }
        if (station is not null && station != from)
            _status = Apoapsis.Game.Game.StationPart(station) is null
                ? $"{station.Name} n'a pas de gare."
                : game.LayTrack(from, station);
        else if (onTrack is { } hit)
            _status = game.Branch(from, hit.Track, hit.S);
        else
            return;
        if (_status.Length == 0)
            PickingTrackFrom = null;
    }

    /// <summary>Petite fenêtre de consigne pendant la pose à la souris (même F3 fermée).</summary>
    private static void BuildPicking(Apoapsis.Game.Game game)
    {
        if (PickingTrackFrom is { } fromId)
        {
            var screen = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new float2(screen.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
            ImGui.Begin("Poser une voie##rail"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
            ImGui.Text($"Voie depuis {game.NodeName(fromId)} : clique une autre gare, ou une voie pour y poser un aiguillage.");
            ImGui.TextDisabled($"Portée {RailNetwork.MaxLength / 1000.0:0} km ; une voie suit l'arc direct entre ses deux bouts.");
            if (_status.Length > 0)
                ImGui.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
            if (ImGui.Button("Annuler##rail"u8))
                (PickingTrackFrom, _status) = (null, "");
            ImGui.End();
        }
        if (Picking is not { } kind)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.Begin("Raccorder##pose"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
        var what = kind == LinkKind.Pipe ? "Tuyau" : "Ligne électrique";
        var first = _pickFirst is null ? null : game.VesselById(_pickFirst);
        ImGui.Text(first is null
            ? $"{what} : clique un premier module posé."
            : $"{what} depuis {first.Name} : clique le second module (à {ColonyNetwork.MaxLength:0} m au plus).");
        if (_status.Length > 0 && first is not null)
            ImGui.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
        if (ImGui.Button("Annuler"u8))
            (Picking, _pickFirst, _status) = (null, null, "");
        ImGui.End();
    }

    public static void Build(Apoapsis.Game.Game game)
    {
        BuildPicking(game);
        if (!Open)
            return;
        var v = game.Vessel;
        ImGui.SetNextWindowSize(new float2(420f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Colonie (F3)"u8, ref Open))
        {
            ImGui.End();
            return;
        }

        var core = v.Parts.Select(p => p.Module<ColonyCoreModule>()).FirstOrDefault(c => c is not null);
        if (core is { Founded: true })
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"Colonie {core.ColonyName}  -  {v.RefBody.Name}");
        else if (core is not null)
        {
            ImGui.Text("Module de fondation à bord."u8);
            ImGui.SetNextItemWidth(220f);
            if (ImGui.InputTextWithHint("##nom"u8, "Nom de la colonie"u8, Name.Buffer, ImGuiInputTextFlags.None))
                Name.EvaluateLength();
            ImGui.SameLine();
            if (ImGui.Button("Fonder"u8))
                _status = game.Found(System.Text.Encoding.UTF8.GetString(Name.ValueSpan));
        }
        else
            ImGui.TextDisabled($"{v.Name} : pas de module de fondation.");

        // Gisement sous le vaisseau.
        ImGui.Separator();
        if (v.Landed)
        {
            ImGui.Text("Gisement sous le vaisseau :"u8);
            var ground = Deposits.Under(v, game.System.Ut, game.GroundFor(v.RefBody)?.Field);
            foreach (var r in Resources.Raw)
                ImGui.Text($"   {Resources.Label(r),-12} {Concentration(r, ground.GetValueOrDefault(r))}");
        }
        else
            ImGui.TextDisabled("Posé, le vaisseau lit le gisement sous lui."u8);

        // Stocks du vaisseau et de tout ce qui lui est relié par des tuyaux.
        var pipes = game.NetworkOf(v, LinkKind.Pipe);
        var any = false;
        foreach (var r in Resources.All)
        {
            var have = ColonyEconomy.Available(pipes, r);
            var room = ColonyEconomy.Space(pipes, r);
            if (have + room <= 0.0)
                continue;
            if (!any)
            {
                ImGui.Separator();
                ImGui.Text(pipes.Count > 1 ? $"Stocks du réseau ({pipes.Count} modules reliés par tuyaux)" : "Stocks");
                any = true;
            }
            ImGui.ProgressBar((float)(have / (have + room)), new float2(220f, 0f), $"{have / 1000.0:0.00} / {(have + room) / 1000.0:0.0} t");
            ImGui.SameLine();
            ImGui.Text(Resources.Label(r));
        }

        // Machines.
        var drills = v.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().ToList();
        var converters = v.Parts.Where(p => p.Module<ConverterModule>() is not null).ToList();
        if (drills.Count + converters.Count > 0)
        {
            ImGui.Separator();
            ImGui.Text("Machines"u8);
            for (var i = 0; i < drills.Count; i++)
            {
                var d = drills[i];
                ImGui.Checkbox($"Foreuse {i + 1}##f{i}", ref d.On);
                ImGui.SameLine();
                ImGui.TextDisabled($"{d.State}   trou {d.HoleRadius:0.0} m");
            }
            for (var i = 0; i < converters.Count; i++)
            {
                var c = converters[i].Module<ConverterModule>()!;
                ImGui.Checkbox($"{converters[i].Name}##c{i}", ref c.On);
                ImGui.SameLine();
                ImGui.TextDisabled(c.State);
            }
        }

        DrawLinks(game, v);
        DrawCrane(game, v);
        DrawStation(game, v);
        DrawTrain(game, v);
        if (v.Landed)
        {
            ImGui.Separator();
            if (ImGui.Button("Construire une gare..."u8))
                StationUi.Show(game);
            ImGui.SameLine();
            ImGui.TextDisabled("(où tu veux, à la souris ; ou dessine la tienne)"u8);
        }

        if (v.Parts.Any(p => p.Module("shipyard") is not null) && core is { Founded: true })
        {
            ImGui.Separator();
            ImGui.TextWrapped("Chantier : au VAB, choisis cette colonie comme départ ; le vaisseau sera construit ici avec ses matériaux et ses ergols."u8);
        }

        // Carte des gisements du corps (relevée par les spectromètres en orbite).
        ImGui.Separator();
        if (game.Surveys.TryGetValue(v.RefBody.Id, out var survey) && survey.Count > 0)
            DrawMap(game, v, survey);
        else
            ImGui.TextDisabled($"Gisements de {v.RefBody.Name} non relevés : mets un spectromètre en orbite (orbite polaire : toute la surface).");

        if (_status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(_status);
        }
        ImGui.End();
    }

    private static string Km(double m) => m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    /// <summary>Gare : voies qui en partent, gares à portée pour en poser une.</summary>
    private static void DrawStation(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.StationPart(v) is null)
            return;
        ImGui.Separator();
        ImGui.Text("Gare"u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(170f);
        if (_renaming != v.Id)
        {
            _renaming = v.Id;
            StationName.SetValue(v.Name);
        }
        if (ImGui.InputText("##nomgare"u8, StationName.Buffer, ImGuiInputTextFlags.None))
            StationName.EvaluateLength();
        ImGui.SameLine();
        if (ImGui.SmallButton("Renommer"u8))
        {
            var name = System.Text.Encoding.UTF8.GetString(StationName.ValueSpan).Trim();
            if (name.Length > 0)
                (v.Name, _status) = (name, $"Gare renommée : {name}");
        }
        foreach (var t in game.Tracks.Where(t => t.A == v.Id || t.B == v.Id).ToList())
        {
            ImGui.TextDisabled($"Voie vers {game.NodeName(t.Other(v.Id))} ({Km(t.Length)}){(game.Occupied(t.Id) ? "  [occupée]" : "")}");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Démonter##voie{t.Id}"))
                game.RemoveTrack(t);
        }
        var candidates = game.TrackCandidates(v).ToList();
        if (candidates.Count == 0 && !game.Tracks.Any(t => t.A == v.Id || t.B == v.Id))
            ImGui.TextDisabled($"Aucune autre gare posée à moins de {Km(RailNetwork.MaxLength)}.");
        foreach (var (other, distance) in candidates)
        {
            ImGui.Text($"{other.Name,-22} {Km(distance)}");
            ImGui.SameLine();
            var cost = game.Career ? $" ({distance * RailNetwork.CostPerMeter / 1000.0:0.0} t)" : "";
            if (ImGui.SmallButton($"Poser une voie{cost}##pose{other.Id}"))
                _status = game.LayTrack(v, other);
        }
        if (ImGui.SmallButton("Voie à la souris"u8))
            (PickingTrackFrom, Picking, _status) = (v.Id, null, "");
        ImGui.SameLine();
        ImGui.TextDisabled("(clic sur une gare ou sur une voie)"u8);

        // Embranchement : un aiguillage sur une voie proche, et une voie de lui à cette gare.
        foreach (var (track, at, distance) in game.BranchCandidates(v).ToList())
        {
            ImGui.Text($"Voie {game.NodeName(track.A)} - {game.NodeName(track.B)} à {Km(distance)}");
            ImGui.SameLine();
            var cost = game.Career ? $" ({distance * RailNetwork.CostPerMeter / 1000.0:0.0} t)" : "";
            if (ImGui.SmallButton($"Embranchement{cost}##emb{track.Id}"))
                _status = game.Branch(v, track, at);
        }
    }

    /// <summary>Train : mise sur la voie, conduite à la main ou navette automatique entre gares.</summary>
    private static void DrawTrain(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.Locomotive(v) is null)
            return;
        ImGui.Separator();
        if (!game.Trains.TryGetValue(v.Id, out var train))
        {
            ImGui.Text("Train : hors de la voie"u8);
            if (game.NearestTrackEnd(v) is { } end)
            {
                ImGui.SameLine();
                if (ImGui.Button($"Mettre sur la voie ({Km(end.Distance)})"))
                    _status = game.PutOnTrack(v);
            }
            else
                ImGui.TextDisabled("Approche-toi à moins de 80 m d'une gare reliée par une voie."u8);
            return;
        }

        ImGui.Text($"Train : {train.State}");
        if (ImGui.RadioButton("Conduite (Z / S, B)"u8, !train.Auto))
            train.Auto = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Navette automatique"u8, train.Auto))
            train.Auto = true;
        ImGui.SameLine();
        if (ImGui.SmallButton("Quitter la voie"u8))
        {
            game.LeaveTrack(v);
            return;
        }

        // Prochain aiguillage dans le sens de marche : où il envoie le train, et le basculer.
        if (!train.Auto && game.NextSwitch(v) is { } sw && game.TrackById(train.Track) is { } on)
        {
            var toward = sw.Route is { } r ? game.NodeName(r.Other(sw.Junction)) : "bout de ligne";
            ImGui.Text($"{game.NodeName(sw.Junction)} : vers {toward}");
            ImGui.SameLine();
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
            ImGui.TextDisabled("Arrêts (en boucle) : le train décharge ce que la gare consomme, charge ce qu'elle produit."u8);
            for (var k = 0; k < train.Stops.Count; k++)
            {
                var name = game.VesselById(train.Stops[k])?.Name ?? "?";
                ImGui.Text($"{(k == train.NextStop % Math.Max(train.Stops.Count, 1) ? ">" : " ")} {k + 1}. {name}");
                ImGui.SameLine();
                if (ImGui.SmallButton($"Retirer##arret{k}"))
                {
                    train.Stops.RemoveAt(k);
                    break;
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

    /// <summary>Grue du rover : module porté (Déposer) ou modules à portée (Soulever).</summary>
    private static void DrawCrane(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.CraneOf(v) is not { } crane)
            return;
        ImGui.Separator();
        ImGui.Text($"Grue ({crane.Crane.Capacity / 1000.0:0} t, {crane.Crane.Reach:0} m)");
        if (game.LoadOf(v) is { } load)
        {
            ImGui.SameLine();
            ImGui.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"porte {load.Name} ({load.Mass / 1000.0:0.0} t)");
            if (ImGui.Button("Déposer"u8))
                _status = game.Drop(v);
            return;
        }
        var candidates = game.LiftCandidates(v).ToList();
        if (candidates.Count == 0)
            ImGui.TextDisabled("Aucun module posé à portée du crochet (recule le rover vers lui)."u8);
        foreach (var (other, distance) in candidates)
        {
            ImGui.Text($"{other.Name,-22} {other.Mass / 1000.0,4:0.0} t  {distance,3:0} m");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Soulever##{other.Id}"))
                _status = game.Lift(v, other);
        }
    }

    /// <summary>Tuyaux et lignes : modules à portée, liaisons posées, courant du réseau.</summary>
    private static void DrawLinks(Apoapsis.Game.Game game, Vessel v)
    {
        if (!v.Landed)
            return;
        var candidates = game.LinkCandidates(v).ToList();
        var mine = game.Links.Where(l => l.A == v.Id || l.B == v.Id).ToList();
        if (candidates.Count == 0 && mine.Count == 0)
            return;
        ImGui.Separator();
        var power = game.NetworkOf(v, LinkKind.Power);
        ImGui.Text("Raccordements"u8);
        ImGui.SameLine();
        if (game.MachinesPowered(v))
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), power.Count > 1 ? $"courant : oui ({power.Count} modules en ligne)" : "courant : oui");
        else
            ImGui.TextColored(new float4(1f, 0.45f, 0.35f, 1f), "courant : non (ni batterie chargée ni production suffisante)"u8);

        foreach (var (other, distance) in candidates)
        {
            ImGui.Text($"{other.Name,-22} {distance,4:0} m");
            foreach (var kind in new[] { LinkKind.Pipe, LinkKind.Power })
            {
                ImGui.SameLine();
                var label = kind == LinkKind.Pipe ? "Tuyau" : "Ligne";
                if (game.LinkBetween(v, other, kind) is not null)
                {
                    ImGui.TextDisabled($"[{label.ToLowerInvariant()} posé{(kind == LinkKind.Pipe ? "" : "e")}]");
                    continue;
                }
                var cost = game.Career ? $" {Apoapsis.Game.Game.CostOf(kind, distance):0} kg" : "";
                if (ImGui.SmallButton($"{label}{cost}##{kind}{other.Id}"))
                    _status = game.Link(v, other, kind);
            }
        }
        foreach (var kind in new[] { LinkKind.Pipe, LinkKind.Power })
        {
            if (ImGui.SmallButton(kind == LinkKind.Pipe ? "Tuyau à la souris"u8 : "Ligne à la souris"u8))
                (Picking, _pickFirst, _status, PickingTrackFrom) = (kind, v.Id, "", null);
            ImGui.SameLine();
        }
        ImGui.TextDisabled("(clic sur le module à relier)"u8);
        foreach (var link in mine)
        {
            var other = game.VesselById(link.A == v.Id ? link.B : link.A);
            ImGui.TextDisabled($"{(link.Kind == LinkKind.Pipe ? "Tuyau" : "Ligne")} vers {other?.Name ?? "?"} ({link.Length:0} m)");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Démonter##{link.Kind}{link.A}{link.B}"))
                game.Unlink(link);
        }
    }

    private static string Concentration(string resource, double fraction) =>
        resource == Resources.Helium3 ? $"{fraction * 1e6:0} ppm" : $"{fraction * 100.0:0.0} %";

    private static void DrawMap(Apoapsis.Game.Game game, Vessel v, ResourceSurvey survey)
    {
        foreach (var r in Resources.Raw)
        {
            if (ImGui.RadioButton($"{Resources.Label(r)}##carte{r}", _mapResource == r))
                _mapResource = r;
            ImGui.SameLine();
        }
        ImGui.NewLine();

        var body = v.RefBody;
        var grade = survey.Grade[Array.IndexOf(Resources.Raw, _mapResource)];
        var max = 1e-9f;
        for (var k = 0; k < grade.Length; k++)
            if (survey.Covered[k])
                max = Math.Max(max, grade[k]);
        var origin = ImGui.GetCursorScreenPos();
        const float cell = 2.2f;
        var dl = ImGui.GetWindowDrawList();
        var unknown = new ImColor8(28, 28, 32, 255);
        for (var j = 0; j < MapH; j++)
            for (var i = 0; i < MapW; i++)
            {
                var k = j * MapW + i;
                var color = unknown;
                if (survey.Covered[k])
                {
                    var t = grade[k] / max;
                    color = new ImColor8((byte)(20 + 235 * t), (byte)(30 + 170 * t * t), (byte)(60 + 40 * (1 - t)), 255);
                }
                var p = origin + new float2(i * cell, j * cell);
                dl.AddRectFilled(p, p + new float2(cell, cell), color);
            }

        float2 At(double lat, double lon) =>
            origin + new float2((float)((lon + 180.0) / 360.0 * MapW * cell), (float)((90.0 - lat) / 180.0 * MapH * cell));

        // Vaisseau, colonies, gisements remarquables, cible.
        void Mark(Vessel x, ImColor8 color)
        {
            var (lat, lon) = ResourceSurvey.LatLon(BodyFrame.At(body, game.System.Ut).ToBody(x.Position));
            dl.AddCircle(At(lat, lon), 5f, color, 12, 2f);
        }
        foreach (var colony in game.Colonies.Where(c => c.RefBody == body))
            Mark(colony, new ImColor8(90, 240, 120, 255));
        Mark(v, new ImColor8(255, 255, 255, 255));
        var hotspots = survey.Hotspots();
        foreach (var h in hotspots.Where(h => h.Resource == _mapResource))
        {
            var p = At(h.Lat, h.Lon);
            dl.AddTriangleFilled(p + new float2(0f, -5f), p + new float2(4.5f, 3f), p + new float2(-4.5f, 3f), new ImColor8(80, 220, 255, 255));
        }
        if (game.SurfaceTarget is { } target && target.Body == body.Id)
        {
            var p = At(target.Lat, target.Lon);
            var red = new ImColor8(255, 70, 60, 255);
            dl.AddLine(p - new float2(6f, 6f), p + new float2(6f, 6f), red, 2f);
            dl.AddLine(p - new float2(-6f, 6f), p + new float2(-6f, 6f), red, 2f);
        }

        // Un clic sur la carte vise ce lieu.
        ImGui.InvisibleButton("##carte"u8, new float2(MapW * cell, MapH * cell));
        if (ImGui.IsItemClicked())
        {
            var m = ImGui.GetMousePos() - origin;
            var lat = 90.0 - m.Y / (MapH * cell) * 180.0;
            var lon = m.X / (MapW * cell) * 360.0 - 180.0;
            game.SurfaceTarget = (body.Id, lat, lon, $"cible {Apoapsis.Game.Game.Place(lat, lon)}");
        }
        ImGui.TextDisabled($"Relevé : {survey.Fraction * 100.0:0} % de {body.Name}   max {Concentration(_mapResource, max)}   (blanc : toi, vert : colonies, bleu : gisements, rouge : cible)");

        // Gisements remarquables de la ressource choisie.
        var listed = hotspots.Where(h => h.Resource == _mapResource).ToList();
        if (listed.Count == 0)
            ImGui.TextDisabled(_mapResource == Resources.Regolith ? "Le régolithe est partout."u8 : "Aucun gisement remarquable relevé pour l'instant."u8);
        foreach (var (h, n) in listed.Select((h, n) => (h, n)))
        {
            ImGui.Text($"{Concentration(h.Resource, h.Grade),9}  {Apoapsis.Game.Game.Place(h.Lat, h.Lon)}");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Viser##g{n}"))
                game.SurfaceTarget = (body.Id, h.Lat, h.Lon, $"{Resources.Label(h.Resource)} {Concentration(h.Resource, h.Grade)}");
        }
        if (game.TargetBearing() is { } bearing && game.SurfaceTarget is { } aim)
        {
            ImGui.Text($"Cible ({aim.Label}) : {bearing.Distance / 1000.0:0.0} km, cap {bearing.Bearing:000}°");
            ImGui.SameLine();
            if (ImGui.SmallButton("Effacer"u8))
                game.SurfaceTarget = null;
        }
    }
}

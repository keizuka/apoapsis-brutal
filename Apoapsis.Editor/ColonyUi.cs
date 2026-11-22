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
public static partial class ColonyUi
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
        if (game.IsEva && v == game.Vessel)
            return; // à pied : on relie des modules, pas l'astronaute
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

    /// <summary>Raccordement à la souris depuis la fenêtre Surface : tuyau, ligne ou couloir (deux modules à cliquer).</summary>
    public static void StartLink(LinkKind kind) => (Picking, _pickFirst, PickingTrackFrom, PickingLoop, PickingEdit, _status) = (kind, null, null, false, false, "");

    /// <summary>Voie à la souris (gare de départ, jalons, arrivée), voie d'évitement, ou retouche du tracé.</summary>
    public static void StartRail() => (PickingTrackFrom, Picking, PickingLoop, PickingEdit, _status) = ("", null, false, false, "");
    public static void StartLoop() => (PickingLoop, PickingTrackFrom, Picking, PickingEdit, _status) = (true, null, null, false, "");
    public static void StartEdit() => (PickingEdit, PickingLoop, PickingTrackFrom, Picking, _status) = (true, false, null, null, "");

    /// <summary>Arrête tout raccordement à la souris.</summary>
    public static void StopPicking() => (Picking, _pickFirst, PickingTrackFrom, PickingLoop, PickingEdit) = (null, null, null, false, false);

    /// <summary>Raccordement à la souris en cours.</summary>
    public static bool PickingAny => Picking is not null || PickingTrackFrom is not null || PickingLoop || PickingEdit;

    /// <summary>Dernier message des raccordements.</summary>
    public static string Status => _status;

    /// <summary>Pose d'un tuyau ou d'une ligne armée depuis le vaisseau actif (essais, APOAPSIS_POSE).</summary>
    public static void ArmLink(Apoapsis.Game.Game game, LinkKind kind) =>
        (Picking, _pickFirst, PickingTrackFrom, PickingLoop, _status) = (kind, game.IsEva ? null : game.Vessel.Id, null, false, "");

    /// <summary>Aperçu sous le curseur : du premier module (ou du dernier jalon) jusqu'au module, à la voie ou au sol visé.</summary>
    public static void Preview(Apoapsis.Game.Game game, Vessel? hit, (Track Track, double S)? onTrack, DVec3? ground)
    {
        DVec3 Center(Vessel v) => game.PartOnBody(v, Apoapsis.Game.Game.StationPart(v) ?? 0);
        if (PickingTrackFrom is not null && game.VesselById(PickingTrackFrom) is { } from)
        {
            DVec3? end = hit is not null && hit != from ? Center(hit)
                : onTrack is { } t ? game.TrackPoint(t.Track, t.S)
                : ground;
            // Voie : tout le tracé en courbes (axe des quais, virages par les jalons) jusqu'au curseur.
            game.RailPreview = end is { } e ? game.PlanRoute(from, RailPoints, hit is not null && hit != from ? hit : null, e, onTrack) : null;
            return;
        }
        if (Picking is { } kind && _pickFirst is not null && game.VesselById(_pickFirst) is { } first)
        {
            DVec3? end = hit is not null && hit != first ? game.PartOnBody(hit, game.ClosestParts(first, hit).B) : ground;
            game.LinkPreview = end is { } e ? (ColonyNetwork.Key(kind), game.PartOnBody(first, 0), e) : null;
        }
    }

    /// <summary>Petite fenêtre de consigne pendant la pose à la souris (même F3 fermée).</summary>
    private static void BuildPicking(Apoapsis.Game.Game game)
    {
        BuildEdit(game);
        if (PickingLoop)
        {
            var screen = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new float2(screen.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
            ImGui.Begin("Voie d'évitement##evitement"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
            ImGui.Text("Clique sur une voie : la voie d'évitement est centrée sur ce point."u8);
            ImGui.SetNextItemWidth(220f);
            ImGui.SliderFloat("Longueur"u8, ref _loopLength, 120f, 2000f, "%.0f m"u8);
            Safe.TextDisabled(game.PaysColonies
                ? $"Coût : {_loopLength * RailNetwork.CostPerMeter / 1000.0:0.0} t de matériaux. Prévois-la plus longue que tes trains."
                : "Prévois-la plus longue que tes trains (un train de 4 voitures fait 30 m).");
            if (_status.Length > 0)
                Safe.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
            if (ImGui.Button("Annuler##evitement"u8))
                (PickingLoop, _status) = (false, "");
            ImGui.End();
        }
        if (PickingTrackFrom is { } fromId)
        {
            var screen = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new float2(screen.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
            ImGui.Begin("Poser une voie##rail"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
            ImGui.Text(fromId.Length == 0
                ? "Voie : clique d'abord la gare de départ."
                : $"Voie depuis {game.NodeName(fromId)} : clique le sol pour un jalon, puis une gare ou une voie pour finir.");
            if (RailPoints.Count > 0)
            {
                ImGui.Text($"{RailPoints.Count} jalon{(RailPoints.Count > 1 ? "s" : "")} posé{(RailPoints.Count > 1 ? "s" : "")}");
                Flow.Next("Retirer le dernier"u8);
                if (ImGui.SmallButton("Retirer le dernier"u8))
                    RailPoints.RemoveAt(RailPoints.Count - 1);
            }
            Safe.TextDisabled($"Portée {RailNetwork.MaxLength / 1000.0:0} km ; une voie suit l'arc direct entre ses deux bouts.");
            if (_status.Length > 0)
                Safe.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
            if (ImGui.Button("Annuler##rail"u8))
            {
                (PickingTrackFrom, _status) = (null, "");
                RailPoints.Clear();
            }
            ImGui.End();
        }
        if (Picking is not { } kind)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 110f), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.Begin("Raccorder##pose"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove);
        var what = ColonyNetwork.Label(kind);
        what = char.ToUpperInvariant(what[0]) + what[1..];
        var first = _pickFirst is null ? null : game.VesselById(_pickFirst);
        ImGui.Text(first is null
            ? $"{what} : clique un premier module posé."
            : $"{what} depuis {first.Name} : clique le second module (à {ColonyNetwork.MaxLength:0} m au plus).");
        if (_status.Length > 0 && first is not null)
            Safe.TextColored(new float4(1f, 0.6f, 0.4f, 1f), _status);
        if (ImGui.Button("Annuler"u8))
            (Picking, _pickFirst, _status) = (null, null, "");
        ImGui.End();
    }

    public static void Build(Apoapsis.Game.Game game)
    {
        BuildPicking(game);
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(420f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Colonie (F3)"u8, ref Open))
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
        var v = game.Vessel;
        if (game.Career && ImGui.CollapsingHeader("Finances de la carrière"u8))
            Finances(game);

        if (game.IsEva && v.Landed)
        {
            // Construction à pied : tout se pose à la souris dans la scène.
            Safe.TextColored(new float4(0.5f, 0.85f, 1f, 1f), "Construction à pied"u8);
            if (ImGui.Button("Poser et raccorder (onglet Construire)"u8))
                SurfaceUi.Show(SurfaceUi.Tab.Build);
            // Caisse de pièces portée à la main : pour réparer loin d'un réseau (train en panne en ligne).
            if (game.HeldCrate is { } crate)
            {
                // Caisse à la main : la poser au sol ou la déposer dans un module ou un wagon proche.
                Safe.TextColored(new float4(0.95f, 0.65f, 0.3f, 1f), $"Caisse à la main : {Resources.Label(crate.Resource)}, {crate.Amount:0} kg");
                if (ImGui.SmallButton("Poser au sol (G)"u8))
                    _status = game.DropCrate();
                if (game.DepositTarget() is { } into)
                {
                    Flow.Next($"Déposer dans {into.Name}");
                    if (ImGui.SmallButton($"Déposer dans {into.Name}"))
                        _status = game.DepositCrate();
                }
            }
            else
            {
                if (ImGui.SmallButton($"Prendre une caisse de pièces ({ColonyEconomy.RepairSpares:0} kg)"))
                    _status = game.TakeSparesCrate();
                foreach (var r in game.CrateResources().ToList())
                {
                    Flow.Next($"{Resources.Label(r)}##caisse{r}");
                    if (ImGui.SmallButton($"{Resources.Label(r)}##caisse{r}"))
                        _status = game.TakeCrate(r);
                }
                if (game.CrateWithinReach() is { } lying && ImGui.SmallButton($"Ramasser la caisse de {Resources.Label(lying.Resource).ToLowerInvariant()} (G)"))
                    _status = game.PickUpCrate();
            }
            if (game.SampleTarget() is { } lab && ImGui.SmallButton($"Déposer {game.Vessel.Samples.Count} échantillon(s) dans {lab.Name}"))
                _status = game.DepositSamples();
            foreach (var (broken, part) in game.RepairCandidates().ToList())
            {
                Safe.TextColored(new float4(1f, 0.55f, 0.35f, 1f), $"En panne : {part.Name} ({broken.Name})");
                Flow.Next($"Réparer ({ColonyEconomy.RepairSpares:0} kg de pièces)##rep{part.GetHashCode()}");
                if (ImGui.SmallButton($"Réparer ({ColonyEconomy.RepairSpares:0} kg de pièces)##rep{part.GetHashCode()}"))
                    _status = game.Repair(broken, part);
            }
            foreach (var (dusty, dust) in game.DustyPanels().ToList())
            {
                Safe.TextColored(new float4(0.9f, 0.6f, 0.35f, 1f), $"Panneaux poussiéreux : {dusty.Name} ({dust * 100.0:0} %)");
                Flow.Next($"Nettoyer##dust{dusty.Id}");
                if (ImGui.SmallButton($"Nettoyer##dust{dusty.Id}"))
                    _status = game.CleanPanels(dusty);
            }
            if (game.PaysColonies)
                Safe.TextDisabled("Payé en matériaux par la colonie la plus proche (500 m)."u8);
            if (game.NearbyDepot() is { } depot)
                DrawDepot(game, depot);
            ImGui.Separator();
        }

        DrawVessel(game, v);

        // Carte des gisements du corps (relevée par les spectromètres en orbite).
        ImGui.Separator();
        if (game.Surveys.TryGetValue(v.RefBody.Id, out var survey) && survey.Count > 0)
            DrawMap(game, v, survey);
        else
            Safe.TextDisabled($"Gisements de {v.RefBody.Name} non relevés : mets un spectromètre en orbite (orbite polaire : toute la surface).");

        if (_status.Length > 0)
        {
            ImGui.Separator();
            Safe.TextWrapped(_status);
        }
    }

    /// <summary>
    /// Gestion d'un vaisseau ou d'une structure posée : fondation et vie de la colonie, gisement, stocks, machines,
    /// raccordements, grue, gare, train, rover automatique (onglet Colonie pour le vaisseau piloté, fiche de l'onglet
    /// Objets pour une structure).
    /// </summary>
    internal static void DrawVessel(Apoapsis.Game.Game game, Vessel v)
    {
        var core = v.Parts.Select(p => p.Module<ColonyCoreModule>()).FirstOrDefault(c => c is not null);
        if (core is { Founded: true })
        {
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"Colonie {core.ColonyName}  -  {v.RefBody.Name}");
            Flow.Next("Statistiques"u8);
            if (ImGui.SmallButton("Statistiques"u8))
                SurfaceUi.Show(SurfaceUi.Tab.Stats);
            Flow.Next("Recherche"u8);
            if (ImGui.SmallButton("Recherche"u8))
                SurfaceUi.Show(SurfaceUi.Tab.Research);
            Flow.Next("Commerce"u8);
            if (ImGui.SmallButton("Commerce"u8))
                TradeUi.Open = !TradeUi.Open;
            if (game.Life.TryGetValue(v.Id, out var life) && life.Morale >= 0.0)
            {
                var color = life.Morale >= 0.7 ? new float4(0.5f, 1f, 0.6f, 1f) : life.Morale >= 0.4 ? new float4(1f, 0.85f, 0.4f, 1f) : new float4(1f, 0.45f, 0.35f, 1f);
                Safe.TextColored(color, $"{(life.City ? $"Ville de {life.Domes} dômes : habitants" : "Colons")} {life.Crew}/{life.Seats}, moral {life.Morale * 100.0:0} %, rendement {life.Efficiency * 100.0:0} %");
                Safe.TextDisabled($"   {life.Detail}");
                Safe.TextDisabled($"   mineurs {life.Miners}/{life.MinersNeeded}, ingénieurs {life.Engineers}/{life.EngineersNeeded}"
                                   + (life.Morale >= 0.7 && life.Seats > life.Crew ? $" ; prochain colon dans {Math.Max(0.0, (life.LastArrival + Apoapsis.Game.Game.ArrivalPeriod - game.System.Ut) / 86400.0):0.0} j" : ""));
            }
        }
        else if (core is not null)
        {
            Safe.TextWrapped(v == game.Vessel ? "Module de fondation à bord : la colonie n'est pas encore fondée."u8 : "Module de fondation : la colonie n'est pas encore fondée."u8);
            ImGui.SetNextItemWidth(220f);
            if (ImGui.InputTextWithHint("##nom"u8, "Nom de la colonie"u8, Name.Buffer, ImGuiInputTextFlags.None))
                Name.EvaluateLength();
            Flow.Next("Fonder"u8);
            if (ImGui.Button("Fonder"u8))
                _status = game.Found(System.Text.Encoding.UTF8.GetString(Name.ValueSpan), v);
        }
        else
            Safe.TextDisabled($"{v.Name} : pas de module de fondation.");

        // Gisement sous le vaisseau.
        ImGui.Separator();
        if (v.Landed)
        {
            Safe.TextWrapped($"Gisement sous {v.Name} :");
            var ground = Deposits.Under(v, game.System.Ut, game.GroundFor(v.RefBody)?.Field);
            foreach (var r in Resources.Raw)
                Safe.TextWrapped($"   {Resources.Label(r),-12} {Concentration(r, ground.GetValueOrDefault(r))}");
        }
        else
            Safe.TextDisabled("Posé, le vaisseau lit le gisement sous lui."u8);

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
                Safe.TextWrapped(pipes.Count > 1 ? $"Stocks du réseau ({pipes.Count} modules reliés par tuyaux)" : "Stocks");
                any = true;
            }
            ImGui.ProgressBar((float)(have / (have + room)), new float2(220f, 0f), $"{have / 1000.0:0.00} / {(have + room) / 1000.0:0.0} t");
            ImGui.SameLine();
            Safe.TextWrapped(Resources.Label(r));
        }

        // Machines.
        var drills = v.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().ToList();
        var converters = v.Parts.Where(p => p.Module<ConverterModule>() is not null).ToList();
        // Colonie orbitale au-dessus d'un ascenseur : on peut descendre en cabine.
        if (v == game.Vessel && !v.Landed && !game.IsEva && core is { Founded: true } && ImGui.SmallButton("Descendre par l'ascenseur orbital"u8))
            _status = game.RideElevatorDown();
        foreach (var md in v.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>())
        {
            ImGui.Separator();
            ImGui.Checkbox(md.Elevator ? "Ascenseur orbital"u8 : md.Down ? "Capsules de rentrée"u8 : "Catapulte"u8, ref md.On);
            if (md.Elevator)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Descendre"u8, ref md.Down);
            }
            ImGui.SameLine();
            Safe.TextDisabled($"{md.State}   {md.Sent / 1000.0:0.0} t envoyées");
        }
        if (drills.Count + converters.Count > 0)
        {
            ImGui.Separator();
            Safe.TextWrapped("Machines"u8);
            for (var i = 0; i < drills.Count; i++)
            {
                var d = drills[i];
                ImGui.Checkbox($"Foreuse {i + 1}##f{i}", ref d.On);
                ImGui.SameLine();
                Safe.TextDisabled($"{d.State}   trou {d.HoleRadius:0.0} m");
            }
            for (var i = 0; i < converters.Count; i++)
            {
                var c = converters[i].Module<ConverterModule>()!;
                ImGui.Checkbox($"{converters[i].Name}##c{i}", ref c.On);
                ImGui.SameLine();
                Safe.TextDisabled(c.State);
            }
        }

        // Projecteurs : allumés la nuit (Ù pour le vaisseau piloté) ; ici, structure par structure.
        if (v.Parts.Count(p => p.Module<LightModule>() is not null) is var floodlights and > 0)
        {
            ImGui.Separator();
            var on = v.LightsOn;
            if (ImGui.Checkbox($"Projecteurs allumés ({floodlights})##lumieres{v.Id}", ref on))
            {
                v.LightsOn = on;
                game.Log($"{v.Name} : projecteurs {(on ? "allumés" : "éteints")}");
            }
        }

        DrawLinks(game, v);
        DrawCrane(game, v);
        DrawStation(game, v);
        DrawTrain(game, v);
        DrawRoverJob(game, v);
        if (v.Parts.Any(p => p.Module("shipyard") is not null) && core is { Founded: true })
        {
            ImGui.Separator();
            Safe.TextWrapped("Chantier : au VAB, choisis cette colonie comme départ ; le vaisseau sera construit ici avec ses matériaux et ses ergols."u8);
        }
    }

    /// <summary>Rover automatique : miner au point visé sur la carte (ou ici), rapporter, recommencer.</summary>
    private static void DrawRoverJob(Apoapsis.Game.Game game, Vessel v)
    {
        if (!Apoapsis.Game.Game.CanMine(v))
            return;
        ImGui.Separator();
        if (game.RoverJobs.TryGetValue(v.Id, out var job))
        {
            Safe.TextWrapped($"Rover automatique : {job.State}  ({job.Loads} chargement{(job.Loads > 1 ? "s" : "")} rapporté{(job.Loads > 1 ? "s" : "")})");
            if (ImGui.SmallButton("Arrêter la mission"u8))
                game.StopRoverJob(v);
            return;
        }
        Safe.TextWrapped("Rover automatique"u8);
        if (game.SurfaceTarget is { } aim && aim.Body == v.RefBody.Id)
        {
            var site = Apoapsis.Game.ResourceSurvey.Direction(aim.Lat, aim.Lon) * v.RefBody.Radius;
            if (ImGui.SmallButton($"Miner à la cible ({aim.Label})"))
                _status = game.StartRoverJob(v, site);
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Miner ici"u8))
            _status = game.StartRoverJob(v, Apoapsis.Game.BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position));
        ImGui.SameLine();
        Safe.TextDisabled("(il rentre décharger à la colonie la plus proche)"u8);
    }

    /// <summary>Grue du rover : module porté (Déposer) ou modules à portée (Soulever).</summary>
    private static void DrawCrane(Apoapsis.Game.Game game, Vessel v)
    {
        if (Apoapsis.Game.Game.CraneOf(v) is not { } crane)
            return;
        ImGui.Separator();
        Safe.TextWrapped($"Grue ({crane.Crane.Capacity / 1000.0:0} t, {crane.Crane.Reach:0} m)");
        if (game.LoadOf(v) is { } load)
        {
            ImGui.SameLine();
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"porte {load.Name} ({load.Mass / 1000.0:0.0} t)");
            if (ImGui.Button("Déposer"u8))
                _status = game.Drop(v);
            return;
        }
        // Caisse suspendue, ou caisses posées à portée du crochet.
        if (game.HookedCrates.TryGetValue(v.Id, out var hooked))
        {
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"porte une caisse de {Resources.Label(hooked.Resource).ToLowerInvariant()} ({hooked.Amount:0} kg)");
            if (ImGui.Button("Poser la caisse"u8))
                _status = game.ReleaseCrate(v);
            return;
        }
        foreach (var (crate, distance) in game.CrateCandidates(v).ToList())
        {
            Safe.TextWrapped($"Caisse de {Resources.Label(crate.Resource).ToLowerInvariant()}  {crate.Amount:0} kg  {distance:0} m");
            Flow.Next($"Accrocher##{crate.Id}");
            if (ImGui.SmallButton($"Accrocher##{crate.Id}"))
                _status = game.HookCrate(v, crate);
        }
        var candidates = game.LiftCandidates(v).ToList();
        if (candidates.Count == 0)
            Safe.TextDisabled("Aucun module posé à portée du crochet (recule le rover vers lui)."u8);
        foreach (var (other, distance) in candidates)
        {
            Safe.TextWrapped($"{other.Name,-22} {other.Mass / 1000.0,4:0.0} t  {distance,3:0} m");
            Flow.Next($"Soulever##{other.Id}");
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
        Safe.TextWrapped("Raccordements"u8);
        ImGui.SameLine();
        if (game.MachinesPowered(v))
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), power.Count > 1 ? $"courant : oui ({power.Count} modules en ligne)" : "courant : oui");
        else
            Safe.TextColored(new float4(1f, 0.45f, 0.35f, 1f), "courant : non (ni batterie chargée ni production suffisante)"u8);

        foreach (var (other, distance) in candidates)
        {
            Safe.TextWrapped($"{other.Name,-22} {distance,4:0} m");
            foreach (var kind in Enum.GetValues<LinkKind>())
            {
                ImGui.SameLine();
                var label = ColonyNetwork.Title(kind);
                if (game.LinkBetween(v, other, kind) is not null)
                {
                    Safe.TextDisabled($"[{label.ToLowerInvariant()} posé{ColonyNetwork.Agree(kind)}]");
                    continue;
                }
                var cost = game.PaysColonies ? $" {Apoapsis.Game.Game.CostOf(kind, distance):0} kg" : "";
                if (ImGui.SmallButton($"{label}{cost}##{kind}{other.Id}"))
                    _status = game.Link(v, other, kind);
            }
        }
        foreach (var kind in Enum.GetValues<LinkKind>())
        {
            if (ImGui.SmallButton($"{ColonyNetwork.Title(kind)} à la souris"))
                (Picking, _pickFirst, _status, PickingTrackFrom, PickingLoop) = (kind, v.Id, "", null, false);
            ImGui.SameLine();
        }
        Safe.TextDisabled("(clic sur le module à relier)"u8);
        foreach (var link in mine)
        {
            var other = game.VesselById(link.A == v.Id ? link.B : link.A);
            Safe.TextDisabled($"{ColonyNetwork.Title(link.Kind)} vers {other?.Name ?? "?"} ({link.Length:0} m)");
            Flow.Next($"Démonter##{link.Kind}{link.A}{link.B}");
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
        Safe.TextDisabled($"Relevé : {survey.Fraction * 100.0:0} % de {body.Name}   max {Concentration(_mapResource, max)}   (blanc : toi, vert : colonies, bleu : gisements, rouge : cible)");

        // Gisements remarquables de la ressource choisie.
        var listed = hotspots.Where(h => h.Resource == _mapResource).ToList();
        if (listed.Count == 0)
            Safe.TextDisabled(_mapResource == Resources.Regolith ? "Le régolithe est partout."u8 : "Aucun gisement remarquable relevé pour l'instant."u8);
        foreach (var (h, n) in listed.Select((h, n) => (h, n)))
        {
            Safe.TextWrapped($"{Concentration(h.Resource, h.Grade),9}  {Apoapsis.Game.Game.Place(h.Lat, h.Lon)}");
            Flow.Next($"Viser##g{n}");
            if (ImGui.SmallButton($"Viser##g{n}"))
                game.SurfaceTarget = (body.Id, h.Lat, h.Lon, $"{Resources.Label(h.Resource)} {Concentration(h.Resource, h.Grade)}");
        }
        if (game.TargetBearing() is { } bearing && game.SurfaceTarget is { } aim)
        {
            Safe.TextWrapped($"Cible ({aim.Label}) : {bearing.Distance / 1000.0:0.0} km, cap {bearing.Bearing:000}°");
            Flow.Next("Effacer"u8);
            if (ImGui.SmallButton("Effacer"u8))
                game.SurfaceTarget = null;
        }
    }
}

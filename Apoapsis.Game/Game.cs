using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>Vue principale : vol (caméra poursuite/cockpit) ou carte orbitale.</summary>
/// <summary>Sorte d'étiquette de la carte (couleur et taille).</summary>
public enum MapLabelKind { Body, Active, Vessel, Target, Debris, Station, Player }

/// <summary>Nom à l'écran (coordonnées normalisées 0..1) et distance à la caméra (m).</summary>
public readonly record struct MapLabel(string Name, double X, double Y, MapLabelKind Kind, double Distance);

public enum ViewMode
{
    Flight,
    Map,
    Vab,
    Menu,
    /// <summary>Éditeur de pièces du joueur (hors partie).</summary>
    PartEditor,
}

/// <summary>
/// État de jeu : système solaire, vaisseau physique, débris et accélération du
/// temps. À warp ×1 la physique est intégrée (gravité, poussée, couple) ; au-delà
/// le vaisseau vit « sur rails » (orbite képlérienne analytique, poussée coupée),
/// comme dans KSP.
/// </summary>
public sealed partial class Game
{
    /// <summary>Altitude de largage sandbox : au-dessus des 140 km d'atmosphère (à 80 km on serait en pleine rentrée).</summary>
    public const double LaunchAltitude = 200e3;

    /// <summary>Inclinaison du site de lancement (Cap Canaveral).</summary>
    public static readonly double LaunchInclination = 28.5 * Math.PI / 180.0;

    public SolarSystem System { get; } = new();

    public PartCatalog Catalog { get; } = PartCatalog.LoadEmbedded().WithCustom();

    public Vessel Vessel { get; private set; } = null!;

    public List<Vessel> Debris { get; } = [];

    /// <summary>Autres vaisseaux (stations, moitiés désamarrées) : sur rails, ciblables, amarrables.</summary>
    public List<Vessel> Others { get; } = [];

    public Craft? Craft { get; private set; }

    public ViewMode View { get; set; } = ViewMode.Flight;

    /// <summary>Suspend l'écoulement du temps (atelier).</summary>
    public bool Paused { get; set; }

    /// <summary>Ordinateur de guidage Apollo, s'il est installé (tools/setup_agc.sh).</summary>
    public AgcPilot? Apollo { get; private set; }

    /// <summary>Le sol tient l'ordinateur du CSM à jour (P27 : REFSMMAT, état vecteur, V48) une fois en orbite.</summary>
    public bool AutoNavUpdate { get; set; } = true;

    /// <summary>
    /// CSM : commutateurs SC CONT / CMC MODE vers l'AGC (défaut des leviers : CMC, AUTO), et mise
    /// à jour de navigation par le sol en orbite, au premier passage puis après chaque accéléré.
    /// </summary>
    private void UpdateCmc()
    {
        if (Apollo is not { CommandModule: true } cmc)
            return;
        var deck = CockpitIfBuilt;
        var cmcControl = deck is null || deck.SwitchState("P1.SC_CONT") != -1;
        var mode = deck?.SwitchState("P1.CMC_MODE") ?? 1;
        cmc.SetCmcSwitches(cmcControl, mode);
        var dsky = cmc.Computer.Dsky;
        var burning = dsky.Prog is "40" or "41" or "47";
        // L'ordinateur ne prend les commandes (jets, SPS) que sur CMC + AUTO, pendant un programme
        // qui manœuvre : poussée (P40, P41), rentrée (P61-P67), manœuvre d'attitude (N18 de R60).
        if (deck is not null)
            cmc.Engaged = cmcControl && mode == 1
                && (dsky.Prog is "40" or "41" or "61" or "62" or "63" or "64" or "65" or "66" or "67" || dsky.Noun == "18");
        // (après le démarrage à froid de l'ordinateur : des touches tapées pendant sont perdues)
        if (AutoNavUpdate && cmc.ClockRunning && cmc.ClockCentiseconds > 600 && !cmc.Typing && !burning && !Vessel.Landed
            && Vessel.AltitudeM > (Vessel.RefBody.Atmosphere?.Height ?? 0.0) + 20_000.0
            && (cmc.UplinkedUt is null || cmc.ClockJumped))
        {
            cmc.ClockJumped = false;
            cmc.UplinkNavigation(Vessel);
            Log("Sol : mise à jour de l'ordinateur du CSM (P27 : REFSMMAT, état vecteur, DAP)");
        }
        // Trajectoire qui rentre dans l'atmosphère terrestre : le sol envoie la cible d'amerrissage,
        // le point d'impact prédit par le jeu.
        else if (AutoNavUpdate && cmc.UplinkedUt is not null && cmc.EntryTargetUt is null && !cmc.Typing && !burning
                 && Vessel.RefBody.Id == "earth" && Vessel.AltitudeM > (Vessel.RefBody.Atmosphere?.Height ?? 0.0) + 20_000.0
                 && System.Ut >= _entryCheckUt)
        {
            _entryCheckUt = System.Ut + 10.0;
            if (Prediction.Predict(Vessel) is { Atmospheric: true, Impact: { } hit })
            {
                cmc.UplinkEntryTarget(hit.Position, hit.Ut - System.Ut, System.Ut);
                EntryTarget = hit;
                Log($"Sol : cible d'amerrissage envoyée ({hit.Latitude:0.0}°, {hit.Longitude:0.0}°)");
            }
        }
    }

    private double _entryCheckUt;

    /// <summary>Dernière cible d'amerrissage envoyée au CSM.</summary>
    public ImpactPoint? EntryTarget { get; private set; }

    /// <summary>
    /// Logiciel de vol selon le vaisseau : Comanche055 avec le poste du module de commande,
    /// Luminary099 sinon. L'ordinateur n'est rechargé que si la corde change.
    /// </summary>
    private void SelectRope()
    {
        // Le poste où l'on est (CM ou LM, amarrés ou non) décide du logiciel.
        var cm = Cockpit?.Part.Module<CockpitModule>() is { } deck
            ? CockpitInterior.ModelDeckName(deck) == "apollo/poste"
            : Vessel.Parts.Any(p => p.Module<CockpitModule>() is { } c && CockpitInterior.ModelDeckName(c) == "apollo/poste");
        if (Apollo is null || Apollo.CommandModule == cm || AgcPilot.TryCreate(cm) is not { } next)
            return;
        Apollo.Dispose();
        Apollo = next;
        Apollo.KeyPressed += k => Checklist.OnKey(k);
        Console.WriteLine($"[apoapsis] AGC : {(cm ? "Comanche055 (CSM)" : "Luminary099 (LM)")}");
    }

    // Scène réutilisée d'une frame à l'autre (pas d'allocation par frame).
    private readonly SceneView _scene = new();
    private int _modelRevision;
    private bool _arraysReady;

    // Textures : couches globales (une fois), puis sol du corps survolé.
    private readonly List<CelestialBody> _layerBodies;
    private Task<PlanetImage?[]>? _layersTask;
    private Task<PlanetImage?>? _surfaceTask;
    private CelestialBody? _surfaceBody;
    private bool _surfaceReady;
    private bool _layersDelivered;
    private bool _crashLogged;

    /// <summary>Le terrain voxel s'affiche sous cette altitude (au-delà, la sphère texturée suffit).</summary>
    public const double TerrainCeiling = 700e3;

    /// <summary>Terrain voxel du corps survolé (gardé en cache tant qu'on reste dans sa SOI).</summary>
    public VoxelTerrain? Terrain { get; private set; }

    /// <summary>Le terrain est dessiné cette frame.</summary>
    public bool TerrainVisible { get; private set; }

    // Sol physique par corps : même champ que le terrain affiché (creusements partagés).
    private readonly Dictionary<CelestialBody, TerrainGround?> _grounds = [];

    /// <summary>Sol du corps (null pour les étoiles et les géantes gazeuses).</summary>
    public TerrainGround? GroundFor(CelestialBody body)
    {
        if (_grounds.TryGetValue(body, out var ground))
            return ground;

        ground = HasSurface(body) ? new TerrainGround(new TerrainField(body)) : null;
        _grounds[body] = ground;

        // Complexes de lancement des sites de ce corps : zones aplanies permanentes.
        if (ground is not null)
            foreach (var site in LaunchSite.Everywhere.Where(s => s.BodyId == body.Id))
                _complexes.Add(new LaunchComplex(site, ground.Field));
        return ground;
    }

    private readonly List<LaunchComplex> _complexes = [];

    /// <summary>
    /// Piste la plus proche sur le corps du vaisseau : seuil d'atterrissage, axe (sens de
    /// l'atterrissage) et hauteur du revêtement au-dessus de la sphère, repère inertiel.
    /// </summary>
    public (DVec3 Threshold, DVec3 Axis, double Level, string Name)? NearestRunway(Vessel v)
    {
        (DVec3, DVec3, double, string)? best = null;
        var bestD = double.PositiveInfinity;
        foreach (var runway in Runways(v.RefBody))
        {
            var d = (runway.Threshold - v.Position).Length();
            if (d < bestD)
                (best, bestD) = (runway, d);
        }
        return best;
    }

    /// <summary>Pistes de l'astre (centres spatiaux et aéroports) : seuil, axe d'atterrissage, hauteur, nom (repère inertiel).</summary>
    public IEnumerable<(DVec3 Threshold, DVec3 Axis, double Level, string Name)> Runways(CelestialBody body)
    {
        GroundFor(body);
        var frame = BodyFrame.At(body, System.Ut);
        foreach (var c in _complexes.Where(c => c.Body == body && c.RunwayDirection is not null))
        {
            var dir = frame.ToInertial(c.RunwayDirection!.Value);
            var axis = frame.ToInertial(c.RunwayAxis);
            var level = c.RunwayLevel + TerrainField.DeckThickness;
            yield return (dir * (body.Radius + level) - axis * (LaunchComplex.RunwayHalfLength - 250.0), axis, level, c.Site.Name);
        }
    }

    /// <summary>
    /// Approche vers une piste, comme un ILS : distance au point visé (m, le long de l'axe), écart à droite de l'axe (m),
    /// angle sous lequel on voit le point visé (°, 3 sur la pente), hauteur (m) ; écarts angulaires lus par les aiguilles
    /// (alignement : vu de l'antenne au bout de la piste, à droite positif ; pente : au-dessus positif), balise survolée
    /// (« OM », « MM », « IM ») et distance DME (m, au seuil).
    /// </summary>
    public readonly record struct RunwayApproach(string Runway, double Distance, double Lateral, double Glide, double Height,
        double Localizer, double GlideError, string? Marker, double Dme);

    /// <summary>Balises de l'ILS : distance au seuil (m) et nom.</summary>
    public static readonly (double At, string Name)[] Markers = [(7200.0, "OM"), (1050.0, "MM"), (300.0, "IM")];

    /// <summary>
    /// Guide d'approche de l'avion piloté vers la piste la plus proche (voir <see cref="RunwayApproach"/>) ;
    /// null au sol, hors d'un avion, ou loin de l'axe d'approche (plus de 25 km, plus de 3 km de côté, de dos).
    /// </summary>
    public RunwayApproach? Approach()
    {
        var v = Vessel;
        if (!v.IsAircraft || v.Landed || v.GroundedWheels > 0)
            return null;
        // La piste dans l'axe de laquelle on se trouve (la plus proche s'il y en a plusieurs).
        RunwayApproach? best = null;
        var up = v.Position.Normalized();
        foreach (var runway in Runways(v.RefBody))
        {
            var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
            var side = axis.Cross(up);
            var toAim = runway.Threshold + axis * 200.0 - v.Position;
            var along = toAim.Dot(axis);
            var lateral = -toAim.Dot(side);
            if (along < 0.0 || along > 25_000.0 || Math.Abs(lateral) > 3000.0 || (best is { } b && b.Distance <= along))
                continue;
            var height = v.Position.Length() - (v.RefBody.Radius + runway.Level);
            var glide = Math.Atan2(height, Math.Max(along, 1.0)) * 180.0 / Math.PI;
            // Antenne d'alignement au bout opposé de la piste : l'aiguille devient plus sensible en approchant.
            var toLocalizer = along - 200.0 + 2.0 * LaunchComplex.RunwayHalfLength - 250.0;
            var localizer = Math.Atan2(lateral, Math.Max(toLocalizer, 1.0)) * 180.0 / Math.PI;
            var fromThreshold = along - 200.0;
            var marker = Markers.FirstOrDefault(m => Math.Abs(fromThreshold - m.At) < Math.Max(150.0, height * 0.6)).Name;
            best = new RunwayApproach(runway.Name, along, lateral, glide, height, localizer, glide - 3.0, marker,
                Math.Sqrt(fromThreshold * fromThreshold + height * height));
        }
        return best;
    }

    /// <summary>Lanceur tenu par les attaches du pas de tir (jusqu'à leur libération) et sa position tenue (repère du corps).</summary>
    private Vessel? _holdVessel;
    private DVec3? _holdAt;

    /// <summary>Durée pendant laquelle les attaches retiennent le lanceur après l'allumage (s) : la poussée monte.</summary>
    public const double HoldDownSeconds = 2.0;

    /// <summary>Masse au-delà de laquelle un lanceur est retenu par des attaches (kg).</summary>
    public const double HoldDownMass = 500_000.0;

    /// <summary>
    /// Attaches du pas de tir : de l'allumage à <see cref="HoldDownSeconds"/> plus tard, le lanceur reste cloué au sol le
    /// temps que ses moteurs montent en poussée, puis elles le libèrent.
    /// </summary>
    private void HoldDown()
    {
        if (_holdVessel is not { } held || held != Vessel || MissionStart < 0.0)
            return;
        var frame = BodyFrame.At(held.RefBody, System.Ut);
        _holdAt ??= frame.ToBody(held.Position);
        if (System.Ut - MissionStart >= HoldDownSeconds)
        {
            (_holdVessel, _holdAt) = (null, null);
            Log("Attaches libérées : décollage");
            return;
        }
        held.Position = frame.ToInertial(_holdAt.Value);
        held.Velocity = Vessel.SurfaceVelocity(held.RefBody, held.Position);
        held.AngularVelocity = DVec3.Zero;
    }

    /// <summary>Complexe de lancement d'un site (créé avec le sol de son corps).</summary>
    public LaunchComplex? ComplexFor(LaunchSite site)
    {
        if (System.GetBody(site.BodyId) is { } body)
            GroundFor(body);
        return _complexes.FirstOrDefault(c => c.Site.Id == site.Id);
    }

    /// <summary>Nuit au point de verticale <paramref name="up"/> (0 plein jour … 1 nuit noire).</summary>
    private double NightAt(DVec3 up, DVec3 position)
    {
        if (System.GetBody("sun") is not { } sun)
            return 0.0;
        var toSun = (System.AbsolutePosition(sun, System.Ut) - position).Normalized();
        return Math.Clamp((0.08 - up.Dot(toSun)) / 0.2, 0.0, 1.0);
    }

    private static bool HasSurface(CelestialBody body) =>
        !body.IsStar && body.Radius > 0.0 && body.Id is not ("jupiter" or "saturn" or "uranus" or "neptune");

    /// <summary>UT du premier allumage (chrono de mission, MET), −1 avant.</summary>
    public double MissionStart { get; private set; } = -1.0;

    private CockpitInterior? _cockpit;

    /// <summary>Postes déjà construits, par pièce : on retrouve ses leviers où on les a laissés (CM quitté pour le LM, puis repris).</summary>
    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<Part, CockpitInterior> _decks = [];

    /// <summary>
    /// Intérieur du poste de pilotage du vaisseau actif (le plus haut des postes
    /// habitables), reconstruit si la pièce change ; null sans cockpit.
    /// </summary>
    /// <summary>Jette le poste en cache : la prochaine lecture reconstruit la planche (éditeur).</summary>
    public void RebuildCockpit(string? deckPath = null)
    {
        if (_cockpit is not null)
            _decks.Remove(_cockpit.Part);
        _cockpit = null;
        // Éditeur : la planche affichée peut être un autre fichier que celle déclarée.
        if (deckPath is { Length: > 0 })
            CockpitDeckOverride = deckPath;
    }

    /// <summary>Fichier de planche imposé à l'aperçu (éditeur), null : celle de la pièce.</summary>
    public string? CockpitDeckOverride { get; set; }

    /// <summary>Poste déjà construit, sans le construire (sauvegarde, diagnostics).</summary>
    public CockpitInterior? CockpitIfBuilt => _cockpit;

    /// <summary>Poste biplace (Gemini) : passe de la place de gauche à celle de droite (et
    /// retour) ; le poste est reconstruit, l'équipier prend l'autre siège.</summary>
    public bool SwapSeat()
    {
        if (Cockpit is not { } deck || deck.Part.Module<CockpitModule>() is not { Style: "biplace", Seats: > 1 } m)
            return false;
        m.RightSeat = !m.RightSeat;
        _decks.Remove(deck.Part);
        _cockpit = null;
        Log(m.RightSeat ? "Place de droite (pilote)" : "Place de gauche (commandant)");
        return true;
    }

    /// <summary>Ordinateur de bord de Gemini (OBC, MDIU, IVI), actif à bord d'un Gemini.</summary>
    public GeminiObc Obc { get; } = new();

    /// <summary>Éditeur de poste : pièce imposée pour l'aperçu (null : celle du vaisseau).</summary>
    public string? CockpitPartOverride { get; set; }

    public CockpitInterior? Cockpit
    {
        get
        {
            if (CockpitPartOverride is { Length: > 0 } forcedId
                && Catalog.Create(forcedId) is { } forced
                && forced.Module<CockpitModule>() is { } forcedModule)
            {
                if (_cockpit?.Part.Id != forced.Id)
                    _cockpit = new CockpitInterior(forced, forcedModule, null, CockpitDeckOverride);
                return _cockpit;
            }
            // Poste choisi par l'équipage ; sinon, dans un assemblage (CSM et LM amarrés), celui de la pièce de
            // départ du vaisseau (le CM qui a amarré le LM) ; sinon le plus haut.
            var decks = Vessel.Parts.Where(p => p.Module<CockpitModule>() is not null).ToList();
            var part = PreferredCockpit is { } chosen && decks.Contains(chosen) ? chosen
                : decks.Count > 1 && decks.FirstOrDefault(p => p.Parent is null) is { } root ? root
                : decks.OrderByDescending(p => p.Position.Y).FirstOrDefault();
            if (part is null)
                return _cockpit = null;
            // Planche éditée sur le disque : on la reconstruit sans relancer.
            if (_cockpit is { DeckFile: { } deckFile } && global::System.IO.File.Exists(deckFile)
                && global::System.IO.File.GetLastWriteTimeUtc(deckFile) != _cockpit.DeckStamp)
            {
                _decks.Remove(_cockpit.Part);
                _cockpit = null;
            }
            if (_cockpit?.Part != part)
            {
                if (!_decks.TryGetValue(part, out var kept))
                    _decks.Add(part, kept = new CockpitInterior(part, part.Module<CockpitModule>()!, null, CockpitDeckOverride));
                _cockpit = kept;
            }
            return _cockpit;
        }
    }

    /// <summary>Nœuds de manœuvre (page MAN).</summary>
    public ManeuverPlanner Maneuvers { get; } = new();

    /// <summary>Centre de mission : suivi, télémétrie, plans et liaisons montantes.</summary>
    public MissionControl Control { get; } = new();

    /// <summary>Procédure en cours (planchette, ou envoyée par le sol).</summary>
    public ChecklistRunner Checklist { get; } = new();

    /// <summary>Cible (page AMR) : un débris ou un autre vaisseau, ou rien.</summary>
    public Vessel? Target { get; private set; }

    /// <summary>Transferts de ressources en cours (page TRF).</summary>
    public List<Transfer> Transfers { get; } = [];

    /// <summary>Passe à la cible suivante (vaisseaux puis débris, du plus proche au plus loin), puis à aucune.</summary>
    public void CycleTarget()
    {
        var candidates = Others.Concat(Remote).OrderBy(d => (AbsoluteOf(d) - VesselPosition()).Length())
            .Concat(Debris.OrderBy(d => (AbsoluteOf(d) - VesselPosition()).Length()))
            .ToList();
        var i = Target is null ? -1 : candidates.IndexOf(Target);
        Target = i + 1 < candidates.Count ? candidates[i + 1] : null;
    }

    /// <summary>Position absolue d'un vaisseau quelconque.</summary>
    public DVec3 AbsoluteOf(Vessel v) => System.AbsolutePosition(v.RefBody, System.Ut) + v.Position;

    /// <summary>Vitesse absolue d'un vaisseau quelconque.</summary>
    public DVec3 AbsoluteVelocityOf(Vessel v) => System.AbsoluteVelocity(v.RefBody, System.Ut) + v.Velocity;

    /// <summary>La cible courante existe encore (pas absorbée, pas évincée).</summary>
    public Vessel? LiveTarget => Target is { } t && (Others.Contains(t) || Debris.Contains(t) || Remote.Contains(t)) ? t : null;

    /// <summary>Multijoueur : vaisseaux des autres joueurs (affichés, ciblables, jamais pilotés ici).</summary>
    public List<Vessel> Remote { get; } = [];

    /// <summary>Session multijoueur en cours (null en solo).</summary>
    public Apoapsis.Game.Net.Multiplayer? Session { get; set; }

    /// <summary>
    /// Fait apparaître une station (plan <paramref name="craftId"/>) sur notre
    /// orbite, <paramref name="distance"/> m devant, son port supérieur tourné vers
    /// nous ; elle devient la cible.
    /// </summary>
    public Vessel? SpawnStation(string craftId = "station_heliade", double distance = 150.0)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == craftId);
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } station)
            return null;

        var orbit = Vessel.OsculatingOrbit;
        var ahead = distance / Math.Max(Vessel.Velocity.Length(), 1.0);
        station.Name = entry.Craft.Name;
        station.RefBody = Vessel.RefBody;
        station.Ground = Vessel.Ground;
        station.Ut = System.Ut;
        station.Position = orbit.PositionAt(System.Ut + ahead);
        station.Velocity = orbit.VelocityAt(System.Ut + ahead);
        station.CurrentStage = -1;
        station.Attitude = DQuat.FromTo(DVec3.UnitY, -station.Velocity.Normalized());
        Others.Add(station);
        Target = station;
        Log($"{station.Name} à {distance:0} m devant");
        return station;
    }

    /// <summary>Vaisseaux pilotables : l'actif, les autres vaisseaux, les débris qui ont un poste de commande.</summary>
    public List<Vessel> Controllable =>
        [Vessel, .. Others.Concat(Debris).Where(d => d.Parts.Any(p => p.Module<CommandModule>() is not null))];

    /// <summary>
    /// Prend les commandes du vaisseau suivant (<paramref name="step"/> = ±1) : l'actuel
    /// passe sur rails parmi les autres vaisseaux et devient la cible.
    /// </summary>
    public void SwitchVessel(int step)
    {
        var list = Controllable;
        if (list.Count < 2)
            return;
        SwitchTo(list[((list.IndexOf(Vessel) + step) % list.Count + list.Count) % list.Count]);
    }

    /// <summary>Prend les commandes de <paramref name="next"/> (un vaisseau pilotable) : l'actuel passe sur rails et devient la cible.</summary>
    public void SwitchTo(Vessel next)
    {
        if (next == Vessel || !Controllable.Contains(next))
            return;

        var previous = Vessel;
        previous.Throttle = 0.0;
        previous.UserControl = DVec3.Zero;
        Others.Remove(next);
        Debris.Remove(next);
        next.IsDebris = false;
        if (previous.Owner is not null)
            Remote.Add(previous); // on descend du vaisseau d'un autre joueur
        else
            Others.Add(previous);

        Vessel = next;
        Vessel.Ground = GroundFor(Vessel.RefBody);
        Target = previous;
        Maneuvers.Nodes.Clear();
        Transfers.Clear();
        WarpTarget = null;
        System.WarpIndex = 0;
        if (Apollo is not null)
            Apollo.Engaged = false;
        SelectRope();
        Log($"Aux commandes : {Vessel.Name}");
    }

    /// <summary>Désamarre tous les ports amarrés du vaisseau actif.</summary>
    public void UndockActive()
    {
        if (IsPassenger)
            return;
        foreach (var port in Vessel.Ports.Where(p => p.DockedTo is not null).ToList())
            if (Vessel.Undock(port) is { } separated)
            {
                // Multijoueur : la moitié construite par un autre joueur lui revient.
                var origin = separated.Parts.Select(p => p.OriginOwner).Distinct().ToList();
                var kept = Vessel.Parts.Select(p => p.OriginOwner).Distinct().ToList();
                if (Session is not null && origin is [null] && kept is [{ } other])
                {
                    // La moitié qui part est la nôtre : on la garde, l'autre (celle qui
                    // garde le plan combiné) revient à son constructeur.
                    var given = Vessel;
                    Vessel = separated;
                    separated.Ground = GroundFor(separated.RefBody);
                    Maneuvers.Nodes.Clear();
                    Session.HandOver(this, given, other);
                    given.Owner = other;
                    Remote.Add(given);
                    Target = given;
                    continue;
                }
                if (Session is not null && origin is [{ } owner])
                {
                    Session.HandOver(this, separated, owner);
                    separated.Owner = owner;
                    Remote.Add(separated);
                }
                else
                    Others.Add(separated);
                Target = separated;
                // L'équipage est installé dans la moitié qui part (le LM qui quitte le CSM) : on la pilote.
                if (PreferredCockpit is { } seat && separated.Parts.Contains(seat) && Controllable.Contains(separated))
                {
                    // Les échantillons suivent l'équipage.
                    separated.Samples.AddRange(Vessel.Samples);
                    Vessel.Samples.Clear();
                    SwitchTo(separated);
                    PreferredCockpit = seat;
                    _cockpit = null;
                    SelectRope();
                }
            }
    }

    /// <summary>Multijoueur : on voyage à bord du vaisseau d'un autre joueur (amarré au nôtre), sans le piloter.</summary>
    public bool IsPassenger => Vessel.Owner is not null;

    /// <summary>Notre vaisseau actif a été amarré par un autre joueur : on monte à bord du vaisseau combiné.</summary>
    public void BecomePassenger(Vessel merged)
    {
        Remote.Remove(merged);
        Vessel = merged;
        Vessel.Ground = GroundFor(merged.RefBody);
        Maneuvers.Nodes.Clear();
        Log($"Amarré par {merged.Owner} : passager à bord de {merged.Name}");
    }

    /// <summary>Un autre joueur nous rend un vaisseau (désamarrage) : il redevient le nôtre.</summary>
    public void TakeBack(Vessel vessel, string? me = null)
    {
        vessel.Owner = null;
        vessel.Ground = GroundFor(vessel.RefBody);
        // Nos pièces redeviennent les nôtres ; celles d'un autre joueur (commandes
        // passées sur un vaisseau combiné) lui reviendront au désamarrage.
        foreach (var p in vessel.Parts)
            if (me is null || p.OriginOwner == me)
                p.OriginOwner = null;
        if (IsPassenger)
        {
            if (Vessel.Id != vessel.Id)
                Remote.Add(Vessel);
            var same = Vessel.Id == vessel.Id;
            Vessel = vessel;
            Log(same ? $"Tu as les commandes de {vessel.Name}" : $"Désamarré : {vessel.Name} est de nouveau à toi");
        }
        else
            Others.Add(vessel);
    }

    public void StartTransfer(ResourceKind kind, int source, int destination)
    {
        if (source == destination)
            return;
        Transfers.Add(new Transfer { Kind = kind, Source = source, Destination = destination });
    }

    /// <summary>Accélération du temps automatique jusqu'à cet UT (null : manuelle).</summary>
    public double? WarpTarget { get; private set; }

    /// <summary>Accélère le temps jusqu'à <paramref name="ut"/> puis revient à ×1 (Δ ignoré si déjà passé).</summary>
    public void WarpTo(double ut, string what)
    {
        if (ut <= System.Ut + 1.0)
            return;
        WarpTarget = ut;
        Log($"Accélération du temps : {what}");
    }

    public void CancelWarp()
    {
        WarpTarget = null;
        System.WarpIndex = 0;
    }

    /// <summary>
    /// Palier de warp vers la cible : le plus grand qui laisse au moins trois frames
    /// avant elle, pour ralentir progressivement et s'arrêter pile.
    /// </summary>
    private void SteerWarp(double dt)
    {
        if (WarpTarget is not { } target)
            return;
        var remaining = target - System.Ut;
        if (remaining <= 0.0)
        {
            WarpTarget = null;
            System.WarpIndex = 0;
            return;
        }
        var index = 0;
        for (var i = SolarSystem.WarpRails.Length - 1; i > 0; i--)
        {
            if (SolarSystem.WarpRails[i] * Math.Max(dt, 1e-3) * 3.0 <= remaining)
            {
                index = i;
                break;
            }
        }
        System.WarpIndex = index;
    }

    /// <summary>Messages de vol récents (temps réel de l'événement, texte), les plus récents à la fin.</summary>
    public List<(DateTime At, string Text)> FlightLog { get; } = [];

    public void Log(string text)
    {
        FlightLog.Add((DateTime.Now, text));
        if (FlightLog.Count > 8)
            FlightLog.RemoveAt(0);
        Console.WriteLine($"[apoapsis] {text}");
    }

    /// <summary>Hauteur du vaisseau au-dessus du relief à la verticale (m), +∞ sans sol.</summary>
    public double RadarAltitude
    {
        get
        {
            if (GroundFor(Vessel.RefBody) is not { } ground)
                return double.PositiveInfinity;
            if (double.IsFinite(Vessel.GroundClearance))
                return Math.Max(Vessel.GroundClearance, 0.0);
            return ground.HeightAbove(Vessel.Position, System.Ut);
        }
    }

    /// <summary>Remonte la caméra si elle passe sous le sol (poursuite près du terrain).</summary>
    public DVec3 KeepAboveGround(DVec3 camPos)
    {
        var body = Vessel.RefBody;
        if (GroundFor(body) is not { } ground)
            return camPos;

        var bodyAbs = System.AbsolutePosition(body, System.Ut);
        var rel = camPos - bodyAbs;
        if (rel.Length() > body.Radius + ground.MaxHeight + 10.0)
            return camPos;

        var height = ground.HeightAbove(rel, System.Ut);
        const double margin = 2.0;
        return height >= margin ? camPos : bodyAbs + rel.Normalized() * (rel.Length() + margin - height);
    }

    public Game()
    {
        VesselMesh.DoorsOpen = DoorsOpenAt;
        // Éphémérides réelles quand les noyaux NAIF sont installés (tools/setup_spice.sh).
        try
        {
            if (Apoapsis.Spice.SpiceEphemeris.TryCreate() is { } ephemeris)
            {
                System.Ephemeris = ephemeris;
                Console.WriteLine("[apoapsis] éphémérides SPICE (DE440) actives");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[apoapsis] SPICE indisponible : {ex.Message}");
        }

        try
        {
            Apollo = AgcPilot.TryCreate();
            if (Apollo is not null)
                Apollo.KeyPressed += k => Checklist.OnKey(k);
            // Procédure lancée par un autre joueur au sol : il suit la progression.
            Checklist.Progress += r =>
            {
                if (r.Active is { } a && Session is { } s && r.From.StartsWith("CAPCOM (", StringComparison.Ordinal) && r.From.EndsWith(')'))
                    s.SendChecklistProgress(r.From[8..^1], Vessel.Id, a.Title, r.Index, a.Steps.Count);
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[apoapsis] AGC indisponible : {ex.Message}");
        }
        ReadStartOverride();
        // APOAPSIS_UT=secondes : date de départ (temps universel depuis J2000), pour les captures.
        if (double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_UT"), global::System.Globalization.NumberStyles.Float,
                global::System.Globalization.CultureInfo.InvariantCulture, out var startUt))
            System.Ut = startUt;
        if (Environment.GetEnvironmentVariable("APOAPSIS_SITE") is { Length: > 0 } siteId)
            Site = LaunchSite.Find(siteId);

        // APOAPSIS_VAISSEAU=mistral_amarrage : autre plan au départ ;
        // APOAPSIS_STATION=150 : station Héliade à 150 m devant (rendez-vous).
        var craft = Environment.GetEnvironmentVariable("APOAPSIS_VAISSEAU");
        // APOAPSIS_TRAIN=1 : train sorti dès le départ (posé sur ses roues au pas de tir).
        if (Environment.GetEnvironmentVariable("APOAPSIS_TRAIN") == "1"
            && Craft.Catalog().FirstOrDefault(c => c.Id == craft).Craft is { } geared)
        {
            geared.GearDown = true;
            if (!Launch(geared))
                Launch("aurore");
        }
        else if (string.IsNullOrWhiteSpace(craft) || !Launch(craft))
            Launch("aurore");
        WorldStarted = false; // vaisseau de démonstration du démarrage : le premier vrai lancement le remplace
        // APOAPSIS_PROCEDURE=sps_burn : procédure lancée au départ (captures).
        // APOAPSIS_PROCEDURE=poussee : nœud de 20 m/s prograde dans 10 min et poussée guidée.
        if (Environment.GetEnvironmentVariable("APOAPSIS_PROCEDURE") == "poussee")
        {
            Maneuvers.Nodes.Clear();
            Maneuvers.AddAt(System.Ut + 600.0).Dv = new DVec3(20.0, 0.0, 0.0);
            if (DskyGuide.BurnProcedure(this) is { } burn)
                Checklist.Start(burn);
        }
        else if (Environment.GetEnvironmentVariable("APOAPSIS_PROCEDURE") is { Length: > 0 } procedure)
            Checklist.Start(procedure);
        // APOAPSIS_RMS=1 : orbiteur seul, soute ouverte, bras levé (captures du Canadarm).
        if (Environment.GetEnvironmentVariable("APOAPSIS_RMS") == "1" && Rms is { } rms)
        {
            while (Vessel.Parts.Any(p => p.Id is "navette_reservoir" or "navette_srb") && Vessel.CurrentStage > 0)
                Stage();
            (Vessel.BayDoorsOpen, Vessel.BayDoors) = (true, 1.0);
            double[] raised = [0.5, 0.9, -1.3, 0.3, 0.0, 0.0];
            for (var i = 0; i < 6; i++)
                rms.Angles[i] = rms.Commands[i] = raised[i];
            // … avec Hubble dans la soute (APOAPSIS_RMS_HUBBLE=1) ; vue du poste arrière (APOAPSIS_POSTE_ARRIERE=1).
            if (Environment.GetEnvironmentVariable("APOAPSIS_RMS_HUBBLE") == "1")
                RunProcedurePlan("soute:hubble");
            if (Environment.GetEnvironmentVariable("APOAPSIS_POSTE_ARRIERE") == "1" && Cockpit is { } deck)
                deck.AftStation = true;
        }
        if (double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_STATION"),
                global::System.Globalization.CultureInfo.InvariantCulture, out var stationDistance))
            SpawnStation(Vessel.Parts.Any(p => p.Id == "gemini_capsule") ? "agena_cible" : "station_heliade", stationDistance);

        _layerBodies = [.. System.Bodies.Values];
        _layersTask = PlanetTextures.LoadLayersAsync(_layerBodies);
    }

    /// <summary>Site de départ (null : orbite basse) ; choisi dans l'atelier ou par APOAPSIS_SITE.</summary>
    public LaunchSite? Site { get; set; }

    /// <summary>Tutoriel guidé en cours (menu principal, « Tutoriels »).</summary>
    public Tutorials Tutorial { get; } = new();

    /// <summary>Trajectoire prévue (impact, traversée de l'atmosphère), refaite deux fois par seconde.</summary>
    public TrajectoryPredictor Prediction { get; } = new();

    /// <summary>Trajectoire prévue après le nœud de manœuvre (aérofreinage, impact) ; vide sans nœud.</summary>
    public TrajectoryPredictor NodePrediction { get; } = new();

    /// <summary>Rayon du pas de tir aplani sous un départ au sol (m).</summary>
    public const double PadRadius = 45.0;

    /// <summary>Corps du départ en orbite (la Terre par défaut).</summary>
    public CelestialBody? LaunchBody { get; set; }

    /// <summary>Altitude du départ (m) ; au-dessus du sol local quand un corps est imposé.</summary>
    public double LaunchHeight { get; set; } = LaunchAltitude;

    /// <summary>Décalage (rad) du point de départ le long de l'orbite, depuis le côté jour.</summary>
    public double LaunchPhase { get; set; }

    /// <summary>
    /// <c>APOAPSIS_DEPART=lune:3000[:90]</c> (corps par identifiant ou nom, altitude
    /// en mètres au-dessus du relief — 0 : posé au sol —, décalage optionnel en
    /// degrés le long de l'orbite) : démarre ailleurs qu'en orbite terrestre, pour
    /// regarder le terrain de près.
    /// </summary>
    private void ReadStartOverride()
    {
        var value = Environment.GetEnvironmentVariable("APOAPSIS_DEPART");
        if (string.IsNullOrWhiteSpace(value))
            return;

        var parts = value.Split(':', 3);
        var body = System.Bodies.Values.FirstOrDefault(b =>
            string.Equals(b.Id, parts[0], StringComparison.OrdinalIgnoreCase)
            || string.Equals(b.Name, parts[0], StringComparison.OrdinalIgnoreCase));
        if (body is null || body.IsStar)
        {
            Console.WriteLine($"[apoapsis] APOAPSIS_DEPART : corps inconnu « {parts[0]} »");
            return;
        }

        LaunchBody = body;
        if (parts.Length > 1 && double.TryParse(parts[1], global::System.Globalization.CultureInfo.InvariantCulture, out var height))
            LaunchHeight = height;
        if (parts.Length > 2 && double.TryParse(parts[2], global::System.Globalization.CultureInfo.InvariantCulture, out var degrees))
            LaunchPhase = degrees * Math.PI / 180.0;
        Console.WriteLine($"[apoapsis] départ : {body.Name}, {LaunchHeight:0} m au-dessus du sol");
    }

    /// <summary>Sélectionne et lance un plan du catalogue (fourni ou joueur).</summary>
    /// <summary>Ombres projetées par le Soleil (réglage graphique) : les couper rend des images.</summary>
    public bool Shadows { get; set; } = true;

    /// <summary>Plus haute altitude (m) et plus grande vitesse (m/s) atteintes depuis le lancement.</summary>
    public double MaxAltitude { get; private set; }
    public double MaxSpeed { get; private set; }

    public bool Launch(string craftId)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == craftId);
        if (entry.Craft is null)
            return false;
        return Launch(entry.Craft);
    }

    /// <summary>Place un plan en orbite basse circulaire, nez prograde, SAS actif.</summary>
    public bool Launch(Craft craft) => Launch(craft, false);

    /// <summary>Lancement ; <paramref name="alternatePad"/> : depuis l'aire de secours du site (pas de tir occupé).</summary>
    public bool Launch(Craft craft, bool alternatePad)
    {
        // Carrière : pièces débloquées et crédits suffisants, puis on paie.
        if (CareerRefusal(craft) is { Length: > 0 } refusal)
        {
            Log(refusal);
            return false;
        }
        if (Others.Any(o => !o.IsDebris))
            SaveBeforeRisk("le lancement"); // monde en cours (colonies, autres vols) gardé tel quel
        if (Career)
            Missions.Funds -= CostOf(craft);
        Replay = null; // un lancement arrête la lecture d'un vol

        var earth = (Site is { } chosen ? System.GetBody(chosen.BodyId) : null) ?? LaunchBody ?? System.GetBody("earth")!;
        var vessel = Vessel.FromCraft(craft, Catalog)
            ?? throw new InvalidOperationException("plan de vaisseau vide");
        vessel.RefBody = earth;
        vessel.Ut = System.Ut;
        vessel.Ground = GroundFor(earth);

        // Le bac à sable démarre côté jour : on choisit l'anomalie vraie qui place
        // le vaisseau à 35° à l'ouest du point subsolaire (lumière rasante).
        var anomaly = DaySideAnomaly(earth, LaunchInclination) + LaunchPhase;
        var radius = earth.Radius + LaunchHeight;
        if (LaunchBody is not null)
        {
            // Départ imposé : l'altitude se compte depuis le relief sous le vaisseau.
            var start = Orbit.FromElements(earth.Mu, radius, 0.0, LaunchInclination, 0.0, 0.0, anomaly, System.Ut);
            var below = BodyFrame.At(earth, System.Ut).ToBody(start.PositionAt(System.Ut)).Normalized();
            radius += GroundFor(earth)?.Field.Height(below) ?? 0.0;
        }
        var orbit = Orbit.FromElements(
            earth.Mu, radius, 0.0, LaunchInclination, 0.0, 0.0, anomaly, System.Ut);
        vessel.Position = orbit.PositionAt(System.Ut);
        vessel.Velocity = orbit.VelocityAt(System.Ut);
        vessel.Attitude = ProgradeAttitude(vessel.Position, vessel.Velocity);

        // Site de lancement, ou altitude nulle : départ posé debout sur un pas de tir aplani.
        if (Site is { } site)
        {
            var frame = BodyFrame.At(earth, System.Ut);
            var complex = ComplexFor(site);
            if (craft.Editor == "hangar" && complex?.RunwayStart(vessel, frame) is { } runway)
            {
                // Avion : en bout de piste, nez dans l'axe, sur ses roues.
                (vessel.Position, vessel.Attitude) = runway;
            }
            else
            {
                var (padDir, padLevel) = alternatePad ? AlternatePad(site) : (site.BodyDirection(), double.NaN);
                var up = frame.ToInertial(padDir);
                var level = !double.IsNaN(padLevel) ? padLevel
                            : complex?.PadLevel ?? (GroundFor(earth) is { } ground ? ground.Field.FlattenPad(site.BodyDirection(), PadRadius) : 0.0);
                if (craft.Editor == "hangar")
                {
                    // Rover sur un site sans piste (Lune, Mars) : à plat sur ses roues au milieu de l'aire.
                    var forward = up.AnyPerpendicular().Normalized();
                    vessel.Attitude = DQuat.FromBasis(forward.Cross(up), forward, up);
                    vessel.Position = up * (earth.Radius + level + TerrainField.DeckThickness + 1.5);
                    vessel.GearDown = true;
                }
                else
                {
                    vessel.Attitude = DQuat.FromTo(DVec3.UnitY, up);
                    vessel.Position = up * (earth.Radius + level + TerrainField.DeckThickness + vessel.CenterOfMassLocal.Y);
                    // Gros lanceurs (Saturn V, navette) : retenus par les attaches du pas de tir jusqu'à pleine poussée.
                    if (vessel.Mass > HoldDownMass)
                        (_holdVessel, _holdAt) = (vessel, null);
                }
            }
            vessel.Velocity = Vessel.SurfaceVelocity(earth, vessel.Position);
        }
        else if (LaunchBody is not null && LaunchHeight <= 0.0)
        {
            var up = vessel.Position.Normalized();
            var level = 0.0;
            if (GroundFor(earth) is { } ground)
            {
                var below = BodyFrame.At(earth, System.Ut).ToBody(up);
                level = ground.Field.FlattenPad(below, PadRadius);
            }
            if (craft.Editor == "hangar")
            {
                // Rover ou avion : à plat sur ses roues (Z vers le haut), lâché de 1,5 m.
                var forward = up.AnyPerpendicular().Normalized();
                vessel.Attitude = DQuat.FromBasis(forward.Cross(up), forward, up);
                vessel.Position = up * (earth.Radius + level + 1.5);
                vessel.GearDown = true;
            }
            else
            {
                vessel.Attitude = DQuat.FromTo(DVec3.UnitY, up);
                vessel.Position = up * (earth.Radius + level + 0.3 + vessel.CenterOfMassLocal.Y);
            }
            vessel.Velocity = Vessel.SurfaceVelocity(earth, vessel.Position);
        }

        // Le premier étage est déjà allumé, poussée coupée : une pression sur
        // espace allume l'étage supérieur et largue le premier (démo d'étagement).
        // Sauf s'il porte des propulseurs à poudre (navette) : impossibles à couper,
        // ils attendent la première pression sur espace.
        vessel.CurrentStage = vessel.MaxStage + 1;
        var firstHasSolids = vessel.Parts.Any(p => p.Stage == vessel.MaxStage && p.Module<EngineModule>() is { Solid: true });
        if (vessel.MaxStage >= 0 && !firstHasSolids)
            vessel.ActivateNextStage();

        // Le monde continue : le vaisseau qu'on pilotait (en orbite, posé ailleurs), les colonies, les
        // gares et les trains restent ; seul ce qui encombre le départ (l'ancienne fusée encore sur le
        // pas de tir) est retiré.
        bool InTheWay(Vessel o) => o.RefBody == vessel.RefBody
            && (o.Position - vessel.Position).Length() < o.BoundingRadius + vessel.BoundingRadius + 2.0;
        var previous = Vessel;
        if (!WorldStarted)
        {
            // Premier lancement : ce qui précède n'est que la démonstration du démarrage.
            Others.Clear();
            Debris.Clear();
        }
        foreach (var gone in Others.Where(InTheWay).ToList())
        {
            Others.Remove(gone);
            Log($"{gone.Name} retiré du pas de tir");
        }
        Debris.RemoveAll(InTheWay);
        var keep = WorldStarted && previous != _recovered && previous is not null && previous != vessel && !previous.IsDebris && !Others.Contains(previous);
        if (keep && InTheWay(previous!))
            Log($"{previous!.Name} retiré du pas de tir");
        else if (keep)
            Others.Add(previous!);
        foreach (var gone in Trains.Keys.Where(id => VesselById(id) is null && id != vessel.Id).ToList())
            Trains.Remove(gone);
        Vessel = vessel;
        Craft = craft;
        Maneuvers.Nodes.Clear();
        Transfers.Clear();
        Target = null;
        MissionStart = -1.0;
        PreferredCockpit = null;
        ResetCallouts();
        Say("go");
        if (Apollo is not null)
            Apollo.Engaged = false;
        SelectRope();
        System.WarpIndex = 0;
        Paused = false;
        WorldStarted = true;
        LaunchState = SaveState();
        Recorder.Start(this);
        return true;
    }

    /// <summary>
    /// Anomalie vraie d'une orbite circulaire inclinée qui place le vaisseau
    /// côté jour, à 35° du point subsolaire. Balayage grossier : l'orbite est
    /// circulaire et le plan fixé par l'inclinaison donnée.
    /// </summary>
    private double DaySideAnomaly(CelestialBody earth, double inclination)
    {
        var sun = System.GetBody("sun");
        if (sun is null)
            return 0.0;

        var toSun = (System.AbsolutePosition(sun, System.Ut) - System.AbsolutePosition(earth, System.Ut)).Normalized();
        var best = double.MinValue;
        var bestAngle = 0.0;
        for (var k = 0; k < 96; k++)
        {
            var angle = k * Math.PI / 48.0;
            var probe = Orbit.FromElements(
                earth.Mu, earth.Radius + LaunchAltitude, 0.0, inclination, 0.0, 0.0, angle, System.Ut);
            var d = probe.PositionAt(System.Ut).Normalized().Dot(toSun);
            if (d > best)
            {
                best = d;
                bestAngle = angle;
            }
        }

        return bestAngle - 35.0 * Math.PI / 180.0;
    }

    /// <summary>Attitude « nez prograde, haut radial ».</summary>
    public static DQuat ProgradeAttitude(DVec3 position, DVec3 velocity)
    {
        var y = velocity.LengthSquared() > 1e-9 ? velocity.Normalized() : DVec3.UnitY;
        var up = position.LengthSquared() > 1e-9 ? position.Normalized() : DVec3.UnitZ;
        var z = (up - y * up.Dot(y)).Normalized();
        if (!z.IsFinite() || z.LengthSquared() < 0.5)
            z = y.AnyPerpendicular();
        var x = y.Cross(z).Normalized();
        return DQuat.FromBasis(x, y, z);
    }

    /// <summary>Position absolue (repère racine) du centre de masse du vaisseau actif.</summary>
    public DVec3 VesselPosition() =>
        System.AbsolutePosition(Vessel.RefBody, System.Ut) + Vessel.Position;

    /// <summary>Vitesse absolue du vaisseau actif.</summary>
    public DVec3 VesselVelocity() =>
        System.AbsoluteVelocity(Vessel.RefBody, System.Ut) + Vessel.Velocity;

    /// <summary>Active l'étage suivant (barre d'espace).</summary>
    public void Stage()
    {
        if (Vessel.Crashed)
            return;
        var separated = false;
        foreach (var debris in Vessel.ActivateNextStage())
        {
            Debris.Add(debris);
            separated = true;
        }
        if (separated && MissionStart >= 0.0)
            Say("separation");
        if (Debris.Count > 12)
            Debris.RemoveAt(0);
    }

    /// <summary>Avance le temps : physique à ×1, rails au-delà ; gère les SOI.</summary>
    public void Update(double dt)
    {
        // Assis au centre de mission seulement en visiteur : passer à un vaisseau (lancement,
        // changement de vaisseau) quitte le pupitre.
        if (CentreSeat is not null && !(IsEva && Vessel.Avatar == Civilian))
            CentreSeat = null;
        if (Replay is not null)
        {
            StepReplay(dt);
            return;
        }
        if (Paused || dt <= 0.0)
        {
            // Éditeurs (pause) : un tutoriel peut y avoir des étapes (première capsule).
            if (dt > 0.0)
                Tutorial.Update(this, dt);
            return;
        }

        // Animation des scaphandres : marche, souffle et flottement.
        foreach (var v in Others.Append(Vessel))
        {
            SuitAnimation.SetCarry(v, v == Vessel && HeldCrate is not null);
            SuitAnimation.Step(v, dt);
        }

        // Journal de bord : plus haut et plus vite atteints depuis le lancement.
        var altitude = Vessel.Position.Length() - Vessel.RefBody.Radius;
        if (altitude > MaxAltitude)
            MaxAltitude = altitude;
        var speed = Vessel.Velocity.Length();
        if (speed > MaxSpeed)
            MaxSpeed = speed;

        // Sauvegarde automatique : toutes les cinq minutes de temps réel, en vol.
        // (Horloge murale, pas le temps simulé : ni les tests ni un warp ne l'avancent.)
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastAutoSave < 0)
            _lastAutoSave = now;
        else if ((now - _lastAutoSave) / (double)global::System.Diagnostics.Stopwatch.Frequency >= AutoSaveInterval
            && CanAutoSave
            && Environment.GetEnvironmentVariable("APOAPSIS_AUTOSAVE") != "0")
        {
            _lastAutoSave = now;
            AutoSave();
        }

        // Pas de rails dans l'atmosphère (comme KSP) : l'air doit pouvoir freiner.
        if (System.WarpIndex > 0 && !FreeWarp && !Vessel.Landed && !Vessel.Crashed && Vessel.ContactCount == 0 && Vessel.GroundedWheels == 0
            && Vessel.RefBody.Atmosphere is { } air && Vessel.Position.Length() - Vessel.RefBody.Radius < air.Height)
        {
            System.WarpIndex = 0;
            WarpTarget = null;
            Log("Accélération du temps impossible dans l'atmosphère");
        }

        SteerWarp(dt);
        var rate = System.WarpRate();
        var delta = dt * rate;
        if (rate > 1.0 && WarpTarget is { } stop && System.Ut + delta > stop)
            delta = Math.Max(stop - System.Ut, 0.0); // pas de dépassement de la cible
        System.Ut += delta;

        // Manœuvre automatique et transferts (temps réel, à ×1 seulement pour la poussée).
        Maneuvers.Update(Vessel, rate <= 1.0 ? dt : 0.0);
        Control.Update(this);
        UpdateProcedurePlan(rate <= 1.0 ? dt : 0.0);
        Checklist.Update(Cockpit, Apollo?.Computer.Dsky, ProcedureCondition);
        if (Cockpit is { } deck)
        {
            var s = Checklist.Step;
            deck.HighlightSwitch = s?.Switch ?? s?.Cover ?? s?.Button;
            deck.HighlightCover = s?.Cover is not null;
            deck.HighlightKey = Checklist.NextKey;
        }
        for (var i = Transfers.Count - 1; i >= 0; i--)
            if (!ResourceTransfer.Step(Vessel, Transfers[i], delta))
                Transfers.RemoveAt(i);

        // Pilote automatique (à ×1) puis l'AGC : ils commandent avant l'intégration.
        Autopilot.Update(this, rate <= 1.0 ? dt : 0.0);
        Missions.Update(this, dt);
        Tutorial.Update(this, dt);
        // L'AGC tourne à vitesse réelle et commande le vaisseau avant l'intégration.
        // En accéléré, l'AGC ne tourne pas mais compte le temps sauté (horloge rattrapée au retour).
        Apollo?.Update(Vessel, rate <= 1.0 ? dt : dt * rate, rate);
        UpdateCmc();
        // Ordinateur de bord de Gemini : IVI, MDIU (accéléromètres intégrés sur le temps simulé).
        if (GeminiObc.Aboard(Vessel))
            Obc.Update(this, rate <= 1.0 ? dt : dt * rate);
        // CSM aux ordres de l'ordinateur (P40) : l'allumage passe par ΔV THRUST A/B armés.
        if (Apollo is { CommandModule: true, Engaged: true } cmc && Cockpit is { } cmDeck && ApolloSwitchActions.Sps(Vessel) is { } sps)
        {
            if (cmc.SpsOn && ApolloSwitchActions.SpsArmed(cmDeck))
                sps.Active = true;
            else
                Vessel.Throttle = 0.0;
        }

        // Amarrage : attraction des ports proches, capture et fusion (à ×1).
        if (rate <= 1.0 && !IsPassenger
            && Docking.Update(Vessel, Others.Concat(Remote.Where(r => Session?.MayAbsorb(r) ?? true))) is { } absorbed)
        {
            Others.Remove(absorbed);
            if (absorbed.Owner is { } owner)
            {
                // Vaisseau d'un autre joueur : ses pièces gardent leur origine, il devient passager.
                Remote.Remove(absorbed);
                foreach (var p in absorbed.Parts)
                    p.OriginOwner ??= owner;
                Session?.Docked(absorbed.Id, Vessel.Id);
                Log($"Amarré à {absorbed.Name} ({owner})");
            }
            if (Target == absorbed)
                Target = null;
        }

        // Collisions : vaisseaux et débris proches (la coque des autres repousse la nôtre).
        // Pas de collision avec les copies des vaisseaux des autres joueurs : chacun
        // simulant sa moitié, le choc serait compté deux fois (l'amarrage, lui, marche).
        Vessel.Neighbors = [.. Others.Concat(Debris).Where(o => (o.Position - Vessel.Position).Length() < 2_000.0
            && !(Carried.TryGetValue(o.Id, out var carry) && carry.Crane == Vessel.Id))]; // module porté par notre grue

        if (IsPassenger)
        {
            // Passager : c'est l'autre joueur qui simule ; entre ses messages, on extrapole.
            if (Vessel.Landed)
                Vessel.PropagateLanded(rate <= 1.0 ? dt : delta);
            else
                Vessel.PropagateRails(rate <= 1.0 ? dt : delta);
        }
        else if (OnTrack(Vessel) || OnRoverJob(Vessel))
            Vessel.PropagateLanded(rate <= 1.0 ? dt : delta); // sur la voie ou en mission : déplacé par UpdateTrains / UpdateRovers
        else if (rate <= 1.0)
        {
            Walk(dt);
            UpdateStamina(dt);
            UpdateTrip(dt);
            Vessel.StepPhysics(dt);
            HoldDown();
        }
        else if (Vessel.Landed || Vessel.Crashed || Vessel.ContactCount > 0 || Vessel.GroundedWheels > 0)
            Vessel.PropagateLanded(delta); // au sol, le warp fait tourner la planète
        else
        {
            Vessel.PropagateRails(delta);
            Vessel.CheckRailsImpact();
        }

        // Débris, autres vaisseaux et vaisseaux des autres joueurs restent sur rails ;
        // tombés au sol, ils y restent.
        foreach (var d in Debris.Concat(Others).Concat(Remote))
        {
            if (d.Crashed || d.Landed)
                d.PropagateLanded(delta); // posés (colonies) : ils tournent avec le sol
            else
            {
                d.PropagateRails(rate <= 1.0 ? dt : delta);
                d.CheckRailsImpact();
            }
        }

        CollideWithBuildings();
        WarnJetsWithoutAir();
        UpdateRefuel(rate <= 1.0 ? dt : delta);
        UpdateRms(rate <= 1.0 ? dt : 0.0);
        UpdateColonies(delta);
        UpdateCarried();
        UpdateTrains(delta);
        UpdateRovers(delta);
        SampleStats();
        UpdateSuits(delta);
        Smoke.Update(this, dt, rate <= 1.0 && !Paused);
        UpdateSeparations(rate <= 1.0 ? dt : 0.0);
        UpdateWheelTracks();
        UpdateLifeSupport(delta);
        Network.Update(this, dt);

        if (MissionStart < 0.0 && Vessel.ActiveEngines.Any(e => e.CurrentThrust > 0.0))
        {
            MissionStart = System.Ut;
            Say("allumage");
        }
        // Bras d'accès de l'équipage : il se replie vers la tour à l'allumage (6 s), revient pour le lancement suivant.
        if (Site is { Center: not null } padSite && ComplexFor(padSite)?.Center is { } padCenter)
        {
            var target = MissionStart >= 0.0 || _holdVessel != Vessel ? 1.0 : 0.0;
            padCenter.CrewArmSwing += Math.Clamp(target - padCenter.CrewArmSwing, -dt / 6.0, dt / 6.0);
        }
        UpdateCallouts();

        // Pièces détruites (surchauffe) : leurs morceaux deviennent des débris.
        foreach (var text in Vessel.Events)
            Log(text);
        Vessel.Events.Clear();
        if (Vessel.Crashed && !_crashLogged)
            Log($"Écrasé à {Vessel.ImpactSpeed:0} m/s");
        _crashLogged = Vessel.Crashed;
        Debris.AddRange(Vessel.NewDebris);
        Vessel.NewDebris.Clear();
        while (Debris.Count > 24)
            Debris.RemoveAt(0);

        CheckSoi(Vessel);
        foreach (var d in Debris.Concat(Others).Concat(Remote))
            CheckSoi(d);
        Prediction.Update(Vessel, dt);
        Recorder.Record(this);
        if (Maneuvers.Current is { } node && node.Ut > System.Ut)
        {
            var after = ManeuverPlanner.OrbitAfter(Vessel.OsculatingOrbit, node);
            NodePrediction.Update(Vessel, dt, (after.PositionAt(node.Ut), after.VelocityAt(node.Ut), node.Ut));
        }
        else
            NodePrediction.Clear();
    }

    private void CheckSoi(Vessel vessel)
    {
        var body = System.SoiFor(vessel.RefBody, vessel.Position, System.Ut);
        if (body == vessel.RefBody)
            return;
        var old = vessel.RefBody.Name;
        vessel.ChangeSoi(System, body, System.Ut);
        vessel.Ground = GroundFor(body);
        Console.WriteLine($"[apoapsis] changement de SOI ({vessel.Name}) : {old} → {body.Name}");
    }

    /// <summary>
    /// Remplit la vue de scène : corps, lignes d'orbite, vaisseau et — en vue vol
    /// — le maillage des pièces en mètres relatifs à la caméra.
    /// </summary>
    /// <summary>Repère de la dernière carte d'ombre rendue (absolu), pour la réutiliser l'image suivante.</summary>
    private DVec3 _shadowAnchor, _shadowToSun = DVec3.UnitX;
    private string _shadowBodyId = "";
    private double _shadowExtent;
    private bool _shadowRendered;

    public SceneView BuildScene(DVec3 camPos, DVec3 camForward, DVec3 camUp, float tanFov, float aspect, float pixelAngle, bool cockpitView = false)
    {
        var scene = _scene;
        if (!_arraysReady)
        {
            scene.Bodies = new SceneBody[SceneView.MaxBodies];
            scene.Lines = new LineVertex[SceneView.MaxLineVertices];
            scene.CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices];
            scene.CockpitIndices = new uint[SceneView.MaxCockpitIndices];
            scene.MeshVertices = new MeshVertex[SceneView.MaxMeshVertices];
            scene.MeshIndices = new uint[SceneView.MaxMeshIndices];
            _arraysReady = true;
        }
        scene.Reset();
        if (Models.ModelLibrary.Revision != _modelRevision)
        {
            _modelRevision = Models.ModelLibrary.Revision;
            scene.ModelLayers = [.. Models.ModelLibrary.Images];
        }

        scene.CamX = camPos.X; scene.CamY = camPos.Y; scene.CamZ = camPos.Z;
        scene.Fx = camForward.X; scene.Fy = camForward.Y; scene.Fz = camForward.Z;
        scene.Ux = camUp.X; scene.Uy = camUp.Y; scene.Uz = camUp.Z;
        scene.TanFov = tanFov;
        scene.Aspect = aspect;
        scene.PixelAngle = pixelAngle;
        scene.Time = (float)(System.Ut % 86400.0);

        var ut = System.Ut;
        var km = 1.0 / 1000.0;

        DeliverTextures(scene);

        // — Corps célestes (le Soleil reste en tête : le shader lit la première étoile) —
        foreach (var body in System.Bodies.Values)
        {
            var rel = (System.AbsolutePosition(body, ut) - camPos) * km;
            var frame = BodyFrame.At(body, ut);
            scene.Bodies[scene.BodyCount++] = new SceneBody
            {
                Px = (float)rel.X, Py = (float)rel.Y, Pz = (float)rel.Z,
                Radius = (float)(body.Radius * km),
                Cr = body.Color.X, Cg = body.Color.Y, Cb = body.Color.Z,
                IsStar = body.IsStar ? 1f : 0f,
                Layer = LayerOf(body),
                SpinCos = (float)frame.Cos,
                SpinSin = (float)frame.Sin,
                AtmoTop = body.Atmosphere is { } air ? (float)(air.Height * km) : 0f,
                BetaR = body.Atmosphere?.Scattering.X ?? 0f,
                BetaG = body.Atmosphere?.Scattering.Y ?? 0f,
                BetaB = body.Atmosphere?.Scattering.Z ?? 0f,
                AtmoScale = (float)((body.Atmosphere?.ScaleHeight ?? 8000.0) * km),
                CloudLayer = ExtraLayer(body, "clouds.jpg"),
                NightLayer = ExtraLayer(body, "night.jpg"),
                CloudHeight = 8f,
                // Tempête de poussière : celle du corps (son ciel), ou, pour le Soleil, celle de
                // l'atmosphère où se trouve le vaisseau (lumière voilée au sol).
                Dust = body.IsStar
                    ? (Vessel.RefBody.Atmosphere is { } here && Vessel.AltitudeM < here.Height * 0.4 ? (float)(NoEvents ? 0.0 : DustLevel(Vessel.RefBody, ut)) : 0f)
                    : (float)(NoEvents ? 0.0 : DustLevel(body, ut)),
            };
        }

        // — Vaisseau actif (point en vue carte) —
        var vrel = (VesselPosition() - camPos) * km;
        scene.Vx = (float)vrel.X; scene.Vy = (float)vrel.Y; scene.Vz = (float)vrel.Z;
        scene.VesselRadius = View == ViewMode.Menu ? 0f : 0.002f;

        // Lumière du ciel : couleur de l'atmosphère, selon la densité de l'air et la hauteur du Soleil.
        var skyUp = Vessel.Position.Normalized();
        scene.SkyUp = new System.Numerics.Vector3((float)skyUp.X, (float)skyUp.Y, (float)skyUp.Z);
        scene.SkyAmbient = default;
        if (Vessel.RefBody.Atmosphere is { } skyAir && System.GetBody("sun") is { } sunBody)
        {
            var toSunDir = (System.AbsolutePosition(sunBody, ut) - VesselPosition()).Normalized();
            var day = Math.Clamp(skyUp.Dot(toSunDir) * 3.0 + 0.25, 0.0, 1.0);
            var thick = Math.Sqrt(Math.Clamp(Vessel.Density / skyAir.Density, 0.0, 1.0));
            scene.SkyAmbient = skyAir.Color * (float)(0.6 * day * thick);
        }

        // — Vue vol : vaisseau et débris maillés pièce par pièce, terrain voxel —
        TerrainVisible = false;
        if (View == ViewMode.Flight)
        {
            // Pas de point en vue de vol ; rayon négatif = l'ombre du vaisseau sur le sol.
            scene.VesselRadius = -(float)(Math.Max(Vessel.BoundingRadius, 1.0) / 1000.0);
            var tVessel = global::System.Diagnostics.Stopwatch.GetTimestamp();
            VesselMesh.HidePilotOf = cockpitView ? Vessel : null;
            VesselMesh.HideHullOf = cockpitView ? Cockpit?.Part : null;
            VesselMesh.TrackTarget = System.GetBody("earth") is { } home ? System.AbsolutePosition(home, ut) : null;
            if (UnderConstruction(Vessel))
                AppendWorksite(scene, Vessel, VesselPosition(), camPos);
            else
                VesselMesh.Append(Vessel, VesselPosition(), camPos, scene);

            // Ombres projetées : carte centrée sur le vaisseau, plus large posé (tour, pas de tir).
            if (Shadows && System.GetBody("sun") is { } shadowSun)
            {
                var toSun = System.AbsolutePosition(shadowSun, ut) - VesselPosition();
                var extent = Vessel.Landed || RadarAltitude < 200.0 ? 0.13 : Math.Max(Vessel.BoundingRadius * 1.4, 25.0) / 1000.0;
                // Une image sur deux, la carte de la précédente sert encore si son centre a bougé de
                // moins de 50 cm (repère du corps : le sol tourne avec lui) et que le Soleil n'a pas
                // tourné : seul son repère suit la caméra.
                var shadowBody = Vessel.RefBody;
                var shadowFrame = BodyFrame.At(shadowBody, ut);
                var shadowBodyAbs = System.AbsolutePosition(shadowBody, ut);
                var anchor = shadowFrame.ToBody(VesselPosition() - shadowBodyAbs);
                var reuse = _shadowRendered && _shadowBodyId == shadowBody.Id && (anchor - _shadowAnchor).Length() < 0.5
                            && extent == _shadowExtent && toSun.Normalized().Dot(_shadowToSun.Normalized()) > 0.99999;
                if (reuse)
                    (anchor, toSun) = (_shadowAnchor, _shadowToSun);
                else
                    (_shadowAnchor, _shadowToSun, _shadowExtent, _shadowBodyId) = (anchor, toSun, extent, shadowBody.Id);
                _shadowRendered = !reuse;
                var center = (shadowBodyAbs + shadowFrame.ToInertial(anchor) - camPos) * km;
                scene.SetShadow(new System.Numerics.Vector3((float)center.X, (float)center.Y, (float)center.Z),
                    new System.Numerics.Vector3((float)toSun.X, (float)toSun.Y, (float)toSun.Z), (float)extent,
                    // Près du sol, carte lointaine de 6 km de côté : relief et bâtiments au-delà de la carte proche.
                    FarShadows && extent <= 0.13 ? 3f : 0f);
                scene.ShadowReuse = reuse;
            }
            var tComplex = global::System.Diagnostics.Stopwatch.GetTimestamp();

            // Complexes de lancement proches : pas de tir, piste, feux ; projecteurs la nuit.
            scene.PadLightPower = 0f;
            var refFrame = BodyFrame.At(Vessel.RefBody, ut);
            var bodyAbs = System.AbsolutePosition(Vessel.RefBody, ut);
            foreach (var complex in _complexes.Where(c => c.Body == Vessel.RefBody))
            {
                var padUp = refFrame.ToInertial(complex.PadDirection);
                var padAbs = bodyAbs + padUp * (complex.Body.Radius + complex.PadLevel);
                if ((padAbs - camPos).Length() > 90e3)
                    continue;
                var night = NightAt(padUp, padAbs);
                complex.Append(scene, refFrame, bodyAbs, camPos, night, ut);
                if (night > 0.0 && (padAbs - camPos).Length() < 5e3)
                {
                    var lamp = (complex.PadLightPosition(refFrame, bodyAbs) - camPos) * km;
                    scene.PadLight = new System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z);
                    scene.PadLightPower = (float)(1.6 * night);
                }
            }

            // Nuit : les colonies (gares, colonies fondées, modules qui produisent) ont leurs
            // projecteurs ; la lumière va au foyer le plus proche de la caméra (pas de tir ou colonie).
            ColonyLights(scene, camPos, ut, km);

            foreach (var debris in Debris.Concat(Others).Concat(Remote))
            {
                var abs = System.AbsolutePosition(debris.RefBody, ut) + debris.Position;
                if ((abs - camPos).Length() >= 50e3)
                    continue;
                if (UnderConstruction(debris))
                    AppendWorksite(scene, debris, abs, camPos); // chantier : échafaudage, montée de bas en haut
                else
                    VesselMesh.Append(debris, abs, camPos, scene);
            }
            AppendTransientFlames(scene, camPos, ut);
            AppendWheelTracks(scene, camPos, ut);
            AppendHookedCrates(scene, camPos, ut);
            AppendRms(scene, camPos, ut);
            AppendLinks(scene, camPos, ut);
            AppendTracks(scene, camPos, ut);
            AppendStationGhost(scene, camPos, ut);
            AppendStationSigns(scene, camPos, ut);
            AppendColonyWindows(scene, camPos, ut);
            AppendLadders(scene, camPos, ut);
            AppendProps(scene, camPos, ut);
            AppendWalkers(scene, camPos, ut);
            AppendTraffic(scene, camPos, ut);
            AppendElevators(scene, camPos, ut);
            // Salle du centre de mission (pupitres opaques : avant les vitrages) et câbles vus de loin.
            AppendMissionRoom(scene, camPos, ut);
            AppendElevatorCables(scene, camPos, ut);
            AppendLinkPreview(scene, camPos, ut);
            // Vitrages puis fumée et vapeur : passe transparente, après tous les maillages opaques.
            VesselMesh.FlushGlass(scene);
            Smoke.Append(scene, System.AbsolutePosition(Vessel.RefBody, ut), camPos);
            var tTerrain = global::System.Diagnostics.Stopwatch.GetTimestamp();
            BuildTerrain(camPos, ut, scene);
            var tEnd = global::System.Diagnostics.Stopwatch.GetTimestamp();
            var f = 1000.0 / global::System.Diagnostics.Stopwatch.Frequency;
            SceneTimings = ((tComplex - tVessel) * f, (tTerrain - tComplex) * f, (tEnd - tTerrain) * f);

            // Vue intérieure : l'habitacle par-dessus le monde (vu par les hublots).
            if (cockpitView && Cockpit is { } cockpit)
            {
                cockpit.DskyState = Apollo?.Computer.Dsky;
                cockpit.AutopilotOn = Autopilot.Mode != AutopilotMode.Off;
                cockpit.MissionElapsed = MissionStart >= 0.0 ? System.Ut - MissionStart : 0.0;
                cockpit.TargetVessel = LiveTarget;
                cockpit.Obc = GeminiObc.Aboard(Vessel) ? Obc : null;
                cockpit.RadarLock = cockpit.Obc is not null && Obc.RadarTarget(this) is not null;
                cockpit.Fill(scene, Vessel, VesselPosition(), camPos);
            }
        }

        // — Lignes d'orbite (vue carte seulement, comme KSP) : corps autour de leur parent, puis vaisseau —
        MapLabels.Clear();
        if (View != ViewMode.Map)
            return scene;

        // Étiquettes de la carte : corps et vaisseaux, en coordonnées d'écran normalisées.
        var camRight = camForward.Cross(camUp).Normalized();
        var camTrueUp = camRight.Cross(camForward);
        void Label(DVec3 abs, string name, MapLabelKind kind)
        {
            var p = abs - camPos;
            var z = p.Dot(camForward);
            if (z <= 0.0)
                return;
            // Caché derrière un corps (Terre entre la caméra et le vaisseau) : pas d'étiquette.
            var length = p.Length();
            var dir = p / length;
            foreach (var body in System.Bodies.Values)
            {
                var c = System.AbsolutePosition(body, ut) - camPos;
                var t = c.Dot(dir);
                if (t > 0.0 && t < length - body.Radius * 0.5 && (c - dir * t).Length() < body.Radius * 0.999 && (abs - System.AbsolutePosition(body, ut)).Length() > body.Radius * 1.001)
                    return;
            }
            var x = p.Dot(camRight) / (z * tanFov * aspect);
            var y = -p.Dot(camTrueUp) / (z * tanFov);
            if (Math.Abs(x) < 1.2 && Math.Abs(y) < 1.2)
                MapLabels.Add(new MapLabel(name, x * 0.5 + 0.5, y * 0.5 + 0.5, kind, z));
        }
        foreach (var body in System.Bodies.Values)
            Label(System.AbsolutePosition(body, ut), body.Name, MapLabelKind.Body);
        foreach (var (name, position) in Network.StationPositions)
            Label(position, name, MapLabelKind.Station);

        // Réseau : liaisons actives, du rouge (faibles) au vert (fortes).
        foreach (var (a, b, strength) in Network.Links)
        {
            var color = LineVertex.Rgb((byte)(230 - 180 * strength), (byte)(80 + 170 * strength), 90);
            AddSegment(a - camPos, b - camPos, color, scene);
        }
        Label(VesselPosition(), Vessel.Name, MapLabelKind.Active);
        foreach (var other in Others)
            Label(System.AbsolutePosition(other.RefBody, ut) + other.Position, other.Name,
                other == LiveTarget ? MapLabelKind.Target : MapLabelKind.Vessel);
        foreach (var remote in Remote)
            Label(System.AbsolutePosition(remote.RefBody, ut) + remote.Position, $"{remote.Name} ({remote.Owner})",
                remote == LiveTarget ? MapLabelKind.Target : MapLabelKind.Player);
        foreach (var debris in Debris)
            Label(System.AbsolutePosition(debris.RefBody, ut) + debris.Position, debris.Name,
                debris == LiveTarget ? MapLabelKind.Target : MapLabelKind.Debris);

        foreach (var body in System.Bodies.Values)
        {
            if (body.Orbit is null || body.Parent is null)
                continue;
            var parentAbs = System.AbsolutePosition(body.Parent, ut);
            var pts = body.Orbit.SamplePoints(128);
            var color = LineVertex.Rgb((byte)(body.Color.X * 140f), (byte)(body.Color.Y * 140f), (byte)(body.Color.Z * 140f));
            AddLineLoop(pts, parentAbs - camPos, color, scene);
        }

        var refAbs = System.AbsolutePosition(Vessel.RefBody, ut);
        var orbitPts = Vessel.OsculatingOrbit.SamplePoints(256, Vessel.RefBody.Soi);
        if (ShowCommNet)
        {
            // Réseau : portées de l'antenne du vaisseau autour des relais et des stations, et
            // orbite en rouge là où aucune liaison ne passerait (relais à leur place actuelle).
            // Chaque sphère de portée est coupée par le plan de l'orbite : le cercle qu'on y voit
            // est exactement la limite que l'orbite franchit.
            var power = CommNetwork.Power(Vessel, relayOnly: false);
            var normal = Vessel.Position.Cross(Vessel.Velocity);
            if (normal.LengthSquared() > 1e-9)
            {
                normal = normal.Normalized();
                var u = (Vessel.Position - normal * Vessel.Position.Dot(normal)).Normalized();
                var w = normal.Cross(u);
                foreach (var (center, radius, ground) in Network.Ranges(power, Vessel))
                {
                    var off = (center - refAbs).Dot(normal);
                    if (Math.Abs(off) < radius)
                        AddCircle(center - normal * off - camPos, Math.Sqrt(radius * radius - off * off), u, w, camForward,
                            ground ? LineVertex.Rgb(70, 150, 200) : LineVertex.Rgb(60, 120, 150), scene);
                }
            }
            for (var i = 0; i + 1 < orbitPts.Length; i++)
            {
                var linked = Network.SignalAt(System, ut, refAbs + (orbitPts[i] + orbitPts[i + 1]) * 0.5, power, Vessel) > 0.0;
                AddSegment(refAbs + orbitPts[i] - camPos, refAbs + orbitPts[i + 1] - camPos,
                    linked ? LineVertex.Rgb(50, 230, 90) : LineVertex.Rgb(235, 60, 50), scene);
            }
        }
        else
            AddLineLoop(orbitPts, refAbs - camPos, LineVertex.Rgb(50, 230, 90), scene);

        // Trajectoire prévue (air, relief) : chemin jaune jusqu'au point d'impact (croix rouge).
        var markSize = (camPos - VesselPosition()).Length() * 0.015;
        if (Prediction.Current is { } path && path.Body == Vessel.RefBody)
        {
            for (var i = 0; i + 1 < path.Points.Length; i++)
                AddSegment(refAbs + path.Points[i] - camPos, refAbs + path.Points[i + 1] - camPos, LineVertex.Rgb(255, 210, 80), scene);
            if (path.Impact is { } impact)
                AddCross(refAbs + impact.Position - camPos, markSize, LineVertex.Rgb(255, 60, 40), scene);
            // Aérofreinage : orbite au sortir de l'atmosphère (vert pâle).
            if (path.Exit is { } exit)
                AddLineLoop(exit.SamplePoints(256, Vessel.RefBody.Soi), refAbs - camPos, LineVertex.Rgb(170, 255, 170), scene);
        }

        // Nœud de manœuvre : orbite prévue après l'impulsion (cyan) et marque du nœud.
        NodeEncounter = null;
        if (Maneuvers.Current is { } node)
        {
            var after = ManeuverPlanner.OrbitAfter(Vessel.OsculatingOrbit, node);
            AddLineLoop(after.SamplePoints(256, Vessel.RefBody.Soi), refAbs - camPos, LineVertex.Rgb(70, 200, 255), scene);
            AddCross(refAbs + Vessel.OsculatingOrbit.PositionAt(node.Ut) - camPos, markSize, LineVertex.Rgb(70, 200, 255), scene);
            // Après le nœud : rencontre d'un satellite (trajectoire d'arrivée en jaune pâle).
            NodeEncounter = Navigation.NextEncounter(System, Vessel.RefBody, after, node.Ut);
            if (NodeEncounter is { } nodeEncounter)
            {
                var childAt = refAbs + System.PositionBetween(nodeEncounter.Body, Vessel.RefBody, nodeEncounter.Ut);
                AddLineLoop(nodeEncounter.Arrival.SamplePoints(256, nodeEncounter.Body.Soi), childAt - camPos, LineVertex.Rgb(255, 240, 150), scene);
                AddCross(refAbs + after.PositionAt(nodeEncounter.Ut) - camPos, markSize, LineVertex.Rgb(255, 240, 150), scene);
            }
            // Après le nœud, si l'on passe dans l'air ou touche le sol : chemin prévu, impact, orbite de sortie.
            if (NodePrediction.Current is { } nodePath && nodePath.Body == Vessel.RefBody)
            {
                for (var i = 0; i + 1 < nodePath.Points.Length; i++)
                    AddSegment(refAbs + nodePath.Points[i] - camPos, refAbs + nodePath.Points[i + 1] - camPos, LineVertex.Rgb(150, 230, 255), scene);
                if (nodePath.Impact is { } nodeImpact)
                    AddCross(refAbs + nodeImpact.Position - camPos, markSize, LineVertex.Rgb(255, 60, 40), scene);
                if (nodePath.Exit is { } nodeExit)
                    AddLineLoop(nodeExit.SamplePoints(256, Vessel.RefBody.Soi), refAbs - camPos, LineVertex.Rgb(170, 255, 170), scene);
            }
        }

        // Cible : son orbite (orange) et la plus proche approche (magenta, sur les deux trajectoires).
        TargetApproach = null;
        if (LiveTarget is { } target)
        {
            var targetAbs = System.AbsolutePosition(target.RefBody, ut);
            AddLineLoop(target.OsculatingOrbit.SamplePoints(256, target.RefBody.Soi), targetAbs - camPos, LineVertex.Rgb(255, 150, 40), scene);
            var approach = Navigation.ClosestApproach(System, Vessel, target, ut);
            TargetApproach = approach;
            AddCross(Navigation.PositionAt(System, Vessel, approach.Ut) - camPos, markSize, LineVertex.Rgb(255, 80, 220), scene);
            AddCross(Navigation.PositionAt(System, target, approach.Ut) - camPos, markSize, LineVertex.Rgb(255, 80, 220), scene);
        }

        // Rencontre : trajectoire d'arrivée dans la SOI du satellite (jaune), à sa position d'alors.
        NextEncounter = Navigation.NextEncounter(System, Vessel, ut);
        if (NextEncounter is { } encounter)
        {
            var childAt = refAbs + System.PositionBetween(encounter.Body, Vessel.RefBody, encounter.Ut);
            AddLineLoop(encounter.Arrival.SamplePoints(256, encounter.Body.Soi), childAt - camPos, LineVertex.Rgb(255, 230, 60), scene);
            AddCross(refAbs + Vessel.OsculatingOrbit.PositionAt(encounter.Ut) - camPos, markSize, LineVertex.Rgb(255, 230, 60), scene);
        }

        return scene;
    }

    /// <summary>Étiquettes de la vue carte (noms des corps et des vaisseaux), refaites à chaque scène.</summary>
    public List<MapLabel> MapLabels { get; } = [];

    /// <summary>Durées (ms) de la dernière scène de vol : vaisseau, complexes et débris, terrain.</summary>
    public (double Vessel, double Complexes, double Terrain) SceneTimings { get; private set; }

    /// <summary>Plus proche approche de la cible (vue carte), null sans cible.</summary>
    public Approach? TargetApproach { get; private set; }

    /// <summary>Rencontre d'un satellite après le nœud de manœuvre (vue carte), null si aucune.</summary>
    public Encounter? NodeEncounter { get; private set; }

    /// <summary>Prochaine entrée dans la SOI d'un satellite (vue carte), null si aucune.</summary>
    public Encounter? NextEncounter { get; private set; }

    /// <summary>Segment (m relatifs caméra) dans les lignes de la carte.</summary>
    private static void AddSegment(DVec3 aRelCam, DVec3 bRelCam, uint color, SceneView scene)
    {
        if (scene.LineVertexCount + 2 > SceneView.MaxLineVertices)
            return;
        var a = aRelCam / 1000.0;
        var b = bRelCam / 1000.0;
        scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)a.X, Y = (float)a.Y, Z = (float)a.Z, Color = color };
        scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)b.X, Y = (float)b.Y, Z = (float)b.Z, Color = color };
    }

    /// <summary>Cercle (m relatifs caméra) dans le plan (u, w) ; les morceaux derrière la caméra sont omis.</summary>
    private static void AddCircle(DVec3 centerRelCam, double radius, DVec3 u, DVec3 w, DVec3 forward, uint color, SceneView scene)
    {
        const int n = 128;
        for (var k = 0; k < n; k++)
        {
            var a0 = 2.0 * Math.PI * k / n;
            var a1 = 2.0 * Math.PI * (k + 1) / n;
            var p0 = centerRelCam + (u * Math.Cos(a0) + w * Math.Sin(a0)) * radius;
            var p1 = centerRelCam + (u * Math.Cos(a1) + w * Math.Sin(a1)) * radius;
            if (p0.Dot(forward) > 0.0 && p1.Dot(forward) > 0.0)
                AddSegment(p0, p1, color, scene);
        }
    }

    /// <summary>Réseau sur la carte (N) : portées des antennes et zones de l'orbite sans liaison.</summary>
    public bool ShowCommNet = true;

    /// <summary>Croix de trois segments (km relatifs caméra) autour d'un point (m relatifs caméra).</summary>
    private static void AddCross(DVec3 pointRelCam, double size, uint color, SceneView scene)
    {
        var km = 1.0 / 1000.0;
        foreach (var axis in new[] { DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ })
        {
            if (scene.LineVertexCount + 2 > SceneView.MaxLineVertices)
                return;
            var a = (pointRelCam - axis * size) * km;
            var b = (pointRelCam + axis * size) * km;
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)a.X, Y = (float)a.Y, Z = (float)a.Z, Color = color };
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)b.X, Y = (float)b.Y, Z = (float)b.Z, Color = color };
        }
    }

    /// <summary>Terrain voxel du corps survolé : LOD autour de la caméra, tronçons persistants.</summary>
    /// <summary>Facteur de subdivision du terrain choisi par la qualité d'affichage (augmenté près du sol).</summary>
    public static double TerrainDetail { get; set; } = 2.0;

    /// <summary>Carte d'ombre lointaine près du sol (réglage de qualité : coupée en qualité basse).</summary>
    public static bool FarShadows { get; set; } = true;

    private void BuildTerrain(DVec3 camPos, double ut, SceneView scene)
    {
        var body = Vessel.RefBody;
        if (!HasSurface(body))
            return; // pas de sol

        if (Terrain?.Body != body)
        {
            Terrain?.Release(scene);
            Terrain = GroundFor(body) is { } ground ? new VoxelTerrain(ground.Field) : new VoxelTerrain(body);
        }

        if (_surfaceBody != body)
        {
            _surfaceBody = body;
            _surfaceReady = false;
            _surfaceTask = PlanetTextures.LoadSurfaceAsync(body);
        }

        if (Vessel.AltitudeM > TerrainCeiling)
            return;

        var bodyAbs = System.AbsolutePosition(body, ut);
        var frame = BodyFrame.At(body, ut);
        // Facteur de subdivision de la qualité choisie. Augmenté près du sol (× 1,5), il multipliait les tronçons à
        // mailler : le sol autour du joueur arrivait plus tard (trous en cabine) — essayé et retiré.
        var camBody = frame.ToBody(camPos - bodyAbs);
        VoxelTerrain.SplitFactor = TerrainDetail;
        scene.TerrainSplitFactor = (float)VoxelTerrain.SplitFactor;
        Terrain.Update(camBody, frame, bodyAbs - camPos, scene);

        scene.TerrainSpinCos = (float)frame.Cos;
        scene.TerrainSpinSin = (float)frame.Sin;
        scene.TerrainRadius = (float)(body.Radius / 1000.0);
        scene.TerrainHasSea = Terrain.Field.HasSea;
        scene.TerrainLayer = LayerOf(body);
        scene.TerrainCloudLayer = ExtraLayer(body, "clouds.jpg");
        scene.TerrainNightLayer = ExtraLayer(body, "night.jpg");
        scene.TerrainSurfaceReady = _surfaceReady;
        (scene.TerrainHaze, scene.TerrainHazeScale) = HazeOf(body);
        // Tempête de poussière (Mars) : le relief se noie dans une brume ocre (le ciel, lui, ne
        // supporte pas d'être épaissi : il virerait au bleu).
        var thick = (float)DustThickening(body, ut);
        scene.TerrainHaze = new System.Numerics.Vector4(scene.TerrainHaze.X * thick, scene.TerrainHaze.Y * thick, scene.TerrainHaze.Z * thick, scene.TerrainHaze.W);
        TerrainVisible = true;
    }

    /// <summary>Poussière d'une tempête (0 clair … 1 au plus fort), d'après le Soleil laissé passer.</summary>
    public static double DustLevel(CelestialBody body, double ut) => Math.Clamp((1.0 - DustStorm(body, ut)) / 0.65, 0.0, 1.0);

    /// <summary>Épaississement de l'air par la poussière (1 hors tempête, jusqu'à ~6 au plus fort d'une tempête martienne).</summary>
    public static double DustThickening(CelestialBody body, double ut) => 1.0 + 7.0 * (1.0 - DustStorm(body, ut));

    /// <summary>Brume du terrain : diffusion au sol (1/km, RVB ; w = 1 si atmosphère) et hauteur d'échelle (km).</summary>
    private static (System.Numerics.Vector4 Haze, float ScaleHeight) HazeOf(CelestialBody body) =>
        body.Atmosphere is { } air
            ? (new(air.Scattering, 1f), (float)(air.ScaleHeight / 1000.0))
            : (default, 8f);

    /// <summary>Remet au renderer les textures dès que leur décodage est fini.</summary>
    private void DeliverTextures(SceneView scene)
    {
        if (_layersTask is { IsCompleted: true } layers)
        {
            _layersTask = null;
            if (layers.IsCompletedSuccessfully)
            {
                scene.PlanetLayers = layers.Result;
                _layersDelivered = true;
            }
            else
                Console.WriteLine($"[apoapsis] textures des corps : {layers.Exception?.GetBaseException().Message}");
        }

        if (_surfaceTask is { IsCompleted: true } surface)
        {
            _surfaceTask = null;
            if (surface.IsCompletedSuccessfully && surface.Result is { } image)
            {
                scene.SurfaceImage = image;
                _surfaceReady = true;
            }
        }
    }

    /// <summary>Couche du corps dans la texture globale (−1 avant le chargement ou sans image).</summary>
    private float LayerOf(CelestialBody body) => _layersDelivered ? _layerBodies.IndexOf(body) : -1f;

    /// <summary>Couche supplémentaire (nuages, nuit) d'un corps, −1 si absente ou pas encore chargée.</summary>
    private float ExtraLayer(CelestialBody body, string file)
    {
        if (!_layersDelivered)
            return -1f;
        var index = Array.FindIndex(PlanetTextures.Extras, e => e.Body == body.Id && e.File == file);
        if (index < 0 || !_extrasPresent[index])
            return -1f;
        return _layerBodies.Count + index;
    }

    private readonly bool[] _extrasPresent = [.. PlanetTextures.Extras.Select(e => PlanetTextures.HasExtra(e.Body, e.File))];

    /// <summary>Ajoute une polyligne (segments consécutifs) en LineList, en km relatifs caméra.</summary>
    private static void AddLineLoop(DVec3[] pts, DVec3 originRelCam, uint color, SceneView scene)
    {
        var km = 1.0 / 1000.0;
        for (var i = 0; i + 1 < pts.Length && scene.LineVertexCount + 2 <= SceneView.MaxLineVertices; i++)
        {
            var a = (pts[i] + originRelCam) * km;
            var b = (pts[i + 1] + originRelCam) * km;
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)a.X, Y = (float)a.Y, Z = (float)a.Z, Color = color };
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)b.X, Y = (float)b.Y, Z = (float)b.Z, Color = color };
        }
    }
}

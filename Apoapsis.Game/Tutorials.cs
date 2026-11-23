using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Étape d'un tutoriel : une consigne et la condition qui la valide. Dans le texte, les
/// lettres, chiffres et signes entre accolades ({W}, {3}, {.}…) sont des touches à leur
/// place QWERTY : l'interface les remplace par celles que le joueur a choisies (Z, Q, A…
/// sur AZERTY avec les touches par défaut).
/// </summary>
public sealed record TutorialStep(string Text, Func<Game, bool> Done);

/// <summary>Tutoriel guidé : une mise en place (vaisseau, lieu, cible), des étapes et le mot de la fin.</summary>
public sealed record Tutorial(string Id, string Title, string Summary, Func<Game, bool> Start, TutorialStep[] Steps, string Success);

/// <summary>
/// Tutoriels guidés pour débuter : première orbite, rendez-vous et amarrage,
/// transfert vers la Lune, alunissage, conduite d'un rover, rentrée atmosphérique, fondation d'une colonie,
/// extraction et production, réseau ferré. Chacun prépare son vol, puis vérifie ses étapes une à une (deux fois
/// par seconde) ; un vaisseau écrasé fait échouer le tutoriel.
/// </summary>
public sealed class Tutorials
{
    public Tutorial? Current { get; private set; }
    public int Step { get; private set; }
    public bool Finished => Current is not null && Step >= Current.Steps.Length;
    public bool Failed { get; private set; }

    private double _clock;

    public TutorialStep? CurrentStep => Current is { } t && Step < t.Steps.Length ? t.Steps[Step] : null;

    public bool Begin(Game game, Tutorial tutorial)
    {
        Stop();
        if (!tutorial.Start(game))
            return false;
        Current = tutorial;
        game.Log($"Tutoriel : {tutorial.Title}");
        return true;
    }

    public void Stop() => (Current, Step, Failed, _clock) = (null, 0, false, 0.0);

    public void Update(Game game, double dt)
    {
        if (Current is null || Finished || Failed)
            return;
        _clock += dt;
        if (_clock < 0.5)
            return;
        _clock = 0.0;
        if (game.Vessel.Crashed)
        {
            Failed = true;
            return;
        }
        // Plusieurs étapes peuvent tomber d'un coup (étape déjà remplie en arrivant).
        while (CurrentStep is { } step && step.Done(game))
            Step++;
    }

    // ------------------------------------------------------------ mises en place

    /// <summary>Lance un plan du catalogue au lieu donné (site, ou corps et altitude), puis rétablit les réglages.</summary>
    private static bool Fly(Game game, string craftId, LaunchSite? site, string? bodyId = null, double height = 0.0)
    {
        var (oldSite, oldBody, oldHeight) = (game.Site, game.LaunchBody, game.LaunchHeight);
        game.Site = site;
        if (bodyId is not null)
            (game.LaunchBody, game.LaunchHeight) = (game.System.GetBody(bodyId), height);
        var ok = game.Launch(craftId);
        (game.Site, game.LaunchBody, game.LaunchHeight) = (oldSite, oldBody, oldHeight);
        if (ok)
            game.View = ViewMode.Flight;
        return ok;
    }

    private static double Peri(Vessel v) => v.OsculatingOrbit.Periapsis() - v.RefBody.Radius;
    private static double Apo(Vessel v) => v.OsculatingOrbit.E < 1.0 ? v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius : double.PositiveInfinity;

    /// <summary>Rentrée : capsule en orbite à 150 km, freinée de 38 m/s (périapse vers 25 km), parachutes rangés.</summary>
    private static bool Reentry(Game game)
    {
        if (!Fly(game, "mistral_retour", null, "earth", 150_000.0))
            return false;
        var v = game.Vessel;
        v.Velocity -= (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Normalized() * 38.0;
        foreach (var chute in v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>())
            chute.State = ParachuteState.Stowed;
        v.CurrentStage = v.MaxStage + 1;
        return true;
    }

    // Première capsule : pièces perso déjà là au départ, et celle que le joueur dessine.
    private static HashSet<string> _knownCustom = [];
    private static string _capsule = "";

    /// <summary>Première capsule : l'éditeur de pièces s'ouvre, à Cap Canaveral par défaut.</summary>
    private static bool FirstCapsule(Game game)
    {
        _knownCustom = [.. game.Catalog.All.Where(p => p.Custom).Select(p => p.Id)];
        _capsule = "";
        game.Site ??= LaunchSite.Find("canaveral");
        game.View = ViewMode.PartEditor;
        return true;
    }

    /// <summary>Capsule perso enregistrée depuis le début du tutoriel (null : pas encore).</summary>
    private static string? NewCapsule(Game game)
    {
        if (game.Catalog.All.FirstOrDefault(p => p.Custom && p.CrewCapacity > 0 && !_knownCustom.Contains(p.Id)) is not { } part)
            return null;
        return _capsule = part.Id;
    }

    // Rover : point et cap de départ, dans le repère du corps (le sol tourne).
    private static DVec3 _roverStart, _roverHeading;

    /// <summary>
    /// Rover posé sur la face visible de la Lune : sans équipage, il n'obéit que relié à
    /// la Terre. On le pose une première fois, puis on le décale le long de l'orbite de
    /// départ (plan incliné de <see cref="Game.LaunchInclination"/>) vers la Terre. Si
    /// cette face est dans la nuit (Lune presque nouvelle), on avance le calendrier
    /// jusqu'à ce que le Soleil y soit levé.
    /// </summary>
    private static bool Rover(Game game)
    {
        var system = game.System;
        var moon = system.GetBody("moon")!;
        var normal = new DVec3(0.0, Math.Cos(Game.LaunchInclination), Math.Sin(Game.LaunchInclination));
        DVec3 NearSide(double ut)
        {
            var toEarth = system.PositionBetween(system.GetBody("earth")!, moon, ut);
            return (toEarth - normal * toEarth.Dot(normal)).Normalized();
        }
        for (var day = 0; day < 30; day++)
        {
            var ut = system.Ut + day * 86400.0;
            if (system.PositionBetween(system.GetBody("sun")!, moon, ut).Normalized().Dot(NearSide(ut)) > 0.5)
            {
                system.Ut = ut;
                break;
            }
        }

        if (!Fly(game, "lrv", null, "moon", 0.0))
            return false;
        var p0 = game.Vessel.Position.Normalized();
        var e = NearSide(system.Ut);
        var phase = game.LaunchPhase;
        game.LaunchPhase = phase + Math.Atan2(normal.Dot(p0.Cross(e)), p0.Dot(e));
        var ok = Fly(game, "lrv", null, "moon", 0.0);
        game.LaunchPhase = phase;
        if (!ok)
            return false;
        var v = game.Vessel;
        var frame = BodyFrame.At(v.RefBody, game.System.Ut);
        (_roverStart, _roverHeading) = (frame.ToBody(v.Position), frame.ToBody(Heading(v)));
        return true;
    }

    /// <summary>
    /// Colonie : nouvelle partie bac à sable (terrain vide, construction gratuite), calendrier avancé jusqu'au jour
    /// sur la mer de la Tranquillité (Soleil à plus de 35° au-dessus de l'horizon), rover Mule sur le site.
    /// </summary>
    private static bool ColonySite(Game game) => ColonySite(game, "rover_mule");

    private static bool ColonySite(Game game, string craftId)
    {
        game.StartSandbox();
        var system = game.System;
        var moon = system.GetBody("moon")!;
        var site = LaunchSite.Find("tranquillite")!;
        var up = site.BodyDirection();
        for (var hour = 0; hour < 30 * 24; hour += 6)
        {
            var ut = system.Ut + hour * 3600.0;
            var sun = system.PositionBetween(system.GetBody("sun")!, moon, ut).Normalized();
            if (BodyFrame.At(moon, ut).ToInertial(up).Dot(sun) > 0.57)
            {
                system.Ut = ut;
                break;
            }
        }
        return Fly(game, craftId, site);
    }

    /// <summary>
    /// Colonie de départ des tutoriels avancés : l'Ancre fondée (nom <paramref name="name"/>, places pleines) à
    /// (<paramref name="east"/>, <paramref name="north"/>) m du vaisseau, et ses modules aux décalages donnés, reliés
    /// à l'Ancre par les liaisons données. Façades vers le sud.
    /// </summary>
    private static Vessel? StarterColony(Game game, double east, double north, string name, params (string Id, double East, double North, LinkKind[] Links)[] modules)
    {
        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var here = frame.ToBody(game.Vessel.Position);
        var e = DVec3.UnitY.Cross(here.Normalized()).Normalized();
        var n = here.Normalized().Cross(e);
        Vessel? Put(string id, double x, double y) =>
            game.PlaceStructure(game.Catalog.Templates[id], "", here + e * x + n * y, 180.0) is { Length: 0 } ? game.Others.Last() : null;
        if (Put("colonie_ancre", east, north) is not { } anchor || game.Found(name, anchor).Length > 0)
            return null;
        foreach (var p in anchor.Parts.Where(p => p.CrewCapacity > 0))
            p.Crew = p.CrewCapacity;
        foreach (var (id, dx, dy, links) in modules)
            if (Put(id, east + dx, north + dy) is { } module)
                foreach (var kind in links)
                    game.Link(module, anchor, kind);
        return anchor;
    }

    private static string _home = "", _outpost = "";

    /// <summary>Extraction : le Prospecteur près d'une colonie fondée (stock de minerai brut, usine, stock de matériaux, réacteur).</summary>
    private static bool MiningSite(Game game)
    {
        if (!ColonySite(game, "rover_prospecteur"))
            return false;
        var colony = StarterColony(game, 0.0, 45.0, "Tranquillité",
            ("conteneur_minerai", 26.0, 0.0, [LinkKind.Pipe]),
            ("usine_u1", 0.0, 28.0, [LinkKind.Pipe, LinkKind.Power]),
            ("conteneur_materiaux", -26.0, 0.0, [LinkKind.Pipe]),
            ("reacteur_kp10", -26.0, 26.0, [LinkKind.Power]));
        _home = colony?.Id ?? "";
        return colony is not null;
    }

    /// <summary>Rail : le Mule entre une colonie fondée (au nord) et un avant-poste fondé à 2 km à l'est.</summary>
    private static bool RailSite(Game game)
    {
        if (!ColonySite(game, "rover_mule"))
            return false;
        var colony = StarterColony(game, 0.0, 45.0, "Tranquillité", ("conteneur_materiaux", 26.0, 0.0, [LinkKind.Pipe]));
        var outpost = StarterColony(game, 2_000.0, 0.0, "Avant-poste Est", ("conteneur_minerai", 26.0, 0.0, [LinkKind.Pipe]));
        (_home, _outpost) = (colony?.Id ?? "", outpost?.Id ?? "");
        return colony is not null && outpost is not null;
    }

    /// <summary>Matériaux en stock dans le réseau de tuyaux de la colonie de départ (kg).</summary>
    private static double HomeMaterials(Game g) =>
        g.VesselById(_home) is { } home ? ColonyEconomy.Available(g.NetworkOf(home, LinkKind.Pipe), Resources.Materials) : 0.0;

    /// <summary>Gare (pas un dépôt) posée à moins de 400 m de la colonie <paramref name="colonyId"/>.</summary>
    private static Vessel? StationNear(Game g, string colonyId) =>
        g.VesselById(colonyId) is not { } colony ? null
        : g.Structures().FirstOrDefault(v => Game.StationPart(v) is not null && !Game.IsDepot(v) && (v.Position - colony.Position).Length() < 400.0);

    /// <summary>Les voies relient ces deux nœuds (gares, dépôts, aiguillages), d'un tronçon à l'autre.</summary>
    private static bool Connected(Game g, string from, string to)
    {
        var seen = new HashSet<string> { from };
        var queue = new Queue<string>([from]);
        while (queue.TryDequeue(out var node))
        {
            if (node == to)
                return true;
            foreach (var t in g.Tracks.Where(t => t.A == node || t.B == node))
                if (seen.Add(t.Other(node)))
                    queue.Enqueue(t.Other(node));
        }
        return false;
    }

    private static bool LinkedStations(Game g) =>
        StationNear(g, _home) is { } a && StationNear(g, _outpost) is { } b && Connected(g, a.Id, b.Id);

    private static bool DepotOnLine(Game g) =>
        StationNear(g, _home) is { } a && g.Structures().Any(v => Game.IsDepot(v) && Connected(g, v.Id, a.Id));

    /// <summary>Colonie fondée sur l'astre du vaisseau (la première), ou null.</summary>
    private static Vessel? FoundedColony(Game g) =>
        g.Structures().FirstOrDefault(v => v.Parts.Any(p => p.Module<ColonyCoreModule>() is { Founded: true }));

    /// <summary>Une structure posée seule de cette pièce existe.</summary>
    private static bool Placed(Game g, string partId) => g.Structures().Any(v => v.Parts is [{ } p] && p.Id == partId);

    /// <summary>Une structure de cette pièce est sur le réseau (tuyaux ou lignes) de la colonie fondée.</summary>
    private static bool OnColonyNetwork(Game g, string partId, LinkKind kind) =>
        FoundedColony(g) is { } colony && g.NetworkOf(colony, kind).Any(v => v != colony && v.Parts.Any(p => p.Id == partId));

    /// <summary>Avant du rover projeté sur l'horizontale (repère inertiel).</summary>
    private static DVec3 Heading(Vessel v)
    {
        var up = v.Position.Normalized();
        var nose = v.Nose;
        return (nose - up * nose.Dot(up)).Normalized();
    }

    private static double RoverDistance(Game g) =>
        (BodyFrame.At(g.Vessel.RefBody, g.System.Ut).ToBody(g.Vessel.Position) - _roverStart).Length();

    private static double RoverTurn(Game g) =>
        Math.Acos(Math.Clamp(BodyFrame.At(g.Vessel.RefBody, g.System.Ut).ToBody(Heading(g.Vessel)).Dot(_roverHeading), -1.0, 1.0)) * 180.0 / Math.PI;

    private static double GroundSpeed(Vessel v) => (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();

    private static IEnumerable<ParachuteModule> Chutes(Vessel v) => v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>();

    /// <summary>Rencontre de la Lune après le nœud de manœuvre courant.</summary>
    private static bool NodeReachesMoon(Game game) =>
        game.Maneuvers.Current is { } node
        && Navigation.NextEncounter(game.System, game.Vessel.RefBody, ManeuverPlanner.OrbitAfter(game.Vessel.OsculatingOrbit, node), node.Ut) is { Body.Id: "moon" };

    private static (double Distance, double Speed) ToTarget(Game game) =>
        game.LiveTarget is { } t && t.RefBody == game.Vessel.RefBody
            ? ((t.Position - game.Vessel.Position).Length(), (t.Velocity - game.Vessel.Velocity).Length())
            : (double.PositiveInfinity, double.PositiveInfinity);

    public static readonly Tutorial[] All =
    [
        new("orbite", "Première orbite",
            "Décoller de Cap Canaveral avec Aurore et se placer en orbite terrestre.",
            g => Fly(g, "aurore", LaunchSite.Find("canaveral")),
            [
                new("Aurore est sur le pas de tir, premier étage prêt. Mets les gaz à fond avec {Z} (Maj et Ctrl dosent la poussée) : la fusée décolle.",
                    g => !g.Vessel.Landed && g.RadarAltitude > 200.0),
                new("Monte tout droit jusqu'à 1 km. Le SAS ({T}) garde le cap ; la ligne GAZ et la navball (en bas) montrent ta poussée et ton attitude.",
                    g => g.RadarAltitude > 1_000.0),
                new("Bascule doucement vers l'est (cap 90 sur la navball) avec {A}/{D} et {W}/{S} : environ 45° d'inclinaison vers 10 km, presque à l'horizontale vers 40 km.",
                    g => g.Vessel.Altitude(g.System.Ut) > 35_000.0),
                new("Ouvre la carte ({M}) et regarde l'apoapse monter. Coupe les gaz ({X}) quand elle passe 150 km. Au besoin, Espace sépare l'étage vide.",
                    g => Apo(g.Vessel) > 145_000.0 && g.Vessel.Throttle < 0.05),
                new("Laisse monter jusqu'à l'apoapse (accéléré : {.} et {,}). Juste avant d'y arriver, SAS prograde (2) et pleine poussée pour relever le périapse au-dessus de 140 km.",
                    g => g.Vessel.RefBody.Id == "earth" && Peri(g.Vessel) > 140_000.0),
            ],
            "Tu es en orbite ! Coupe les gaz ({X}) : tu fais le tour de la Terre en une heure et demie environ."),

        new("amarrage", "Rendez-vous et amarrage",
            "En orbite basse dans une capsule Mistral, rejoindre la station Héliade et s'y amarrer.",
            g => Fly(g, "mistral_amarrage", null) && g.SpawnStation("station_heliade", 1_500.0) is not null,
            [
                new("La station Héliade est ta cible, 1,5 km devant, sur la même orbite. Active le RCS ({R}) et SAS ({T}), puis avance avec la flèche haut (la flèche bas recule).",
                    g => ToTarget(g).Distance < 400.0),
                new("Freine (flèche bas) : sous 100 m, la vitesse relative doit tomber sous 1 m/s. Le MFD (F2) donne distance et vitesse de la cible ; la page AMR peut aligner les ports pour toi.",
                    g => ToTarget(g) is { Distance: < 100.0, Speed: < 1.0 }),
                new("Approche le port d'amarrage de la station, nez vers elle, à moins de 0,5 m/s. Corrige l'écart avec les flèches gauche/droite et Page haut/bas. Le contact verrouille l'amarrage.",
                    g => g.Vessel.Ports.Any(p => p.DockedTo is not null)),
            ],
            "Amarré ! Tu peux transférer des ressources (MFD) ou te désamarrer depuis le menu de la pièce (clic droit)."),

        new("lune", "Vers la Lune",
            "Depuis l'orbite terrestre, préparer et faire l'injection translunaire avec un noeud de manoeuvre.",
            g => Fly(g, "aurore", null),
            [
                new("Aurore est en orbite basse autour de la Terre. Ouvre la carte ({M}) et clique sur ton orbite (ligne verte) : un noeud de manoeuvre apparaît.",
                    g => g.Maneuvers.Current is not null),
                new("Ouvre les écrans (F2), page MAN : donne au noeud environ 3 100 m/s prograde (PRO +, pas de 10 m/s), puis déplace-le le long de l'orbite (T - / T +) jusqu'à voir la rencontre avec la Lune (trajectoire jaune pâle, ligne « Après le noeud » du panneau Carte).",
                    NodeReachesMoon),
                new("Page MAN : WARP NOEUD pour arriver juste avant, puis EXÉCUTER (le pilote oriente et pousse), ou à la main : SAS sur le noeud (page PIL) et pleine poussée ({Z}), coupée ({X}) quand le reste tombe à zéro.",
                    g => g.Vessel.RefBody.Id == "earth" && Navigation.NextEncounter(g.System, g.Vessel, g.System.Ut) is { Body.Id: "moon" } && g.Vessel.Throttle < 0.05),
                new("En route ! Le trajet dure environ trois jours : accélère le temps ({.}, {,} pour ralentir) jusqu'à entrer dans la sphère d'influence de la Lune.",
                    g => g.Vessel.RefBody.Id == "moon"),
            ],
            "Te voilà chez la Lune ! Pour t'y mettre en orbite, pose un noeud au périapse et freine en rétrograde."),

        new("alunissage", "Alunissage",
            "Depuis l'orbite lunaire à 15 km, poser le module lunaire en douceur.",
            g => Fly(g, "apollo_lm", null, "moon", 15_000.0),
            [
                new("Tu es en orbite lunaire à 15 km dans le module lunaire. SAS rétrograde (3), puis pleine poussée ({Z}) pour casser ta vitesse orbitale : le périapse doit passer sous la surface.",
                    g => g.Vessel.RefBody.Id == "moon" && Peri(g.Vessel) < 0.0),
                new("Continue de freiner en rétrograde, en dosant les gaz (Maj, Ctrl) : vise une vitesse de chute d'environ un dixième de l'altitude (100 m/s à 1 km).",
                    g => g.RadarAltitude < 1_000.0),
                new("Sors le train ({G}) et descends lentement : moins de 5 m/s sous 100 m, à la verticale (SAS rétrograde garde le module droit quand on ralentit).",
                    g => g.Vessel.Landed && !g.Vessel.Crashed),
            ],
            "Posé sur la Lune ! Coupe les gaz ({X}). En sortie extravéhiculaire ({H}), {P} plante un drapeau."),

        new("rover", "Rouler sur la Lune",
            "Conduire le rover lunaire d'Apollo : avancer, tourner, s'arrêter.",
            Rover,
            [
                new("Le LRV est posé sur la Lune. {W} fait avancer et {S} reculer (les flèches haut et bas aussi, RCS coupé).",
                    g => GroundSpeed(g.Vessel) > 2.0),
                new("Tourne avec {A} et {D} : les roues avant et arrière braquent. Doucement, la gravité lunaire est faible et un virage serré renverse le LRV. Fais un demi-tour.",
                    g => RoverTurn(g) > 150.0),
                new("Éloigne-toi de 200 m de ton point de départ.",
                    g => RoverDistance(g) > 200.0),
                new("Arrête-toi : freins ({F} maintenu, ou B) jusqu'à l'arrêt complet.",
                    g => GroundSpeed(g.Vessel) < 0.3),
            ],
            "Bien conduit ! Le LRV se déploie aussi depuis le module lunaire posé (apollo_lm_lrv, touche {J}) ; sur Mars, essaie Perseverance en Vol rapide."),

        new("apollo11", "Apollo 11 : la Lune et retour",
            "Toute la mission guidée par la procédure : Saturn V, orbite, injection translunaire, amarrage du LM, orbite lunaire, alunissage, "
            + "sortie, remontée, rendez-vous, retour et rentrée.",
            g => Fly(g, "saturn_v", LaunchSite.Find("canaveral")) && g.Checklist.Start("apollo11"),
            [
                new("Suis la procédure Apollo 11 dans sa fenêtre (en bas) : chaque étape désigne la commande à actionner, en surbrillance dans le poste ({C} pour la vue intérieure), ou attend un événement du vol et se valide d'elle-même.",
                    g => g.Vessel.Landed && g.Vessel.RefBody.Id == "moon" && g.Vessel.Parts.Any(p => p.Id == "apollo_lm_descente")),
                new("« The Eagle has landed. » Sortie sur la Lune ({H}), drapeau ({P}), échantillons ({K}), puis retour à bord ({H}) : la procédure continue jusqu'à la Terre. Chaque chapitre commence par une sauvegarde automatique.",
                    g => g.Missions.Samples.Any(s => s.StartsWith("moon:"))),
            ],
            "Équipage et échantillons lunaires récupérés : mission accomplie."),

        new("apollo13", "Apollo 13 : « Houston, on a eu un problème »",
            "En route vers la Lune, le réservoir d'oxygène explose : le LM devient canot de sauvetage, retour libre autour de la "
            + "Lune au moteur de descente, poussée PC+2, rentrée dans le CM.",
            g => Fly(g, "saturn_v", LaunchSite.Find("canaveral")) && g.Checklist.Start("apollo13"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) : après l'explosion, passe dans le LM ; toutes les poussées du retour se font à son moteur de descente.",
                    g => g.Checklist.Completed == "apollo13"),
            ],
            "Équipage récupéré : « un échec réussi »."),

        new("sts", "Navette : lancement et mise en orbite",
            "Toute la montée guidée par la procédure STS depuis le poste du commandant : mise sous tension, GPC, OPS 101, "
            + "boosters, MECO, réservoir externe, insertion OMS-2, orbite et soute ouverte.",
            g => Fly(g, "navette", LaunchSite.Find("canaveral")) && g.Checklist.Start("sts"),
            [
                new("Suis la procédure STS dans sa fenêtre (en bas) : chaque étape désigne la commande à actionner, en surbrillance dans le poste ({C} pour la vue intérieure), ou attend un événement du vol et se valide d'elle-même.",
                    g => g.Vessel.Parts.All(p => p.Id != "navette_reservoir") && g.Vessel.OsculatingOrbit.Periapsis() - g.Vessel.RefBody.Radius > 150e3),
            ],
            "En orbite ! Ouvre la soute (poste arrière, R13L) pour évacuer la chaleur."),

        new("sts31", "STS-31 : déploiement de Hubble",
            "Discovery emporte le télescope spatial dans sa soute : montée, ouverture des portes, puis le bras robotique "
            + "saisit Hubble, le sort de la soute et le libère.",
            g => Fly(g, "navette", LaunchSite.Find("canaveral")) && g.Checklist.Start("sts31"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) ; le bras se commande à l'onglet Navette du pilote automatique (F6) ou au poste arrière (A8U), en regardant par les hublots arrière.",
                    g => g.Checklist.Completed == "sts31"),
            ],
            "Hubble est en orbite : trente ans de découvertes commencent."),

        new("sts41b", "STS-41-B : vol libre sur le MMU",
            "Bruce McCandless, 7 février 1984 : sortie par le sas de la soute sur le fauteuil propulsé (MMU), premier vol "
            + "d'un homme sans câble dans l'espace, puis retour à bord.",
            g => Fly(g, "navette", LaunchSite.Find("canaveral")) && g.Checklist.Start("sts41b"),
            [
                new("Suis la procédure dans sa fenêtre (en bas). Sur le MMU, la translation (comme le RCS) pousse aux jets d'azote : 11,8 kg, de quoi faire une vingtaine de m/s en tout, à garder pour revenir.",
                    g => g.Checklist.Completed == "sts41b"),
            ],
            "Retour à bord : « a heck of a big leap for me »."),

        new("sts_iss", "Navette : amarrage à l'ISS",
            "Lancement, rendez-vous avec la Station spatiale internationale à 400 km, amarrage par le système d'amarrage "
            + "de l'orbiteur (à l'avant de la soute), désamarrage.",
            g => Fly(g, "navette", LaunchSite.Find("canaveral")) && g.Checklist.Start("sts_iss"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) : montée, puis transfert et freinage aux OMS vers l'ISS, approche et amarrage au pilote automatique (F6, Rendez-vous).",
                    g => g.Checklist.Completed == "sts_iss"),
            ],
            "La navette a quitté l'ISS : mission accomplie."),

        new("vostok1", "Vostok 1 : Youri Gagarine",
            "Le premier homme dans l'espace, 12 avril 1961 : R-7 depuis Baïkonour, un tour de la Terre, rétrofreinage, "
            + "rentrée balistique et atterrissage dans la steppe.",
            g => Fly(g, "vostok", LaunchSite.Find("baikonour")) && g.Checklist.Start("vostok1"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) : le vol est automatique, il suffit d'étager (Espace) au bon moment et d'accélérer le temps.",
                    g => g.Checklist.Completed == "vostok1"),
            ],
            "« Poïekhali ! » : 108 minutes, premier homme dans l'espace."),

        new("ma6", "Friendship 7 : trois orbites",
            "Le premier vol orbital américain guidé pas à pas : Atlas, trois orbites, rétrofusées, rentrée, parachutes, récupération.",
            g => Fly(g, "mercury_atlas", LaunchSite.Find("canaveral")) && g.Checklist.Start("ma6"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) : les commandes à actionner sont en surbrillance dans la capsule ({C}) ; Entrée valide une étape à faire soi-même.",
                    g => g.Checklist.Completed == "ma6"),
            ],
            "« Godspeed, John Glenn » : mission accomplie."),

        new("gt12", "Gemini 12 : rendez-vous avec l'Agena",
            "Dernier vol Gemini guidé : Titan II, rendez-vous et amarrage avec l'Agena, rétrofusées, rentrée, récupération.",
            g => Fly(g, "gemini_titan", LaunchSite.Find("canaveral")) && g.Checklist.Start("gt12"),
            [
                new("Suis la procédure dans sa fenêtre (en bas) : les commandes à actionner sont en surbrillance dans la capsule ({C}) ; Entrée valide une étape à faire soi-même.",
                    g => g.Checklist.Completed == "gt12"),
            ],
            "Fin du programme Gemini : la route de la Lune est ouverte."),

        new("vol", "Premier vol",
            "Décoller de Cap Canaveral avec le Faucon, monter, revenir sur la piste et s'y poser.",
            g => Fly(g, "faucon", LaunchSite.Find("canaveral")),
            [
                new("Le Faucon est en bout de piste. Pleins gaz ({Z}) : le réacteur met quelques secondes à monter en régime. Il brûle le kérosène des réservoirs de fuselage et l'oxygène de l'air, avalé par ses deux écopes.",
                    g => GroundSpeed(g.Vessel) > 40.0),
                new("À 75 m/s, cabre doucement ({S}) : l'avion décolle. Rentre le train ({G}) une fois en l'air.",
                    g => g.Vessel.GroundedWheels == 0 && g.RadarAltitude > 50.0),
                new("Monte à 3 000 m, en douceur. Le réacteur perd de la poussée avec l'altitude et s'éteint vers 26 km : pour aller plus haut, il faut un moteur-fusée (le moteur combiné Sterne bascule tout seul).",
                    g => g.Vessel.AltitudeM > 3000.0),
                new("Reviens vers la piste. Le guide d'approche apparaît sous la boule quand tu es dans l'axe, à moins de 25 km : losange au centre, tu es sur l'axe et sur la pente de 3°. Au bout de la piste, les feux d'approche montrent deux blancs et deux rouges sur la bonne pente.",
                    g => g.Approach() is not null),
                new("Pose-toi : train sorti ({G}), gaz réduits, arrondi près du sol, puis freins ({F}) jusqu'à l'arrêt. Le pilote automatique (F6, onglet Avion) sait aussi le faire : « Atterrir sur la piste ».",
                    g => g.Vessel.GroundedWheels > 0 && GroundSpeed(g.Vessel) < 1.0
                         && g.NearestRunway(g.Vessel) is { } rw && (rw.Threshold - g.Vessel.Position).Length() < 4000.0),
            ],
            "Bel atterrissage ! Au hangar, essaie le Foudre et sa postcombustion (touche {9}), ou le moteur combiné Sterne pour monter en orbite."),

        new("rentree", "Rentrée et parachutes",
            "Ramener la capsule Mistral sur Terre : bouclier face à l'air, parachutes, posé en douceur.",
            Reentry,
            [
                new("La capsule redescend : ouvre la carte ({M}), la croix rouge marque l'impact prévu. Puis SAS rétrograde ({3}) : le bouclier, sous la capsule, fait face à l'air.",
                    g => g.Vessel is { SasOn: true, SasMode: SasMode.Retrograde }),
                new("Arme les parachutes (Espace) : ils s'ouvriront seuls quand l'air sera assez dense et la vitesse assez basse.",
                    g => Chutes(g.Vessel).Any(c => c.State != ParachuteState.Stowed)),
                new("Rentrée : le plasma coupe la radio et le bouclier chauffe (jauges sur la capsule). Laisse faire, en gardant le SAS rétrograde.",
                    g => g.Vessel.Altitude(g.System.Ut) < 25_000.0),
                new("La capsule ralentit dans l'air épais : le parachute pilote, puis la voile principale près du sol.",
                    g => Chutes(g.Vessel).Any(c => c.State == ParachuteState.Deployed)),
                new("Dernière ligne droite : moins de 10 m/s au contact.",
                    g => g.Vessel.Landed && !g.Vessel.Crashed),
            ],
            "Posée ! L'équipage est rentré. Les parachutes se larguent seuls une fois au sol."),

        new("capsule", "Ta première capsule",
            "Dessiner sa propre capsule dans l'éditeur de pièces, la poser sur une fusée et la faire voler.",
            FirstCapsule,
            [
                new("Voici l'éditeur de pièces. Garde le rôle Capsule ; règle diamètre, hauteur et places, glisse les points du profil, choisis une couleur. Puis « Enregistrer ».",
                    g => NewCapsule(g) is not null),
                new("Clique « Essayer au VAB » : ta capsule est en main. Pose-la au sommet d'une fusée (par exemple Aurore, à la place de sa capsule Mistral), puis lance.",
                    g => g.View == ViewMode.Flight && g.Vessel.Parts.Any(p => p.Id == _capsule)),
                new("Plein gaz ({Z}) et SAS ({T}) : monte au-dessus de 5 km avec ta capsule.",
                    g => g.Vessel.Parts.Any(p => p.Id == _capsule) && g.RadarAltitude > 5_000.0),
            ],
            "Ta capsule vole ! Dans l'éditeur, « Aménager le poste » dessine son tableau de bord, et « Exporter » la partage avec d'autres joueurs."),

        new("colonie", "Fonder une colonie",
            "Sur la Lune avec le rover Mule : poser le module de fondation, fonder la colonie, la raccorder à un stock, à un réacteur et à une usine (nouvelle partie bac à sable).",
            ColonySite,
            [
                new("La fenêtre Surface (F3) est ouverte sur l'onglet Construire. Dans la liste, catégorie Colonie, choisis « Module de fondation Ancre », puis « Poser à la souris » : un fantôme suit le curseur. Clique sur le sol à 30 m environ devant le rover.",
                    g => Placed(g, "colonie_ancre")),
                new("La pose reste armée pour enchaîner les modules : clique « Terminer la pose ». Puis clique sur le bâtiment dans la scène : sa fiche s'ouvre (onglet Objets). Plus bas, dans « Gestion », donne un nom à la colonie et clique « Fonder ».",
                    g => FoundedColony(g) is not null),
                new("Une colonie a besoin de stocks. Onglet Construire : pose un « Conteneur de matériaux CX-10 » à 20 ou 30 m de la colonie (tuyaux et lignes font 60 m au plus). « Terminer la pose » arrête la pose en série.",
                    g => Placed(g, "conteneur_materiaux")),
                new("Relie-le à la colonie : en bas de l'onglet Construire, « Tuyau », puis clique le conteneur, puis la colonie. Les modules reliés par tuyaux mettent leurs stocks en commun.",
                    g => OnColonyNetwork(g, "conteneur_materiaux", LinkKind.Pipe)),
                new("De l'énergie, jour et nuit : pose un « Réacteur Kilopower KP-10 » (catégorie Énergie) à 30 m de la colonie, puis « Ligne électrique » : clique le réacteur, puis la colonie.",
                    g => OnColonyNetwork(g, "reacteur_kp10", LinkKind.Power)),
                new("Pour finir, une usine : pose une « Usine de matériaux U-1 » près du conteneur, et relie-la par un tuyau (ses ressources) et par une ligne électrique (son courant). Sa fiche, section Gestion, montre « courant : oui » et l'interrupteur de la machine.",
                    g => OnColonyNetwork(g, "usine_u1", LinkKind.Pipe) && OnColonyNetwork(g, "usine_u1", LinkKind.Power)),
            ],
            "Ta colonie tourne ! Il lui faut du régolithe et des métaux : une foreuse sur un rover ou une base, ou un rover automatique (fiche du rover, « Miner ici »). Ensuite : un dôme d'habitat pour accueillir des colons, une gare et des trains (onglet Carte). Ctrl+Z annule une pose ; en carrière, tout se paie en matériaux et se construit sur un chantier."),

        new("production", "Extraire et produire",
            "Une colonie lunaire est fondée : envoyer le rover Prospecteur forer, rapporter le minerai, et faire tourner l'usine (nouvelle partie bac à sable).",
            MiningSite,
            [
                new("Tu pilotes le Prospecteur (foreuse et benne). Ouvre la fenêtre Surface (F3), onglet Colonie : section « Rover automatique », clique « Miner ici ». (Plus tard, la carte des gisements, en bas du même onglet, permet de viser un meilleur site : « Miner à la cible ».)",
                    g => g.OnRoverJob(g.Vessel)),
                new("Le rover fore jusqu'à remplir sa benne, puis rentre décharger dans le conteneur de minerai de la colonie. Accélère le temps ({.}, {,} pour ralentir) : quelques heures de jeu.",
                    g => g.RoverJobs.TryGetValue(g.Vessel.Id, out var job) && job.Loads >= 1),
                new("L'usine U-1, reliée par tuyau au minerai et par ligne au courant, transforme régolithe et métaux en matériaux. Sa fiche (clic dessus) montre son état dans « Gestion → Machines ». Attends la première demi-tonne de matériaux.",
                    g => HomeMaterials(g) >= 500.0),
            ],
            "La chaîne tourne : minerai, usine, matériaux. Les matériaux paient les constructions en carrière ; un deuxième rover ou une foreuse fixe accélèrent l'extraction, et l'onglet Statistiques suit les débits."),

        new("rail", "Relier par le rail",
            "Relier une colonie lunaire à un avant-poste à 2 km : deux gares, une ligne posée depuis la carte, un dépôt et un train (nouvelle partie bac à sable).",
            RailSite,
            [
                new("Une colonie est au nord, l'avant-poste Est à 2 km. Fenêtre Surface (F3), onglet Construire, « Gares et dépôt » : pose une « Gare G-1 (quai) » à moins de 400 m de la colonie (à la souris).",
                    g => StationNear(g, _home) is not null),
                new("L'avant-poste est trop loin pour la souris : onglet Carte, outil « Poser une gare », clique près de l'avant-poste Est (à moins de 400 m) pour y poser la deuxième gare.",
                    g => StationNear(g, _outpost) is not null),
                new("Toujours sur la carte, outil « Choisir / relier » : clique la première gare puis la seconde, puis « Construire ce tracé ». La voie suit le relief (remblais, tunnels si besoin).",
                    LinkedStations),
                new("Les trains sortent d'un dépôt : pose un « Dépôt ferroviaire DF-1 » près de la première gare, puis relie-le à la voie (Construire → « Voie ferrée » : clique le dépôt, puis la gare).",
                    DepotOnLine),
                new("Clique le dépôt (sa fiche s'ouvre) : « Construire le train ». Onglet Trains, « Prendre les commandes » du nouveau train ; puis onglet Colonie, section Train : ajoute les deux gares (« + nom de la gare ») et coche « Navette automatique ».",
                    g => StationNear(g, _home) is { } a && StationNear(g, _outpost) is { } b && g.Trains.Values.Any(t => t.Stops.Contains(a.Id) && t.Stops.Contains(b.Id))),
            ],
            "La ligne est en service : le train fait la navette et transporte voyageurs et fret entre les gares. Onglet Voies : grande vitesse, démontage d'une partie de voie ; onglet Carte : outil « Mesurer » pour préparer les prochaines lignes."),
    ];
}

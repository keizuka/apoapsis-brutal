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
/// transfert vers la Lune, alunissage, conduite d'un rover, rentrée atmosphérique. Chacun prépare son vol, puis vérifie ses étapes une à une (deux fois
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
                new("Le LRV est posé sur la Lune. RCS coupé ({R} s'il est allumé), la flèche haut fait avancer et la flèche bas reculer.",
                    g => GroundSpeed(g.Vessel) > 2.0),
                new("Tourne avec {A} et {D} : les roues avant et arrière braquent. Doucement, la gravité lunaire est faible et un virage serré renverse le LRV. Fais un demi-tour.",
                    g => RoverTurn(g) > 150.0),
                new("Éloigne-toi de 200 m de ton point de départ.",
                    g => RoverDistance(g) > 200.0),
                new("Arrête-toi : freins ({F} maintenu, ou B) jusqu'à l'arrêt complet.",
                    g => GroundSpeed(g.Vessel) < 0.3),
            ],
            "Bien conduit ! Le LRV se déploie aussi depuis le module lunaire posé (apollo_lm_lrv, touche {J}) ; sur Mars, essaie Perseverance en Vol rapide."),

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
    ];
}

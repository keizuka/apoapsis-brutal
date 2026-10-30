using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Étape d'un tutoriel : une consigne et la condition qui la valide. Dans le texte, les
/// lettres et signes entre accolades ({W}, {Z}, {.}…) sont des touches à leur place QWERTY :
/// l'interface les remplace par celles du clavier du joueur (Z, Q, A… sur AZERTY).
/// </summary>
public sealed record TutorialStep(string Text, Func<Game, bool> Done);

/// <summary>Tutoriel guidé : une mise en place (vaisseau, lieu, cible), des étapes et le mot de la fin.</summary>
public sealed record Tutorial(string Id, string Title, string Summary, Func<Game, bool> Start, TutorialStep[] Steps, string Success);

/// <summary>
/// Tutoriels guidés pour débuter : première orbite, rendez-vous et amarrage,
/// alunissage. Chacun prépare son vol, puis vérifie ses étapes une à une (deux fois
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
    ];
}

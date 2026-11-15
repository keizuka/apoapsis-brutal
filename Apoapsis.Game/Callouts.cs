namespace Apoapsis.Game;

/// <summary>
/// Annonces de la salle de contrôle (voix du directeur de vol et du CAPCOM) : identifiant et texte.
/// Les voix sont enregistrées d'avance par tools/annonces.sh (espeak-ng, français) dans
/// Apoapsis.Editor/Annonces ; le jeu les passe entre deux bips Quindar, comme à la radio.
/// </summary>
public static class Callouts
{
    public static readonly (string Id, string Text)[] All =
    [
        ("go", "Tous les postes sont GO pour le lancement."),
        ("allumage", "Allumage."),
        ("decollage", "Décollage ! La tour est dégagée."),
        ("separation", "Séparation confirmée."),
        ("orbite", "Orbite atteinte. Beau travail."),
        ("alarme", "Alarme générale. On regarde ça."),
        ("alarme_ok", "Alarme acquittée, on continue."),
        ("contact", "Contact. Moteur coupé."),
        ("eruption", "Alerte éruption solaire. Tout le monde à l'abri."),
        ("tempete", "Tempête de poussière en approche."),
        ("panne", "On a une panne, une équipe s'en occupe."),
        ("train", "Le train entre en gare."),
        ("but", "La colonie est autonome. Félicitations à toute l'équipe."),
    ];

    public static string Text(string id) => All.FirstOrDefault(c => c.Id == id).Text ?? id;
}

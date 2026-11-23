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
        ("roulis", "Programme de roulis."),
        ("pleine_poussee", "Go pour pleine poussée."),
        ("go_tli", "Apollo 11, vous êtes GO pour l'injection translunaire."),
        ("go_loi", "Vous êtes GO pour l'insertion en orbite lunaire."),
        ("go_descente", "Vous êtes GO pour la descente motorisée."),
        ("aigle", "Houston, ici la base de la Tranquillité. L'Aigle a atterri."),
        ("petit_pas", "C'est un petit pas pour l'homme, un bond de géant pour l'humanité."),
        ("go_remontee", "Vous êtes GO pour la remontée."),
        ("amerrissage", "Amerrissage confirmé. Bienvenue à la maison."),
        ("godspeed", "Bonne chance, John Glenn."),
        ("arret_roues", "Arrêt des roues. Bienvenue à la maison, et félicitations pour une superbe mission."),
        ("probleme", "Houston, nous avons eu un problème."),
        ("poiekhali", "Poïékhali ! C'est parti !"),
    ];

    public static string Text(string id) => All.FirstOrDefault(c => c.Id == id).Text ?? id;
}

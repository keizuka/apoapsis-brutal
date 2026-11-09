using System.Globalization;
using Apoapsis.Agc;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Lecture en clair du DSKY : programme, demande en cours, registres décodés, voyants, quoi faire.</summary>
public sealed record DskyReading(string Program, string Display, IReadOnlyList<string> Registers,
    string Action, IReadOnlyList<string> Lamps);

/// <summary>
/// Guide du DSKY pour le joueur : traduit l'affichage (verbe, nom, registres aux unités et
/// virgules implicites du logiciel de vol) et dit quelle touche l'ordinateur attend ; prépare
/// aussi une poussée guidée P30 + P40 à partir du nœud de manœuvre du joueur.
/// </summary>
public static class DskyGuide
{
    private const double Ft = 0.3048;
    private const double Nmi = 1.852;

    /// <summary>Registre « +12345 » → valeur entière signée, ou null s'il est éteint.</summary>
    public static long? Value(string register)
    {
        var digits = register.Trim().TrimStart('+', '-');
        if (digits.Length != 5 || !digits.All(char.IsAsciiDigit))
            return null;
        var n = long.Parse(digits, CultureInfo.InvariantCulture);
        return register.TrimStart().StartsWith('-') ? -n : n;
    }

    private static string Num(double v, string format) => v.ToString(format, CultureInfo.GetCultureInfo("fr-FR"));

    /// <summary>« mmbss » (minutes, blanc, secondes) des registres de temps courts (N40, N44).</summary>
    private static string MinSec(string register)
    {
        var r = register.Trim();
        var sign = r.StartsWith('-') ? "-" : "";
        var d = r.TrimStart('+', '-');
        return d.Length == 5 ? $"{sign}{d[..2]} min {d[3..]} s" : register;
    }

    /// <summary>Libellés et décodage des registres R1..R3 des noms les plus utiles.</summary>
    private static string[]? Decode(string noun, string[] reg, bool commandModule)
    {
        string Feet(string label, int i)
        {
            if (Value(reg[i]) is not { } v)
                return $"{label} : éteint";
            var fts = v / 10.0;
            return $"{label} : {Num(fts, "0.0")} ft/s ({Num(fts * Ft, "0.0")} m/s)";
        }
        string Nm(string label, int i) => Value(reg[i]) is { } v
            ? $"{label} : {Num(v / 10.0, "0.0")} mille nautique ({Num(v / 10.0 * Nmi, "0")} km)" : $"{label} : éteint";
        string Deg(string label, int i) => Value(reg[i]) is { } v ? $"{label} : {Num(v / 100.0, "0.00")}°" : $"{label} : éteint";
        string Raw(string label, int i) => $"{label} : {reg[i].Trim()}";

        return noun switch
        {
            "33" or "34" or "36" or "65" => [
                Value(reg[0]) is { } h ? $"R1 heures : {h}" : Raw("R1 heures", 0),
                Value(reg[1]) is { } m ? $"R2 minutes : {m}" : Raw("R2 minutes", 1),
                Value(reg[2]) is { } cs ? $"R3 secondes : {Num(cs / 100.0, "0.00")}" : Raw("R3 secondes (x100)", 2)],
            "81" => [Feet("R1 ΔVX vers l'avant (prograde)", 0), Feet("R2 ΔVY hors du plan (anti-normale)", 1),
                Feet("R3 ΔVZ vers le bas (radial -)", 2)],
            "42" => [Nm("R1 apoapse après la poussée", 0), Nm("R2 périapse après la poussée", 1), Feet("R3 ΔV à donner", 2)],
            "44" => [Nm("R1 apoapse", 0), Nm("R2 périapse", 1), $"R3 temps de chute libre : {MinSec(reg[2])}"],
            "40" => [$"R1 temps avant l'allumage : {MinSec(reg[0])} (négatif = avant)", Feet("R2 VG, vitesse encore à gagner", 1),
                Feet("R3 ΔV déjà gagné", 2)],
            "85" => [Feet("R1 VG axe X (nez)", 0), Feet("R2 VG axe Y", 1), Feet("R3 VG axe Z", 2)],
            "18" => [Deg("R1 roulis visé", 0), Deg("R2 tangage visé", 1), Deg("R3 lacet visé", 2)],
            "20" => [Deg("R1 cardan extérieur (roulis)", 0), Deg("R2 cardan intérieur (tangage)", 1), Deg("R3 cardan milieu (lacet)", 2)],
            "22" => [Deg("R1 nouveau cardan extérieur", 0), Deg("R2 nouveau cardan intérieur", 1), Deg("R3 nouveau cardan milieu", 2)],
            "43" => [Deg("R1 latitude", 0), Deg("R2 longitude", 1), Nm("R3 altitude", 2)],
            "61" when commandModule => [Deg("R1 latitude visée", 0), Deg("R2 longitude visée", 1), Raw("R3", 2)],
            "09" => [.. Enumerable.Range(0, 3).Select(i => $"R{i + 1} alarme {reg[i].Trim()} : {Alarm(reg[i].Trim())}")],
            _ => null,
        };
    }

    /// <summary>Sens des codes d'alarme les plus courants (N09, octal).</summary>
    public static string Alarm(string code) => code.TrimStart('+', '-', ' ') switch
    {
        "" or "00000" => "aucune",
        "00210" => "la plateforme inertielle (IMU) n'est pas en marche",
        "00220" => "plateforme non alignée (pas de REFSMMAT) : demander une mise à jour au sol",
        "01201" or "01202" => "ordinateur surchargé : il a abandonné une tâche, sans gravité si ça ne dure pas",
        "01703" => "allumage trop proche : TIG repoussé, recharger P30 avec plus de marge",
        "00404" => "plateforme en position inutilisable pour l'alignement",
        "01426" => "plateforme à contrôler (P61) : PRO pour continuer",
        _ => "voir la documentation de l'AGC",
    };

    /// <summary>Lecture complète du DSKY, avec la touche attendue.</summary>
    public static DskyReading Read(Dsky d, bool commandModule)
    {
        var r = ChecklistRunner.ReferenceFor(commandModule);
        string Name(IReadOnlyList<(string Code, string Name)> list, string code) =>
            list.FirstOrDefault(p => p.Code == code).Name ?? "";

        var prog = d.Prog.Trim();
        var program = prog.Length == 0 ? "Aucun programme affiché"
            : $"P{prog} : {(Name(r.Programs, "P" + prog) is { Length: > 0 } pn ? pn : "programme")}";
        var verb = d.Verb.Trim();
        var noun = d.Noun.Trim();
        var display = verb.Length == 0 ? "" : $"VERB {verb} ({Name(r.Verbs, "V" + verb)}) - NOUN {noun} ({Name(r.Nouns, "N" + noun)})";

        var reg = new[] { d.Register(0), d.Register(1), d.Register(2) };
        IReadOnlyList<string> registers = Decode(noun, reg, commandModule)
            ?? [.. reg.Select((x, i) => x.Trim().Length > 0 ? $"R{i + 1} : {x.Trim()}" : "").Where(x => x.Length > 0)];

        var action = Action(d, verb, noun, reg);

        var lamps = new List<string>();
        if (d.OprErr)
            lamps.Add("OPR ERR : touche refusée. RSET pour l'éteindre, puis recommencer la saisie.");
        if (d.ProgAlarm)
            lamps.Add("PROG : alarme du programme. VERB 05 NOUN 09 ENTR pour lire le code, RSET pour l'éteindre.");
        if (d.KeyRel)
            lamps.Add("KEY REL : l'ordinateur veut afficher quelque chose ; KEY REL pour lui rendre le DSKY.");
        if (d.UplinkActy)
            lamps.Add("UPLINK ACTY : le sol est en train d'écrire dans l'ordinateur, ne rien taper.");
        if (d.GimbalLock)
            lamps.Add("GIMBAL LOCK : cardan milieu trop près de 90° : la plateforme risque de se bloquer, tourner le vaisseau.");
        if (d.NoAtt)
            lamps.Add("NO ATT : pas de référence d'attitude (plateforme éteinte ou en alignement).");
        if (d.Restart)
            lamps.Add("RESTART : l'ordinateur a redémarré ; RSET pour éteindre le voyant.");
        if (d.Temp)
            lamps.Add("TEMP : température de la plateforme hors limites.");
        return new DskyReading(program, display, registers, action, lamps);
    }

    private static string Action(Dsky d, string verb, string noun, string[] reg)
    {
        if (!d.Flashing)
            return verb switch
            {
                "16" => "Affichage qui se met à jour tout seul : rien à taper, surveiller.",
                "" => "DSKY au repos : VERB 37 ENTR puis un numéro de programme pour en lancer un.",
                _ => "Rien n'est demandé : l'ordinateur travaille ou affiche une information.",
            };
        return verb switch
        {
            "21" or "22" or "23" or "24" or "25" =>
                "Saisie en cours : tape + ou -, puis 5 chiffres, puis ENTR pour chaque registre (CLR efface une erreur).",
            "37" => "Choix d'un programme : 2 chiffres puis ENTR (00 = repos, 30 = préparer une poussée, 40 = poussée SPS).",
            "99" => "Autorisation d'allumage : PRO pour laisser le moteur s'allumer. Pour abandonner : VERB 34 ENTR.",
            "50" => noun switch
            {
                "18" => "Orientation demandée : PRO et l'ordinateur tourne le vaisseau lui-même (CMC MODE sur AUTO). "
                    + "Quand l'attitude est bonne et que V50N18 revient : ENTR pour l'accepter.",
                "25" => reg[0].Trim().TrimStart('+') switch
                {
                    "00204" => "Test des cardans du SPS proposé : PRO pour le faire.",
                    "00062" => "Séparer le module de service, puis PRO.",
                    var c => $"Action demandée (code {c}) : la faire, puis PRO.",
                },
                _ => "L'ordinateur demande une action à l'équipage : la faire, puis PRO.",
            },
            "05" when noun == "09" => "Codes d'alarme affichés : PRO pour continuer, RSET pour éteindre le voyant.",
            "04" or "05" or "06" =>
                "L'ordinateur montre des valeurs à vérifier : PRO pour les accepter. Pour les changer : VERB 25 ENTR "
                + "(VERB 21, 22 ou 23 pour un seul registre), puis + ou -, 5 chiffres, ENTR.",
            _ => "Réponse attendue : PRO pour continuer.",
        };
    }

    /// <summary>
    /// Poussée guidée pour le prochain nœud de manœuvre : P30 (heure et ΔV chargés touche par
    /// touche, valeurs calculées pour le joueur) puis la procédure P40 du véhicule. Null sans
    /// ordinateur Apollo ou sans nœud à venir.
    /// </summary>
    public static Checklist? BurnProcedure(Game game)
    {
        if (game.Apollo is not { } agc || NextNode(game) is not { } node)
            return null;
        var (tig, lv) = MissionControl.P30Registers(agc.ClockCentiseconds, node.Ut - game.System.Ut, node.Dv);
        var vehicle = agc.CommandModule ? "CSM" : "LM";
        var lead = node.Ut - game.System.Ut;
        static string R(string[] v) => string.Join(" ", v);

        List<ChecklistStep> steps =
        [
            Keys($"Lancer P30 (préparer une poussée) : VERB 37 ENTR 30 ENTR. Le DSKY affiche alors V06N33 qui clignote : "
                + $"l'heure d'allumage.", "V37E30E", "30"),
            Keys($"Charger l'heure d'allumage (horloge de l'ordinateur) : VERB 25 ENTR, puis heures, minutes, secondes x100, "
                + $"chacun suivi d'ENTR. Ici {R(tig)} = {Value(tig[0])} h {Value(tig[1])} min "
                + $"{Num((Value(tig[2]) ?? 0) / 100.0, "0.00")} s, soit dans {Num(lead / 60.0, "0.0")} min.",
                $"V25E{tig[0]}E{tig[1]}E{tig[2]}E", "30"),
            Keys("Heure vérifiée : PRO. Le DSKY passe à V06N81 : le ΔV.", "P", "30"),
            Keys($"Charger le ΔV en dixièmes de pied/s (repère local) : VERB 25 ENTR, puis X (vers l'avant), Y (hors plan), "
                + $"Z (vers le bas), chacun suivi d'ENTR. Ici {R(lv)} : {Num(node.Dv.X, "0.0")} m/s prograde, "
                + $"{Num(node.Dv.Y, "0.0")} m/s normale, {Num(node.Dv.Z, "0.0")} m/s radiale.",
                $"V25E{lv[0]}E{lv[1]}E{lv[2]}E", "30"),
            Keys("ΔV vérifié : PRO. V06N42 montre l'apoapse et le périapse après la poussée (en milles nautiques).", "P", "30"),
            Keys("Orbite prévue vérifiée : PRO. P30 est terminé, la poussée est en mémoire.", "P", null),
        ];
        if (ChecklistRunner.ForProgram("P40", vehicle) is { } p40)
            steps.AddRange(p40.Steps);
        return new Checklist("poussee", $"Poussée guidée : {Num(node.Total, "0.0")} m/s (P30 + P40)", "Programme", steps, vehicle,
            "", "Charge le nœud de manœuvre dans l'ordinateur (P30) puis exécute la poussée guidée (P40).");

        static ChecklistStep Keys(string text, string keys, string? prog) => new(text, null, null, null, 1, keys, prog, false);
    }

    /// <summary>Premier nœud de manœuvre encore à venir.</summary>
    public static ManeuverNode? NextNode(Game game) =>
        game.Maneuvers.Nodes.Where(n => n.Ut > game.System.Ut).OrderBy(n => n.Ut).FirstOrDefault();
}

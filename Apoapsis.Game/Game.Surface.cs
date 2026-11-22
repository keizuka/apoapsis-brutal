using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Éditeur de surface : pièces qui se posent seules au sol (modules de colonie, énergie, support de vie,
/// gares, dépôt), structures posées sur un astre, déplacement, rotation et démolition, lignes de chemin
/// de fer et suppression d'une partie d'une voie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Catégories du catalogue dont les pièces se posent seules au sol.</summary>
    public static readonly string[] GroundCategories = ["Colonie", "Énergie", "Support de vie"];

    /// <summary>La pièce se pose seule au sol (ni radiale, ni d'une autre catégorie).</summary>
    public static bool Groundable(Part p) =>
        !p.Radial && !p.Hidden && (GroundCategories.Contains(p.Category) || p.Module("rail_station") is not null);

    /// <summary>Pièces posables au sol, par catégorie puis par nom.</summary>
    public IEnumerable<Part> GroundParts() =>
        Catalog.Templates.Values.Where(Groundable).OrderBy(p => Array.IndexOf(GroundCategories, p.Category) is var i && i < 0 ? 99 : i).ThenBy(p => p.Name);

    /// <summary>
    /// Pose une pièce seule au sol (gare : <see cref="BuildStation"/>) au point visé, cap <paramref name="heading"/> ;
    /// "" ou la raison du refus. En carrière, payée en matériaux et soumise à la recherche ; en bac à sable
    /// (colonies sans coût), gratuite. <paramref name="fromMap"/> : portée de la carte (300 km des gares et colonies).
    /// </summary>
    public string PlaceStructure(Part part, string name, DVec3 ground, double heading, bool fromMap = false)
    {
        if (part.Module("rail_station") is not null)
            return BuildStation(part, name, ground, heading, fromMap);
        if (!Groundable(part))
            return $"{part.Name} ne se pose pas seule au sol.";
        if (TechOf(part.Id) is { } tech && !Researched(tech.Id))
            return $"Il faut d'abord la recherche « {tech.Name} » (fenêtre Recherche).";
        if (!Unlocked(part))
            return $"{part.Name} n'est pas encore débloquée.";
        if (PlacementProblem(part, ground, fromMap) is { Length: > 0 } problem)
            return problem;
        if (PaysColonies)
        {
            var group = ConstructionSupply();
            if (ColonyEconomy.Available(group, Resources.Materials) < part.DryMass)
                return $"Matériaux insuffisants : {part.DryMass / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, part.DryMass);
        }
        var craft = Craft.ParseOrThrow($$"""
            {"id": "module", "name": "Module", "version": 2, "parts": [
              {"part": "{{part.Id}}", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
            """);
        var body = Vessel.RefBody;
        var module = Vessel.FromCraft(craft, Catalog) ?? throw new InvalidOperationException("pièce introuvable au catalogue");
        module.Name = string.IsNullOrWhiteSpace(name) ? part.Name : name.Trim();
        module.RefBody = body;
        module.Ground = GroundFor(body);
        module.Ut = System.Ut;
        module.CurrentStage = -1;
        module.Attitude = StationAttitude(body, ground, heading);
        PlaceOnGround(module, ground);
        Others.Add(module);
        if (PaysColonies)
            StartWorksite(module);
        Log($"Posé : {module.Name} ({part.Name})");
        return "";
    }

    /// <summary>
    /// Vitrine (captures) : pose gratuitement un exemplaire de chaque pièce qui a un bâtiment au sol, en grille de
    /// 26 m au nord du vaisseau (5 par rangée, la première à 40 m) ; renvoie une ligne par pièce (nom et position).
    /// Façades tournées vers le vaisseau (au sud). <paramref name="only"/> : cette pièce seule, à 18 m au nord (gros plan).
    /// </summary>
    public List<string> Showcase(string? only = null)
    {
        if (only == "colonie")
            return ShowcaseColony();
        var lines = new List<string>();
        var free = FreeColonies;
        FreeColonies = true;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var here = frame.ToBody(Vessel.Position);
        var (east, north) = Compass(here);
        var parts = GroundParts().Where(p => PartModel.ForGround(p) is not null && (only is null || p.Id == only)).ToList();
        for (var i = 0; i < parts.Count; i++)
        {
            var (col, row) = only is null ? (i % 5, i / 5) : (2, 0);
            var at = here + east * ((col - 2) * 26.0) + north * (only is null ? 40.0 + row * 26.0 : 18.0);
            var why = PlaceStructure(parts[i], "", at, 180.0);
            lines.Add(why.Length == 0 ? $"{parts[i].Id} : est {(col - 2) * 26.0:0} m, nord {40.0 + row * 26.0:0} m" : $"{parts[i].Id} : {why}");
        }
        FreeColonies = free;
        return lines;
    }

    /// <summary>
    /// Vitrine « colonie » : à 40 m au nord du vaisseau, l'Ancre fondée avec quatre colons, un conteneur et une usine
    /// reliés par tuyaux, un réacteur relié par une ligne ; façades vers le sud.
    /// </summary>
    private List<string> ShowcaseColony()
    {
        var free = FreeColonies;
        FreeColonies = true;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var here = frame.ToBody(Vessel.Position);
        var (east, north) = Compass(here);
        Vessel? Put(string id, double e, double n) =>
            PlaceStructure(Catalog.Templates[id], "", here + east * e + north * n, 180.0) is { Length: 0 } ? Others.Last() : null;
        var lines = new List<string>();
        if (Put("colonie_ancre", 0.0, 40.0) is { } anchor)
        {
            Found("Vitrine", anchor);
            foreach (var p in anchor.Parts.Where(p => p.CrewCapacity > 0))
                p.Crew = p.CrewCapacity;
            if (Put("conteneur_materiaux", 22.0, 40.0) is { } store)
                Link(store, anchor, LinkKind.Pipe);
            if (Put("usine_u1", 0.0, 66.0) is { } plant)
            {
                Link(plant, anchor, LinkKind.Pipe);
                Link(plant, anchor, LinkKind.Power);
            }
            if (Put("reacteur_kp10", -22.0, 40.0) is { } reactor)
                Link(reactor, anchor, LinkKind.Power);
            lines.Add($"colonie : {Structures().Count()} structures, {anchor.Parts.Sum(p => p.Crew)} colons");
        }
        FreeColonies = free;
        return lines;
    }

    /// <summary>Le plan est un train (il roule sur les voies : il sort d'un dépôt, pas du sol).</summary>
    public bool IsTrainCraft(Craft craft) =>
        craft.Parts.Any(cp => Catalog.Templates.GetValueOrDefault(cp.PartId)?.Module("train") is not null);

    /// <summary>
    /// Bac à sable : fait apparaître le véhicule <paramref name="craft"/> au point du sol visé, cap <paramref name="heading"/>
    /// (réservoirs pleins, équipage du plan), sans prendre ses commandes. "" ou la raison du refus.
    /// </summary>
    public string SpawnVehicle(Craft craft, DVec3 ground, double heading)
    {
        if (Career)
            return "En carrière, un véhicule se construit au chantier d'une colonie.";
        if (IsTrainCraft(craft))
            return "Un train sort d'un dépôt (onglet Trains).";
        if (OutOfReach(ground) is { Length: > 0 } far)
            return far;
        var body = Vessel.RefBody;
        var vessel = Vessel.FromCraft(craft, Catalog) ?? throw new InvalidOperationException("plan vide");
        vessel.RefBody = body;
        vessel.Ut = System.Ut;
        vessel.Ground = GroundFor(body);
        vessel.CurrentStage = vessel.MaxStage + 1;
        vessel.Rebuild();
        // Hangar (rover, avion) : +Y vers l'avant, +Z vers le haut ; atelier (fusée) : debout, +Y vers le haut.
        var frame = BodyFrame.At(body, System.Ut);
        var (east, north) = Compass(ground);
        var a = heading * Math.PI / 180.0;
        var forward = frame.ToInertial(east * Math.Cos(a) + north * Math.Sin(a));
        var up = frame.ToInertial(ground.Normalized());
        vessel.Attitude = craft.Editor == "hangar"
            ? DQuat.FromBasis(forward.Cross(up), forward, up).Normalized()
            : DQuat.FromBasis(forward, up, forward.Cross(up)).Normalized();
        PlaceOnGround(vessel, ground);
        Others.Add(vessel);
        Log($"Apparu : {vessel.Name}");
        return "";
    }

    /// <summary>Structures posées sur l'astre du vaisseau actif : tout vaisseau posé qui n'est ni un train, ni un débris, ni un piéton.</summary>
    public IEnumerable<Vessel> Structures() =>
        Others.Where(o => o.RefBody == Vessel.RefBody && o.Landed && !o.IsDebris && !OnTrack(o) && Locomotive(o) is null
                          && o.Parts is not [{ Id: "astronaute" }]);

    /// <summary>Nature d'une structure, pour la liste : gare, dépôt, véhicule, colonie, module.</summary>
    public static string Kind(Vessel v) =>
        IsDepot(v) ? "Dépôt" : StationPart(v) is not null ? "Gare"
        : v.Parts.Any(p => p.Module<WheelModule>() is not null) ? "Véhicule"
        : v.Parts.Any(p => p.Module<ColonyCoreModule>() is { Founded: true }) ? "Colonie"
        : v.Parts.Count > 1 ? "Base" : "Module";

    /// <summary>Direction locale de l'est et du nord en un point du corps (repère du corps).</summary>
    private static (DVec3 East, DVec3 North) Compass(DVec3 at)
    {
        var up = at.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        return (east, up.Cross(east));
    }

    /// <summary>
    /// Déplace une structure posée au point <paramref name="ground"/> et la tourne de <paramref name="turn"/> degrés
    /// autour de la verticale (sens trigonométrique vu du ciel) ; une gare emmène ses voies. "" ou la raison du refus.
    /// </summary>
    public string MoveStructure(Vessel v, DVec3 ground, double turn = 0.0, bool fromMap = false)
    {
        if (StationPart(v) is not null && v.Parts.Count == 1)
            return MoveStation(v, ground, StationHeading(v) + turn, fromMap);
        if (v == Vessel || !v.Landed || OnTrack(v) || IsCarried(v))
            return "Seule une structure posée (pas le vaisseau piloté) se déplace.";
        if (PlacementProblem(v.Parts[0], ground, fromMap, moving: v) is { Length: > 0 } problem && Arc(BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position), ground) > 0.5)
            return problem; // tourner sur place reste permis
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var oldUp = frame.ToInertial(frame.ToBody(v.Position).Normalized());
        var newUp = frame.ToInertial(ground.Normalized());
        // Même orientation par rapport au sol, tournée autour de la nouvelle verticale.
        v.Attitude = (DQuat.FromAxisAngle(newUp, turn * Math.PI / 180.0) * DQuat.FromTo(oldUp, newUp) * v.Attitude).Normalized();
        PlaceOnGround(v, ground);
        Log($"{v.Name} déplacé");
        return "";
    }

    /// <summary>Tourne une structure posée de <paramref name="turn"/> degrés sur place.</summary>
    public string RotateStructure(Vessel v, double turn) =>
        MoveStructure(v, BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position).Normalized() * v.Position.Length(), turn, fromMap: true);

    /// <summary>
    /// Démolit une structure posée : ses voies (et les aiguillages restés seuls), ses tuyaux, lignes et couloirs,
    /// sa mission de rover, ses arrêts dans les navettes. Les trains à son quai restent sur la voie. "" ou la raison du refus.
    /// </summary>
    public string Demolish(Vessel v)
    {
        if (v == Vessel)
            return "Impossible de démolir le vaisseau piloté.";
        if (!Others.Contains(v) || OnTrack(v))
            return "Ce n'est pas une structure posée.";
        if (Career && v.Parts.Sum(p => p.Crew) > 0)
            return $"{v.Name} a encore de l'équipage à bord."; // en bac à sable, on retire aussi un véhicule équipé
        foreach (var t in Tracks.Where(t => t.A == v.Id || t.B == v.Id).ToList())
            RemoveTrack(t);
        Links.RemoveAll(l => l.A == v.Id || l.B == v.Id);
        foreach (var carried in Carried.Where(kv => kv.Key == v.Id || kv.Value.Crane == v.Id).Select(kv => kv.Key).ToList())
            Carried.Remove(carried);
        RoverJobs.Remove(v.Id);
        foreach (var job in RoverJobs.Where(kv => kv.Value.Home == v.Id).Select(kv => kv.Key).ToList())
            RoverJobs.Remove(job);
        foreach (var s in Trains.Values)
        {
            s.Stops.RemoveAll(id => id == v.Id);
            if (s.Service == v.Id)
                s.Service = null;
            s.NextStop = s.Stops.Count == 0 ? 0 : s.NextStop % s.Stops.Count;
        }
        Life.Remove(v.Id);
        Worksites.Remove(v.Id);
        PanelDust.Remove(v.Id);
        Others.Remove(v);
        if (PlannedLink is { } plan && (plan.From == v.Id || plan.To == v.Id))
            PlannedLink = null;
        Log($"{v.Name} démoli");
        return "";
    }

    /// <summary>
    /// Lignes du réseau : tronçons consécutifs entre deux gares (ou aiguillages à plus de deux voies, ou bouts
    /// de voie), à travers les jalons ; chaque ligne une fois, dans l'ordre du parcours.
    /// </summary>
    public List<List<Track>> TrackLines()
    {
        var lines = new List<List<Track>>();
        var seen = new HashSet<string>();
        bool Through(string node) => IsJunction(node) && TracksAt(node).Count == 2;
        foreach (var start in Tracks.Where(t => t.Body == Vessel.RefBody.Id))
        {
            if (seen.Contains(start.Id))
                continue;
            // Remonte vers le bout A jusqu'au bout de la ligne, puis la parcourt jusqu'à l'autre bout.
            var (t, outer) = (start, start.A);
            for (var guard = 0; guard < 10_000 && Through(outer); guard++)
            {
                var previous = TracksAt(outer).First(x => x != t);
                if (previous == start)
                    break; // boucle fermée
                (t, outer) = (previous, previous.Other(outer));
            }
            var line = new List<Track>();
            var from = outer;
            for (var guard = 0; guard < 10_000; guard++)
            {
                line.Add(t);
                seen.Add(t.Id);
                var next = t.Other(from);
                if (!Through(next) || TracksAt(next).First(x => x != t) is var following && seen.Contains(following.Id))
                    break;
                (t, from) = (following, next);
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>Supprime toute une ligne (ses tronçons et jalons).</summary>
    public void RemoveLine(IEnumerable<Track> line)
    {
        foreach (var t in line.ToList())
            RemoveTrack(t);
    }

    /// <summary>Passe une ligne en grande vitesse ou en ligne normale (même tracé).</summary>
    public void SetHighSpeed(IEnumerable<Track> line, bool highSpeed)
    {
        foreach (var t in line.ToList())
            if (Tracks.IndexOf(t) is var i && i >= 0)
                Tracks[i] = t with { HighSpeed = highSpeed };
        Log(highSpeed ? "Ligne passée à grande vitesse" : "Ligne repassée en ligne normale");
    }

    /// <summary>
    /// Démonte la partie d'un tronçon entre les abscisses <paramref name="s0"/> et <paramref name="s1"/> (m depuis le
    /// bout A) : coupe aux deux points (bouts de voie), puis retire le morceau du milieu. "" ou la raison du refus.
    /// </summary>
    public string RemoveTrackPart(Track track, double s0, double s1)
    {
        if (!Tracks.Contains(track))
            return "Voie introuvable.";
        (s0, s1) = (Math.Min(s0, s1), Math.Max(s0, s1));
        if (s1 - s0 < 5.0)
            return "Partie trop courte (5 m au moins).";
        if (Trains.Values.Any(s => s.Track == track.Id && s.S >= s0 - 20.0 && s.S <= s1 + 20.0))
            return "Un train est sur cette partie de la voie.";
        // Assez près d'un bout : on retire jusqu'au bout plutôt que de laisser un moignon.
        var (toA, toB) = (s0 < 20.0, s1 > track.Length - 20.0);
        if (toA && toB)
        {
            RemoveTrack(track);
            return "";
        }
        var current = track;
        if (!toB)
        {
            SplitAt(current, s1, $"Bout de voie {Junctions.Count + 1}");
            current = Tracks.First(t => t.Id == track.Id); // la première moitié garde l'identifiant
        }
        if (!toA)
        {
            SplitAt(current, s0, $"Bout de voie {Junctions.Count + 1}");
            // La moitié de A garde l'identifiant ; le morceau à retirer est celui qui part de la coupure en s0.
            var cut = Tracks.First(t => t.Id == track.Id).B;
            current = Tracks.First(t => t.A == cut && t.Id != track.Id);
        }
        RemoveTrack(current);
        Log($"Partie de voie démontée ({s1 - s0:0} m)");
        return "";
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Apoapsis.Core;

/// <summary>
/// Pièce dessinée par le joueur (éditeur de pièces) : rôle, profil de révolution, dimensions,
/// verrière d'avion, couleur. Elle s'enregistre en JSON au format des pièces du jeu (avec
/// <c>"custom": true</c> et le dessin d'origine sous <c>"editor"</c>) dans
/// <see cref="Folder"/> ; son identifiant commence toujours par <see cref="Prefix"/>, si bien
/// qu'aucune pièce du jeu ne peut être remplacée.
/// </summary>
public sealed class PartDesign
{
    public const string Prefix = "perso_";
    public const string Category = "Mes pièces";

    public static readonly string[] Roles = ["capsule", "cockpit", "reservoir", "structure"];
    public static readonly string[] RoleNames = ["Capsule", "Cockpit d'avion", "Réservoir", "Structure"];

    /// <summary>Rôle des moteurs (éditeur de moteurs), à part des rôles de l'éditeur de pièces.</summary>
    public const string EngineRole = "moteur";

    public static string RoleName(string role) => role == EngineRole ? "Moteur" : RoleNames[Math.Max(0, Array.IndexOf(Roles, role))];

    /// <summary>Profils prêts à l'emploi : nom affiché et points (rayon 0…1, hauteur −0,5…+0,5, du bas vers le haut).</summary>
    public static readonly (string Id, string Name, (double R, double Y)[] Points)[] Presets =
    [
        ("cylindre", "Cylindre", [(1.0, -0.5), (1.0, 0.5)]),
        ("cone", "Cône", [(1.0, -0.5), (0.35, 0.5)]),
        ("capsule", "Capsule à bouclier", [(0.92, -0.5), (1.0, -0.44), (0.82, -0.1), (0.55, 0.3), (0.32, 0.42), (0.3, 0.5)]),
        ("ogive", "Ogive", [(1.0, -0.5), (0.97, -0.2), (0.86, 0.05), (0.66, 0.25), (0.4, 0.4), (0.06, 0.5)]),
        ("nez", "Nez d'avion", [(1.0, -0.5), (1.0, -0.1), (0.9, 0.12), (0.7, 0.3), (0.42, 0.44), (0.08, 0.5)]),
        ("adaptateur", "Adaptateur", [(1.0, -0.5), (1.0, -0.42), (0.6, 0.42), (0.6, 0.5)]),
    ];

    public string Id = "";
    public string Name = "Nouvelle pièce";
    public string Description = "";
    public string Role = "capsule";

    /// <summary>Profil normalisé (rayon 0…1 du diamètre, hauteur −0,5…+0,5), du bas vers le haut.</summary>
    public List<(double R, double Y)> Profile = [.. Presets[2].Points];

    /// <summary>Diamètre au plus large (m) et hauteur (m).</summary>
    public double Diameter = 2.4, Height = 2.6;

    /// <summary>Cockpit d'avion : hauteur de la section / largeur (1 = rond, &lt; 1 aplati).</summary>
    public double Flatten = 1.0;

    /// <summary>Verrière (cockpit d'avion) : centre le long de la pièce (0 bas … 1 haut), longueur et hauteur (m).</summary>
    public double CanopyAt = 0.45, CanopyLength = 1.6, CanopyHeight = 0.45;

    /// <summary>Places (capsule, cockpit).</summary>
    public int Seats = 1;

    public float R = 0.86f, G = 0.87f, B = 0.88f;
    public bool Metal;

    // ---- Contenu (phase 2)

    /// <summary>Capsule, cockpit : vivres (jours pour tout l'équipage) et batterie (Wh).</summary>
    public int LifeDays = 14;
    public double Battery = 3000.0;

    /// <summary>Capsule : bouclier thermique ablatif au fond, épaisseur (cm).</summary>
    public bool HeatShield = true;
    public double ShieldThickness = 3.0;

    /// <summary>Capsule, cockpit : parachute intégré (taille calculée pour ~7 m/s à l'arrivée).</summary>
    public bool Parachute = true;

    /// <summary>Capsule, cockpit : blocs RCS et leur monergol (kg).</summary>
    public bool Rcs = true;
    public double RcsPropellant = 40.0;

    /// <summary>Capsule, cockpit : poste aménagé dans l'éditeur de poste (planche <see cref="DeckId"/>).</summary>
    public bool HasDeck;

    /// <summary>
    /// Capsule, cockpit : intérieur modélisé d'une pièce du jeu repris tel quel (« capsules/friendship7 »…),
    /// en lecture seule ; vide = poste générique ou aménagé (<see cref="HasDeck"/>).
    /// </summary>
    public string Interior = "";

    /// <summary>Identifiant de la planche de la pièce : perso/ + identifiant de la pièce.</summary>
    public string DeckId => "perso/" + Id;

    /// <summary>Dossier des planches des pièces du joueur.</summary>
    public static string DeckFolder => Path.Combine(Folder, "postes");

    public string DeckPath => Path.Combine(DeckFolder, Id + ".json");

    /// <summary>Réservoir : ergols (<see cref="Propellants"/>).</summary>
    public string Fuel = "kerolox";

    /// <summary>Ergols d'un réservoir : nom, masse volumique moyenne (kg/m³), masse à vide / ergols.</summary>
    public static readonly (string Id, string Name, double Density, double DryFraction)[] Propellants =
    [
        ("kerolox", "LOX / kérosène", 1030.0, 0.06),
        ("hydrolox", "LOX / hydrogène", 360.0, 0.12),
        ("methalox", "LOX / méthane", 830.0, 0.08),
        ("hypergolique", "Hypergoliques (N2O4 / UDMH)", 1180.0, 0.07),
        ("monergol", "Monergol (hydrazine, RCS)", 1010.0, 0.10),
        ("kerosene", "Kérosène seul (réacteurs)", 800.0, 0.06),
    ];

    public const double MinDiameter = 0.3, MaxDiameter = 10.0, MinHeight = 0.2, MaxHeight = 30.0;

    public bool Crewed => Role is "capsule" or "cockpit";

    /// <summary>Dossier des pièces du joueur (<see cref="DataPaths.UserData"/>/apoapsis-brutal/pieces).</summary>
    public static string Folder => FolderOverride ?? Path.Combine(DataPaths.UserData, "apoapsis-brutal", "pieces");

    /// <summary>Autre dossier des pièces du joueur (tests).</summary>
    public static string? FolderOverride;

    public static string PathOf(string id) => Path.Combine(Folder, id + ".json");

    /// <summary>Identifiant libre tiré du nom : perso_ + nom simplifié (+ numéro si déjà pris).</summary>
    public static string NewId(string name, Func<string, bool> taken)
    {
        var slug = new string(name.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '-')
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        if (slug.Length == 0)
            slug = "piece";
        if (slug.Length > 32)
            slug = slug[..32];
        var id = Prefix + slug;
        for (var i = 2; taken(id); i++)
            id = $"{Prefix}{slug}_{i}";
        return id;
    }

    /// <summary>Remet les valeurs dans leurs bornes et le profil en ordre (au moins deux points, du bas vers le haut).</summary>
    public void Clamp()
    {
        if (!Roles.Contains(Role) && Role != EngineRole)
            Role = "structure";
        ClampEngine();
        Diameter = Math.Clamp(Diameter, MinDiameter, MaxDiameter);
        Height = Math.Clamp(Height, MinHeight, MaxHeight);
        Flatten = Math.Clamp(Flatten, 0.5, 1.0);
        CanopyAt = Math.Clamp(CanopyAt, 0.1, 0.9);
        CanopyLength = Math.Clamp(CanopyLength, 0.6, Math.Max(0.6, Height * 0.9));
        CanopyHeight = Math.Clamp(CanopyHeight, 0.2, 1.2);
        Seats = Math.Clamp(Seats, 1, Role == "cockpit" ? 2 : 7);
        if (!Crewed)
            Interior = "";
        HasDeck &= Crewed && Interior.Length == 0;
        LifeDays = Math.Clamp(LifeDays, 1, 90);
        Battery = Math.Clamp(Battery, 200.0, 50_000.0);
        ShieldThickness = Math.Clamp(ShieldThickness, 1.0, 10.0);
        RcsPropellant = Math.Clamp(RcsPropellant, 5.0, 500.0);
        if (!Propellants.Any(p => p.Id == Fuel))
            Fuel = "kerolox";
        if (Role != "capsule")
            HeatShield = false;
        Profile = [.. Profile.Select(p => (Math.Clamp(p.R, 0.0, 1.0), Math.Clamp(p.Y, -0.5, 0.5))).OrderBy(p => p.Item2)];
        if (Profile.Count < 2)
            Profile = [.. Presets[0].Points];
        // Le point le plus large fait le diamètre annoncé.
        var max = Profile.Max(p => p.R);
        if (max > 1e-6 && Math.Abs(max - 1.0) > 1e-9)
            Profile = [.. Profile.Select(p => (p.R / max, p.Y))];
    }

    /// <summary>Rayon (m) à une hauteur relative −0,5…+0,5, interpolé le long du profil.</summary>
    public double RadiusAt(double y)
    {
        var r = Diameter * 0.5;
        if (y <= Profile[0].Y)
            return Profile[0].R * r;
        for (var i = 1; i < Profile.Count; i++)
            if (y <= Profile[i].Y)
            {
                var (a, b) = (Profile[i - 1], Profile[i]);
                var t = b.Y - a.Y > 1e-9 ? (y - a.Y) / (b.Y - a.Y) : 1.0;
                return (a.R + (b.R - a.R) * t) * r;
            }
        return Profile[^1].R * r;
    }

    // ------------------------------------------------------------------ moteurs (phase 4)

    /// <summary>Moteur : épaisseur de la plaque de poussée (m) ; son diamètre est <see cref="Diameter"/>.</summary>
    public double PlateThickness = 0.3;

    /// <summary>Moteur : nombre de chambres et disposition (<see cref="Layouts"/>).</summary>
    public int EngineCount = 1;
    public string Layout = "centre";

    /// <summary>Moteur : poussée dans le vide de chaque chambre (kN), optimisation de la tuyère (sol / vide).</summary>
    public double EngineThrust = 900.0;
    public bool VacuumNozzle;

    /// <summary>Moteur : ergols et cycle (<see cref="EngineFuels"/>, <see cref="Cycles"/>).</summary>
    public string EngineFuel = "kerolox";
    public string Cycle = "generateur";

    /// <summary>Moteur : cardan, débattement (°), et s'il équipe toutes les chambres ou seulement celle du centre.</summary>
    public bool Gimbal = true;
    public double GimbalDeg = 5.0;
    public bool GimbalAll = true;

    public static readonly (string Id, string Name)[] Layouts =
    [
        ("centre", "Un seul, au centre"), ("anneau", "En anneau"), ("anneau_centre", "Anneau + centre"), ("grappe", "Grappe serrée"),
    ];

    public static readonly (string Id, string Name)[] EngineFuels =
    [
        ("kerolox", "LOX / kérosène"), ("hydrolox", "LOX / hydrogène"), ("methalox", "LOX / méthane"), ("hypergolique", "Hypergoliques"),
    ];

    /// <summary>Cycles : nom, poussée / poids d'une chambre (kérosène), écart d'Isp au cycle à générateur.</summary>
    public static readonly (string Id, string Name, double Twr, double IspBonus)[] Cycles =
    [
        ("pression", "Alimenté sous pression", 45.0, -0.08),
        ("generateur", "Générateur de gaz", 140.0, 0.0),
        ("expandeur", "Expandeur", 60.0, 0.04),
        ("etage", "Combustion étagée", 90.0, 0.07),
    ];

    /// <summary>Isp (s) au sol et dans le vide d'une tuyère optimisée au sol, cycle à générateur.</summary>
    private static (double Sl, double Vac) BaseIsp(string fuel) => fuel switch
    {
        "hydrolox" => (365.0, 425.0),
        "methalox" => (300.0, 330.0),
        "hypergolique" => (270.0, 300.0),
        _ => (282.0, 311.0),
    };

    /// <summary>Isp au sol et dans le vide : ergols, cycle, puis optimisation (vide : +8 % dans le vide, mauvais au sol).</summary>
    public (double Sl, double Vac) Isp
    {
        get
        {
            var (sl, vac) = BaseIsp(EngineFuel);
            var bonus = 1.0 + Cycles.First(c => c.Id == Cycle).IspBonus;
            (sl, vac) = (sl * bonus, vac * bonus);
            return VacuumNozzle ? (Math.Round(sl * 0.55), Math.Round(vac * 1.08)) : (Math.Round(sl), Math.Round(vac));
        }
    }

    /// <summary>Poussée totale dans le vide (kN) et au sol.</summary>
    public double TotalThrust => EngineThrust * EngineCount;
    public double TotalThrustSl => TotalThrust * Isp.Sl / Isp.Vac;

    /// <summary>Diamètre de sortie d'une tuyère (m) : poussée / (1 300 kN/m² au sol, 220 dans le vide).</summary>
    public double ExitDiameter => Math.Sqrt(EngineThrust / (VacuumNozzle ? 220.0 : 1300.0) * 4.0 / Math.PI);

    /// <summary>Longueur chambre + tuyère (m), sous la plaque.</summary>
    public double NozzleLength => ExitDiameter * (VacuumNozzle ? 2.2 : 1.5) + 0.3;

    /// <summary>Centres des chambres sur la plaque (x, z en m), selon la disposition.</summary>
    public List<(double X, double Z)> EngineLayout()
    {
        var list = new List<(double X, double Z)>();
        var plate = Diameter * 0.5;
        var exit = ExitDiameter * 0.5;
        void Ring(int n, double radius, double phase)
        {
            for (var i = 0; i < n; i++)
            {
                var a = phase + 2.0 * Math.PI * i / n;
                list.Add((Math.Cos(a) * radius, Math.Sin(a) * radius));
            }
        }
        switch (Layout)
        {
            case "anneau":
                Ring(EngineCount, Math.Max(plate - exit * 1.05, 0.0), Math.PI / 4.0);
                break;
            case "anneau_centre":
                list.Add((0.0, 0.0));
                Ring(EngineCount - 1, Math.Max(plate - exit * 1.05, 0.0), Math.PI / 4.0);
                break;
            case "grappe":
            {
                // Couronnes serrées autour du centre : 1, puis 6, 12, 18… chambres.
                var spacing = exit * 2.15;
                list.Add((0.0, 0.0));
                for (var k = 1; list.Count < EngineCount; k++)
                    Ring(Math.Min(6 * k, EngineCount - list.Count), k * spacing, 0.0);
                break;
            }
            default:
                list.Add((0.0, 0.0));
                break;
        }
        return list;
    }

    /// <summary>Problème de disposition (tuyères hors de la plaque ou qui se chevauchent), "" si tout tient.</summary>
    public string EngineProblem
    {
        get
        {
            if (Role != EngineRole)
                return "";
            var exit = ExitDiameter * 0.5;
            var layout = EngineLayout();
            if (layout.Any(e => Math.Sqrt(e.X * e.X + e.Z * e.Z) + exit > Diameter * 0.5 + 0.02))
                return "Les tuyères dépassent de la plaque : agrandis-la, ou réduis la poussée par moteur.";
            for (var i = 0; i < layout.Count; i++)
                for (var j = i + 1; j < layout.Count; j++)
                    if (Math.Sqrt(Math.Pow(layout[i].X - layout[j].X, 2) + Math.Pow(layout[i].Z - layout[j].Z, 2)) < exit * 2.02)
                        return "Les tuyères se chevauchent : moins de moteurs, moins de poussée, ou une plus grande plaque.";
            return "";
        }
    }

    /// <summary>Débattement effectif (°) : seules les chambres à cardan orientent la poussée.</summary>
    public double EffectiveGimbal
    {
        get
        {
            if (!Gimbal)
                return 0.0;
            // Sans chambre au centre (anneau), toutes les chambres pivotent.
            var moving = GimbalAll || Layout == "anneau" ? EngineCount : 1;
            return Math.Round(GimbalDeg * moving / Math.Max(EngineCount, 1), 3);
        }
    }

    /// <summary>Masse d'un moteur (kg) : plaque (structure) plus chambres (poussée / poids du cycle).</summary>
    private double EngineMass
    {
        get
        {
            var twr = Cycles.First(c => c.Id == Cycle).Twr * (EngineFuel == "hydrolox" ? 0.7 : 1.0) * (VacuumNozzle ? 0.8 : 1.0);
            var chambers = TotalThrust * 1000.0 / (twr * 9.80665);
            var plate = Math.PI * Math.Pow(Diameter * 0.5, 2) * PlateThickness * 180.0;
            return chambers + plate + (Gimbal ? EngineCount * 15.0 : 0.0);
        }
    }

    private string EngineSummary =>
        $"{EngineCount} moteur(s) {Cycles.First(c => c.Id == Cycle).Name.ToLowerInvariant()}, {EngineFuels.First(f => f.Id == EngineFuel).Name}, dessiné(s) dans l'éditeur de moteurs.";

    private void ClampEngine()
    {
        if (Role != EngineRole)
            return;
        if (!Layouts.Any(l => l.Id == Layout))
            Layout = "centre";
        if (!EngineFuels.Any(f => f.Id == EngineFuel))
            EngineFuel = "kerolox";
        if (!Cycles.Any(c => c.Id == Cycle))
            Cycle = "generateur";
        EngineCount = Layout switch
        {
            "centre" => 1,
            "anneau" => Math.Clamp(EngineCount, 2, 30),
            "anneau_centre" => Math.Clamp(EngineCount, 3, 31),
            _ => Math.Clamp(EngineCount, 1, 37),
        };
        PlateThickness = Math.Clamp(PlateThickness, 0.1, 1.0);
        EngineThrust = Math.Clamp(EngineThrust, 5.0, 8000.0);
        GimbalDeg = Math.Clamp(GimbalDeg, 0.5, 10.0);
        Height = PlateThickness + NozzleLength;
        Profile = [.. Presets[0].Points];
    }

    /// <summary>Volume intérieur (m³) et surface de la coque (m²), par tranches du profil.</summary>
    public (double Volume, double Area) Measure()
    {
        double volume = 0.0, area = 0.0;
        var r = Diameter * 0.5;
        var flatten = Role == "cockpit" ? Flatten : 1.0;
        for (var i = 1; i < Profile.Count; i++)
        {
            var (r0, r1) = (Profile[i - 1].R * r, Profile[i].R * r);
            var dh = (Profile[i].Y - Profile[i - 1].Y) * Height;
            volume += Math.PI * dh / 3.0 * (r0 * r0 + r0 * r1 + r1 * r1) * flatten;
            area += Math.PI * (r0 + r1) * Math.Sqrt(dh * dh + (r1 - r0) * (r1 - r0));
        }
        return (volume, area);
    }

    private (string Id, string Name, double Density, double DryFraction) FuelSpec => Propellants.First(p => p.Id == Fuel);

    /// <summary>Ergols d'un réservoir (kg) : 85 % du volume à la masse volumique des ergols choisis.</summary>
    public double Propellant => Role == "reservoir" ? Math.Round(Measure().Volume * 0.85 * FuelSpec.Density) : 0.0;

    /// <summary>Rayon du fond (m) : où se pose le bouclier.</summary>
    public double BottomRadius => Profile[0].R * Diameter * 0.5;

    /// <summary>Ablatif du bouclier (kg) : fond plein, épaisseur choisie, 1 500 kg/m³.</summary>
    public double Ablator => Role == "capsule" && HeatShield
        ? Math.Round(Math.PI * BottomRadius * BottomRadius * ShieldThickness * 0.01 * 1500.0) : 0.0;

    /// <summary>Surface du parachute principal (m²) : ~7 m/s au niveau de la mer pour la pièce seule.</summary>
    public double ChuteArea => Crewed && Parachute ? Math.Round(Math.Max(20.0, ShellMass * 0.27)) : 0.0;

    /// <summary>Masse de la coque et de l'équipement de base, sans les options.</summary>
    private double ShellMass
    {
        get
        {
            var (_, area) = Measure();
            return Role switch
            {
                "capsule" => area * 90.0 + Seats * 350.0,
                "cockpit" => area * 60.0 + Seats * 300.0,
                "reservoir" => Math.Max(area * 22.0, Propellant * FuelSpec.DryFraction),
                _ => area * 30.0,
            };
        }
    }

    /// <summary>Masse à vide (kg) : coque, plus bouclier, parachute, RCS (à sec) et batterie.</summary>
    public double DryMass
    {
        get
        {
            if (Role == EngineRole)
                return Math.Round(EngineMass);
            var mass = ShellMass;
            if (Crewed)
            {
                mass += Battery * 0.02;
                mass += ChuteArea * 0.27;
                if (Rcs)
                    mass += 20.0 + RcsPropellant * 0.3;
            }
            mass += Ablator * 1.2;
            return Math.Round(mass);
        }
    }

    /// <summary>Pièce du jeu (format parts/*.json) correspondant à ce dessin.</summary>
    public JsonObject ToJson()
    {
        Clamp();
        static JsonArray Arr(params double[] v) => [.. v.Select(x => (JsonNode)Math.Round(x, 4))];
        var radius = Diameter * 0.5;
        var top = Math.Max(Profile[^1].R * radius, 0.05);
        var json = new JsonObject
        {
            ["id"] = Id,
            ["name"] = Name,
            ["category"] = Category,
            ["description"] = Description.Length > 0 ? Description : Role == EngineRole ? EngineSummary : $"{RoleName(Role)} dessinée dans l'éditeur de pièces.",
            ["custom"] = true,
            ["mass"] = DryMass,
            ["height"] = Math.Round(Height, 4),
            ["radius"] = Math.Round(radius, 4),
            ["radius_top"] = Math.Round(top, 4),
            ["color"] = Arr(R, G, B),
            ["metallic"] = Metal ? 0.8 : 0.2,
            ["radial_profile"] = new JsonArray([.. Profile.Select(p => (JsonNode)Arr(p.R, p.Y))]),
            ["drag"] = Role == "cockpit" ? 0.12 : 0.3,
            ["max_temp"] = Role == "capsule" ? 1500 : 1300,
            ["crash_tolerance"] = Crewed ? 14 : 8,
        };
        var modules = new JsonArray();
        switch (Role)
        {
            case "capsule":
                json["crew_capacity"] = Seats;
                modules.Add(new JsonObject { ["type"] = "command", ["torque"] = 15.0 + 8.0 * Seats });
                modules.Add(new JsonObject { ["type"] = "cockpit", ["seats"] = Seats });
                if (HeatShield)
                {
                    modules.Add(new JsonObject { ["type"] = "heatshield", ["ablator"] = Ablator, ["ablate_temp"] = 700 });
                }
                break;
            case "cockpit":
            {
                json["crew_capacity"] = Seats;
                json["flatten"] = Math.Round(Flatten, 3);
                var cy = (CanopyAt - 0.5) * Height;
                json["canopy"] = Arr(cy, CanopyLength, CanopyHeight);
                // L'œil sous la verrière, un peu en arrière de son milieu.
                var eye = new DVec3(Seats > 1 ? -0.4 : 0.0, cy - CanopyLength * 0.12, RadiusAt(CanopyAt - 0.5) * Flatten + CanopyHeight * 0.25);
                modules.Add(new JsonObject { ["type"] = "command", ["torque"] = 10.0, ["plane"] = true });
                modules.Add(new JsonObject
                {
                    ["type"] = "cockpit", ["seats"] = Seats, ["style"] = "avion",
                    ["look"] = Arr(0, 1, 0.12), ["up"] = Arr(0, 0, 1), ["eye"] = Arr(eye.X, eye.Y, eye.Z),
                });
                break;
            }
            case "reservoir":
                // Le monergol nourrit le RCS (réserve commune) ; les autres, les moteurs.
                modules.Add(Fuel == "monergol"
                    ? new JsonObject { ["type"] = "rcs", ["thrust"] = 0.0, ["isp"] = 230, ["propellant"] = Propellant }
                    : new JsonObject { ["type"] = "tank", ["propellant"] = Propellant, ["fuel"] = Fuel });
                break;
        }
        if (Crewed)
        {
            // Planche aménagée par le joueur, ou intérieur modélisé d'une pièce du jeu.
            var cockpit = modules.OfType<JsonObject>().First(m => (string?)m["type"] == "cockpit");
            if (Interior.Length > 0)
                cockpit["deck"] = Interior;
            else if (HasDeck)
                cockpit["deck"] = DeckId;
            json["life_support_days"] = LifeDays;
            modules.Add(new JsonObject { ["type"] = "battery", ["capacity"] = Battery });
            if (Parachute)
                modules.Add(new JsonObject { ["type"] = "parachute", ["area"] = ChuteArea, ["drogue_area"] = Math.Round(ChuteArea * 0.06, 1) });
            if (Rcs)
                modules.Add(new JsonObject { ["type"] = "rcs", ["thrust"] = 0.45, ["isp"] = 230, ["propellant"] = RcsPropellant });
        }
        if (Role == EngineRole)
        {
            var (sl, vac) = Isp;
            modules.Add(new JsonObject
            {
                ["type"] = "engine", ["thrust_vac"] = Math.Round(TotalThrust, 1), ["isp_vac"] = vac, ["isp_sl"] = sl,
                ["gimbal"] = EffectiveGimbal, ["fuel"] = EngineFuel,
            });
            // Une flamme par tuyère, à la sortie (bas de la pièce) ; la plaque pour le dessin.
            var exit = ExitDiameter * 0.5;
            json["nozzles"] = new JsonArray([.. EngineLayout().Select(e => (JsonNode)Arr(e.X, -Height * 0.5, e.Z, exit))]);
            json["plate"] = Math.Round(PlateThickness, 3);
            json["max_temp"] = 2000;
            json.Remove("radial_profile");
        }
        json["modules"] = modules;
        json["editor"] = new JsonObject
        {
            ["role"] = Role, ["diameter"] = Diameter, ["height"] = Height, ["flatten"] = Flatten,
            ["canopy_at"] = CanopyAt, ["canopy_length"] = CanopyLength, ["canopy_height"] = CanopyHeight,
            ["seats"] = Seats, ["metal"] = Metal,
            ["life_days"] = LifeDays, ["battery"] = Battery, ["heatshield"] = HeatShield, ["shield_cm"] = ShieldThickness,
            ["parachute"] = Parachute, ["rcs"] = Rcs, ["rcs_propellant"] = RcsPropellant, ["fuel"] = Fuel, ["deck"] = HasDeck, ["interior"] = Interior,
            ["plate"] = PlateThickness, ["engines"] = EngineCount, ["layout"] = Layout, ["engine_thrust"] = EngineThrust,
            ["vacuum"] = VacuumNozzle, ["engine_fuel"] = EngineFuel, ["cycle"] = Cycle, ["gimbal"] = Gimbal,
            ["gimbal_deg"] = GimbalDeg, ["gimbal_all"] = GimbalAll,
            ["profile"] = new JsonArray([.. Profile.Select(p => (JsonNode)Arr(p.R, p.Y))]),
        };
        return json;
    }

    public string ToJsonText() => ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Dessin relu depuis le JSON d'une pièce perso (null si ce n'en est pas une).</summary>
    public static PartDesign? FromJson(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || o["editor"] is not JsonObject e)
                return null;
            if ((string?)e["role"] == StationDesign.Role)
                return null; // gare : StationDesign
            var id = (string?)o["id"] ?? "";
            if (!id.StartsWith(Prefix, StringComparison.Ordinal))
                return null;
            static double D(JsonNode? n, double fallback) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;
            static bool B(JsonNode? n, bool fallback) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
            var d = new PartDesign
            {
                Id = id,
                Name = (string?)o["name"] ?? "Pièce",
                Description = (string?)o["description"] ?? "",
                Role = (string?)e["role"] ?? "structure",
                Diameter = D(e["diameter"], 2.0),
                Height = D(e["height"], 2.0),
                Flatten = D(e["flatten"], 1.0),
                CanopyAt = D(e["canopy_at"], 0.45),
                CanopyLength = D(e["canopy_length"], 1.6),
                CanopyHeight = D(e["canopy_height"], 0.45),
                Seats = (int)D(e["seats"], 1),
                Metal = B(e["metal"], false),
                LifeDays = (int)D(e["life_days"], 14),
                Battery = D(e["battery"], 3000.0),
                HeatShield = B(e["heatshield"], true),
                ShieldThickness = D(e["shield_cm"], 3.0),
                Parachute = B(e["parachute"], true),
                Rcs = B(e["rcs"], true),
                RcsPropellant = D(e["rcs_propellant"], 40.0),
                Fuel = (string?)e["fuel"] ?? "kerolox",
                HasDeck = B(e["deck"], false),
                Interior = (string?)e["interior"] ?? "",
                PlateThickness = D(e["plate"], 0.3),
                EngineCount = (int)D(e["engines"], 1),
                Layout = (string?)e["layout"] ?? "centre",
                EngineThrust = D(e["engine_thrust"], 900.0),
                VacuumNozzle = B(e["vacuum"], false),
                EngineFuel = (string?)e["engine_fuel"] ?? "kerolox",
                Cycle = (string?)e["cycle"] ?? "generateur",
                Gimbal = B(e["gimbal"], true),
                GimbalDeg = D(e["gimbal_deg"], 5.0),
                GimbalAll = B(e["gimbal_all"], true),
            };
            if (o["color"] is JsonArray c && c.Count >= 3)
                (d.R, d.G, d.B) = ((float)D(c[0], 0.8), (float)D(c[1], 0.8), (float)D(c[2], 0.8));
            if (e["profile"] is JsonArray profile)
                d.Profile = [.. profile.OfType<JsonArray>().Where(p => p.Count >= 2).Select(p => (D(p[0], 1.0), D(p[1], 0.0)))];
            d.Clamp();
            return d;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public PartDesign Copy()
    {
        var c = (PartDesign)MemberwiseClone();
        c.Profile = [.. Profile];
        return c;
    }

    /// <summary>Dessins enregistrés du joueur, triés par nom.</summary>
    public static List<PartDesign> LoadAll()
    {
        var list = new List<PartDesign>();
        if (!Directory.Exists(Folder))
            return list;
        foreach (var file in Directory.EnumerateFiles(Folder, Prefix + "*.json"))
        {
            try
            {
                if (FromJson(File.ReadAllText(file)) is { } d)
                    list.Add(d);
            }
            catch (IOException)
            {
            }
        }
        return [.. list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Enregistre le dessin dans <see cref="Folder"/> ; renvoie le fichier écrit.</summary>
    public string Save()
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(Id);
        File.WriteAllText(path, ToJsonText());
        return path;
    }

    public static bool Delete(string id)
    {
        if (!id.StartsWith(Prefix, StringComparison.Ordinal) || !File.Exists(PathOf(id)))
            return false;
        File.Delete(PathOf(id));
        var deck = Path.Combine(DeckFolder, id + ".json");
        if (File.Exists(deck))
            File.Delete(deck);
        return true;
    }

    // ---------------------------------------------------------------- partage (phase 5)

    /// <summary>Dossier où l'éditeur exporte les pièces à partager (~/apoapsis-pieces).</summary>
    public static string ExportFolder => ExportOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "apoapsis-pieces");

    /// <summary>Autre dossier d'export (tests).</summary>
    public static string? ExportOverride;

    /// <summary>
    /// Exporte la pièce en un seul fichier : la pièce (format du jeu, dessin compris) et, si elle
    /// en a un, son poste aménagé sous « poste ». Renvoie le fichier écrit.
    /// </summary>
    public string Export(string? folder = null)
    {
        folder ??= ExportFolder;
        Directory.CreateDirectory(folder);
        var json = ToJson();
        if (HasDeck && File.Exists(DeckPath) && JsonNode.Parse(File.ReadAllText(DeckPath)) is JsonObject deck)
            json["poste"] = deck;
        var path = Path.Combine(folder, Id + ".json");
        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    /// <summary>
    /// Importe une pièce exportée (ou le JSON d'une pièce perso) dans le dossier du joueur. Une
    /// pièce au même identifiant mais différente reçoit un nouvel identifiant (rien n'est écrasé) ;
    /// son poste suit. Renvoie le dessin importé, null si le fichier n'est pas une pièce perso.
    /// </summary>
    public static PartDesign? Import(string path, Func<string, bool> taken)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        JsonObject? deck;
        try
        {
            deck = JsonNode.Parse(text)?["poste"] as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (FromJson(text) is not { } design)
            return null;
        var existing = File.Exists(PathOf(design.Id)) ? FromJson(File.ReadAllText(PathOf(design.Id))) : null;
        // Déjà là, à l'identique (pièce et poste) : rien à faire.
        if (existing is not null && SameDeck(existing, deck)
            && existing.Copy().WithDeck(false).ToJsonText() == design.Copy().WithDeck(false).ToJsonText())
            return existing;
        if (existing is not null || taken(design.Id))
            design.Id = NewId(design.Name, id => taken(id) || File.Exists(PathOf(id)));
        if (deck is not null)
        {
            design.HasDeck = true;
            deck["id"] = design.DeckId;
            Directory.CreateDirectory(DeckFolder);
            File.WriteAllText(design.DeckPath, deck.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        else
            design.HasDeck = false;
        design.Save();
        return design;
    }

    private PartDesign WithDeck(bool deck)
    {
        HasDeck = deck;
        return this;
    }

    /// <summary>Poste local de la pièce identique à celui du fichier (aucun des deux, ou le même contenu hors identifiant).</summary>
    private static bool SameDeck(PartDesign local, JsonObject? deck)
    {
        var mine = local.HasDeck && File.Exists(local.DeckPath) ? JsonNode.Parse(File.ReadAllText(local.DeckPath)) as JsonObject : null;
        if (mine is null || deck is null)
            return mine is null && deck is null;
        var (a, b) = ((JsonObject)mine.DeepClone(), (JsonObject)deck.DeepClone());
        a.Remove("id");
        b.Remove("id");
        return JsonNode.DeepEquals(a, b);
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Id} ({Role}, Ø{Diameter:0.##} × {Height:0.##} m)");
}

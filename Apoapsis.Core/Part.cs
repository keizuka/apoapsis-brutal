using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>
/// Gouverne découpée dans le modèle d'une autre pièce (élevons et direction de l'orbiteur,
/// dont le modèle est d'un seul tenant) : boîte de sélection dans le repère de la pièce,
/// charnière (A→B, à peu près selon X) et, quand <see cref="Chord"/> est positif, charnière
/// déduite du bord de fuite réel mesuré dans la boîte (recule de cette corde) le long de
/// <see cref="SpanAxis"/> (0 = X, 2 = Z) — utile quand le modèle n'est pas symétrique.
/// </summary>
public sealed record SurfaceCut(string Host, DVec3 Min, DVec3 Max, DVec3 HingeA, DVec3 HingeB);

/// <summary>
/// Une pièce de vaisseau, construite depuis <c>parts/*.json</c> : masse à vide,
/// dimensions, couleur et modules. Port de <c>core/parts/part.gd</c> sans la
/// partie aérodynamique (étape 4).
///
/// L'axe de la pièce est +Y (comme dans le jeu Godot) : le nez du vaisseau est
/// en +Y, les moteurs poussent vers +Y. <see cref="Position"/> est la position
/// dans le repère du vaisseau (origine = point le plus bas de la pile).
/// </summary>
public sealed class Part
{
    public string Id = "";
    public string Name = "";
    public string Category = "";
    public string Description = "";

    /// <summary>Masse à vide (kg).</summary>
    public double DryMass;

    public double Height = 1.0;
    public double Radius = 0.5;
    public double RadiusTop = 0.5;

    /// <summary>« cylinder », « box » ou « wing ».</summary>
    public string Shape = "cylinder";

    /// <summary>Dimensions d'une boîte (m).</summary>
    public double SizeX = 1.0, SizeY = 1.0, SizeZ = 1.0;

    /// <summary>Pièce radiale (s'attache sur le flanc d'une autre).</summary>
    public bool Radial;

    public float Cr = 0.8f, Cg = 0.8f, Cb = 0.8f;

    /// <summary>Apparence (modèle 3D) : couleur d'accent, motif, profil, métal, aile trapézoïdale.</summary>
    public float Ar = -1f, Ag, Ab;
    public string Pattern = "";
    public string Profile = "";
    /// <summary>Réglages du modèle (gare : longueur du quai, abri, bâtiment, stockage…), lus de « options ».</summary>
    public Dictionary<string, double> Options = [];
    /// <summary>Profil radial optionnel, couples (rayon normalisé, hauteur normalisée) de −0,5 à +0,5.</summary>
    public List<(double Radius, double Height)> RadialProfile = [];

    /// <summary>Pièce du joueur (éditeur de pièces, <see cref="PartDesign"/>) : dessinée d'après son profil.</summary>
    public bool Custom;
    /// <summary>Pièce perso : hauteur / largeur de la section (cockpit d'avion aplati).</summary>
    public double Flatten = 1.0;
    /// <summary>Pièce perso : verrière (centre le long de l'axe, longueur, hauteur en m), longueur 0 = aucune.</summary>
    public (double Y, double Length, double Height) Canopy;
    /// <summary>Moteur perso : épaisseur de la plaque de poussée (m) ; les chambres sont dans <see cref="Nozzles"/>.</summary>
    public double Plate;
    /// <summary>Pièce perso : son JSON d'origine, embarqué dans les plans, sauvegardes et messages réseau.</summary>
    public string? SourceJson;
    public double Metallic = 0.2;
    public double TipChord = -1.0;
    public double Sweep;

    /// <summary>Modèle glTF (data/models) qui remplace le dessin procédural : fichier, échelle, axes, décalage.</summary>
    /// <summary>Prix imposé (crédits) ; 0 = calculé par <see cref="PartCost"/>.</summary>
    public double Cost;

    public string ModelFile = "";
    /// <summary>Échelle du modèle, par axe : un nombre dans le JSON vaut pour les trois.</summary>
    public DVec3 ModelScale = DVec3.One;
    public DQuat ModelAxes = DQuat.Identity;
    public DVec3 ModelOffset;

    /// <summary>Tranche du modèle gardée (hauteur Y dans les unités du fichier) : un étage d'un lanceur entier.</summary>
    public (double Min, double Max)? ModelClip;

    /// <summary>Nœuds du fichier gardés, avec leurs descendants (vide : tout le fichier) : un étage
    /// d'un lanceur entier quand ses pièces s'emboîtent en hauteur (tuyères dans l'interétage).</summary>
    public string[] ModelNodes = [];

    /// <summary>Gouverne découpée dans le modèle d'une autre pièce (voir <see cref="Apoapsis.Core.SurfaceCut"/>).</summary>
    public SurfaceCut? ModelCut;

    /// <summary>Gouverne fendue en deux volets qui s'écartent en aérofrein (direction de l'orbiteur).</summary>
    public bool SpeedBrake;

    /// <summary>Articulations du modèle importé (tuyère orientable, antenne dépliable) : voir <see cref="ModelJoint"/>.</summary>
    public List<ModelJoint> ModelJoints = [];

    /// <summary>Modèles posés en plus du modèle principal (moteurs texturés) : voir <see cref="ModelAttachment"/>.</summary>
    public List<ModelAttachment> ModelAttachments = [];

    /// <summary>Tuyères pour les flammes (repère de la pièce) : sortie et rayon ; vide = celles du modèle procédural.</summary>
    public List<(DVec3 Exit, double Radius)> Nozzles = [];

    /// <summary>Pièce non dessinée : couverte par le modèle d'une autre (orbiteur entier sur son nez).</summary>
    public bool Hidden;

    /// <summary>Train rentré invisible (logé dans la coque d'une autre pièce : orbiteur).</summary>
    public bool HideRetracted;

    /// <summary>Places d'équipage (0 : sonde automatique, pilotable seulement avec une liaison).</summary>
    public int CrewCapacity;

    /// <summary>Astronautes à bord (plein au lancement ; les sorties extravéhiculaires le vident).</summary>
    public int Crew;

    // — Aérothermique (port de part.gd) —
    /// <summary>Cd axial, air venant du haut (nez).</summary>
    public double Drag = 0.5;

    /// <summary>Cd axial, air venant du bas (culot).</summary>
    public double DragBase = 0.9;

    /// <summary>Cd latéral (flanc).</summary>
    public double DragSide = 0.8;

    /// <summary>Corps émoussé : la pression sur le culot passe ce nombre de mètres plus haut (stabilité des capsules).</summary>
    public double BluntOffset;

    /// <summary>Finesse hypersonique du corps émoussé (portance / traînée), décentrage du centre de masse.</summary>
    public double LiftToDrag = Vessel.CapsuleLiftToDrag;

    /// <summary>Température au-delà de laquelle la pièce est détruite (K).</summary>
    public double MaxTemp = 1300.0;

    /// <summary>Masse de peau qui chauffe (kg/m²).</summary>
    public double SkinMass = 15.0;

    /// <summary>Vitesse d'impact supportée (m/s).</summary>
    public double CrashTolerance = 8.0;

    /// <summary>Jambe d'atterrissage : appui amorti (ressort plus souple, amortissement fort).</summary>
    public bool Leg;

    public PartModule[] Modules = [];

    // — État d'instance (pas dans le modèle) —
    public int Stage = -1;
    public int Segment = -1;
    public int ParentIndex = -1;
    public Part? Parent;
    public List<Part> Children = [];

    public DVec3 Position;
    public DQuat Rotation = DQuat.Identity;

    /// <summary>Une pièce est empilée dessus / dessous : pas de traînée sur cette face.</summary>
    public bool TopCovered, BottomCovered;

    /// <summary>Température de peau (K) et flux reçu (W, affichage).</summary>
    public double Temperature = 290.0;

    /// <summary>Sous une coiffe : à l'abri du vent et de l'échauffement.</summary>
    public bool Shielded;

    /// <summary>Enveloppe (SLA de la Saturn V) : abrite les pièces logées dans son volume tant que
    /// son découpleur n'a pas été déclenché (ses panneaux s'ouvrent alors).</summary>
    public bool Shroud;

    /// <summary>Multijoueur : joueur qui a construit la pièce (null : nous). Au désamarrage, elle lui revient.</summary>
    public string? OriginOwner;
    public double HeatFlux;

    public double FrontalArea(bool top)
    {
        if (Shape is "box" or "wing")
            return SizeX * SizeZ;
        var r = top ? RadiusTop : Radius;
        return Math.PI * r * r;
    }

    public double SideArea() => Shape is "box" or "wing" ? SizeY * Math.Max(SizeX, SizeZ) : Height * (Radius + RadiusTop);

    /// <summary>Masse thermique : la peau, pas toute la structure.</summary>
    public double ThermalMass() =>
        Math.Clamp((SideArea() + FrontalArea(true) + FrontalArea(false)) * SkinMass, 5.0, Math.Max(TotalMass, 5.0));

    public double TotalMass => DryMass + Modules.Sum(m => m.ExtraMass);

    public double FuelMass => Modules.Sum(m => m.ExtraMass);

    public double MaxRadius => Math.Max(Radius, RadiusTop);

    public bool IsRadial => Radial;

    public PartModule? Module(string type) => Modules.FirstOrDefault(m => m.Type == type);

    public T? Module<T>() where T : PartModule => Modules.OfType<T>().FirstOrDefault();

    /// <summary>Copie indépendante (les réservoirs repartent pleins).</summary>
    public Part Clone()
    {
        var p = (Part)MemberwiseClone();
        p.Modules = Modules.Select(m => m.Clone()).ToArray();
        p.Parent = null;
        p.Children = [];
        p.Segment = -1;
        p.ParentIndex = -1;
        foreach (var m in p.Modules)
            m.Part = p;
        return p;
    }

    /// <summary>Pièce et tout son sous-arbre (elle-même comprise).</summary>
    public static List<Part> Subtree(Part p)
    {
        var outList = new List<Part> { p };
        for (var i = 0; i < outList.Count; i++)
            outList.AddRange(outList[i].Children);
        return outList;
    }
}

/// <summary>Comportement attaché à une pièce (réservoir, moteur, commande…).</summary>
/// <summary>
/// Articulation d'un modèle importé : les nœuds glTF <see cref="Nodes"/> forment une pièce
/// mobile qui tourne autour de l'origine du nœud <see cref="Pivot"/> (le modèle est
/// dessiné dans la pose de référence : tuyère au neutre, antenne dépliée).
/// « gimbal » : la tuyère suit la commande de cardan du moteur de la pièce (tangage X,
/// lacet Z du vaisseau). « deploy » : repliée tant qu'une pièce est accrochée sous celle-ci,
/// dépliée en <see cref="Seconds"/> ensuite ; <see cref="Axis"/> est l'axe de la charnière,
/// <see cref="Stowed"/> la direction du bras replié. « aim » : deux cardans qui orientent
/// <see cref="Boresight"/> vers la Terre, lacet autour de <see cref="Axis"/> puis tangage
/// autour de <see cref="Axis2"/>, en <see cref="Seconds"/> par demi-tour.
/// Vecteurs dans le repère de la pièce, pose de référence. <see cref="Parent"/> : indice
/// de l'articulation qui porte celle-ci (−1 : la pièce elle-même). Butées du pointage
/// (rad) : hors d'elles, l'antenne reste en butée.
/// </summary>
public sealed record ModelJoint(string Kind, string[] Nodes, string Pivot, DVec3 Axis, DVec3 Stowed, double Seconds,
    DVec3 Axis2 = default, DVec3 Boresight = default, int Parent = -1,
    double YawMin = -Math.PI, double YawMax = Math.PI, double PitchMin = -Math.PI, double PitchMax = Math.PI,
    string Signal = "", double RangeLo = 0.0, double RangeHi = 1.0, double Angle = 0.0, bool Reverse = false);

/// <summary>
/// Modèle posé en plus du modèle principal, une copie par point de <see cref="At"/> (repère de la
/// pièce, lacet en degrés autour de +Y). S'il se charge, les nœuds <see cref="Replaces"/> du
/// modèle principal ne sont pas dessinés ; s'il manque, le modèle principal reste entier.
/// </summary>
public sealed record ModelAttachment(string File, string[] Replaces, List<(DVec3 Position, double Yaw)> At,
    double Scale = 1.0);

public abstract class PartModule
{
    /// <summary>Type tel qu'écrit dans le JSON (« tank », « engine »…).</summary>
    public abstract string Type { get; }

    /// <summary>Configuration JSON brute (pour les options non typées).</summary>
    public JsonElement Config;

    public Part Part = null!;

    /// <summary>Masse supplémentaire portée par le module (ergols), en kg.</summary>
    public virtual double ExtraMass => 0.0;

    /// <summary>Appelé quand l'étage de la pièce est activé (barre d'espace).</summary>
    public virtual void OnStage() { }

    /// <summary>Ligne d'état pour l'interface.</summary>
    public virtual string Status() => "";

    public abstract PartModule Clone();
}

/// <summary>Réservoir d'ergols (une seule masse mélangée, kg).</summary>
public sealed class TankModule : PartModule
{
    public override string Type => "tank";

    public double Capacity;
    public double Amount;

    /// <summary>Réglage : réservoir verrouillé (rien n'en sort).</summary>
    public bool Locked;

    /// <summary>Ergols contenus (kerolox, hydrolox…) ; vide : réservoir universel (pièces du jeu).</summary>
    public string Fuel = "";

    /// <summary>
    /// Ce réservoir peut-il alimenter des moteurs à <paramref name="fuel"/> ? (vide d'un côté : oui). Le kérosène
    /// des réacteurs (<see cref="Kerosene"/>) est à part : sans oxydant, seul un réacteur le brûle, et un réacteur
    /// ne brûle que lui.
    /// </summary>
    public bool Feeds(string fuel) =>
        Fuel == Kerosene || fuel == Kerosene ? Fuel == fuel : Fuel.Length == 0 || fuel.Length == 0 || Fuel == fuel;

    /// <summary>Carburant des réacteurs (sans oxydant : l'oxygène vient de l'air).</summary>
    public const string Kerosene = "kerosene";

    public override double ExtraMass => Amount;

    public override string Status() => $"{Amount / 1000.0:0.0} / {Capacity / 1000.0:0.0} t";

    public override PartModule Clone() => (TankModule)MemberwiseClone();
}

/// <summary>Moteur-fusée : poussée le long de +Y, Isp selon la pression.</summary>
public sealed class EngineModule : PartModule
{
    public override string Type => "engine";

    /// <summary>Poussée dans le vide (N).</summary>
    public double ThrustVac = 100_000.0;
    public double IspVac = 300.0;
    public double IspSl = 250.0;
    public double Gimbal; // rad
    public double MinThrottle;

    /// <summary>Réglages : limiteur de poussée et de cardan (0..1).</summary>
    public double ThrustLimit = 1.0;
    public double GimbalLimit = 1.0;
    public bool Solid;

    /// <summary>
    /// Réacteur (turbofan, turboréacteur) : il brûle l'oxygène de l'air, pas d'un réservoir. Sans air
    /// oxygéné (vide, Lune, Mars), il ne pousse pas ; sa poussée baisse avec la densité de l'air et
    /// tombe à zéro en approchant de <see cref="MaxMach"/> ; il met du temps à monter en régime.
    /// </summary>
    public bool AirBreathing;

    /// <summary>Réacteur : Mach au-delà duquel il ne pousse plus (0 : pas de limite).</summary>
    public double MaxMach;

    /// <summary>
    /// Postcombustion (réacteur) : facteur de poussée quand elle est allumée (0 : pas de postcombustion) et Isp
    /// correspondante (bien plus faible : elle brûle beaucoup plus pour pousser un peu plus).
    /// </summary>
    public double AfterburnerThrust;
    public double AfterburnerIsp;

    /// <summary>
    /// Moteur combiné : réacteur dans l'air, moteur-fusée (oxydant embarqué) quand l'air ne suffit plus. Les
    /// caractéristiques de l'autre mode sont rangées ici et échangées avec les courantes à chaque bascule
    /// (<see cref="SwapMode"/>) ; <see cref="AirBreathing"/> dit le mode courant.
    /// </summary>
    public bool Combined;
    public double OtherThrust, OtherIspVac, OtherIspSl, OtherGimbal;
    public string OtherFuel = "";

    /// <summary>Moteur combiné : le mode réacteur (la fusée est l'autre).</summary>
    public bool InAirMode => !Combined || AirBreathing;

    /// <summary>Bascule réacteur ↔ fusée d'un moteur combiné.</summary>
    public void SwapMode()
    {
        (ThrustVac, OtherThrust) = (OtherThrust, ThrustVac);
        (IspVac, OtherIspVac) = (OtherIspVac, IspVac);
        (IspSl, OtherIspSl) = (OtherIspSl, IspSl);
        (Gimbal, OtherGimbal) = (OtherGimbal, Gimbal);
        (Fuel, OtherFuel) = (OtherFuel, Fuel);
        AirBreathing = !AirBreathing;
        Rpm = AirBreathing ? 0.0 : Rpm;
    }

    /// <summary>
    /// Caractéristiques dans le vide (bilan Δv de l'atelier) : celles de la fusée pour un moteur combiné, rien pour un
    /// réacteur seul.
    /// </summary>
    public (double Thrust, double IspVac, double IspSl, string Fuel)? VacuumMode() =>
        !Combined ? (AirBreathing ? null : (ThrustVac, IspVac, IspSl, Fuel))
        : AirBreathing ? (OtherThrust, OtherIspVac, OtherIspSl, OtherFuel) : (ThrustVac, IspVac, IspSl, Fuel);

    /// <summary>Réacteur : surface d'entrée d'air qu'il lui faut à plein régime (m² ; par défaut 0,5 m² par 100 kN).</summary>
    public double IntakeNeed;

    /// <summary>Réacteur : part de son besoin en air que les entrées d'air du vaisseau couvrent (0 … 1).</summary>
    public double IntakeShare = 1.0;

    /// <summary>Réacteur : vitesse de montée en régime (part du plein régime par seconde).</summary>
    public double Spool = 1.0;

    /// <summary>Réacteur : régime courant (0 … 1), suit la manette à la vitesse <see cref="Spool"/>.</summary>
    public double Rpm;

    /// <summary>Réacteur éteint faute d'air (vide, air trop rare, air sans oxygène).</summary>
    public bool NoAir;

    /// <summary>Densité relative (ρ / ρ₀ au sol terrestre) sous laquelle un réacteur s'éteint (vers 26 km).</summary>
    public const double MinAirRatio = 0.03;

    /// <summary>
    /// Part de la poussée au point fixe qu'un réacteur donne dans cet air : 0 sans oxygène ou sous
    /// <see cref="MinAirRatio"/>, ∝ (ρ/ρ₀)^0,7 (moins d'air avalé en altitude), un gain de compression
    /// dynamique avec le Mach, puis une chute à zéro sur le dernier quart avant <see cref="MaxMach"/>.
    /// </summary>
    public double AirFactor(double density, double mach, bool oxygen)
    {
        if (!AirBreathing)
            return 1.0;
        return AirModeFactor(density, mach, oxygen);
    }

    /// <summary><see cref="AirFactor"/> du mode réacteur, quel que soit le mode courant (bascule d'un moteur combiné).</summary>
    public double AirModeFactor(double density, double mach, bool oxygen)
    {
        var ratio = density / 1.225;
        if (!oxygen || ratio <= MinAirRatio)
            return 0.0;
        var thin = Math.Pow(ratio, 0.7) * Math.Clamp((ratio - MinAirRatio) / MinAirRatio, 0.0, 1.0);
        var ram = 1.0 + 0.35 * mach;
        var limit = MaxMach > 0.0 ? Math.Clamp((MaxMach - mach) / (0.25 * MaxMach), 0.0, 1.0) : 1.0;
        return thin * ram * limit;
    }

    /// <summary>Ergols brûlés (kerolox, hydrolox…) ; vide : n'importe quel réservoir (pièces du jeu).</summary>
    public string Fuel = "";

    /// <summary>
    /// Allure de la flamme : « kerolox » (orange, fumée sombre), « hydrolox » (presque invisible, bleutée, losanges de
    /// choc), « hypergolique » (pâle, rosée), « solide » (blanche, éclatante), « reacteur », « nucleaire » ; vide : selon
    /// <see cref="Fuel"/> et le type du moteur.
    /// </summary>
    public string Plume = "";

    /// <summary>Allure effective de la flamme (<see cref="Plume"/>, sinon déduite des ergols).</summary>
    public string PlumeKind => Plume.Length > 0 ? Plume
        : Solid ? "solide"
        : AirBreathing ? "reacteur"
        : Fuel switch { "hydrolox" => "hydrolox", "hypergolique" or "monergol" => "hypergolique", "methalox" => "methalox", _ => "kerolox" };

    public bool Active;
    public bool Flameout;

    /// <summary>Durée de combustion programmée (s, 0 : jusqu'à épuisement) — ex. arrêt des
    /// moteurs d'appoint de l'Atlas (BECO) ; <see cref="Burned"/> : temps déjà brûlé.</summary>
    public double BurnTime;
    public double Burned;

    /// <summary>Arrêté au bout de sa durée programmée (ne se rallume plus).</summary>
    public bool Cutoff;

    /// <summary>Poussée instantanée (N), pour l'interface.</summary>
    public double CurrentThrust;

    public double IspAt(double pressureAtm) =>
        AirBreathing ? IspVac : IspVac + (IspSl - IspVac) * Math.Clamp(pressureAtm, 0.0, 1.0);

    public override void OnStage() => Active = true;

    public override string Status()
    {
        if (Cutoff)
            return "arrêt programmé";
        if (NoAir && Active)
            return IntakeShare <= 0.0 ? "éteint : pas d'entrée d'air" : "éteint : pas d'air";
        if (Combined && Active)
            return $"{(AirBreathing ? "réacteur" : "fusée")} {CurrentThrust / 1000.0:0} kN";
        if (Flameout && Active)
            return "panne sèche";
        return Active ? $"{CurrentThrust / 1000.0:0} kN" : "éteint";
    }

    public override PartModule Clone() => (EngineModule)MemberwiseClone();
}

/// <summary>Poste de commande ou roue de réaction : couple (N·m).</summary>
public sealed class CommandModule : PartModule
{
    private readonly string _type;

    public CommandModule(string type = "command") => _type = type;

    public override string Type => _type;

    /// <summary>Couple d'autorité (N·m).</summary>
    public double Torque = 20_000.0;

    public override PartModule Clone() => (CommandModule)MemberwiseClone();
}

/// <summary>Propulseurs d'attitude : translation et appoint de couple.</summary>
public sealed class RcsModule : PartModule
{
    public override string Type => "rcs";

    /// <summary>Poussée par axe (N).</summary>
    public double Thrust = 450.0;
    public double ThrustLimit = 1.0;
    public double Isp = 230.0;
    public double Capacity = 40.0;
    public double Amount = 40.0;
    public double Firing;

    public override double ExtraMass => Amount;

    public override string Status() => $"{Amount:0.0} / {Capacity:0} kg";

    public override PartModule Clone() => (RcsModule)MemberwiseClone();
}

/// <summary>
/// Coiffe (comme KSP) : une base en pile qui enveloppe automatiquement tout ce qui
/// est posé au-dessus d'elle — cylindre à la largeur de la charge puis ogive —, ou
/// un simple cône si rien n'y est posé. Tant qu'elle est en place, la charge est à
/// l'abri du vent et de l'échauffement ; à son étage, elle s'ouvre en deux
/// demi-coques larguées de côté.
/// </summary>
public sealed class FairingModule : PartModule
{
    public override string Type => "fairing";

    /// <summary>Jeu entre la charge et la coque (m), masse surfacique de la coque (kg/m²).</summary>
    public double Margin = 0.15;
    public double ArealMass = 7.0;

    public bool Deployed;

    /// <summary>Profil de la coque (rayon, hauteur) dans le repère de la base, du bas vers la pointe.</summary>
    public List<(double R, double Y)> Profile = [];

    /// <summary>Demi-coque larguée : −1 ou +1 (côté), 0 pour la coque entière.</summary>
    public int Half;

    /// <summary>Origine du profil dans le repère de la pièce (une demi-coque est centrée sur sa masse).</summary>
    public DVec3 Origin;

    public double ShellMass;
    public double MaxRadius;

    /// <summary>Surface latérale de la coque (m²), pour la traînée de flanc.</summary>
    public double ShellArea;

    /// <summary>Révision du profil (le modèle 3D est refait quand elle change).</summary>
    public int Revision;

    public override double ExtraMass => Deployed && Half == 0 ? 0.0 : ShellMass;

    public override string Status() => Deployed ? "larguée" : $"coque {ShellMass:0} kg";

    public override PartModule Clone()
    {
        var c = (FairingModule)MemberwiseClone();
        c.Profile = [.. Profile];
        return c;
    }

    /// <summary>
    /// Enveloppe la charge : <paramref name="payload"/> donne pour chaque pièce posée
    /// au-dessus sa position et rotation dans le repère de la base, et son gabarit.
    /// </summary>
    public void Shape(Part fairingBase, IEnumerable<(DVec3 Pos, DQuat Rot, Part Template)> payload)
    {
        var baseR = fairingBase.RadiusTop;
        var y0 = fairingBase.Height * 0.5;

        // Rayon nécessaire par tranche de 20 cm.
        const double step = 0.2;
        var need = new SortedDictionary<int, double>();
        var top = y0;
        foreach (var (pos, rot, t) in payload)
        {
            var axis = rot.Rotate(DVec3.UnitY);
            var lateral = new DVec3(pos.X, 0.0, pos.Z).Length();
            var aligned = Math.Abs(axis.Y) > 0.98 && t.Shape is not ("box" or "wing");
            var half = aligned ? t.Height * 0.5 : Math.Max(t.Height * 0.5, t.MaxRadius);
            var lo = pos.Y - half;
            var hi = pos.Y + half;
            top = Math.Max(top, hi);
            for (var k = (int)Math.Floor(Math.Max(lo, y0) / step); k * step <= hi; k++)
            {
                var slice = k * step;
                var r = aligned
                    ? lateral + t.Radius + (t.RadiusTop - t.Radius) * Math.Clamp((slice - lo) / Math.Max(hi - lo, 1e-6), 0.0, 1.0)
                    : lateral + t.MaxRadius;
                need[k] = Math.Max(need.GetValueOrDefault(k), r + Margin);
            }
        }

        var rMax = Math.Max(baseR, need.Count > 0 ? need.Values.Max() : 0.0);
        var profile = new List<(double R, double Y)> { (baseR, y0) };
        var y = y0;
        if (rMax > baseR + 0.01)
        {
            // Évasement jusqu'à la largeur de la charge.
            y += (rMax - baseR) * 1.2;
            profile.Add((rMax, y));
        }

        // Cylindre jusqu'au dernier endroit où la charge reste large, puis ogive
        // allongée jusqu'à couvrir aussi le haut de la charge.
        var cylTop = need.Count > 0 ? need.Where(n => n.Value > rMax * 0.55).Select(n => n.Key * step).DefaultIfEmpty(y).Max() : y + 0.3 * rMax;
        cylTop = Math.Max(cylTop, y);
        if (cylTop > y + 0.01)
            profile.Add((rMax, cylTop));
        var length = Math.Max(1.6 * rMax, top - cylTop + 0.6 * rMax);
        for (var guard = 0; guard < 20; guard++)
        {
            var ok = true;
            foreach (var (k, r) in need)
            {
                var yy = k * step;
                if (yy <= cylTop)
                    continue;
                var t = 1.0 - (yy - cylTop) / length; // 1 au pied de l'ogive, 0 à la pointe
                if (t <= 0.0 || OgiveRadius(rMax, t) < r)
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
                break;
            length *= 1.15;
        }
        const int rings = 12;
        for (var i = 1; i <= rings; i++)
        {
            var t = 1.0 - (double)i / rings;
            profile.Add((Math.Max(OgiveRadius(rMax, t), i == rings ? 0.03 * rMax : 0.0), cylTop + length * i / rings));
        }

        Profile = profile;
        MaxRadius = rMax;
        ShellArea = 0.0;
        for (var i = 1; i < profile.Count; i++)
        {
            var (r0, ya) = profile[i - 1];
            var (r1, yb) = profile[i];
            ShellArea += Math.PI * (r0 + r1) * Math.Sqrt((r1 - r0) * (r1 - r0) + (yb - ya) * (yb - ya));
        }
        ShellMass = ShellArea * ArealMass;
        Revision++;
    }

    private static double OgiveRadius(double rMax, double t) => rMax * Math.Pow(Math.Clamp(t, 0.0, 1.0), 0.62);
}

/// <summary>Découpleur : à l'activation, sépare la pièce et son sous-arbre.</summary>
public sealed class DecouplerModule : PartModule
{
    public override string Type => "decoupler";

    /// <summary>Impulsion de séparation (N·s).</summary>
    public double Impulse = 2000.0;
    public double BaseImpulse = 2000.0;
    public bool Crossfeed;
    public bool Fired;

    /// <summary>Poids mort à larguer en montée hors de l'atmosphère dense (tour de sauvetage).</summary>
    public bool Jettison;

    public override string Status() => Fired ? "séparé" : "";

    public override PartModule Clone() => (DecouplerModule)MemberwiseClone();
}

/// <summary>
/// Bouclier thermique ablatif : au-delà de <see cref="AblateTemp"/>, il absorbe le
/// flux reçu en consommant son ablateur (port de heatshield_module.gd).
/// </summary>
/// <summary>
/// Prise d'air (surface de captation, m²) : les réacteurs du vaisseau se partagent leur surface. Au-delà de son
/// Mach de conception, une prise simple (écope) étrangle l'air (onde de choc droite) : sa surface utile baisse ;
/// une prise à cône (nez) reste efficace bien plus vite.
/// </summary>
public sealed class IntakeModule : PartModule
{
    public override string Type => "intake";

    public double Area = 0.3;

    /// <summary>Mach jusqu'où la prise donne toute sa surface (0 : pas de limite).</summary>
    public double MaxMach;

    /// <summary>Surface utile (m²) au nombre de Mach donné : pleine jusqu'à <see cref="MaxMach"/>, puis divisée par deux à chaque Mach de plus.</summary>
    public double AreaAt(double mach) =>
        MaxMach <= 0.0 || mach <= MaxMach ? Area : Area * Math.Pow(0.5, mach - MaxMach);

    public override PartModule Clone() => (IntakeModule)MemberwiseClone();
}

/// <summary>Scaphandre : réserve d'oxygène (s de temps simulé).</summary>
public sealed class SuitModule : PartModule
{
    public override string Type => "suit";

    public double Capacity = 7.0 * 3600.0;
    public double Oxygen = 7.0 * 3600.0;

    public override string Status() => $"Oxygène {TimeSpan.FromSeconds(Oxygen):h\\hmm}";

    public override PartModule Clone() => (SuitModule)MemberwiseClone();
}

public sealed class HeatshieldModule : PartModule
{
    public override string Type => "heatshield";

    public double Ablator = 500.0;
    public double Capacity = 500.0;
    public double AblateTemp = 700.0;

    /// <summary>Chaleur d'ablation (J/kg).</summary>
    public double HeatOfAblation = 3.0e7;

    /// <summary>Débit d'ablation (kg/s), pour l'affichage.</summary>
    public double Ablating;

    public override double ExtraMass => Ablator;

    /// <summary>Part du flux (W) absorbée pendant <paramref name="dt"/> ; consomme l'ablateur.</summary>
    public double Absorb(double power, double dt)
    {
        Ablating = 0.0;
        if (Ablator <= 0.0 || Part is null || Part.Temperature < AblateTemp || dt <= 0.0 || power <= 0.0)
            return 0.0;
        var mass = Math.Min(power * 0.97 * dt / HeatOfAblation, Ablator);
        Ablator -= mass;
        Ablating = mass / dt;
        return mass * HeatOfAblation / dt;
    }

    public override string Status() => $"ablateur {Ablator:0} / {Capacity:0} kg";

    public override PartModule Clone() => (HeatshieldModule)MemberwiseClone();
}

/// <summary>
/// Port d'amarrage (port de docking_port_module.gd) : face d'accostage au sommet
/// de la pièce (+Y local). La capture et la fusion sont dans
/// <c>Vessel.Docking.cs</c> et <c>Game/Docking.cs</c>.
/// </summary>
public sealed class DockingPortModule : PartModule
{
    public override string Type => "docking_port";

    /// <summary>Capture : écart (m), désalignement (rad) et vitesse relative (m/s) maximaux.</summary>
    public double CaptureRange = 0.35;
    public double CaptureAngle = 15.0 * Math.PI / 180.0;
    public double CaptureSpeed = 1.0;

    /// <summary>Port d'en face une fois amarré.</summary>
    public Part? DockedTo;

    /// <summary>
    /// Calage du roulis à l'amarrage (modules d'une station dessinés dans un même repère) :
    /// deux ports « align » confondent les repères des deux vaisseaux, pas seulement leurs axes.
    /// </summary>
    public bool Align;

    /// <summary>Après un désamarrage, pas de recapture avant ce délai (s).</summary>
    public double Cooldown;

    public bool IsFree => DockedTo is null && Cooldown <= 0.0;

    public override string Status() => DockedTo is not null ? "amarré" : "libre";

    public override PartModule Clone()
    {
        var c = (DockingPortModule)MemberwiseClone();
        c.DockedTo = null;
        return c;
    }
}

/// <summary>
/// Poste de pilotage habitable (port de la config « cockpit » du jeu Godot) :
/// places, œil du pilote, direction de repos et hublots, dans le repère de la
/// pièce (Y = axe, avant = −Z). Sert à construire l'intérieur 3D (IVA).
/// </summary>
public sealed class CockpitModule : PartModule
{
    public override string Type => "cockpit";

    public int Seats = 3;

    /// <summary>Œil du pilote (m, repère de la pièce).</summary>
    public DVec3 Eye = new(0.0, -0.75, 0.45);

    /// <summary>L'œil vient du JSON : sinon il est déduit des dimensions de la pièce.</summary>
    public bool EyeSet;

    /// <summary>Poste biplace : le joueur est à la place de droite (en vol, pas enregistré).</summary>
    public bool RightSeat;

    /// <summary>Regard au repos et haut de la tête (capsule : allongé sur le dos, vers le haut et l'avant).</summary>
    public DVec3 Look = new DVec3(0.0, 0.8, -1.0).Normalized();
    public DVec3 Up = DVec3.UnitY;

    /// <summary>Hublots : angle du centre (°, 0 = avant, + vers +X), demi-largeur (°), anneau bas, anneau haut (sur 20).</summary>
    public (double Angle, double HalfWidth, int RingLow, int RingHigh)[] Windows =
        [(-95.0, 17.5, 7, 13), (95.0, 17.5, 7, 13), (0.0, 12.5, 14, 17)];

    /// <summary>Rayon du hublot de toit (m).</summary>
    public double TopWindow = 0.22;

    /// <summary>Habitacle particulier (« navette » : poste de pilotage de l'orbiteur), sinon générique.</summary>
    public string Style = "";

    /// <summary>Poste modélisé (data/models/&lt;deck&gt;.glb et .json), prioritaire sur le style ; vide : aucun.</summary>
    public string Deck = "";

    /// <summary>Intérieur modélisé, quand il diffère de la planche : la cabine ne change plus
    /// si l'on rattache une autre planche à la pièce (vide : c'est <see cref="Deck"/>).</summary>
    public string Interior = "";

    /// <summary>Consommation électrique du poste habité (W, JSON « draw ») ; 0 : rien.</summary>
    public double Draw;

    /// <summary>Part de cette consommation en service (0..1), réglée par les commandes du poste
    /// (bus alternatifs coupés : instruments éteints). Non sauvegardée : le poste la recalcule.</summary>
    public double DrawFactor = 1.0;

    public override PartModule Clone() => (CockpitModule)MemberwiseClone();
}

/// <summary>État d'un parachute.</summary>
public enum ParachuteState
{
    Stowed,
    Armed,
    Drogue,
    Deployed,
    Cut,
}

/// <summary>
/// Parachute (port de parachute_module.gd) : armé à l'activation de son étage, il
/// s'ouvre seul quand l'air est assez dense et la vitesse assez basse — d'abord en
/// voile réduite (pilote), puis en grand sous <see cref="DeployAltitude"/> au-dessus
/// du relief. Largué une fois posé.
/// </summary>
public sealed class ParachuteModule : PartModule
{
    public override string Type => "parachute";

    public double Area = 450.0;
    public double DrogueArea = 25.0;
    public double Cd = 1.2;
    public double MinPressure = 0.04; // atm
    public double MaxSpeed = 260.0;   // m/s
    public double DeployAltitude = 1500.0;

    public ParachuteState State = ParachuteState.Stowed;

    /// <summary>Ouverture progressive (0..1) de l'étape en cours.</summary>
    public double Opening;

    /// <summary>Surface de voile actuelle (m²).</summary>
    public double CurrentArea => State switch
    {
        ParachuteState.Drogue => DrogueArea * Math.Min(Opening * 2.0, 1.0),
        ParachuteState.Deployed => DrogueArea + (Area - DrogueArea) * Opening * Opening,
        _ => 0.0,
    };

    public bool IsOpen => State is ParachuteState.Drogue or ParachuteState.Deployed;

    public override void OnStage()
    {
        if (State == ParachuteState.Stowed)
            State = ParachuteState.Armed;
    }

    public override string Status() => State switch
    {
        ParachuteState.Stowed => "rangé",
        ParachuteState.Armed => "armé",
        ParachuteState.Drogue => "pilote",
        ParachuteState.Deployed => "ouvert",
        _ => "largué",
    };

    public override PartModule Clone() => (ParachuteModule)MemberwiseClone();
}

/// <summary>
/// Train d'atterrissage (port de wheel_module.gd) : jambe à amortisseur terminée
/// par une roue. La pièce est radiale : la jambe sort selon +X de la pièce, la roue
/// roule selon +Y, son essieu est selon Z. Freins, orientation par le lacet
/// (roue avant), moteur pour les rovers, rentrée.
/// </summary>
public sealed class WheelModule : PartModule
{
    public override string Type => "wheel";

    public double WheelRadius = 0.4;
    public double Strut = 1.0;
    public double Steer;          // rad
    public bool Brake = true;
    public double Friction = 0.9;
    public double Motor;          // N
    /// <summary>Réglages : force des freins (0..1), moteur, direction et son inversion.</summary>
    public double BrakeForce = 1.0;
    public bool MotorOn = true, SteerOn = true, SteerInvert;
    public double MaxDriveSpeed = 25.0;

    /// <summary>Sortie de la jambe (0 rentrée … 1 sortie), animée.</summary>
    public double Extension = 1.0;

    // État du dernier pas (affichage, visuel).
    public bool Grounded;
    public double Compression;

    /// <summary>Angle de rotation de la roue (rad), cumulé avec le roulement au sol (dessin des bandes et des écrous).</summary>
    public double Spin;
    public double Load;

    /// <summary>Longueur de la jambe et de la roue sorties (m).</summary>
    public double Reach => Strut + WheelRadius;

    public override string Status() => Extension < 0.99 ? "rentré" : Grounded ? $"au sol {Load / 1000.0:0} kN" : "sorti";

    public override PartModule Clone() => (WheelModule)MemberwiseClone();
}

/// <summary>
/// Surface portante (aile, aileron, gouverne ; port de aero_surface_module.gd).
/// Repère de la pièce radiale : X = envergure, Y = corde (le long du vaisseau),
/// portance selon Z. Avec <see cref="MaxDeflection"/>, c'est une gouverne : elle
/// pivote autour de son envergure, et son rôle (profondeur, aileron, direction)
/// se déduit de sa place par rapport au centre de masse, comme dans KSP.
/// </summary>
public sealed class AeroSurfaceModule : PartModule
{
    public override string Type => "aero_surface";

    public double Chord = 2.0;
    public double Span = 1.0;
    public double MaxDeflection; // rad
    public double Deflection;    // rad, braquage courant

    /// <summary>Réglages : part du débattement, angle de déploiement (rad) et son état, inversion, axes servis.</summary>
    public double Authority = 1.0;
    public double DeployAngle;
    public bool Deployed;
    public bool Invert;
    public bool PitchOn = true, YawOn = true, RollOn = true;

    public double Area => Chord * Span;

    public bool IsControl => MaxDeflection > 0.0;

    public override PartModule Clone() => (AeroSurfaceModule)MemberwiseClone();
}

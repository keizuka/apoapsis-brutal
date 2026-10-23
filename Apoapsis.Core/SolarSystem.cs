using System.Numerics;

namespace Apoapsis.Core;

/// <summary>
/// Système solaire : port de <c>core/universe/universe.gd</c>.
///
/// Par défaut, éléments képlériens moyens J2000 pour les 10 corps
/// (auto-suffisant, testable). Si <see cref="Ephemeris"/> est branché
/// (Apoapsis.Spice + noyaux NAIF), les positions et vitesses viennent des
/// éphémérides NASA, comme dans le jeu Godot.
///
/// Unités : m, s. Repère : écliptique J2000, convention Godot (Y = nord).
/// </summary>
public sealed class SolarSystem
{
    /// <summary>Échelle d'accélération du temps « sur rails » (identique au jeu Godot).</summary>
    public static readonly double[] WarpRails = [1.0, 5.0, 10.0, 50.0, 100.0, 1000.0, 10000.0, 100000.0, 1000000.0];

    private const double Au = 149597870700.0; // m (unité astronomique exacte)
    private const double Deg = Math.PI / 180.0;

    public Dictionary<string, CelestialBody> Bodies { get; } = new();

    /// <summary>L'étoile racine.</summary>
    public CelestialBody Root { get; private set; } = null!;

    /// <summary>Temps universel courant (s TDB depuis J2000 12:00).</summary>
    public double Ut { get; set; }

    /// <summary>Index dans l'échelle <see cref="WarpRails"/>.</summary>
    public int WarpIndex { get; set; }

    public double WarpRate() => WarpRails[WarpIndex];

    public CelestialBody? GetBody(string id) => Bodies.GetValueOrDefault(id);

    /// <summary>Éphémérides externes (SPICE), null = képlérien seul.</summary>
    public IEphemeris? Ephemeris { get; set; }

    private bool UsesEphemeris(CelestialBody a, CelestialBody b) =>
        Ephemeris is { } e && e.Covers(a) && e.Covers(b);

    public SolarSystem()
    {
        //             id          nom          parent     μ (m³/s²)          rayon (m)
        var sun = Add("sun", "Soleil", null, 1.32712440018e20, 695700e3, star: true, color: new Vector3(1f, 0.92f, 0.75f), spice: ("10", "SUN"));
        Add("mercury", "Mercure", sun, 2.2032e13, 2439.7e3, color: new Vector3(0.55f, 0.52f, 0.5f), spin: 58.646 * 86400.0,
            elements: (57.909e9, 0.20563593, 7.00497902, 48.33076593, 29.12703035, 174.79252722), spice: ("199", "MERCURY"));
        Add("venus", "Vénus", sun, 3.24859e14, 6051.8e3, color: new Vector3(0.9f, 0.8f, 0.6f), spin: -243.0187 * 86400.0,
            atmo: 250e3, elements: (108.209e9, 0.00677672, 3.39467605, 76.67984255, 54.92262463, 50.37663232), spice: ("299", "VENUS"));
        var earth = Add("earth", "Terre", sun, 3.986004418e14, 6371e3, color: new Vector3(0.3f, 0.45f, 0.7f), spin: 86164.0905,
            atmo: 140e3, elements: (Au, 0.01671123, -0.00001531, 0.0, 102.93768193, -2.47311027), spice: ("399", "EARTH"));
        Add("moon", "Lune", earth, 4.9048695e12, 1737.4e3, color: new Vector3(0.6f, 0.6f, 0.58f), spin: 27.321661 * 86400.0,
            elements: (384.400e6, 0.0549, 5.145, 125.08, 193.07, -184.987345), spice: ("301", "MOON"));
        Add("mars", "Mars", sun, 4.282837e13, 3389.5e3, color: new Vector3(0.75f, 0.42f, 0.25f), spin: 88642.66,
            atmo: 125e3, elements: (227.940e9, 0.09339410, 1.84969142, 49.55953891, -73.5031685, 19.39019754), spice: ("4", "MARS"));
        Add("jupiter", "Jupiter", sun, 1.26686534e17, 69911e3, color: new Vector3(0.8f, 0.7f, 0.55f), spin: 35729.7,
            elements: (778.341e9, 0.04838624, 1.30439695, 100.47390909, -85.74542926, 19.66796068), spice: ("5", "JUPITER"));
        Add("saturn", "Saturne", sun, 3.7931187e16, 58232e3, color: new Vector3(0.85f, 0.78f, 0.6f), spin: 38362.4,
            elements: (1426.494e9, 0.05386179, 2.48599187, 113.66242448, -21.06354617, -42.64463408), spice: ("6", "SATURN"));
        Add("uranus", "Uranus", sun, 5.793939e15, 25362e3, color: new Vector3(0.6f, 0.8f, 0.85f), spin: -62064.0,
            elements: (2870.973e9, 0.04725744, 0.77263783, 74.01692503, 96.93735127, 142.28382821), spice: ("7", "URANUS"));
        Add("neptune", "Neptune", sun, 6.836529e15, 24622e3, color: new Vector3(0.3f, 0.45f, 0.85f), spin: 57998.4,
            elements: (4498.253e9, 0.00859048, 1.77004347, 131.78422574, -86.81946347, -100.08479196), spice: ("8", "NEPTUNE"));

        // Sphères d'influence : |a| · (μ_enfant/μ_parent)^0,4 (universe.gd).
        foreach (var b in Bodies.Values)
            if (b.Orbit is not null)
                b.Soi = Math.Abs(b.Orbit.A) * Math.Pow(b.Mu / b.Parent!.Mu, 0.4);
    }

    /// <summary>
    /// ajoute un corps. <paramref name="elements"/> = (a m, e, i°, Ω°, ϖ°, M0°) à
    /// l'époque J2000 ; l'argument de périapsis est ϖ − Ω et l'anomalie moyenne L − ϖ.
    /// </summary>
    private CelestialBody Add(
        string id, string name, CelestialBody? parent, double mu, double radius,
        Vector3 color, (double a, double e, double i, double lan, double argp, double m0)? elements = null,
        bool star = false, double atmo = 0.0, double spin = 0.0, (string target, string name)? spice = null)
    {
        var b = new CelestialBody
        {
            Id = id,
            Name = name,
            Mu = mu,
            Radius = radius,
            Color = color,
            IsStar = star,
            AtmoHeight = atmo,
            Atmosphere = atmo > 0.0 ? Atmosphere.For(id) : null,
            SpinRate = spin is 0.0 ? 0.0 : 2.0 * Math.PI / spin,
            Parent = parent,
            SpiceTarget = spice?.target,
            SpiceName = spice?.name,
            SpiceFrame = spice is { } sp ? "IAU_" + sp.name : null,
        };
        if (elements is { } el)
        {
            b.Orbit = Orbit.FromElements(parent!.Mu, el.a, el.e, el.i * Deg, el.lan * Deg, el.argp * Deg, el.m0 * Deg, 0.0);
            parent.Children.Add(b);
        }
        Bodies[id] = b;
        Root ??= b;
        return b;
    }

    // --- Positions ----------------------------------------------------------

    /// <summary>Position de <paramref name="body"/> relative à <paramref name="frame"/> au temps t.</summary>
    public DVec3 PositionBetween(CelestialBody body, CelestialBody frame, double t)
    {
        if (body == frame)
            return DVec3.Zero;
        if (UsesEphemeris(body, frame))
            return Ephemeris!.State(body, frame, t).Position;
        return AbsolutePosition(body, t) - AbsolutePosition(frame, t);
    }

    /// <summary>Vitesse de <paramref name="body"/> relative à <paramref name="frame"/> au temps t.</summary>
    public DVec3 VelocityBetween(CelestialBody body, CelestialBody frame, double t)
    {
        if (body == frame)
            return DVec3.Zero;
        if (UsesEphemeris(body, frame))
            return Ephemeris!.State(body, frame, t).Velocity;
        return AbsoluteVelocity(body, t) - AbsoluteVelocity(frame, t);
    }

    /// <summary>Position dans le repère de l'étoile racine.</summary>
    public DVec3 AbsolutePosition(CelestialBody body, double t)
    {
        if (body != Root && UsesEphemeris(body, Root))
            return Ephemeris!.State(body, Root, t).Position;
        var pos = DVec3.Zero;
        for (var b = body; b is not null && b.Parent is not null; b = b.Parent)
            pos += b.Orbit!.PositionAt(t);
        return pos;
    }

    /// <summary>Vitesse dans le repère de l'étoile racine.</summary>
    public DVec3 AbsoluteVelocity(CelestialBody body, double t)
    {
        if (body != Root && UsesEphemeris(body, Root))
            return Ephemeris!.State(body, Root, t).Velocity;
        var vel = DVec3.Zero;
        for (var b = body; b is not null && b.Parent is not null; b = b.Parent)
            vel += b.Orbit!.VelocityAt(t);
        return vel;
    }

    /// <summary>
    /// Corps dont la sphère d'influence contient la position <paramref name="r"/>
    /// (relative à <paramref name="frame"/>). Remonte vers les parents, puis descend
    /// dans les enfants — algorithme de <c>universe.gd:soi_for</c>.
    /// </summary>
    public CelestialBody SoiFor(CelestialBody frame, DVec3 r, double t)
    {
        var b = frame;
        var pos = r;
        while (b.Parent is not null && pos.Length() > b.Soi)
        {
            pos += PositionBetween(b, b.Parent, t);
            b = b.Parent;
        }
        var descended = true;
        while (descended)
        {
            descended = false;
            foreach (var c in b.Children)
            {
                var rel = pos - PositionBetween(c, b, t);
                if (rel.Length() < c.Soi)
                {
                    b = c;
                    pos = rel;
                    descended = true;
                    break;
                }
            }
        }
        return b;
    }

    /// <summary>Date UTC correspondante à l'instant universel t (secondes depuis J2000 12:00 TDB).</summary>
    public static DateTime UtcDate(double t) => new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(t);
}

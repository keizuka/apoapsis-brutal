using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Complexe de lancement d'un site : pas de tir (dalle, carneau, tour ombilicale à
/// bras, paratonnerres, mâts d'éclairage, blockhaus) et, sur Terre, une piste de
/// 2 600 × 45 m (marquages, numéros, bandes de seuil, balisage lumineux, rampe
/// d'approche, PAPI) avec son aire de stationnement, son hangar, sa tour de contrôle
/// et sa manche à air. Le sol est aplani en zones permanentes (TerrainField).
///
/// Repère local d'une installation : X = est (ou axe de piste), Y = verticale,
/// Z = X × Y (sud), origine au sol aplani. Les feux sont redessinés chaque frame,
/// grossis avec la distance la nuit pour rester visibles, et clignotent s'il le faut.
/// </summary>
public sealed class LaunchComplex
{
    public const double PadRadius = 45.0;
    public const double PadSlab = 40.0;
    public const double RunwayHalfLength = 1300.0;
    public const double RunwayHalfWidth = 22.5;
    private const double RunwayZoneHalfLength = 1650.0;
    private const double RunwayZoneRadius = 170.0;

    /// <summary>Feu : position locale (m), couleur, taille (m), clignotant.</summary>
    /// <summary>Feu : position locale, couleur, taille ; <paramref name="Papi"/> &gt; 0 : feu d'approche, blanc vu au-dessus de cet angle (°), rouge en dessous.</summary>
    private readonly record struct Light(DVec3 Local, float R, float G, float B, double Size, bool Blink = false, double Papi = 0.0);

    private readonly PartModel _padModel = new();
    private readonly PartModel _runwayModel = new();
    private readonly List<Light> _padLights = [];
    private readonly List<Light> _runwayLights = [];

    /// <summary>Bâtiment ou engin modélisé (glTF NASA) posé sur une zone aplanie : fichier, échelle, lacet.</summary>
    private sealed record Showpiece(string File, double Scale, double YawDeg, DVec3 Direction, double Level, DVec3 Lift)
    {
        public PartModel? Model;
    }

    private readonly List<Showpiece> _showpieces = [];

    public LaunchSite Site { get; }
    public CelestialBody Body { get; }

    /// <summary>Verticale du pas de tir (repère du corps) et altitude de son sol aplani (m).</summary>
    public DVec3 PadDirection { get; }
    public double PadLevel { get; }

    /// <summary>Centre de la piste (repère du corps), son axe (tangent, vers l'est) et son altitude ; null sans piste.</summary>
    public DVec3? RunwayDirection { get; }
    public DVec3 RunwayAxis { get; }
    public double RunwayLevel { get; }

    /// <summary>Centre spatial du site (bâtiments, pas de tir et piste modélisés), null sinon.</summary>
    public SpaceCenter? Center { get; }

    public LaunchComplex(LaunchSite site, TerrainField field)
    {
        Site = site;
        Body = field.Body;
        PadDirection = site.BodyDirection();

        // Centre spatial d'un seul tenant : son pas de tir (à la verticale du site, hauteur du
        // socle) et sa piste remplacent les procéduraux ; rien d'autre à construire.
        if (site.Center is { } centerId && SpaceCenter.Load(centerId) is { } center)
        {
            Center = center;
            PadLevel = center.Place(field, PadDirection) - TerrainField.DeckThickness;
            if (center.Runway is { } rw)
            {
                var (dir, level) = center.Vertical((rw.A + rw.B) * 0.5);
                // seuil B (ouest) → seuil A (est) : l'axe de décollage de RunwayStart
                var axis = center.DirectionToBody((rw.A - rw.B).Normalized());
                RunwayDirection = dir;
                RunwayAxis = (axis - dir * axis.Dot(dir)).Normalized();
                RunwayLevel = level - TerrainField.DeckThickness;
            }
            return;
        }

        // Aéroport : rien que la piste, à l'emplacement et au cap réels (le « pas de tir » est son centre).
        if (site.RunwayHeading is { } heading)
        {
            var up = PadDirection;
            var east = DVec3.UnitY.Cross(up).Normalized();
            var north = up.Cross(east);
            var h = heading * Math.PI / 180.0;
            RunwayDirection = up;
            RunwayAxis = (north * Math.Cos(h) + east * Math.Sin(h)).Normalized();
            RunwayLevel = field.FlattenZone(up, RunwayAxis, RunwayZoneHalfLength, RunwayZoneRadius, RunwayHalfWidth + 8.0);
            PadLevel = RunwayLevel;
            BuildRunway(heading, terminal: true);
            return;
        }

        PadLevel = field.FlattenZone(PadDirection, DVec3.Zero, 0.0, PadRadius, PadSlab);
        BuildPad();

        // Cap Canaveral : le vrai bâtiment d'assemblage (VAB), une table de lancement mobile
        // et un transporteur, à 5 km à l'ouest-sud-ouest du pas de tir 39A (modèles NASA).
        if (site.Id == "canaveral")
        {
            AddShowpiece(field, "vab.glb", 11.7, 90.0, east: -4600.0, south: 2400.0, radius: 260.0, lift: 2.9);
            AddShowpiece(field, "mobile_launcher.glb", 48.0, 0.0, east: -4380.0, south: 2160.0, radius: 90.0, lift: 0.0);
            AddShowpiece(field, "crawler.glb", 4.5, 0.0, east: -4380.0, south: 2040.0, radius: 40.0, lift: 0.2);
        }

        if (field.HasSea)
        {
            // Piste à 3 km du pas de tir, du côté le plus plat et le plus sec.
            var up = PadDirection;
            var east = DVec3.UnitY.Cross(up).Normalized();
            var north = up.Cross(east);
            (DVec3 Dir, double Score) best = (DVec3.Zero, double.PositiveInfinity);
            foreach (var offset in new[] { north, -north, east, -east, (north + east).Normalized(), (north - east).Normalized() })
            {
                var dir = (up * field.Radius + offset * 3000.0).Normalized();
                var axis = (east - dir * east.Dot(dir)).Normalized();
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity, wet = 0;
                for (var i = -10; i <= 10; i++)
                {
                    var p = (dir * field.Radius + axis * (RunwayZoneHalfLength * i / 10.0)).Normalized();
                    var raw = field.RawHeight(p);
                    if (raw <= 0.0)
                        wet++;
                    var hgt = Math.Max(raw, 0.0);
                    (lo, hi) = (Math.Min(lo, hgt), Math.Max(hi, hgt));
                }
                var score = wet * 200.0 + (hi - lo);
                if (score < best.Score)
                    best = (dir, score);
            }

            var runway = best.Dir;
            RunwayAxis = (east - runway * east.Dot(runway)).Normalized();
            RunwayDirection = runway;
            RunwayLevel = field.FlattenZone(runway, RunwayAxis, RunwayZoneHalfLength, RunwayZoneRadius, RunwayHalfWidth + 8.0);
            BuildRunway(90.0);
        }
    }

    private void AddShowpiece(TerrainField field, string file, double scale, double yawDeg, double east, double south, double radius, double lift)
    {
        if (Models.ModelLibrary.PathOf(file) is null)
            return; // modèles NASA absents : rien à montrer
        var up = PadDirection;
        var e = DVec3.UnitY.Cross(up).Normalized();
        var s = e.Cross(up);
        var dir = (up * field.Radius + e * east + s * south).Normalized();
        var level = field.FlattenZone(dir, DVec3.Zero, 0.0, radius, 0.0);
        _showpieces.Add(new Showpiece(file, scale, yawDeg, dir, level, new DVec3(0.0, lift * scale, 0.0)));
    }

    // ------------------------------------------------------------------ pas de tir

    private void BuildPad()
    {
        var m = _padModel;
        var concrete = PartModel.Color(0.56, 0.56, 0.54, Finish.Matte);
        var darkConcrete = PartModel.Color(0.3, 0.3, 0.29, Finish.Matte);
        var steel = PartModel.Color(0.55, 0.56, 0.58, Finish.Metal);
        var red = PartModel.Color(0.72, 0.16, 0.1, Finish.Paint);
        var deck = TerrainField.DeckThickness;

        // Dalle, carneau vers le sud, couronne du pied de lancement.
        m.Lathe([(PadSlab, -3.0), (PadSlab, deck)], concrete, segs: 48, caps: true);
        m.Box(new DVec3(0.0, deck + 0.01, 24.0), PartModel.Axes, new DVec3(9.0, 0.03, 32.0), PartModel.Color(0.08, 0.08, 0.08, Finish.Matte));
        m.Disc(deck + 0.02, 4.0, 6.5, up: true, steel);
        for (var i = 0; i < 8; i++)
        {
            var a = i * Math.PI / 4.0 + Math.PI / 8.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            m.Box(dir * 5.2 + DVec3.UnitY * (deck + 0.6), (DVec3.UnitY.Cross(dir), DVec3.UnitY, dir), new DVec3(0.8, 1.2, 0.8), steel);
        }

        // Tour ombilicale en treillis, à l'ouest : 4 montants, ceintures tous les 6 m, croix de Saint-André.
        const double towerX = -24.0, half = 4.0, height = 78.0;
        for (var cx = -1; cx <= 1; cx += 2)
            for (var cz = -1; cz <= 1; cz += 2)
                m.Box(new DVec3(towerX + cx * half, height * 0.5, cz * half), PartModel.Axes, new DVec3(0.6, height, 0.6), red);
        for (var y = 0.0; y < height; y += 6.0)
        {
            foreach (var (c, s) in new[]
                     {
                         (new DVec3(towerX, y + 6.0, -half), new DVec3(half * 2.0, 0.35, 0.35)),
                         (new DVec3(towerX, y + 6.0, half), new DVec3(half * 2.0, 0.35, 0.35)),
                         (new DVec3(towerX - half, y + 6.0, 0.0), new DVec3(0.35, 0.35, half * 2.0)),
                         (new DVec3(towerX + half, y + 6.0, 0.0), new DVec3(0.35, 0.35, half * 2.0)),
                     })
                m.Box(c, PartModel.Axes, s, red);

            // Diagonales sur les quatre faces.
            foreach (var (faceCenter, along, normal) in new[]
                     {
                         (new DVec3(towerX, y + 3.0, -half), DVec3.UnitX, DVec3.UnitZ),
                         (new DVec3(towerX, y + 3.0, half), DVec3.UnitX, DVec3.UnitZ),
                         (new DVec3(towerX - half, y + 3.0, 0.0), DVec3.UnitZ, DVec3.UnitX),
                         (new DVec3(towerX + half, y + 3.0, 0.0), DVec3.UnitZ, DVec3.UnitX),
                     })
            {
                foreach (var sign in new[] { 1.0, -1.0 })
                {
                    var d = (along * (half * 2.0) + DVec3.UnitY * (6.0 * sign)).Normalized();
                    m.Box(faceCenter, (d, normal.Cross(d), normal), new DVec3(Math.Sqrt(64.0 + 36.0), 0.25, 0.25), red);
                }
            }
        }
        m.Box(new DVec3(towerX, height + 0.3, 0.0), PartModel.Axes, new DVec3(half * 2.6, 0.6, half * 2.6), steel);
        m.Lathe([(0.25, height), (0.12, height + 12.0)], steel, segs: 8);

        // Bras d'accès vers le lanceur.
        foreach (var y in new[] { 20.0, 40.0, 60.0 })
        {
            m.Box(new DVec3(towerX + half + 7.0, y, 0.0), PartModel.Axes, new DVec3(14.0, 1.3, 1.8), steel);
            m.Box(new DVec3(towerX + half + 13.5, y, 0.0), PartModel.Axes, new DVec3(1.2, 2.4, 2.4), PartModel.Color(0.85, 0.85, 0.83, Finish.Paint));
        }

        // Paratonnerres et mâts d'éclairage.
        foreach (var angle in new[] { 60.0, 180.0 + 20.0, 300.0 })
        {
            var a = angle * Math.PI / 180.0;
            var p = new DVec3(Math.Cos(a) * 37.0, 0.0, Math.Sin(a) * 37.0);
            m.Lathe([(0.6, 0.0), (0.25, 95.0)], PartModel.Color(0.8, 0.8, 0.78, Finish.Paint), segs: 10, offset: p);
            _padLights.Add(new Light(p + DVec3.UnitY * 95.5, 1f, 0.1f, 0.05f, 0.8, Blink: true));
        }
        foreach (var angle in new[] { 30.0, 120.0, 240.0, 330.0 })
        {
            var a = angle * Math.PI / 180.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var p = dir * 33.0;
            m.Lathe([(0.35, 0.0), (0.25, 26.0)], steel, segs: 8, offset: p);
            var toPad = (-dir + DVec3.UnitY * 0.35).Normalized();
            var side = DVec3.UnitY.Cross(toPad).Normalized();
            m.Box(p + DVec3.UnitY * 27.0 - dir * 0.6, (side, toPad.Cross(side), toPad), new DVec3(3.2, 2.0, 0.6), PartModel.Color(0.15, 0.15, 0.16, Finish.Metal));
            _padLights.Add(new Light(p + DVec3.UnitY * 27.0 - dir * 1.0, 1f, 0.93f, 0.75f, 1.6));
        }

        // Blockhaus.
        m.Box(new DVec3(26.0, 2.0, -22.0), PartModel.Axes, new DVec3(10.0, 4.6, 7.0), darkConcrete);

        // Balisage d'obstacle de la tour.
        _padLights.Add(new Light(new DVec3(towerX, height + 12.3, 0.0), 1f, 0.1f, 0.05f, 0.9, Blink: true));
        foreach (var y in new[] { 26.0, 52.0 })
            _padLights.Add(new Light(new DVec3(towerX - half - 0.4, y, 0.0), 1f, 0.12f, 0.05f, 0.6));
    }

    // ------------------------------------------------------------------ piste

    /// <summary>
    /// Piste (axe X du repère local, décollage vers +X au cap <paramref name="heading"/>), balisage, aire, hangar, tour,
    /// manche à air ; <paramref name="terminal"/> : aérogare et parkings d'un aéroport.
    /// </summary>
    private void BuildRunway(double heading, bool terminal = false)
    {
        var m = _runwayModel;
        var deck = TerrainField.DeckThickness;
        var asphalt = PartModel.Color(0.13, 0.13, 0.14, Finish.Matte);
        var shoulder = PartModel.Color(0.32, 0.32, 0.31, Finish.Matte);
        var paint = PartModel.Color(0.92, 0.92, 0.9, Finish.Matte);
        var concrete = PartModel.Color(0.5, 0.5, 0.48, Finish.Matte);
        const double L = RunwayHalfLength, W = RunwayHalfWidth;

        m.Box(new DVec3(0.0, deck * 0.5 - 0.5, 0.0), PartModel.Axes, new DVec3(2.0 * L, deck + 1.0, 2.0 * W), asphalt);
        foreach (var s in new[] { -1.0, 1.0 })
        {
            m.Box(new DVec3(0.0, deck * 0.5 - 0.52, s * (W + 4.0)), PartModel.Axes, new DVec3(2.0 * L + 60.0, deck + 0.96, 8.0), shoulder);
            m.Box(new DVec3(0.0, deck + 0.01, s * (W - 1.5)), PartModel.Axes, new DVec3(2.0 * L - 20.0, 0.02, 0.9), paint);
        }

        // Axe : tirets de 30 m tous les 60 m.
        for (var x = -L + 180.0; x <= L - 180.0; x += 60.0)
            m.Box(new DVec3(x, deck + 0.01, 0.0), PartModel.Axes, new DVec3(30.0, 0.02, 0.9), paint);

        foreach (var end in new[] { -1.0, 1.0 })
        {
            // Bandes de seuil (« touches de piano ») et zones de toucher.
            for (var k = 0; k < 4; k++)
                foreach (var s in new[] { -1.0, 1.0 })
                    m.Box(new DVec3(end * (L - 25.0), deck + 0.01, s * (3.0 + k * 4.5)), PartModel.Axes, new DVec3(40.0, 0.02, 1.8), paint);
            foreach (var s in new[] { -1.0, 1.0 })
                m.Box(new DVec3(end * (L - 330.0), deck + 0.01, s * 9.0), PartModel.Axes, new DVec3(45.0, 0.02, 6.0), paint);

            // Numéro lu depuis l'approche : le cap d'atterrissage en dizaines de degrés (09 au seuil ouest d'une piste est-ouest).
            var number = (int)Math.Round((end < 0.0 ? heading : heading + 180.0) % 360.0 / 10.0);
            Numerals(m, (number == 0 ? 36 : number).ToString("00"), end * (L - 95.0), end < 0.0 ? 1.0 : -1.0, deck + 0.012, paint);
        }

        // Aire de stationnement, bretelle, hangar (au nord, Z < 0), tour de contrôle, manche à air.
        m.Box(new DVec3(0.0, deck * 0.5 - 0.5, -40.0), PartModel.Axes, new DVec3(24.0, deck + 1.0, 30.0), asphalt);
        m.Box(new DVec3(0.0, deck * 0.5 - 0.5, -80.0), PartModel.Axes, new DVec3(240.0, deck + 1.0, 50.0), concrete);
        var hangar = PartModel.Color(0.78, 0.79, 0.8, Finish.Paint);
        m.Box(new DVec3(0.0, 6.0, -128.0), PartModel.Axes, new DVec3(96.0, 24.0, 44.0), hangar);
        m.Lathe([(18.0, -48.0), (18.0, 48.0)], hangar, segs: 24, caps: true, offset: new DVec3(0.0, 12.0, -128.0),
            rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX));
        m.Box(new DVec3(0.0, 9.0, -105.8), PartModel.Axes, new DVec3(80.0, 18.0, 0.4), PartModel.Color(0.22, 0.24, 0.27, Finish.Metal));
        m.Lathe([(3.0, 0.0), (2.4, 28.0)], concrete, segs: 16, caps: true, offset: new DVec3(160.0, 0.0, -95.0));
        m.Lathe([(5.0, 28.0), (5.4, 32.0), (4.6, 34.0)], PartModel.Color(0.12, 0.2, 0.25, Finish.Glass), segs: 16, caps: true, offset: new DVec3(160.0, 0.0, -95.0));
        _runwayLights.Add(new Light(new DVec3(160.0, 36.5, -95.0), 1f, 0.1f, 0.05f, 0.8, Blink: true));
        if (terminal)
        {
            // Aérogare : grand hall vitré au bord de l'aire, passerelles, parking devant.
            var glass = PartModel.Color(0.16, 0.26, 0.32, Finish.Glass);
            var wall = PartModel.Color(0.85, 0.85, 0.82, Finish.Paint);
            m.Box(new DVec3(-520.0, deck * 0.5 - 0.5, -95.0), PartModel.Axes, new DVec3(520.0, deck + 1.0, 80.0), concrete);
            m.Box(new DVec3(-520.0, 9.0, -150.0), PartModel.Axes, new DVec3(360.0, 18.0, 30.0), wall);
            m.Box(new DVec3(-520.0, 9.0, -134.8), PartModel.Axes, new DVec3(352.0, 14.0, 0.4), glass);
            m.Box(new DVec3(-520.0, 18.6, -150.0), PartModel.Axes, new DVec3(366.0, 1.2, 36.0), PartModel.Color(0.6, 0.6, 0.62, Finish.Metal));
            for (var x = -660.0; x <= -380.0; x += 70.0)
                m.Box(new DVec3(x, 5.0, -122.0), PartModel.Axes, new DVec3(4.0, 3.5, 22.0), wall);
            for (var x = -680.0; x <= -360.0; x += 160.0)
                _runwayLights.Add(new Light(new DVec3(x, 19.5, -150.0), 1f, 0.85f, 0.6f, 0.6));
        }
        m.Lathe([(0.15, 0.0), (0.1, 8.0)], paint, segs: 8, offset: new DVec3(-200.0, 0.0, -42.0));
        m.Lathe([(0.9, 0.0), (0.35, 4.0)], PartModel.Color(1.0, 0.45, 0.1, Finish.Paint), segs: 12, offset: new DVec3(-200.0, 7.5, -42.0),
            rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX));

        // Balisage : bords tous les 60 m, seuils verts, extrémités rouges, rampe d'approche, PAPI, bretelle.
        for (var x = -L; x <= L + 1.0; x += 60.0)
            foreach (var s in new[] { -1.0, 1.0 })
                _runwayLights.Add(new Light(new DVec3(x, deck + 0.35, s * (W + 1.0)), 1f, 0.95f, 0.8f, 0.5));
        foreach (var end in new[] { -1.0, 1.0 })
        {
            for (var z = -W; z <= W + 0.1; z += 3.0)
            {
                _runwayLights.Add(new Light(new DVec3(end * (L + 3.0), deck + 0.35, z), 0.2f, 1f, 0.3f, 0.5));
                _runwayLights.Add(new Light(new DVec3(end * (L - 3.0), deck + 0.35, z), 1f, 0.15f, 0.1f, 0.4));
            }
            for (var d = 30.0; d <= 330.0; d += 30.0)
            {
                for (var z = -6.0; z <= 6.1; z += 3.0)
                    _runwayLights.Add(new Light(new DVec3(end * (L + d), 0.8, z), 1f, 1f, 0.95f, 0.5));
                if (Math.Abs(d - 150.0) < 1.0)
                    for (var z = -18.0; z <= 18.1; z += 3.0)
                        _runwayLights.Add(new Light(new DVec3(end * (L + d), 0.8, z), 1f, 1f, 0.95f, 0.5));
            }
            // PAPI : quatre feux à gauche du seuil ; le plus proche de la piste vire au blanc au-dessus de 3,5°,
            // le plus éloigné au-dessus de 2,5° : sur la pente de 3°, deux blancs et deux rouges.
            for (var k = 0; k < 4; k++)
                _runwayLights.Add(new Light(new DVec3(end * (L - 330.0), 1.0, (W + 12.0 + k * 9.0)),
                    1f, 1f, 0.95f, 0.7, Papi: 3.5 - k / 3.0));
        }
        for (var z = -W - 2.0; z >= -55.0; z -= 8.0)
            _runwayLights.Add(new Light(new DVec3(0.0, deck + 0.3, z), 0.2f, 0.9f, 0.4f, 0.35));
    }

    /// <summary>Chiffres à sept segments peints sur la piste : lus vers +X (<paramref name="facing"/> = 1) ou −X.</summary>
    private static void Numerals(PartModel m, string text, double x, double facing, double y, uint color)
    {
        const double h = 18.0, w = 8.0, t = 1.6, gap = 3.0;
        // Bits : a=1, b=2, c=4, d=8, e=16, f=32, g=64 (comme le DSKY).
        int Mask(char c) => c switch
        {
            '0' => 0b0111111, '1' => 0b0000110, '2' => 0b1011011, '3' => 0b1001111, '4' => 0b1100110,
            '5' => 0b1101101, '6' => 0b1111101, '7' => 0b0000111, '8' => 0b1111111, '9' => 0b1101111, _ => 0,
        };
        // Repère du glyphe : u vers la droite du pilote, v vers le haut du chiffre (sens d'avance).
        var forward = new DVec3(facing, 0.0, 0.0);
        var right = new DVec3(0.0, 0.0, facing); // pilote face à +X : sa droite est +Z (sud)
        var total = text.Length * w + (text.Length - 1) * gap;
        for (var i = 0; i < text.Length; i++)
        {
            var mask = Mask(text[i]);
            var u0 = -total * 0.5 + i * (w + gap);
            (int Bit, double U, double V, double Du, double Dv)[] segments =
            [
                (1, u0 + w * 0.5, h, w, t), (2, u0 + w, h * 0.75, t, h * 0.5), (4, u0 + w, h * 0.25, t, h * 0.5),
                (8, u0 + w * 0.5, 0.0, w, t), (16, u0, h * 0.25, t, h * 0.5), (32, u0, h * 0.75, t, h * 0.5),
                (64, u0 + w * 0.5, h * 0.5, w, t),
            ];
            foreach (var (bit, u, v, du, dv) in segments)
            {
                if ((mask & bit) == 0)
                    continue;
                var center = new DVec3(x, y, 0.0) + right * u + forward * (v - h * 0.5);
                m.Box(center, PartModel.Axes, new DVec3(dv, 0.02, du), color);
            }
        }
    }

    // ------------------------------------------------------------------ par frame

    /// <summary>
    /// Ajoute pas de tir et piste à la scène s'ils sont à moins de 80 km de la caméra.
    /// <paramref name="night"/> (0 jour … 1 nuit) règle l'éclat des feux.
    /// </summary>
    public void Append(SceneView scene, BodyFrame frame, DVec3 bodyAbs, DVec3 camPos, double night, double time)
    {
        if (Center is { } center)
        {
            center.Append(scene, frame, bodyAbs, camPos, night, time);
            return;
        }
        AppendSite(scene, frame, bodyAbs, camPos, PadDirection, PadLevel, null, _padModel, _padLights, night, time);
        if (RunwayDirection is { } runway)
            AppendSite(scene, frame, bodyAbs, camPos, runway, RunwayLevel, RunwayAxis, _runwayModel, _runwayLights, night, time);

        foreach (var piece in _showpieces)
        {
            var (origin, q) = Place(frame, bodyAbs, piece.Direction, piece.Level, null);
            var rel = origin - camPos;
            if (rel.Length() > 60e3)
                continue;
            if (piece.Model is null && Models.ModelLibrary.File(piece.File) is { } source)
                piece.Model = Models.ModelLibrary.Place(source.Mesh, new DVec3(piece.Scale, piece.Scale, piece.Scale),
                    DQuat.FromAxisAngle(DVec3.UnitY, piece.YawDeg * Math.PI / 180.0), piece.Lift);
            if (piece.Model is { } model)
                VesselMesh.AddModel(scene, model, rel, q);
        }
    }

    /// <summary>Position et base (est/axe, verticale, sud) d'une installation dans le repère racine.</summary>
    private (DVec3 Origin, DQuat Rotation) Place(BodyFrame frame, DVec3 bodyAbs, DVec3 direction, double level, DVec3? axis)
    {
        var up = direction;
        var x = axis ?? DVec3.UnitY.Cross(up).Normalized();
        var z = x.Cross(up);
        var origin = bodyAbs + frame.ToInertial(up * (Body.Radius + level));
        var q = DQuat.FromBasis(frame.ToInertial(x), frame.ToInertial(up), frame.ToInertial(z));
        return (origin, q);
    }

    private void AppendSite(SceneView scene, BodyFrame frame, DVec3 bodyAbs, DVec3 camPos, DVec3 direction, double level,
        DVec3? axis, PartModel model, List<Light> lights, double night, double time)
    {
        var (origin, q) = Place(frame, bodyAbs, direction, level, axis);
        var rel = origin - camPos;
        if (rel.Length() > 80e3)
            return;
        VesselMesh.AddModel(scene, model, rel, q);

        static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        var (ax, ay, az) = (F(q.Rotate(DVec3.UnitX)), F(q.Rotate(DVec3.UnitY)), F(q.Rotate(DVec3.UnitZ)));
        var blinkOn = (time % 1.2) < 0.6;
        var brightness = (float)(0.35 + 0.65 * night);
        foreach (var light in lights)
        {
            if (light.Blink && !blinkOn)
                continue;
            var p = rel + q.Rotate(light.Local);
            // La nuit, le feu garde au moins ~3 pixels de large quelle que soit la distance.
            var size = Math.Max(light.Size, night > 0.05 ? p.Length() * scene.PixelAngle * 3.0 * night : 0.0);
            var (r, g, b) = (light.R, light.G, light.B);
            if (light.Papi > 0.0)
            {
                // Angle sous lequel on voit le feu, au-dessus de l'horizontale du site ; un peu plus gros (visibles de loin).
                var elevation = Math.Asin(Math.Clamp(-p.Dot(q.Rotate(DVec3.UnitY)) / Math.Max(p.Length(), 1e-6), -1.0, 1.0)) * 180.0 / Math.PI;
                (r, g, b) = elevation >= light.Papi ? (1f, 1f, 0.95f) : (1f, 0.12f, 0.08f);
                size = Math.Max(size, p.Length() * scene.PixelAngle * 4.0);
            }
            var color = MeshVertex.Rgba(r * brightness, g * brightness, b * brightness, 0f);
            VesselMesh.AddLight(scene, p, ax, ay, az, size, color);
        }
    }

    /// <summary>Spot du pas de tir pour l'éclairage nocturne du lanceur : position (repère racine).</summary>
    public DVec3 PadLightPosition(BodyFrame frame, DVec3 bodyAbs) =>
        Place(frame, bodyAbs, PadDirection, PadLevel, null).Origin + frame.ToInertial(PadDirection) * 30.0;

    /// <summary>
    /// Pose un avion au seuil ouest de la piste, nez vers l'est, sur ses roues.
    /// Renvoie position et attitude (repère inertiel, relatifs au centre du corps).
    /// </summary>
    public (DVec3 Position, DQuat Attitude)? RunwayStart(Vessel vessel, BodyFrame frame)
    {
        if (RunwayDirection is not { } runway)
            return null;

        // « Bas » du vaisseau : la moyenne des jambes de train (repère du vaisseau).
        var down = DVec3.Zero;
        foreach (var wheel in vessel.Wheels)
            down += wheel.Part.Rotation.Rotate(DVec3.UnitX);
        if (down.LengthSquared() < 1e-9)
            down = -DVec3.UnitZ;
        down = (down - DVec3.UnitY * down.Dot(DVec3.UnitY)).Normalized();
        var upV = -down;
        var qv = DQuat.FromBasis(DVec3.UnitY.Cross(upV), DVec3.UnitY, upV);

        var up = frame.ToInertial(runway);
        var forward = frame.ToInertial(RunwayAxis);
        var qw = DQuat.FromBasis(forward.Cross(up), forward, up);
        var attitude = qw * qv.Conjugate();

        // Hauteur : les roues touchent juste le sol (≈ 10 cm d'enfoncement).
        var lowest = 0.0;
        foreach (var wheel in vessel.Wheels)
        {
            var (mount, leg, _, _) = Vessel.WheelFrame(wheel.Part, wheel);
            var tip = mount - vessel.CenterOfMassLocal + leg * wheel.Reach;
            lowest = Math.Max(lowest, -tip.Dot(upV));
        }
        if (lowest <= 0.0)
            lowest = vessel.BoundingRadius;

        var start = runway * (Body.Radius + RunwayLevel + TerrainField.DeckThickness) + RunwayAxis * -(RunwayHalfLength - 150.0);
        var startDir = start.Normalized();
        var position = frame.ToInertial(startDir * (Body.Radius + RunwayLevel + TerrainField.DeckThickness + lowest - 0.1));
        return (position, attitude);
    }
}

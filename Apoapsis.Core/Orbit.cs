namespace Apoapsis.Core;

/// <summary>
/// Orbite képlérienne (coniques raccordées), port fidèle de <c>core/orbit/orbit.gd</c>.
/// Repère « convention Godot » : Y = nord (normale du plan de référence).
///
/// On stocke la base périfocale P (vers le périapside), Q, W (normale) plutôt que
/// des angles : pas de singularité pour les orbites circulaires/équatoriales.
/// Tout est en double ; angles en radians, distances en mètres.
/// </summary>
public sealed class Orbit
{
    private const double Eps = 1e-9;

    /// <summary>Paramètre gravitationnel du corps (m³/s²).</summary>
    public double Mu;

    /// <summary>Excentricité.</summary>
    public double E;

    /// <summary>Paramètre (semi-latus rectum, m).</summary>
    public double Parameter;

    /// <summary>Demi-grand axe (m, négatif si hyperbole).</summary>
    public double A;

    /// <summary>Anomalie moyenne à l'époque (rad).</summary>
    public double M0;

    /// <summary>Temps universel de référence (s depuis J2000).</summary>
    public double Epoch;

    /// <summary>Base périfocale : vers le périapside.</summary>
    public DVec3 P = new(1, 0, 0);

    /// <summary>Base périfocale : dans le plan orbital, à 90° après le périapside.</summary>
    public DVec3 Q = new(0, 0, -1);

    /// <summary>Normale du plan orbital.</summary>
    public DVec3 W = new(0, 1, 0);

    /// <summary>
    /// Orbite à partir d'éléments classiques (angles en radians).
    /// Rotation 3-1-3 dans le repère mathématique (Z nord), passage au repère Godot (Y nord).
    /// </summary>
    public static Orbit FromElements(
        double mu, double sma, double ecc, double inc, double lan,
        double argp, double meanAnomaly, double t = 0.0)
    {
        var o = new Orbit
        {
            Mu = mu,
            A = sma,
            E = ecc,
            Parameter = sma * (1.0 - ecc * ecc),
            M0 = meanAnomaly,
            Epoch = t,
        };
        var cO = Math.Cos(lan); var sO = Math.Sin(lan);
        var ci = Math.Cos(inc); var si = Math.Sin(inc);
        var cw = Math.Cos(argp); var sw = Math.Sin(argp);
        o.P = MathToGodot(cO * cw - sO * sw * ci, sO * cw + cO * sw * ci, sw * si);
        o.Q = MathToGodot(-cO * sw - sO * cw * ci, -sO * sw + cO * cw * ci, cw * si);
        o.W = MathToGodot(sO * si, -cO * si, ci);
        return o;
    }

    /// <summary>Orbite à partir d'un vecteur d'état (r, v relatifs au corps) au temps t.</summary>
    public static Orbit FromState(DVec3 r, DVec3 v, double mu, double t)
    {
        var o = new Orbit { Mu = mu, Epoch = t };
        var rl = r.Length();
        var h = r.Cross(v);
        var hl = h.Length();
        if (hl < Eps)
        {
            // Trajectoire radiale (chute verticale) : on triche avec un h minuscule.
            h = r.Cross(v + r.AnyPerpendicular() * 1e-6);
            hl = h.Length();
        }
        var ev = (r * (v.LengthSquared() - mu / rl) - v * r.Dot(v)) * (1.0 / mu);
        o.E = ev.Length();
        o.Parameter = hl * hl / mu;
        o.A = Math.Abs(1.0 - o.E) > Eps ? o.Parameter / (1.0 - o.E * o.E) : double.PositiveInfinity;
        o.W = h / hl;
        if (o.E > 1e-7)
            o.P = ev / o.E;
        else
        {
            o.E = 0.0;
            o.P = r / rl;
        }
        o.Q = o.W.Cross(o.P);
        var nu = Math.Atan2(r.Dot(o.Q), r.Dot(o.P));
        o.M0 = o.MeanFromTrue(nu);
        return o;
    }

    private static DVec3 MathToGodot(double mx, double my, double mz) => new(mx, mz, -my);

    // --- Grandeurs dérivées -------------------------------------------------

    public bool IsHyperbolic() => E >= 1.0;

    public double Periapsis() => Parameter / (1.0 + E);

    public double Apoapsis() => E < 1.0 ? Parameter / (1.0 - E) : double.PositiveInfinity;

    public double Period() => E < 1.0 ? 2.0 * Math.PI * Math.Sqrt(A * A * A / Mu) : double.PositiveInfinity;

    public double MeanMotion()
    {
        var aa = Math.Abs(A);
        return Math.Sqrt(Mu / (aa * aa * aa));
    }

    /// <summary>Inclinaison sur le plan de référence (rad).</summary>
    public double Inclination() => Math.Acos(Math.Clamp(W.Y, -1.0, 1.0));

    /// <summary>Inclinaison par rapport à l'équateur d'un corps de pôle <paramref name="pole"/>.</summary>
    public double InclinationTo(DVec3 pole) => Math.Acos(Math.Clamp(W.Dot(pole), -1.0, 1.0));

    public double RadiusAt(double nu) => Parameter / (1.0 + E * Math.Cos(nu));

    /// <summary>Anomalie vraie maximale atteignable (hyperbole : asymptote).</summary>
    public double MaxTrueAnomaly() => E >= 1.0 ? Math.Acos(-1.0 / E) : Math.PI;

    // --- Anomalies ---------------------------------------------------------

    public double MeanFromTrue(double nu)
    {
        if (E < 1.0)
        {
            var Eanom = 2.0 * Math.Atan2(Math.Sqrt(1.0 - E) * Math.Sin(nu / 2.0), Math.Sqrt(1.0 + E) * Math.Cos(nu / 2.0));
            return Eanom - E * Math.Sin(Eanom);
        }
        var H = 2.0 * Math.Atanh(Math.Sqrt((E - 1.0) / (E + 1.0)) * Math.Tan(nu / 2.0));
        return E * Math.Sinh(H) - H;
    }

    public double TrueFromMean(double m)
    {
        if (E < 1.0)
        {
            m = FPosMod(m + Math.PI, 2.0 * Math.PI) - Math.PI;
            var Eanom = E < 0.8 ? m : Math.PI * Math.Sign(m);
            for (var i = 0; i < 50; i++)
            {
                var d = (Eanom - E * Math.Sin(Eanom) - m) / (1.0 - E * Math.Cos(Eanom));
                Eanom -= d;
                if (Math.Abs(d) < 1e-13)
                    break;
            }
            return 2.0 * Math.Atan2(Math.Sqrt(1.0 + E) * Math.Sin(Eanom / 2.0), Math.Sqrt(1.0 - E) * Math.Cos(Eanom / 2.0));
        }
        var H = Math.Asinh(m / E);
        for (var i = 0; i < 80; i++)
        {
            var d = (E * Math.Sinh(H) - H - m) / (E * Math.Cosh(H) - 1.0);
            H -= d;
            if (Math.Abs(d) < 1e-13)
                break;
        }
        return 2.0 * Math.Atan(Math.Sqrt((E + 1.0) / (E - 1.0)) * Math.Tanh(H / 2.0));
    }

    public double MeanAt(double t) => M0 + MeanMotion() * (t - Epoch);

    public double TrueAnomalyAt(double t) => TrueFromMean(MeanAt(t));

    /// <summary>Temps universel du prochain passage à l'anomalie vraie nu (après t).</summary>
    public double NextTimeAtTrue(double nu, double t)
    {
        var dm = MeanFromTrue(nu) - MeanAt(t);
        if (E < 1.0)
            dm = FPosMod(dm, 2.0 * Math.PI);
        return t + dm / MeanMotion();
    }

    // --- Vecteurs d'état ---------------------------------------------------

    public DVec3 PositionAtTrue(double nu)
    {
        var r = RadiusAt(nu);
        return P * (r * Math.Cos(nu)) + Q * (r * Math.Sin(nu));
    }

    public DVec3 VelocityAtTrue(double nu)
    {
        var k = Math.Sqrt(Mu / Parameter);
        return P * (-k * Math.Sin(nu)) + Q * (k * (E + Math.Cos(nu)));
    }

    public DVec3 PositionAt(double t) => PositionAtTrue(TrueAnomalyAt(t));

    public DVec3 VelocityAt(double t) => VelocityAtTrue(TrueAnomalyAt(t));

    /// <summary>Anomalie vraie où le rayon vaut r (branche montante, ≥ 0), ou NaN.</summary>
    public double TrueAtRadius(double r)
    {
        var c = E > Eps ? (Parameter / r - 1.0) / E : 2.0;
        if (Math.Abs(c) > 1.0)
            return double.NaN;
        return Math.Acos(c);
    }

    /// <summary>Points de la trajectoire (pour l'affichage), coupée au rayon max.</summary>
    public DVec3[] SamplePoints(int count, double maxRadius = double.PositiveInfinity)
    {
        var pts = new DVec3[count + 1];
        var nuMax = Math.PI;
        if (E >= 1.0)
            nuMax = MaxTrueAnomaly() - 1e-3;
        if (double.IsFinite(maxRadius))
        {
            var nr = TrueAtRadius(maxRadius);
            if (!double.IsNaN(nr))
                nuMax = Math.Min(nuMax, nr);
        }
        var closed = E < 1.0 && nuMax >= Math.PI;
        for (var i = 0; i <= count; i++)
        {
            var nu = -nuMax + 2.0 * nuMax * i / count;
            pts[i] = PositionAtTrue(nu);
        }
        if (closed)
            pts[count] = pts[0];
        return pts;
    }

    private static double FPosMod(double a, double b) => ((a % b) + b) % b;
}

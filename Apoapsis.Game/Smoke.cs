using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Fumée et vapeur (particules) : nuage qui roule au sol sous un lanceur au décollage
/// (poussière sur un corps sans air), traînée de condensation derrière les moteurs dans
/// l'atmosphère (plus épaisse pour les propulseurs à poudre). Les bouffées sont des
/// panneaux face à la caméra, dessinés en dernier dans une passe transparente.
/// Positions relatives au centre du corps, freinées vers l'air qui tourne avec lui. Avions : traînées de condensation
/// des réacteurs au-dessus de 8 km (air glacé), fumée bleutée des pneus qui touchent la piste à l'atterrissage.
/// </summary>
public sealed class Smoke
{
    private struct Puff
    {
        public DVec3 Pos, Vel;
        public double Age, Life, Size0, Size1, Seed;
        public float Opacity, Shade;
        public bool Dust, Glow;
    }

    public const int MaxPuffs = 1800;

    private readonly List<Puff> _puffs = [];
    private CelestialBody? _body;
    private double _groundBudget, _trailBudget, _plasmaBudget, _steamBudget, _contrailBudget;

    /// <summary>Roues au sol à la frame précédente (pour voir le contact à l'atterrissage).</summary>
    private readonly HashSet<WheelModule> _rolling = [];

    /// <summary>Altitude au-dessus de laquelle les réacteurs laissent des traînées de condensation (m).</summary>
    public const double ContrailAltitude = 8000.0;

    public int Count => _puffs.Count;

    /// <summary>Bouffées de traînée de condensation en vie (tests).</summary>
    public int ContrailPuffs => _puffs.Count(p => p.Life >= 25.0);

    /// <summary>Contacts de pneus fumants depuis le début (tests).</summary>
    public int TireSmokes { get; private set; }

    public void Clear() => _puffs.Clear();

    public void Update(Game game, double dt, bool realTime)
    {
        var v = game.Vessel;
        if (!realTime || dt <= 0.0 || v.RefBody != _body)
        {
            _puffs.Clear();
            _rolling.Clear();
            _body = v.RefBody;
            if (!realTime || dt <= 0.0)
                return;
        }
        var body = v.RefBody;
        var rng = Random.Shared;

        // Émission : poussée réelle des moteurs allumés.
        var engines = v.ActiveEngines.Where(e => v.Throttle > 0.0 || e.Solid).ToList();
        var thrust = engines.Count == 0 ? 0.0 : v.AvailableThrust() * Math.Max(v.Throttle, engines.Any(e => e.Solid) ? 1.0 : 0.0);
        if (thrust > 1000.0)
        {
            var up = v.Position.Normalized();
            var solid = engines.Any(e => e.Solid);
            var power = Math.Clamp(Math.Log10(thrust / 1e4), 0.3, 3.0); // 10 kN … 10 MN
            var height = game.RadarAltitude;
            var exhaust = v.Position - v.Nose * Math.Max(v.BoundingRadius * 0.8, 2.0);
            var air = body.HasAtmosphere ? Math.Clamp(v.Density / 1.2, 0.0, 1.0) : 0.0;
            // Teinte de la traînée selon les ergols : kérosène sombre (riche en suie), hydrogène blanc et léger
            // (vapeur d'eau), poudre blanc cassé, très dense.
            var kero = engines.Any(e => e.PlumeKind == "kerolox");
            var hydro = !solid && !kero && engines.Any(e => e.PlumeKind == "hydrolox");

            // Nuage au sol (ou poussière sans air), tant que le jet touche le sol.
            var reach = 60.0 * power;
            if (height < reach)
            {
                _groundBudget += dt * 60.0 * power * (1.0 - height / reach);
                for (; _groundBudget >= 1.0; _groundBudget -= 1.0)
                {
                    var side = (up.AnyPerpendicular().Normalized() * (rng.NextDouble() * 2 - 1)
                                + up.Cross(up.AnyPerpendicular()).Normalized() * (rng.NextDouble() * 2 - 1)).Normalized();
                    var ground = v.Position - up * height + side * (rng.NextDouble() * 6.0);
                    var spread = (12.0 + 18.0 * rng.NextDouble()) * power * (1.0 - 0.6 * height / reach);
                    _puffs.Add(new Puff
                    {
                        Pos = ground + up * (1.0 + rng.NextDouble() * 2.0),
                        Vel = Vessel.SurfaceVelocity(body, ground) + side * spread + up * (air > 0 ? 3.0 + 4.0 * rng.NextDouble() : 1.0),
                        Life = air > 0 ? 9.0 + 6.0 * rng.NextDouble() : 3.0 + 2.0 * rng.NextDouble(),
                        Size0 = 3.0 * power, Size1 = (air > 0 ? 18.0 : 8.0) * power,
                        Opacity = air > 0 ? 0.55f : 0.35f, Shade = (float)(0.8 + 0.15 * rng.NextDouble()),
                        Seed = rng.NextDouble() * 100.0, Dust = air <= 0,
                    });
                }
            }

            // Traînée dans l'atmosphère.
            if (air > 0.02 && v.AirSpeed > 5.0)
            {
                _trailBudget += dt * (solid ? 30.0 : 14.0) * Math.Min(power, 2.0);
                for (; _trailBudget >= 1.0; _trailBudget -= 1.0)
                {
                    var back = exhaust - v.Velocity.Normalized() * rng.NextDouble() * Math.Min(v.AirSpeed * dt, 40.0);
                    _puffs.Add(new Puff
                    {
                        Pos = back,
                        Vel = Vessel.SurfaceVelocity(body, back) + (v.Velocity - Vessel.SurfaceVelocity(body, back)) * 0.1,
                        Life = (solid ? 14.0 : 5.0) * (0.6 + 0.4 * air),
                        Size0 = 2.0 * power, Size1 = (solid ? 14.0 : 7.0) * power,
                        Opacity = (float)((solid ? 0.6 : hydro ? 0.18 : kero ? 0.42 : 0.3) * Math.Sqrt(air)),
                        Shade = solid ? 0.85f : kero ? 0.42f : 0.97f,
                        Seed = rng.NextDouble() * 100.0,
                    });
                }
            }
        }
        else
            _groundBudget = _trailBudget = 0.0;

        // Pas de tir terrestre : le déluge d'eau sous le lanceur part en vapeur, une colonne blanche qui monte des
        // carneaux de part et d'autre (les premières secondes, jusqu'à ~150 m).
        if (thrust > 1e6 && body.Id == "earth" && game.RadarAltitude < 150.0 && game.Site is not null)
        {
            _steamBudget += dt * 30.0;
            var up = v.Position.Normalized();
            var side = up.AnyPerpendicular().Normalized();
            for (; _steamBudget >= 1.0; _steamBudget -= 1.0)
            {
                var s = rng.NextDouble() < 0.5 ? -1.0 : 1.0;
                var foot = v.Position - up * game.RadarAltitude + side * (s * (35.0 + 15.0 * rng.NextDouble()));
                _puffs.Add(new Puff
                {
                    Pos = foot + up * 2.0,
                    Vel = Vessel.SurfaceVelocity(body, foot) + up * (12.0 + 10.0 * rng.NextDouble()) + side * (s * 6.0 * rng.NextDouble()),
                    Life = 8.0 + 5.0 * rng.NextDouble(),
                    Size0 = 8.0, Size1 = 40.0,
                    Opacity = 0.32f, Shade = 1f,
                    Seed = rng.NextDouble() * 100.0,
                });
            }
        }
        else
            _steamBudget = 0.0;

        // Traînées de condensation : réacteurs allumés dans l'air glacé de haute altitude (vapeur d'eau des gaz qui gèle).
        var jets = v.ActiveEngines.Where(e => e.AirBreathing && e.CurrentThrust > 0.0).ToList();
        if (jets.Count > 0 && body.HasAtmosphere && v.AltitudeM > ContrailAltitude && v.AirSpeed > 50.0)
        {
            _contrailBudget += dt * 25.0;
            for (; _contrailBudget >= 1.0; _contrailBudget -= 1.0)
            {
                var jet = jets[rng.Next(jets.Count)];
                var exit = v.Position + v.Attitude.Rotate(jet.Part.Position - v.CenterOfMassLocal)
                           - v.Velocity.Normalized() * (3.0 + rng.NextDouble() * Math.Min(v.AirSpeed * dt, 30.0));
                _puffs.Add(new Puff
                {
                    Pos = exit,
                    Vel = Vessel.SurfaceVelocity(body, exit),
                    Life = 25.0 + 10.0 * rng.NextDouble(),
                    Size0 = 1.0, Size1 = 14.0,
                    Opacity = 0.45f, Shade = 1f,
                    Seed = rng.NextDouble() * 100.0,
                });
            }
        }
        else
            _contrailBudget = 0.0;

        // Pneus qui touchent la piste vite : bouffée de caoutchouc brûlé (la roue passe d'un coup à la vitesse du sol).
        foreach (var part in v.Parts)
        {
            if (part.Module<WheelModule>() is not { } w)
                continue;
            if (w.Grounded && !_rolling.Contains(w) && v.AirSpeed > 25.0 && body.HasAtmosphere)
            {
                var (mount, leg, _, _) = Vessel.WheelFrame(part, w);
                var contact = v.Position + v.Attitude.Rotate(mount + leg * w.Reach - v.CenterOfMassLocal);
                var ground = Vessel.SurfaceVelocity(body, contact);
                TireSmokes++;
                for (var k = 0; k < 10; k++)
                    _puffs.Add(new Puff
                    {
                        Pos = contact + v.Position.Normalized() * 0.3,
                        Vel = ground + (v.Velocity - ground) * (0.15 * rng.NextDouble()) + v.Position.Normalized() * rng.NextDouble(),
                        Life = 1.5 + 1.5 * rng.NextDouble(),
                        Size0 = 0.6, Size1 = 4.0 + 2.0 * rng.NextDouble(),
                        Opacity = 0.5f, Shade = 0.82f,
                        Seed = rng.NextDouble() * 100.0,
                    });
            }
            if (w.Grounded)
                _rolling.Add(w);
            else
                _rolling.Remove(w);
        }

        // Rentrée : sillage de plasma lumineux (bouffées émissives laissées derrière).
        var plasma = v.PlasmaIntensity;
        if (plasma > 0.05 && v.AirSpeed > 1000.0)
        {
            _plasmaBudget += dt * 40.0 * plasma;
            var radius = Math.Max(v.BoundingRadius, 1.5);
            for (; _plasmaBudget >= 1.0; _plasmaBudget -= 1.0)
            {
                var wake = v.Position - v.Velocity.Normalized() * radius * (0.5 + rng.NextDouble());
                _puffs.Add(new Puff
                {
                    Pos = wake,
                    Vel = v.Velocity * (0.9 + 0.08 * rng.NextDouble()),
                    Life = 0.8 + 0.8 * rng.NextDouble(),
                    Size0 = radius * 2.0, Size1 = radius * (6.0 + 6.0 * plasma),
                    Opacity = (float)(0.35 + 0.4 * plasma), Shade = (float)(0.7 + 0.3 * plasma),
                    Seed = rng.NextDouble() * 100.0, Glow = true,
                });
            }
        }
        else
            _plasmaBudget = 0.0;

        // Mouvement : la vitesse tend vers celle de l'air (qui tourne avec le corps) ;
        // sans air, la poussière retombe.
        var damping = Math.Exp(-dt * (body.HasAtmosphere ? 0.5 : 0.05));
        var g = body.Mu / (body.Radius * body.Radius);
        for (var i = _puffs.Count - 1; i >= 0; i--)
        {
            var p = _puffs[i];
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                _puffs.RemoveAt(i);
                continue;
            }
            var wind = Vessel.SurfaceVelocity(body, p.Pos);
            p.Vel = wind + (p.Vel - wind) * damping;
            if (p.Dust)
                p.Vel -= p.Pos.Normalized() * g * dt;
            p.Pos += p.Vel * dt;
            _puffs[i] = p;
        }
        if (_puffs.Count > MaxPuffs)
            _puffs.RemoveRange(0, _puffs.Count - MaxPuffs);
    }

    /// <summary>Ajoute les bouffées à la scène (après tous les maillages opaques).</summary>
    public void Append(SceneView scene, DVec3 bodyAbs, DVec3 camPos)
    {
        if (_puffs.Count == 0)
            return;
        if (scene.MeshBlendStart < 0)
            scene.MeshBlendStart = scene.MeshIndexCount;
        // Du plus loin au plus proche : le mélange alpha veut cet ordre.
        var order = Enumerable.Range(0, _puffs.Count)
            .Select(i => (i, d: (bodyAbs + _puffs[i].Pos - camPos).LengthSquared()))
            .OrderByDescending(x => x.d).Select(x => x.i);
        const double km = 1e-3;
        foreach (var i in order)
        {
            if (scene.MeshVertexCount + 4 > SceneView.MaxMeshVertices || scene.MeshIndexCount + 6 > SceneView.MaxMeshIndices)
                break;
            var p = _puffs[i];
            var center = bodyAbs + p.Pos - camPos;
            var dist = center.Length();
            if (dist < 1.0 || dist > (p.Glow ? 200e3 : 30e3))
                continue;
            var t = p.Age / p.Life;
            var size = p.Size0 + (p.Size1 - p.Size0) * Math.Sqrt(t);
            var fade = Math.Min(p.Age / (p.Glow ? 0.03 : 0.4), 1.0) * (t > 0.6 ? (1.0 - t) / 0.4 : 1.0);
            var dir = center / dist;
            var right = dir.Cross(Math.Abs(dir.Y) < 0.95 ? DVec3.UnitY : DVec3.UnitX).Normalized();
            var up = right.Cross(dir);
            // Rotation propre de chaque bouffée (évite les motifs alignés).
            var (s, c) = Math.SinCos(p.Seed);
            (right, up) = (right * c + up * s, up * c - right * s);
            var alpha = (float)(p.Opacity * fade);
            var color = p.Glow ? MeshVertex.Rgba(1f, 0.45f + 0.35f * p.Shade * (float)(1.0 - t), 0.25f + 0.3f * (float)(1.0 - t), alpha)
                : p.Dust ? MeshVertex.Rgba(0.62f * p.Shade, 0.58f * p.Shade, 0.52f * p.Shade, alpha)
                : MeshVertex.Rgba(p.Shade, p.Shade, p.Shade, alpha);
            var n = -dir;
            var start = scene.MeshVertexCount;
            for (var k = 0; k < 4; k++)
            {
                var (u, w) = k switch { 0 => (0f, 0f), 1 => (1f, 0f), 2 => (1f, 1f), _ => (0f, 1f) };
                var pos = (center + right * ((u - 0.5) * size) + up * ((w - 0.5) * size)) * km;
                scene.MeshVertices[start + k] = new MeshVertex
                {
                    X = (float)pos.X, Y = (float)pos.Y, Z = (float)pos.Z,
                    Nx = (float)n.X, Ny = (float)n.Y, Nz = (float)n.Z,
                    Color = color,
                    Lx = (float)p.Seed, Ly = p.Glow ? 1f : 0f, Lz = 0f,
                    Material = PartModel.Mat.Smoke,
                    U = u, V = w, Layer = -1f,
                };
            }
            scene.MeshVertexCount += 4;
            var idx = scene.MeshIndices;
            var j = scene.MeshIndexCount;
            idx[j] = (uint)start; idx[j + 1] = (uint)start + 1; idx[j + 2] = (uint)start + 2;
            idx[j + 3] = (uint)start; idx[j + 4] = (uint)start + 2; idx[j + 5] = (uint)start + 3;
            scene.MeshIndexCount += 6;
        }
    }
}

using Apoapsis.Core;

namespace Apoapsis.Editor;

/// <summary>
/// Caméra de cinéma du rejeu : elle change de plan toutes les 9 s, comme un film de mission. Plans (repère du
/// vaisseau, il le suit) : poursuite derrière et au-dessus, profil, contre-plongée sous le vaisseau, gros plan du nez,
/// et plan fixe au sol (spectateur sur l'astre, le vaisseau passe) près du sol. Le regard va toujours au vaisseau.
/// </summary>
public static class CinemaCamera
{
    public static bool Active { get; set; }

    private const double ShotLength = 9.0;
    private static double _clock;
    private static int _shot = -1;
    private static DVec3 _groundSpot; // plan fixe : point de l'astre (repère du corps)

    public static void Apply(Apoapsis.Game.Game game, double dt, ref DVec3 camPos, ref DVec3 forward, ref DVec3 up)
    {
        var v = game.Vessel;
        var size = Math.Max(v.BoundingRadius, 2.0);
        var center = game.VesselPosition();
        var radial = v.Position.Normalized();
        _clock += dt;
        var shot = (int)(_clock / ShotLength) % 5;
        var frame = Apoapsis.Game.BodyFrame.At(v.RefBody, game.System.Ut);
        if (shot != _shot)
        {
            _shot = shot;
            // Spectateur au sol : un peu en avant de la trace, à côté.
            var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
            var ahead = surface - radial * surface.Dot(radial);
            ahead = ahead.LengthSquared() > 1.0 ? ahead.Normalized() : radial.AnyPerpendicular().Normalized();
            _groundSpot = frame.ToBody(v.Position + ahead * size * 12.0 + ahead.Cross(radial) * size * 6.0);
        }
        DVec3 Local(double x, double y, double z) => center + v.Attitude.Rotate(new DVec3(x, y, z) * size);
        var low = game.RadarAltitude < 3000.0 && v.RefBody.HasAtmosphere;
        camPos = shot switch
        {
            0 => Local(0.0, -3.2, 1.2),     // poursuite
            1 => Local(3.5, 0.2, 0.3),      // profil
            2 => Local(-1.2, -0.8, -2.6),   // contre-plongée
            3 => Local(0.6, 1.6, 0.5),      // gros plan du nez
            _ => low
                ? game.KeepAboveGround(center - v.Position + frame.ToInertial(_groundSpot) + radial * 3.0)
                : Local(-4.0, 3.0, 2.0),    // en orbite : trois-quarts avant éloigné
        };
        camPos = game.KeepAboveGround(camPos);
        var look = center - camPos;
        if (look.LengthSquared() < 1e-6)
            return;
        forward = look.Normalized();
        var u = shot == 4 && low ? radial : v.Attitude.Rotate(DVec3.UnitZ) * 0.3 + radial * 0.7;
        up = (u - forward * u.Dot(forward)).Normalized();
    }
}

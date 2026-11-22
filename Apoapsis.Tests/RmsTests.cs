using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Bras robotique de la navette : il va chercher un satellite au-dessus de la soute, le saisit, le déplace et le libère.</summary>
public class RmsTests(ITestOutputHelper output)
{
    [Fact]
    public void Canadarm_Grabs_Moves_And_Releases_A_Satellite()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("navette"));
        var v = game.Vessel;
        while (v.Parts.Any(p => p.Id is "navette_reservoir" or "navette_srb") && v.CurrentStage > 0)
            game.Stage();
        v.SetSas(SasMode.Stability);
        game.Update(0.02);
        var arm = game.Rms!;
        Assert.NotNull(arm);
        Assert.Equal("Ouvrir d'abord les portes de soute.", game.RmsGrab());

        // Soute ouverte, satellite immobile 9 m au-dessus du milieu de la soute.
        v.BayDoorsOpen = true;
        for (var t = 0.0; t < 25.0; t += 0.1)
            game.Update(0.1);
        var bay = v.Parts.First(p => p.Id == "navette_soute");
        var above = bay.Position + new DVec3(0.0, 0.0, 9.0);
        var sat = game.SpawnStation("hubble", 1000.0)!;
        sat.Position = v.Position + v.Attitude.Rotate(above - v.CenterOfMassLocal);
        sat.Velocity = v.Velocity;
        game.SetTarget(sat);
        Assert.True(game.RmsReach(above));
        for (var t = 0.0; t < 120.0; t += 0.05)
        {
            sat.Position = v.Position + v.Attitude.Rotate(above - v.CenterOfMassLocal); // il ne dérive pas pendant l'approche
            sat.Velocity = v.Velocity;
            game.Update(0.05);
        }
        var pose = game.RmsPose(arm);
        output.WriteLine($"pince à {(pose.Tip - above).Length():0.00} m du point visé");
        Assert.True((pose.Tip - above).Length() < 0.2, "le bras n'atteint pas le point visé");
        Assert.Equal("", game.RmsGrab());

        // Le bras le soulève : coude et épaule bougent, le satellite suit la pince.
        var before = v.Attitude.RotateInverse(sat.Position - v.Position);
        arm.Commands[1] += 0.3;
        for (var t = 0.0; t < 10.0; t += 0.05)
            game.Update(0.05);
        var after = v.Attitude.RotateInverse(sat.Position - v.Position);
        output.WriteLine($"satellite déplacé de {(after - before).Length():0.0} m");
        Assert.True((after - before).Length() > 1.0);

        // Libéré : il s'écarte lentement.
        game.RmsRelease();
        Assert.Null(arm.Payload);
        var gap0 = (sat.Position - v.Position).Length();
        for (var t = 0.0; t < 60.0; t += 0.05)
            game.Update(0.05);
        var gap1 = (sat.Position - v.Position).Length();
        output.WriteLine($"écart {gap0:0.0} → {gap1:0.0} m en 60 s");
        Assert.InRange(gap1 - gap0, 0.3, 10.0);
    }
}

using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Bille FDAI du poste Apollo : angles vus de l'équipage et rotation de la bille.</summary>
public class FdaiTests
{
    private const double Deg = Math.PI / 180.0;

    /// <summary>
    /// Équateur, x = haut local, y = nord, −z = est. Le nez de la pièce pointe au nord à
    /// l'horizontale, la tête de l'équipage vers le haut ; puis rotation monde <paramref name="turn"/>.
    /// </summary>
    private static (double H, double P, double R) Angles(DQuat turn)
    {
        var entry = Craft.Catalog().First(c => c.Id == "csm_essai");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Module<CockpitModule>()?.Interior == "apollo/poste");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!);
        v.Position = new DVec3(6.6e6, 0.0, 0.0);
        // Repère de la pièce : nez +Y, tête −Z (Config.Up du poste Apollo) ; X = Y × Z.
        Assert.Equal(-DVec3.UnitZ, part.Module<CockpitModule>()!.Up.Normalized());
        var (noseW, zW) = (DVec3.UnitY, -DVec3.UnitX);
        var bodyToWorld = DQuat.FromBasis(noseW.Cross(zW), noseW, zW);
        v.Attitude = turn * bodyToWorld * part.Rotation.Conjugate();
        return cockpit.CrewAttitude(v);
    }

    [Fact]
    public void Crew_Attitude_Reads_Heading_Pitch_And_Roll()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/poste.glb") is null)
            return;
        var level = Angles(DQuat.Identity);
        Assert.InRange(level.H, -1e-6, 1e-6);
        Assert.InRange(level.P, -1e-6, 1e-6);
        Assert.InRange(level.R, -1e-6, 1e-6);

        var up30 = Angles(DQuat.FromAxisAngle(-DVec3.UnitZ, 30 * Deg));      // nez vers le haut
        Assert.InRange(up30.P / Deg, 29.9, 30.1);
        Assert.InRange(up30.R / Deg, -0.1, 0.1);

        var east40 = Angles(DQuat.FromAxisAngle(DVec3.UnitX, -40 * Deg));    // nez vers l'est
        Assert.InRange(east40.H / Deg, 39.9, 40.1);
        Assert.InRange(east40.P / Deg, -0.1, 0.1);

        var right20 = Angles(DQuat.FromAxisAngle(DVec3.UnitY, 20 * Deg));    // penché à droite
        Assert.InRange(right20.R / Deg, 19.9, 20.1);
        Assert.InRange(right20.P / Deg, -0.1, 0.1);
    }

    /// <summary>
    /// Calcul dans le repère du générateur (Blender) ; dans le jeu le nœud est en glTF Y-haut :
    /// ligne de visée = −AxisZ, haut = AxisY (CockpitInterior).
    /// Bille (axes du panneau : X droite, Y ligne de visée, Z haut ; texture : longitude depuis
    /// −Y vers +X, latitude selon Z) : le point (cap, tangage) vient face à l'équipage, et le
    /// roulis à droite tourne l'horizon dans le sens inverse des aiguilles d'une montre.
    /// </summary>
    [Fact]
    public void Fdai_Ball_Brings_Heading_And_Pitch_In_Front_And_Counter_Rotates_Roll()
    {
        static DQuat Ball(double h, double p, double r) =>
            DQuat.FromAxisAngle(DVec3.UnitY, -r) * DQuat.FromAxisAngle(DVec3.UnitX, p) * DQuat.FromAxisAngle(DVec3.UnitZ, -h);
        foreach (var (h, p) in new[] { (0.0, 0.0), (40.0, 0.0), (0.0, 30.0), (-70.0, -20.0), (130.0, 45.0) })
        {
            var (sh, ch) = Math.SinCos(h * Deg);
            var (sp, cp) = Math.SinCos(p * Deg);
            var mark = new DVec3(sh * cp, -ch * cp, sp);
            var front = Ball(h * Deg, p * Deg, 0.0).Rotate(mark);
            Assert.True(front.Dot(-DVec3.UnitY) > 0.9999, $"cap {h}, tangage {p} : {front}");
        }
        var up = Ball(0.0, 0.0, 20 * Deg).Rotate(DVec3.UnitZ);
        Assert.True(up.X < -0.3, $"roulis à droite : le haut de la bille part à gauche ({up})");
    }
}

/// <summary>Énergie du CSM : consommation du poste et piles à combustible du SM.</summary>
public class ApolloPowerTests
{
    [Fact]
    public void Cockpit_Draw_And_Fuel_Cells_Follow_The_Switch_Factors()
    {
        var entry = Craft.Catalog().First(c => c.Id == "csm_essai");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        foreach (var p in v.Parts.Where(p => p.CrewCapacity > 0))
            p.Crew = p.CrewCapacity;
        var seat = v.Parts.Select(p => p.Module<CockpitModule>()).First(m => m is not null)!;
        var cells = v.Parts.Select(p => p.Module<SolarModule>()).First(m => m is { Constant: true })!;
        Assert.Equal(1200.0, seat.Draw);

        var full = Electric.Demand(v);
        seat.DrawFactor = 0.35;
        Assert.Equal(full - 1200.0 * 0.65, Electric.Demand(v), 6);

        var produced = Electric.Step(v, 1.0, DVec3.UnitX, 1.5e11, true);
        cells.Scale = 1.0 / 3.0;
        var oneCell = Electric.Step(v, 1.0, DVec3.UnitX, 1.5e11, true);
        Assert.Equal(produced / 3.0, oneCell, 6);
    }
}

/// <summary>Repère des nœuds du poste Apollo (glTF Y-haut) tel que le jeu le lit.</summary>
public class ApolloDeckAxesTests
{
    /// <summary>
    /// Bille FDAI : AxisY = haut du panneau (côté de la tête de l'équipage), −AxisZ = ligne de
    /// visée (de l'œil vers la bille). Les confondre permutait lacet et roulis.
    /// </summary>
    [Fact]
    public void Fdai_Ball_Node_Up_Is_Y_And_Line_Of_Sight_Is_Minus_Z()
    {
        if (Apoapsis.Game.Models.ModelLibrary.File("apollo/poste.glb") is not { } model)
            return;
        var part = PartCatalog.LoadEmbedded().Create("apollo_cm")!;
        var cockpit = part.Module<CockpitModule>()!;
        foreach (var name in new[] { "P1.FDAI1.Ball", "P2.FDAI2.Ball" })
        {
            var ball = model.Nodes[name];
            var sight = (ball.Position - cockpit.Eye).Normalized();
            Assert.True((-ball.AxisZ).Dot(sight) > 0.5, $"{name} : ligne de visée {-ball.AxisZ}, œil→bille {sight}");
            Assert.True(ball.AxisY.Dot(cockpit.Up.Normalized()) > 0.5, $"{name} : haut {ball.AxisY}, tête {cockpit.Up}");
        }
    }

    /// <summary>
    /// Voyants du DSKY : toutes les lentilles du modèle sont peintes éteintes (PROG était peinte
    /// allumée en amont) ; seul l'éclairage dessiné par le jeu dit qu'un voyant est allumé.
    /// </summary>
    [Fact]
    public void Dsky_Lamp_Lenses_Are_Painted_Off()
    {
        if (Apoapsis.Game.Models.ModelLibrary.File("apollo/poste.glb") is not { } model)
            return;
        var off = model.Nodes["P2.DSKY.Lamp_KEY_REL"];
        var lens = model.Mesh.Colors[off.FirstVertex];
        foreach (var (name, n) in model.Nodes)
            if (name.StartsWith("P2.DSKY.Lamp_", StringComparison.Ordinal))
                for (var v = n.FirstVertex; v < n.FirstVertex + n.VertexCount; v++)
                    Assert.True(model.Mesh.Colors[v] == lens, $"{name} : lentille peinte {model.Mesh.Colors[v]:X8}, éteinte {lens:X8}");
    }
}

using Apoapsis.Core;
using Apoapsis.Game.Models;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Articulations des modèles importés : tuyère et antenne du module de service Apollo.</summary>
public class ModelJointTests
{
    [Fact]
    public void Apollo_Service_Module_Splits_Its_Nozzle_And_High_Gain_Antenna()
    {
        if (ModelLibrary.PathOf("apollo/sm_bloc2.glb") is null)
            return; // données 3D absentes (dépôt de test minimal)
        var part = PartCatalog.LoadEmbedded().Create("apollo_sm")!;
        var split = ModelJoints.Split(part);
        Assert.NotNull(split);
        var (baseModel, pieces) = split.Value;
        Assert.Equal(3, pieces.Length);
        Assert.True(baseModel.Indices.Count > 0);

        // Tuyère : pivot sur l'axe, au-dessus de la cloison arrière ; la pièce descend jusqu'à la sortie.
        var gimbal = pieces.Single(p => p.Joint.Kind == "gimbal");
        Assert.True(Math.Abs(gimbal.Pivot.X) < 0.05 && Math.Abs(gimbal.Pivot.Z) < 0.05, $"pivot {gimbal.Pivot}");
        var lowest = gimbal.Model.Positions.Min(p => p.Y) + gimbal.Pivot.Y;
        Assert.InRange(lowest, -4.9, -4.7); // sortie de tuyère (nozzles du JSON : -4,83)

        // Antenne : pivot au bord arrière, repliée en tournant d'un quart de tour.
        var hga = pieces.Single(p => p.Joint.Kind == "deploy");
        Assert.InRange(new DVec3(hga.Pivot.X, 0.0, hga.Pivot.Z).Length(), 1.7, 2.0);
        Assert.InRange(Math.Abs(hga.StowAngle), Math.PI / 2 - 0.05, Math.PI / 2 + 0.05);
        // Tête d'antenne portée par le bras, au bout de celui-ci.
        var head = pieces.Single(p => p.Joint.Kind == "aim");
        Assert.Equal(1, head.Joint.Parent);
        Assert.InRange((head.Pivot - hga.Pivot).Length(), 1.2, 1.4);
        // Repliée, le bras passe sous la pièce (vers −Y, l'arrière).
        var center = DVec3.Zero;
        foreach (var p in hga.Model.Positions)
            center += p;
        center /= hga.Model.Positions.Count;
        var stowed = DQuat.FromAxisAngle(hga.Joint.Axis.Normalized(), hga.StowAngle).Rotate(center);
        Assert.True(stowed.Normalized().Y < -0.8, $"antenne repliée vers {stowed.Normalized()}");
    }

    /// <summary>Antenne orientable : lacet puis tangage amènent l'axe des paraboles sur la cible.</summary>
    [Fact]
    public void Aim_Angles_Bring_The_Boresight_On_The_Target()
    {
        var joint = new ModelJoint("aim", ["x"], "x", new DVec3(0.6122, 0.0, 0.7907), DVec3.Zero, 12.0,
            new DVec3(0.7907, 0.0, -0.6122), new DVec3(0.0, -1.0, 0.0), 1);
        var rng = new Random(4);
        for (var k = 0; k < 200; k++)
        {
            var d = new DVec3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized();
            var (yaw, pitch) = Apoapsis.Game.VesselMesh.AimAngles(joint, d);
            var yawQ = DQuat.FromAxisAngle(joint.Axis.Normalized(), yaw);
            var turn = DQuat.FromAxisAngle(yawQ.Rotate(joint.Axis2.Normalized()), pitch) * yawQ;
            var aimed = turn.Rotate(joint.Boresight);
            Assert.True(aimed.Dot(d) > 0.999, $"cible {d} : visée {aimed}");
        }
    }

    [Fact]
    public void Orbiter_Hull_Has_Gear_Doors_Bay_Doors_And_Body_Flap()
    {
        if (ModelLibrary.PathOf("navette/atlantis_clean.glb") is null)
            return;
        var part = PartCatalog.LoadEmbedded().Create("navette_nez")!;
        var split = ModelJoints.Split(part);
        Assert.NotNull(split);
        var hinges = split.Value.Pieces;
        Assert.All(hinges, h => Assert.Equal("hinge", h.Joint.Kind));
        Assert.All(hinges, h => Assert.True(h.Model.Indices.Count > 0, h.Joint.Pivot));
        Assert.Equal(7, hinges.Count(h => h.Joint.Signal == "gear"));   // 4 trappes, 3 jambes
        Assert.Equal(2, hinges.Count(h => h.Joint.Signal == "bay"));

        // Jambes : la roue sortie descend sous le ventre, celle du train avant devant le centre.
        var nose = hinges.Single(h => h.Joint.Pivot == "NLG.Strut");
        Assert.True(nose.Pivot.Y > 5.0 && nose.Model.Positions.Min(p => p.Z) < -2.4);
        var main = hinges.Single(h => h.Joint.Pivot == "MLG.R.Strut");
        Assert.True(main.Pivot.X > 3.0 && main.Pivot.Y < -14.0);
    }

    [Fact]
    public void Orbiter_Gear_And_Bay_Doors_Move_In_Orbit()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        var v = game.Vessel;
        Assert.Equal(0.0, v.GearExtension, 6);   // train rentré au départ
        v.GearDown = true;
        v.BayDoorsOpen = true;
        v.SpeedBrakeCommand = 1.0;
        for (var i = 0; i < 300; i++)
            v.StepPhysics(0.1);                    // 30 s en orbite, loin du sol
        Assert.Equal(1.0, v.GearExtension, 6);
        Assert.Equal(1.0, v.BayDoors, 6);
        Assert.Equal(1.0, v.SpeedBrake, 6);
        Assert.Equal(3, v.Parts.Count(p => p.Id.StartsWith("navette_train")));
    }
}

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
}

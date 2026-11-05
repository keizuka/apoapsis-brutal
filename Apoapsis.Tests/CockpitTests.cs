using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Cockpit IVA : intérieur construit, œil, et visée de la planche à la souris.</summary>
public class CockpitTests
{
    private static (Vessel Vessel, CockpitInterior Cockpit) Capsule()
    {
        var entry = Craft.Catalog().First(c => c.Id == "mistral_amarrage");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        v.Attitude = DQuat.FromAxisAngle(new DVec3(0.3, 1.0, 0.2).Normalized(), 0.7);
        var part = v.Parts.First(p => p.Module<CockpitModule>() is not null);
        return (v, new CockpitInterior(part, part.Module<CockpitModule>()!));
    }

    [Fact]
    public void Resting_Gaze_Hits_The_Middle_Of_The_Panel()
    {
        var (v, cockpit) = Capsule();
        var abs = new DVec3(7e6, 1e5, -3e5);
        cockpit.CameraBasis(v, abs, 0.0, 0.0, out var eye, out var forward, out _);

        var pixel = cockpit.PanelPixel(v, abs, eye, forward);
        Assert.NotNull(pixel);
        Assert.Equal(SceneView.CanvasWidth * 0.5f, pixel!.Value.X, 1);
        Assert.Equal(SceneView.CanvasHeight * 0.5f, pixel.Value.Y, 1);
    }

    [Fact]
    public void Panel_Corners_Map_To_Canvas_Corners_And_Outside_Misses()
    {
        var (v, cockpit) = Capsule();
        var abs = DVec3.Zero;
        cockpit.CameraBasis(v, abs, 0.0, 0.0, out var eye, out _, out _);

        // Coin haut-gauche de la planche, vu de l'œil.
        var origin = abs + v.Attitude.Rotate(cockpit.Part.Position - v.CenterOfMassLocal);
        var q = v.Attitude * cockpit.Part.Rotation;
        var (x, y, _) = cockpit.PanelAxes;
        var corner = origin + q.Rotate(cockpit.PanelCenter - x * (CockpitInterior.PanelWidth * 0.499) + y * (CockpitInterior.PanelHeight * 0.499));
        var pixel = cockpit.PanelPixel(v, abs, eye, (corner - eye).Normalized());
        Assert.NotNull(pixel);
        Assert.InRange(pixel!.Value.X, 0f, 4f);
        Assert.InRange(pixel.Value.Y, 0f, 4f);

        // Au-delà du bord : rien.
        var beyond = origin + q.Rotate(cockpit.PanelCenter - x * (CockpitInterior.PanelWidth * 0.6));
        Assert.Null(cockpit.PanelPixel(v, abs, eye, (beyond - eye).Normalized()));
    }

    [Fact]
    public void Apollo_Deck_Has_A_Clickable_3d_Dsky()
    {
        var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Id == "apollo_cm");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!, console3d: true);
        Assert.False(cockpit.HasCanvas); // planche en vraie 3D : pas de toile ImGui

        var abs = DVec3.Zero;
        cockpit.CameraBasis(v, abs, 0.0, 0.0, out var eye, out var forward, out _);
        // Le regard de repos tombe au centre de la planche, pas sur le DSKY (à gauche).
        Assert.Null(cockpit.DskyKeyAt(v, abs, eye, forward));

        // Le centre du clavier DSKY rend bien la touche du milieu (5).
        var origin = abs + v.Attitude.Rotate(part.Position - v.CenterOfMassLocal);
        var q = v.Attitude * part.Rotation;
        var target = origin + q.Rotate(cockpit.DskyKeypadCenter);
        Assert.Equal(Apoapsis.Agc.DskyKey.D5, cockpit.DskyKeyAt(v, abs, eye, (target - eye).Normalized()));
    }

    [Fact]
    public void Apollo_Switches_Are_Clickable()
    {
        var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Id == "apollo_cm");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!, console3d: true);
        Assert.True(cockpit.SwitchCount >= 8);

        var abs = DVec3.Zero;
        cockpit.CameraBasis(v, abs, 0.0, 0.0, out var eye, out _, out _);
        var center = cockpit.SwitchWorldCenter(v, abs, 0);
        Assert.Equal(0, cockpit.SwitchAt(v, abs, eye, (center - eye).Normalized()));
        Assert.Equal(CockpitSwitchAction.Sas, cockpit.ActionAt(0));
    }

    [Fact]
    public void Apollo_Deck_Fits_In_The_Scene_Buffers()
    {
        var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Id == "apollo_cm");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!);
        var scene = new SceneView
        {
            CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
            CockpitIndices = new uint[SceneView.MaxCockpitIndices],
        };
        cockpit.Fill(scene, v, DVec3.Zero, DVec3.Zero);
        Assert.True(scene.CockpitVertexCount < SceneView.MaxCockpitVertices - 3000,
            $"sommets = {scene.CockpitVertexCount} / {SceneView.MaxCockpitVertices}");
    }

    [Fact]
    public void Interior_Fits_In_The_Scene_Buffers()
    {
        var (v, cockpit) = Capsule();
        var scene = new SceneView
        {
            CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
            CockpitIndices = new uint[SceneView.MaxCockpitIndices],
        };
        cockpit.Fill(scene, v, DVec3.Zero, DVec3.Zero);
        Assert.InRange(scene.CockpitVertexCount, 1000, SceneView.MaxCockpitVertices - 1);
        Assert.Equal(0, scene.CockpitIndexCount % 3);
        Assert.NotNull(scene.CanvasOrigin);
    }
}

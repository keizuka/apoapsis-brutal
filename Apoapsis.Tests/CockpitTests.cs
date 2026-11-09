using Apoapsis.Agc;
using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Game.Models;
using Apoapsis.Render;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Cockpit IVA : intérieur construit, œil, et visée de la planche à la souris.</summary>
[Collection("XDG_DATA_HOME")]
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

    /// <summary>Poste Apollo MDC : les leviers, caches et boutons de la console sont repérés et visables.</summary>
    [Fact]
    public void Apollo_Modeled_Switches_Are_Found_And_Answer_The_Ray()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/poste.glb") is null)
            return;
        var entry = Craft.Catalog().First(c => c.Id == "csm_essai");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Module<CockpitModule>()?.Interior == "apollo/poste");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!);
        var switches = cockpit.ModelSwitches;
        Assert.True(switches.Count > 250, $"{switches.Count} commandes");
        foreach (var name in new[] { "P1.SC_CONT", "P1.CMC_MODE", "P1.DV_THRUST_A", "P1.THRUST_ON", "P8.AUTO_RCS_A1" })
            Assert.Contains(switches, s => s.Name == name);
        Assert.Contains(switches, s => s.Name == "P1.DV_THRUST_A" && s.Kind == "cover");
    }

    /// <summary>Poste de Friendship 7 : commandes repérées ; poignée en T et glissière changent d'état.</summary>
    [Fact]
    public void Friendship7_Switches_Are_Found_And_Move()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/friendship7.glb") is null)
            return;
        // États des commandes enregistrés dans un dossier jetable, pas dans celui du joueur.
        var dir = Path.Combine(Path.GetTempPath(), $"apoapsis-poste-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir);
        try
        {
            Friendship7_Switches_Move();
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static void Friendship7_Switches_Move()
    {
        var entry = Craft.Catalog().First(c => c.Id == "mercury");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Module<CockpitModule>()?.Interior == "capsules/friendship7");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!);
        Assert.Equal("mercury_ma6", cockpit.SwitchTableId);
        var switches = cockpit.ModelSwitches;
        Assert.True(switches.Count > 60, $"{switches.Count} commandes");
        foreach (var (name, kind) in new[] { ("LEFT.ABORT", "button"), ("LEFT.SQUIB", "lever"),
                     ("LEFT.T_HANDLE_1", "handle"), ("LEFT.LANDING_BAG_MODE", "slide"), ("MAIN.SUIT_FAN", "lever") })
            Assert.Contains(switches, s => s.Name == name && s.Kind == kind);

        var handle = switches.ToList().FindIndex(s => s.Name == "LEFT.T_HANDLE_1");
        Assert.Equal(1, cockpit.PressModelSwitch(handle, true)[0].State);
        Assert.Equal(0, cockpit.PressModelSwitch(handle, true)[0].State);
        var slide = switches.ToList().FindIndex(s => s.Name == "LEFT.LANDING_BAG_MODE");
        Assert.Equal(1, cockpit.PressModelSwitch(slide, true)[0].State);
        Assert.Equal(2, cockpit.PressModelSwitch(slide, true)[0].State);
        Assert.Equal(2, cockpit.PressModelSwitch(slide, true)[0].State);     // butée
        Assert.Equal(1, cockpit.PressModelSwitch(slide, false)[0].State);
    }

    /// <summary>Poste Apollo MDC : chaque touche du DSKY répond au rayon qui la vise.</summary>
    [Fact]
    public void Apollo_Modeled_Dsky_Keys_Answer_The_Ray_That_Aims_At_Them()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/poste.glb") is null)
            return; // données 3D absentes (dépôt de test minimal)
        var entry = Craft.Catalog().First(c => c.Id == "csm_essai");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Module<CockpitModule>()?.Interior == "apollo/poste");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!);
        Assert.True(cockpit.HasModeledInstruments, "le poste MDC doit exposer ses instruments");

        var abs = new DVec3(7e6, 1e5, -3e5);
        cockpit.CameraBasis(v, abs, 0.0, 0.0, out var eye, out _, out _);
        var keys = cockpit.ModeledDskyKeys(v, abs);
        Assert.Equal(19, keys.Count);
        Assert.Contains(keys, k => k.Key == DskyKey.Enter);
        foreach (var (key, center) in keys)
        {
            var dir = (center - eye).Normalized();
            Assert.Equal(key, cockpit.DskyKeyAt(v, abs, eye, dir));
        }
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
        Assert.Equal("sas", cockpit.ActionAt(0));
    }

    /// <summary>En jeu, le poste Apollo est l'intérieur modélisé du projet MDC : sa
    /// console (interrupteurs, DSKY) fait partie du maillage, aucune planche n'est
    /// posée par-dessus. La planche de référence reste accessible pour l'éditeur.</summary>
    [Fact]
    public void Apollo_Modeled_Interior_Has_No_Custom_Panel()
    {
        var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Id == "apollo_cm");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!, console3d: false);

        Assert.False(cockpit.HasCanvas);
        Assert.Equal(0, cockpit.SwitchCount);
        Assert.False(cockpit.HasScreens);

        // L'intérieur est bien là : les sommets du maillage modélisé remplissent le tampon.
        var scene = new SceneView
        {
            CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
            CockpitIndices = new uint[SceneView.MaxCockpitIndices],
        };
        cockpit.Fill(scene, v, DVec3.Zero, DVec3.Zero);
        Assert.True(scene.CockpitVertexCount > 400000, $"sommets = {scene.CockpitVertexCount}");
    }

    [Fact]
    public void Cockpit_Deck_RoundTrips_Through_Json()
    {
        var deck = CockpitDeck.LoadEmbedded("apollo/poste");
        Assert.NotNull(deck);
        var copy = CockpitDeck.Parse(deck!.ToJson());
        Assert.NotNull(copy);
        Assert.Equal(deck.Id, copy!.Id);
        Assert.Equal(deck.Controls.Count, copy.Controls.Count);
        for (var i = 0; i < deck.Controls.Count; i++)
            Assert.Equal(deck.Controls[i], copy.Controls[i]);
    }

    [Fact]
    public void Cockpit_Deck_Saves_And_Reloads()
    {
        var deck = CockpitDeck.LoadEmbedded("apollo/poste");
        Assert.NotNull(deck);
        var path = Path.Combine(Path.GetTempPath(), $"poste-{Guid.NewGuid():N}.json");
        try
        {
            deck!.Save(path);
            Assert.True(File.Exists(path));
            var reread = CockpitDeck.LoadFromFile(path);
            Assert.NotNull(reread);
            Assert.Equal(deck.Controls.Count, reread!.Controls.Count);
            Assert.Equal(deck.Controls[0], reread.Controls[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Cockpit_Deck_Carries_Action_Parameters_And_Screens()
    {
        var deck = CockpitDeck.Parse(
            """{"id":"essai","controls":[{"kind":"toggle","u":0.1,"v":0.2,"action":"mfd","label":"MFD","param":5,"arg":"MAN"},{"kind":"screen","u":-0.2,"v":0.1,"action":"none","label":"ECRAN","arg":"VOL","w":0.12,"h":0.08}]}""");
        Assert.NotNull(deck);
        Assert.Equal(2, deck!.Controls.Count);
        Assert.Equal(5, deck.Controls[0].Param);
        Assert.Equal("MAN", deck.Controls[0].Arg);
        Assert.Equal(0.12, deck.Controls[1].Width, 6);
        Assert.Equal(0.08, deck.Controls[1].Height, 6);

        var copy = CockpitDeck.Parse(deck.ToJson());
        Assert.NotNull(copy);
        Assert.Equal(deck.Controls, copy!.Controls);
    }

    [Fact]
    public void Apollo_Screen_Controls_Draw_Live_Text()
    {
        var path = Path.Combine(Path.GetTempPath(), $"deck-{Guid.NewGuid():N}.json");
        var baseDeck = CockpitDeck.LoadEmbedded("apollo/poste");
        Assert.NotNull(baseDeck);
        var withScreen = baseDeck!.WithControls(baseDeck.Controls.Append(
            new CockpitControl("screen", 0.0, -0.30, "none", "MFD", 0, "VOL", 0.16, 0.10)));
        withScreen.Save(path);
        try
        {
            var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
            var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
            var part = v.Parts.First(p => p.Id == "apollo_cm");
            var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!, true, path);
            var scene = new SceneView
            {
                CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
                CockpitIndices = new uint[SceneView.MaxCockpitIndices],
            };
            cockpit.Fill(scene, v, DVec3.Zero, DVec3.Zero);

            var green = MeshVertex.Rgba(0.35f, 1.0f, 0.55f, 1f);
            var count = 0;
            for (var i = 0; i < scene.CockpitVertexCount; i++)
                if (scene.CockpitVertices[i].Color == green)
                    count++;
            Assert.True(count > 100, $"sommets verts = {count}");

            // Le quad de l'écran échantillonne la toile : u/v positifs, sans couche de modèle.
            var textured = 0;
            for (var i = 0; i < scene.CockpitVertexCount; i++)
            {
                var vertex = scene.CockpitVertices[i];
                if (vertex.Layer < 0f && vertex.U >= 0f && vertex.V >= 0f)
                    textured++;
            }
            Assert.True(textured >= 4, $"sommets texturés par la toile = {textured}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Apollo_Deck_Comes_From_Data()
    {
        var deck = CockpitDeck.LoadEmbedded("apollo/poste");
        Assert.NotNull(deck);
        // Planche de travail de l'éditeur : des interrupteurs, un écran, une boule FDAI.
        // Le nombre exact change à chaque édition, il n'est donc pas figé ici.
        Assert.NotNull(deck);
        Assert.True(deck!.Controls.Count >= 15, $"planche trop pauvre : {deck.Controls.Count} contrôles");
        Assert.Contains(deck.Controls, c => c.Kind == "toggle");
        Assert.Contains(deck.Controls, c => c.Kind == "screen");
        Assert.Equal("sas", deck.Controls[0].Action);
        Assert.Equal("SAS", deck.Controls[0].Label);
        Assert.Equal(-0.285, deck.Controls[0].U, 6);
        Assert.Equal(-0.165, deck.Controls[0].V, 6);

        // La planche 3D reprend le fichier, dans le même ordre.
        var entry = Craft.Catalog().First(c => c.Id == "saturn_v");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        var part = v.Parts.First(p => p.Id == "apollo_cm");
        var cockpit = new CockpitInterior(part, part.Module<CockpitModule>()!, console3d: true);
        Assert.Equal(deck.Controls.Count(c => c.Kind == "toggle"), cockpit.SwitchCount);
        Assert.Equal("sas", cockpit.ActionAt(0));
        Assert.Equal("abort", cockpit.ActionAt(7));
        Assert.Equal("none", cockpit.ActionAt(8));
    }

    [Fact]
    public void Cockpit_Deck_Rejects_Invalid_Json()
    {
        Assert.Null(CockpitDeck.Parse("{ pas du json"));
        Assert.Null(CockpitDeck.Parse("{}"));

        // Un contrôle sans v est ignoré ; les champs absents prennent les valeurs par défaut.
        var deck = CockpitDeck.Parse(
            """{"id":"essai","controls":[{"u":0.1},{"u":0.2,"v":0.3,"action":"gear","label":"G"}]}""");
        Assert.NotNull(deck);
        var control = Assert.Single(deck!.Controls);
        Assert.Equal("toggle", control.Kind);
        Assert.Equal("gear", control.Action);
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

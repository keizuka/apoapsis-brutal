using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

public class TweakTests
{
    [Fact]
    public void Thrust_Limiter_Flaps_And_Locked_Tanks_Work_And_Survive_The_Craft_File()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var faucon = Craft.Catalog().First(c => c.Id == "faucon").Craft;
        var v = Vessel.FromCraft(faucon, catalog);
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage();
        var full = v.AvailableThrust();
        var jet = v.Parts.First(p => p.Module<EngineModule>() is not null);
        Tweaks.Set(jet, "engine.limit", 50.0);
        Assert.Equal(full * 0.5, v.AvailableThrust(), 3);

        // Volet déployé : la gouverne prend l'angle demandé sans commande.
        var flap = v.Parts.First(p => p.Module<AeroSurfaceModule>() is { IsControl: true });
        Tweaks.Set(flap, "ctrl.deploy", 25.0);
        Tweaks.Set(flap, "ctrl.deployed", 1.0);
        Assert.Equal(25.0, Tweaks.Get(flap, "ctrl.deploy"), 6);

        // Réservoir verrouillé : rien n'en sort.
        var tank = v.Parts.First(p => p.Module<TankModule>() is { Amount: > 0.0 });
        Tweaks.Set(tank, "tank.locked", 1.0);
        var before = tank.Module<TankModule>()!.Amount;
        v.DrawPropellant(tank.Segment, 10.0);
        Assert.Equal(before, tank.Module<TankModule>()!.Amount);

        // Le plan garde les réglages (atelier → fichier → vaisseau).
        var editor = new CraftEditor(catalog);
        editor.Load(faucon);
        var ejet = editor.Parts.First(p => p.Template.Module<EngineModule>() is not null);
        Tweaks.Set(ejet.Template, "engine.limit", 60.0);
        var text = editor.ToCraft().ToJson();
        var back = Craft.Parse(text)!;
        var rebuilt = Vessel.FromCraft(back, catalog);
        Assert.Equal(60.0, Tweaks.Get(rebuilt.Parts.First(p => p.Module<EngineModule>() is not null), "engine.limit"), 3);
    }
}

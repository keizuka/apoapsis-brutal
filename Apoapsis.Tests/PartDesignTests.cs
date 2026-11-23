using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Éditeur de pièces (phase 1) : fichier relu à l'identique, pièces du jeu protégées, dessin, vol.</summary>
// Même collection que les autres tests qui changent PartDesign.FolderOverride (StationTests) : jamais en parallèle.
[Collection("XDG_DATA_HOME")]
public class PartDesignTests(ITestOutputHelper output)
{
    private static PartDesign Capsule(string name = "Essai capsule") => new()
    {
        Id = PartDesign.Prefix + "essai_capsule", Name = name, Role = "capsule", Diameter = 4.0, Height = 3.0, Seats = 3,
        Profile = [.. PartDesign.Presets.First(p => p.Id == "capsule").Points],
    };

    private static Part ToPart(PartDesign d) => PartCatalog.ParsePart(d.ToJsonText())!;

    [Fact]
    public void Design_Round_Trips_Through_Its_File()
    {
        var d = Capsule();
        d.Profile.Insert(2, (0.9, -0.3));
        d.R = 0.2f;
        d.Metal = true;
        var back = PartDesign.FromJson(d.ToJsonText())!;
        Assert.Equal(d.ToJsonText(), back.ToJsonText());

        var part = ToPart(d);
        Assert.True(part.Custom);
        Assert.Equal(PartDesign.Category, part.Category);
        Assert.Equal(2.0, part.Radius, 6);
        Assert.Equal(3, part.CrewCapacity);
        Assert.Equal(d.Profile.Count, part.RadialProfile.Count);
        Assert.NotNull(part.Module<CockpitModule>());
    }

    [Fact]
    public void Custom_Parts_Never_Replace_Game_Parts()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var original = catalog.Template("mercury_capsule")!;
        var fake = ToPart(Capsule());
        fake.Id = "mercury_capsule";
        Assert.False(catalog.Put(fake));
        Assert.Same(original, catalog.Template("mercury_capsule"));
        Assert.False(catalog.Remove("apollo_cm"));

        // Un fichier perso_… du dossier du joueur qui se dit « apollo_cm » est ignoré.
        var folder = Directory.CreateTempSubdirectory("pieces").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "perso_essai_capsule.json"), Capsule().ToJsonText());
            var hostile = Capsule().ToJson();
            hostile["id"] = "apollo_cm";
            File.WriteAllText(Path.Combine(folder, "perso_pirate.json"), hostile.ToJsonString());
            var apollo = catalog.Template("apollo_cm");
            catalog.WithCustom(folder);
            Assert.NotNull(catalog.Template("perso_essai_capsule"));
            Assert.Same(apollo, catalog.Template("apollo_cm"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void New_Ids_Are_Prefixed_And_Free()
    {
        var taken = new HashSet<string> { "perso_ma_capsule" };
        Assert.Equal("perso_ma_capsule_2", PartDesign.NewId("Ma capsule !", taken.Contains));
        Assert.Equal("perso_eclair", PartDesign.NewId("Éclair", taken.Contains));
    }

    [Theory]
    [InlineData("capsule")]
    [InlineData("cockpit")]
    [InlineData("reservoir")]
    [InlineData("structure")]
    public void Every_Role_Is_Drawn_From_Its_Profile(string role)
    {
        var d = new PartDesign { Id = PartDesign.Prefix + "essai_" + role, Role = role, Diameter = 2.0, Height = 3.0, Flatten = 0.8, Profile = [.. PartDesign.Presets[0].Points] };
        var part = ToPart(d);
        var model = PartModel.Build(part);
        Assert.True(model.Positions.Count > 100);
        // Le dessin tient dans la pièce : rayon et hauteur (la verrière dépasse sur le dos).
        var r = model.Positions.Max(p => Math.Sqrt(p.X * p.X + p.Z * p.Z));
        Assert.True(r <= part.Radius * 1.02 + (part.Module<RcsModule>() is { Thrust: > 0.0 } ? 0.35 : 0.0), $"rayon {r:0.00}");
        // (le bouclier dépasse sous le fond, le couvercle du parachute au sommet)
        Assert.True(model.Positions.All(p => Math.Abs(p.Y) <= part.Height * 0.5 + 0.15));
        if (role == "cockpit")
        {
            Assert.NotNull(model.Glass);
            Assert.True(model.Positions.Max(p => p.Z) <= part.Radius * 0.8 + 1e-6, "section aplatie en hauteur");
        }
        if (role == "reservoir")
            Assert.True(part.Module<TankModule>()!.Capacity > 5000.0);
    }

    /// <summary>Aurore coiffée d'une capsule perso : décolle et monte droit.</summary>
    [Fact]
    public void Rocket_With_A_Custom_Capsule_Lifts_Off()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        var design = Capsule();
        Assert.True(game.Catalog.Put(ToPart(design)));
        var craft = Craft.Catalog().First(c => c.Id == "aurore").Craft;
        var top = craft.Parts.First(p => p.PartId == "capsule_mistral");
        var old = game.Catalog.Template("capsule_mistral")!;
        top.PartId = design.Id;
        top.Pos += DVec3.UnitY * (design.Height - old.Height) * 0.5;   // même bas, sur le réservoir
        Assert.True(game.Launch(craft));
        var v = game.Vessel;
        Assert.Contains(v.Parts, p => p.Id == design.Id && p.Crew == 3);
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 40.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"après 40 s : {v.AltitudeM / 1000:0.0} km");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 2_000.0);
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.95);
    }

    /// <summary>Faucon au nez perso : posé sur la piste, sur ses roues, piloté depuis le cockpit perso.</summary>
    [Fact]
    public void Plane_With_A_Custom_Cockpit_Stands_On_The_Runway()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        var design = new PartDesign
        {
            Id = PartDesign.Prefix + "essai_nez", Name = "Nez", Role = "cockpit", Diameter = 1.25, Height = 2.6, Flatten = 0.85,
            Profile = [.. PartDesign.Presets.First(p => p.Id == "nez").Points],
        };
        Assert.True(game.Catalog.Put(ToPart(design)));
        var craft = Craft.Catalog().First(c => c.Id == "faucon").Craft;
        craft.Parts.First(p => p.PartId == "cockpit_faucon").PartId = design.Id;
        Assert.True(game.Launch(craft));
        var v = game.Vessel;
        Assert.True(v.IsAircraft);
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"roues au sol {v.GroundedWheels}, posé {v.Landed}, contacts {v.ContactCount}, alt {v.AltitudeM:0.0} m");
        Assert.False(v.Crashed);
        Assert.True(v.GroundedWheels >= 3);
        Assert.Equal(design.Id, v.Parts[0].Id);
    }

    // ------------------------------------------------------------------ phase 2 : contenu

    private static Vessel Alone(PartDesign d, CelestialBody body)
    {
        var catalog = new PartCatalog();
        Assert.True(catalog.Put(ToPart(d)));
        var v = Vessel.FromCraft(new Craft { Parts = [new CraftPart { PartId = d.Id }] }, catalog)!;
        v.RefBody = body;
        return v;
    }

    [Fact]
    public void Capsule_Contents_Become_Modules()
    {
        var d = Capsule();
        (d.LifeDays, d.Battery, d.ShieldThickness, d.RcsPropellant) = (30, 8000.0, 4.0, 120.0);
        var part = ToPart(d);
        Assert.Equal(8000.0, part.Module<BatteryModule>()!.Capacity);
        Assert.Equal(d.Ablator, part.Module<HeatshieldModule>()!.Capacity);
        Assert.True(d.Ablator > 500.0);
        Assert.Equal(d.ChuteArea, part.Module<ParachuteModule>()!.Area);
        Assert.Equal(120.0, part.Module<RcsModule>()!.Capacity);
        Assert.NotNull(part.Module<LifeSupportModule>());
        Assert.Equal(d.ToJsonText(), PartDesign.FromJson(d.ToJsonText())!.ToJsonText());

        // Sans options : ni bouclier, ni parachute, ni RCS, et plus léger.
        var bare = Capsule();
        (bare.HeatShield, bare.Parachute, bare.Rcs) = (false, false, false);
        var plain = ToPart(bare);
        Assert.Null(plain.Module<HeatshieldModule>());
        Assert.Null(plain.Module<ParachuteModule>());
        Assert.Null(plain.Module<RcsModule>());
        Assert.True(bare.DryMass < Capsule().DryMass);
    }

    [Fact]
    public void Tank_Holds_The_Chosen_Propellant()
    {
        PartDesign Tank(string fuel) => new()
        {
            Id = PartDesign.Prefix + "essai_" + fuel, Role = "reservoir", Fuel = fuel, Diameter = 3.0, Height = 8.0,
            Profile = [.. PartDesign.Presets[0].Points],
        };
        var kerolox = Tank("kerolox");
        var hydrolox = Tank("hydrolox");
        Assert.True(hydrolox.Propellant < kerolox.Propellant * 0.4, "l'hydrogène est bien moins dense");
        Assert.True(hydrolox.DryMass / hydrolox.Propellant > kerolox.DryMass / kerolox.Propellant);
        Assert.Equal(kerolox.Propellant, ToPart(kerolox).Module<TankModule>()!.Capacity);

        // Monergol : la réserve du RCS, pas des moteurs.
        var mono = ToPart(Tank("monergol"));
        Assert.Null(mono.Module<TankModule>());
        Assert.Equal(Tank("monergol").Propellant, mono.Module<RcsModule>()!.Capacity);
        Assert.Equal(0.0, mono.Module<RcsModule>()!.Thrust);
    }

    /// <summary>Rentrée à 7,6 km/s : la capsule à bouclier survit, la même sans bouclier brûle.</summary>
    [Fact]
    public void Shield_Saves_The_Capsule_On_Reentry()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        (bool Survived, double Ablated) Fly(bool shield)
        {
            var d = Capsule();
            d.HeatShield = shield;
            var v = Alone(d, earth);
            var (up, east) = (DVec3.UnitX, DVec3.UnitZ);
            var dir = (east * Math.Cos(-0.026) + up * Math.Sin(-0.026)).Normalized();
            v.Position = up * (earth.Radius + 75_000.0);
            v.Velocity = dir * 7_600.0;
            v.Attitude = DQuat.FromTo(DVec3.UnitY, -dir);
            var hs = v.Parts[0].Module<HeatshieldModule>();
            var before = hs?.Ablator ?? 0.0;
            for (var t = 0.0; t < 240.0 && !v.Crashed && v.Parts.Count > 0; t += 1.0 / 30.0)
                v.StepPhysics(1.0 / 30.0);
            output.WriteLine($"bouclier {shield} : {string.Join(" ; ", v.Events)}, vitesse air {v.AirSpeed:0} m/s");
            var alive = !v.Events.Any(e => e.Contains("surchauffe")) && v.Parts.Any(p => p.Id == d.Id);
            return (alive, before - (hs?.Ablator ?? 0.0));
        }
        var with = Fly(true);
        var without = Fly(false);
        Assert.True(with.Survived, "la capsule à bouclier devrait survivre");
        Assert.True(with.Ablated > 0.0, "l'ablatif devrait être consommé");
        Assert.False(without.Survived, "sans bouclier, la capsule devrait brûler");
    }

    /// <summary>Le parachute intégré, armé à 8 km, pose la capsule seule en douceur.</summary>
    [Fact]
    public void Built_In_Parachute_Lands_The_Capsule_Softly()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Alone(Capsule(), earth);
        v.Ground = new SphereGround(earth);
        var up = DVec3.UnitX;
        v.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        v.Position = up * (earth.Radius + 8_000.0);
        v.Velocity = Vessel.SurfaceVelocity(earth, v.Position) - up * 150.0;
        var chute = v.Parts[0].Module<ParachuteModule>()!;
        chute.OnStage();   // armé (clic droit en vol)
        Assert.Equal(ParachuteState.Armed, chute.State);
        var impact = 0.0;
        for (var t = 0.0; t < 900.0 && !v.Landed && !v.Crashed; t += 1.0 / 30.0)
        {
            var before = -(v.Velocity - Vessel.SurfaceVelocity(earth, v.Position)).Dot(v.Position.Normalized());
            v.StepPhysics(1.0 / 30.0);
            if (v.ContactCount > 0 && impact == 0.0)
                impact = before;
        }
        output.WriteLine($"toucher à {impact:0.0} m/s");
        Assert.False(v.Crashed);
        Assert.InRange(impact, 0.5, 10.0);
    }

    /// <summary>Un réservoir de monergol perso alimente les RCS des autres pièces.</summary>
    [Fact]
    public void Monopropellant_Tank_Feeds_The_Rcs()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var capsule = Capsule();
        var mono = new PartDesign
        {
            Id = PartDesign.Prefix + "essai_mono", Role = "reservoir", Fuel = "monergol", Diameter = 4.0, Height = 0.6,
            Profile = [.. PartDesign.Presets[0].Points],
        };
        var catalog = new PartCatalog();
        catalog.Put(ToPart(capsule));
        catalog.Put(ToPart(mono));
        var craft = new Craft
        {
            Parts =
            [
                new CraftPart { PartId = capsule.Id },
                new CraftPart { PartId = mono.Id, Parent = 0, Pos = new DVec3(0, -(capsule.Height + mono.Height) * 0.5, 0) },
            ],
        };
        var v = Vessel.FromCraft(craft, catalog)!;
        v.RefBody = earth;
        Assert.Equal(capsule.RcsPropellant + mono.Propellant, v.RemainingMonopropellant, 3);
    }

    // ------------------------------------------------------------- phase 3 : postes

    [Fact]
    public void Cabin_Declares_Its_Deck_Or_The_Game_Interior()
    {
        var d = Capsule();
        Assert.Equal("", ToPart(d).Module<CockpitModule>()!.Deck);
        d.HasDeck = true;
        Assert.Equal("perso/" + d.Id, ToPart(d).Module<CockpitModule>()!.Deck);
        d.Interior = "capsules/friendship7";
        d.Clamp();
        Assert.False(d.HasDeck, "un intérieur du jeu ne s'aménage pas");
        Assert.Equal("capsules/friendship7", ToPart(d).Module<CockpitModule>()!.Deck);
        Assert.Equal("capsules/friendship7", PartDesign.FromJson(d.ToJsonText())!.Interior);
        var tank = new PartDesign { Id = PartDesign.Prefix + "r", Role = "reservoir", HasDeck = true, Interior = "x" };
        tank.Clamp();
        Assert.False(tank.HasDeck);
        Assert.Equal("", tank.Interior);
    }

    /// <summary>
    /// Planches : celle d'une pièce perso vient du dossier du joueur ; une planche du jeu n'y est
    /// jamais cherchée (un fichier du joueur qui se dit « apollo/poste » est ignoré).
    /// </summary>
    [Fact]
    public void Player_Decks_Live_Apart_From_Game_Decks()
    {
        var folder = Directory.CreateTempSubdirectory("pieces").FullName;
        PartDesign.FolderOverride = folder;
        try
        {
            var d = Capsule();
            d.HasDeck = true;
            var control = new CockpitControl("toggle", 0.1, 0.05, "sas", "SAS");
            new CockpitDeck { Id = d.DeckId, Version = 1, Controls = [control] }.Save(d.DeckPath);
            new CockpitDeck { Id = "apollo/poste", Version = 1, Controls = [] }.Save(Path.Combine(PartDesign.DeckFolder, "pirate.json"));

            Assert.Equal(d.DeckPath, CockpitDeck.FindSourceFile(d.DeckId));
            Assert.NotEqual(Path.GetDirectoryName(CockpitDeck.FindSourceFile("apollo/poste") ?? ""), PartDesign.DeckFolder);
            Assert.DoesNotContain(CockpitDeck.AllEmbedded(), deck => CockpitDeck.IsPlayerDeck(deck.Id));

            // Le poste 3D de la pièce charge sa planche perso.
            var part = ToPart(d);
            var interior = new CockpitInterior(part, part.Module<CockpitModule>()!, null);
            Assert.Equal(d.DeckPath, interior.DeckFile);

            // Supprimer la pièce supprime aussi son poste.
            File.WriteAllText(PartDesign.PathOf(d.Id), d.ToJsonText());
            Assert.True(PartDesign.Delete(d.Id));
            Assert.False(File.Exists(d.DeckPath));
        }
        finally
        {
            PartDesign.FolderOverride = null;
            Directory.Delete(folder, true);
        }
    }

    // ------------------------------------------------------------- phase 4 : moteurs

    private static PartDesign Engine(string layout = "grappe", int count = 7, double thrust = 700.0, bool gimbal = true) => new()
    {
        Id = PartDesign.Prefix + "essai_moteur", Name = "Moteur", Role = PartDesign.EngineRole, Diameter = 4.0,
        Layout = layout, EngineCount = count, EngineThrust = thrust, Gimbal = gimbal, GimbalDeg = 5.0,
    };

    [Fact]
    public void Engine_Design_Sums_Its_Chambers()
    {
        // Un « Merlin » : 845 kN au vide, kérosène, générateur de gaz, tuyère pour le sol.
        var merlin = Engine("centre", 1, 845.0);
        merlin.Clamp();
        Assert.Equal((282.0, 311.0), merlin.Isp);
        Assert.InRange(merlin.ExitDiameter, 0.85, 0.97);

        var d = Engine();
        d.Clamp();
        Assert.Equal("", d.EngineProblem);
        var part = ToPart(d);
        var e = part.Module<EngineModule>()!;
        Assert.Equal(4900.0 * 1000.0, e.ThrustVac, 3);
        Assert.Equal(d.Isp.Vac, e.IspVac);
        Assert.Equal(5.0 * Math.PI / 180.0, e.Gimbal, 6);
        Assert.Equal(7, part.Nozzles.Count);
        Assert.All(part.Nozzles, n => Assert.True(Math.Sqrt(n.Exit.X * n.Exit.X + n.Exit.Z * n.Exit.Z) + n.Radius <= part.Radius + 0.03));
        Assert.All(part.Nozzles, n => Assert.Equal(-part.Height * 0.5, n.Exit.Y, 6));
        Assert.Equal(d.ToJsonText(), PartDesign.FromJson(d.ToJsonText())!.ToJsonText());

        // Le dessin : plaque et chambres, rien sous la sortie des tuyères.
        var model = PartModel.Build(part);
        Assert.True(model.Positions.Count > 500);
        Assert.True(model.Positions.Min(q => q.Y) >= -part.Height * 0.5 - 1e-6);

        // Cardan au centre seulement : 1 chambre sur 7.
        d.GimbalAll = false;
        Assert.Equal(Math.Round(5.0 / 7.0, 3), d.EffectiveGimbal);
        // Tuyère pour le vide : meilleure dans le vide, mauvaise au sol, plus grande.
        var vac = Engine("centre", 1, 845.0);
        vac.VacuumNozzle = true;
        Assert.True(vac.Isp.Vac > merlin.Isp.Vac && vac.Isp.Sl < merlin.Isp.Sl && vac.ExitDiameter > merlin.ExitDiameter * 2.0);
        // Hydrogène : meilleur Isp, moteur plus lourd à poussée égale.
        var lh2 = Engine("centre", 1, 845.0);
        lh2.EngineFuel = "hydrolox";
        Assert.True(lh2.Isp.Vac > 400.0 && lh2.DryMass > merlin.DryMass);
    }

    [Fact]
    public void Crowded_Plates_Are_Refused()
    {
        var d = Engine("grappe", 19, 2000.0);
        d.Clamp();
        Assert.NotEqual("", d.EngineProblem);
        var ring = Engine("anneau", 12, 800.0);
        ring.Diameter = 3.0;
        ring.Clamp();
        Assert.Contains("chevauchent", ring.EngineProblem);
    }

    /// <summary>Aurore au premier étage perso (7 × 700 kN) : décolle et monte droit.</summary>
    [Fact]
    public void Rocket_With_A_Custom_Engine_Lifts_Off()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        var d = Engine();
        d.Clamp();
        Assert.True(game.Catalog.Put(ToPart(d)));
        var craft = Craft.Catalog().First(c => c.Id == "aurore").Craft;
        var old = game.Catalog.Template("engine_sirocco")!;
        var first = craft.Parts.First(p => p.PartId == "engine_sirocco");
        var top = first.Pos.Y + old.Height * 0.5;
        first.PartId = d.Id;
        first.Pos = new DVec3(0.0, top - d.Height * 0.5, 0.0);
        Assert.True(game.Launch(craft));
        var v = game.Vessel;
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 40.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"après 40 s : {v.AltitudeM / 1000:0.0} km");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 2_000.0);
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.95);
    }

    /// <summary>Le cardan oriente la poussée : à commande égale, le moteur orientable fait tourner la fusée bien plus vite.</summary>
    [Fact]
    public void Gimbal_Turns_The_Rocket()
    {
        double Turn(bool gimbal)
        {
            var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
            var d = Engine(gimbal: gimbal);
            d.Clamp();
            game.Catalog.Put(ToPart(d));
            var craft = Craft.Catalog().First(c => c.Id == "aurore").Craft;
            var old = game.Catalog.Template("engine_sirocco")!;
            var first = craft.Parts.First(p => p.PartId == "engine_sirocco");
            var top = first.Pos.Y + old.Height * 0.5;
            first.PartId = d.Id;
            first.Pos = new DVec3(0.0, top - d.Height * 0.5, 0.0);
            game.Launch(craft);
            var v = game.Vessel;
            v.Throttle = 1.0;
            for (var t = 0.0; t < 8.0; t += 1.0 / 50.0)
                game.Update(1.0 / 50.0);
            var up = v.Position.Normalized();
            v.UserControl = new DVec3(1.0, 0.0, 0.0);   // tangage plein
            for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
                game.Update(1.0 / 50.0);
            return Math.Acos(Math.Clamp(v.Nose.Dot(v.Position.Normalized()), -1.0, 1.0)) * 180.0 / Math.PI;
        }
        var with = Turn(true);
        var without = Turn(false);
        output.WriteLine($"inclinaison après 3 s : {with:0.0}° avec cardan, {without:0.0}° sans");
        Assert.True(with > without * 2.0 + 1.0, $"avec {with:0.0}°, sans {without:0.0}°");
    }

    // ------------------------------------------------------------- phase 5 : partage

    /// <summary>Aurore coiffée d'une capsule perso, en plan (au catalogue de <paramref name="game"/>).</summary>
    private static Craft AuroreWith(Apoapsis.Game.Game game, PartDesign design)
    {
        Assert.True(game.Catalog.Put(ToPart(design)));
        var editor = new CraftEditor(game.Catalog);
        var craft = Craft.Catalog().First(c => c.Id == "aurore").Craft;
        var top = craft.Parts.First(p => p.PartId == "capsule_mistral");
        top.Pos += DVec3.UnitY * (design.Height - game.Catalog.Template("capsule_mistral")!.Height) * 0.5;
        top.PartId = design.Id;
        editor.Load(craft);
        return editor.ToCraft();
    }

    /// <summary>Un plan enregistré emporte ses pièces perso : chez un autre joueur (catalogue sans elles), il se charge.</summary>
    [Fact]
    public void Craft_Files_Carry_Their_Custom_Parts()
    {
        var mine = new Apoapsis.Game.Game();
        var craft = AuroreWith(mine, Capsule());
        Assert.Single(craft.CustomParts);
        var text = craft.ToJson();

        var other = PartCatalog.LoadEmbedded();
        Assert.Null(other.Template(Capsule().Id));
        var back = Craft.Parse(text)!;
        var editor = new CraftEditor(other);
        editor.Load(back);
        Assert.Equal(craft.Parts.Count, editor.Parts.Count);
        Assert.Contains(editor.Parts, p => p.PartId == Capsule().Id);
        Assert.NotNull(other.Template(Capsule().Id));
    }

    /// <summary>Sauvegarde et multijoueur : l'instantané d'un vaisseau emporte ses pièces perso.</summary>
    [Fact]
    public void Snapshots_Carry_Their_Custom_Parts()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch(AuroreWith(game, Capsule())));
        var json = VesselSnapshot.ToJson(game.Vessel);
        Assert.Single(json["custom_parts"]!.AsArray());

        var other = PartCatalog.LoadEmbedded();
        var v = VesselSnapshot.FromJson(json, other, new SolarSystem());
        Assert.NotNull(v);
        Assert.Contains(v!.Parts, p => p.Id == Capsule().Id && p.CrewCapacity == 3);

        // Sans pièce perso : rien d'embarqué.
        var plain = new Apoapsis.Game.Game();
        Assert.Null(VesselSnapshot.ToJson(plain.Vessel)["custom_parts"]);
    }

    /// <summary>Sauvegarde et multijoueur : le poste aménagé suit la pièce perso, gardé en mémoire chez celui qui ne l'a pas.</summary>
    [Fact]
    public void Snapshots_Carry_The_Fitted_Deck()
    {
        var root = Directory.CreateTempSubdirectory("poste_embarque").FullName;
        PartDesign.FolderOverride = Path.Combine(root, "pieces");
        try
        {
            var d = Capsule("Poste embarque");
            d.HasDeck = true;
            d.Save();
            new CockpitDeck { Id = d.DeckId, Version = 1, Controls = [new CockpitControl("toggle", 0.1, 0.0, "sas", "SAS")] }.Save(d.DeckPath);
            var part = ToPart(d);
            var embedded = PartCatalog.Embedded([part])!;
            Assert.NotNull(embedded[0]!["poste"]);

            // Chez l'autre joueur : ni la pièce ni son fichier de poste.
            Directory.Delete(PartDesign.Folder, true);
            CockpitDeck.ForgetReceived();
            Assert.Null(CockpitDeck.LoadEmbedded(d.DeckId));
            var other = PartCatalog.LoadEmbedded();
            Assert.Equal(1, other.Embed(System.Text.Json.Nodes.JsonNode.Parse(embedded.ToJsonString())));
            var deck = CockpitDeck.LoadEmbedded(d.DeckId)!;
            Assert.Equal(d.DeckId, deck.Id);
            Assert.Single(deck.Controls);
            Assert.False(File.Exists(d.DeckPath));   // jamais écrit dans son dossier

            // Il le relaie à son tour (sauvegarde, autre joueur).
            Assert.NotNull(PartCatalog.Embedded([other.Template(d.Id)!])![0]!["poste"]);
        }
        finally
        {
            CockpitDeck.ForgetReceived();
            PartDesign.FolderOverride = null;
            Directory.Delete(root, true);
        }
    }

    /// <summary>Exporter puis importer : la pièce et son poste ; un import qui tomberait sur une autre pièce change d'identifiant.</summary>
    [Fact]
    public void Export_And_Import_Keep_The_Deck()
    {
        var root = Directory.CreateTempSubdirectory("partage").FullName;
        PartDesign.FolderOverride = Path.Combine(root, "pieces");
        PartDesign.ExportOverride = Path.Combine(root, "export");
        try
        {
            var d = Capsule();
            d.HasDeck = true;
            d.Save();
            new CockpitDeck { Id = d.DeckId, Version = 1, Controls = [new CockpitControl("toggle", 0.1, 0.0, "sas", "SAS")] }.Save(d.DeckPath);
            var file = d.Export();
            Assert.NotNull(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!["poste"]);

            // Même pièce déjà là : rien de neuf (même identifiant).
            var same = PartDesign.Import(file, _ => false)!;
            Assert.Equal(d.Id, same.Id);

            // Chez nous, une autre pièce porte ce nom : l'import prend un nouvel identifiant.
            var mine = Capsule();
            mine.Diameter = 1.5;
            mine.HasDeck = false;
            mine.Save();
            File.Delete(d.DeckPath);
            var imported = PartDesign.Import(file, _ => false)!;
            Assert.NotEqual(d.Id, imported.Id);
            Assert.StartsWith(PartDesign.Prefix, imported.Id);
            Assert.Equal(1.5, PartDesign.FromJson(File.ReadAllText(PartDesign.PathOf(d.Id)))!.Diameter, 6);   // la nôtre intacte
            Assert.True(imported.HasDeck);
            var deck = CockpitDeck.LoadFromFile(imported.DeckPath)!;
            Assert.Equal(imported.DeckId, deck.Id);
            Assert.Single(deck.Controls);

            Assert.Null(PartDesign.Import(Path.Combine(root, "absent.json"), _ => false));
        }
        finally
        {
            PartDesign.FolderOverride = null;
            PartDesign.ExportOverride = null;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Custom_Parts_Cost_More_And_Need_A_First_Flight()
    {
        var custom = ToPart(Capsule());
        var serial = ToPart(Capsule());
        serial.Custom = false;
        Assert.InRange(PartCost.Of(custom), PartCost.Of(serial) * 1.25 - 50.0, PartCost.Of(serial) * 1.25 + 50.0);   // arrondi à 50
        var small = ToPart(new PartDesign { Id = PartDesign.Prefix + "petit", Role = "structure", Diameter = 0.5, Height = 0.3 });
        Assert.Equal("saut", PartCost.UnlockedBy(small));
    }

    /// <summary>Tutoriel « Ta première capsule » : enregistrer une capsule, la lancer, monter à 5 km.</summary>
    [Fact]
    public void First_Capsule_Tutorial_Runs_Through()
    {
        var game = new Apoapsis.Game.Game();
        var tutorial = Tutorials.All.First(t => t.Id == "capsule");
        Assert.True(game.Tutorial.Begin(game, tutorial));
        Assert.Equal(ViewMode.PartEditor, game.View);
        game.Paused = true;   // éditeurs : le jeu est en pause, les étapes avancent quand même
        game.Update(1.0);
        Assert.Equal(0, game.Tutorial.Step);

        var design = Capsule();
        var craft = AuroreWith(game, design);
        game.Update(1.0);
        Assert.Equal(1, game.Tutorial.Step);

        game.Paused = false;
        game.Site = LaunchSite.Find("kourou");
        Assert.True(game.Launch(craft));
        game.View = ViewMode.Flight;
        var v = game.Vessel;
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 60.0 && !game.Tutorial.Finished; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"étape {game.Tutorial.Step}, altitude {game.RadarAltitude:0} m");
        Assert.True(game.Tutorial.Finished);
    }

    // ------------------------------------------------------------- ergols typés

    /// <summary>Pile : réservoir kérosène, réservoir hydrogène, moteur hydrogène (perso).</summary>
    private static Vessel FuelStack(string engineFuel, out TankModule kero, out TankModule hydro, PartCatalog? catalog = null)
    {
        var shape = PartDesign.Presets[0].Points;
        var k = new PartDesign { Id = PartDesign.Prefix + "essai_kero", Role = "reservoir", Fuel = "kerolox", Diameter = 3.0, Height = 3.0, Profile = [.. shape] };
        var h = new PartDesign { Id = PartDesign.Prefix + "essai_hydro", Role = "reservoir", Fuel = "hydrolox", Diameter = 3.0, Height = 3.0, Profile = [.. shape] };
        var e = Engine("centre", 1, 200.0);
        e.Diameter = 3.0;
        e.EngineFuel = engineFuel;
        e.Clamp();
        catalog ??= new PartCatalog();
        foreach (var d in new[] { k, h, e })
            Assert.True(catalog.Put(ToPart(d)));
        var craft = new Craft
        {
            Parts =
            [
                new CraftPart { PartId = k.Id },
                new CraftPart { PartId = h.Id, Parent = 0, Pos = new DVec3(0, -3.0, 0) },
                new CraftPart { PartId = e.Id, Parent = 1, Pos = new DVec3(0, -1.5 - e.Height * 0.5, 0) },
            ],
        };
        var v = Vessel.FromCraft(craft, catalog)!;
        v.RefBody = new SolarSystem().GetBody("earth")!;
        kero = v.Parts[0].Module<TankModule>()!;
        hydro = v.Parts[1].Module<TankModule>()!;
        return v;
    }

    [Fact]
    public void Custom_Engine_Burns_Only_Its_Own_Propellant()
    {
        var v = FuelStack("hydrolox", out var kero, out var hydro);
        var engine = v.Parts[2].Module<EngineModule>()!;
        Assert.Equal("hydrolox", engine.Fuel);
        Assert.Equal("kerolox", kero.Fuel);
        Assert.Equal(hydro.Amount, v.PropellantIn(engine.Part.Segment, engine.Fuel).Amount, 3);

        // Le prélèvement réel ne touche que l'hydrogène, même au-delà de ce qu'il contient.
        var keroBefore = kero.Amount;
        var got = v.DrawPropellant(engine.Part.Segment, hydro.Amount + 500.0, engine.Fuel);
        Assert.Equal(keroBefore, kero.Amount);
        Assert.Equal(0.0, hydro.Amount, 3);
        Assert.True(got < keroBefore + 1.0);

        // Le bilan d'étages aussi : le kérosène reste à bord, inutilisé, et le VAB le signale.
        var w = FuelStack("hydrolox", out _, out _);
        var problems = StageStats.FuelProblems(w.Parts);
        Assert.Single(problems);
        Assert.Contains("aucun moteur", problems[0]);
        var mixed = StageStats.Compute(w.Parts).DvVac;
        var u = FuelStack("hydrolox", out _, out _);
        u.Parts[0].Module<TankModule>()!.Fuel = "hydrolox"; // tout l'ergol devient brûlable
        Assert.True(StageStats.Compute(u.Parts).DvVac > mixed * 1.3);
    }

    [Fact]
    public void Engine_Without_Its_Propellant_Flames_Out()
    {
        var v = FuelStack("methalox", out var kero, out var hydro);
        var problems = StageStats.FuelProblems(v.Parts);
        Assert.Contains(problems, p => p.Contains("aucun réservoir LOX / méthane"));
        Assert.Equal(0.0, StageStats.Compute(v.Parts).DvVac);
        Assert.Equal(0.0, v.DrawPropellant(v.Parts[2].Segment, 10.0, "methalox"));
    }

    [Fact]
    public void Game_Parts_Stay_Universal()
    {
        // Un moteur du jeu (non typé) vide un réservoir perso ; un moteur perso vide un réservoir du jeu.
        var catalog = PartCatalog.LoadEmbedded();
        // Seul le kérosène des avions est à part (réservoirs de fuselage, réacteurs) ; et l'orbiteur historique, dont les
        // SSME ne boivent que l'hydrolox du réservoir externe et les OMS leurs hypergoliques (un réservoir universel les
        // alimente toujours).
        var generic = catalog.All.Where(p => !p.Id.StartsWith("navette_", StringComparison.Ordinal)).ToList();
        Assert.All(generic.Select(p => p.Module<TankModule>()).OfType<TankModule>(), t => Assert.Contains(t.Fuel, new[] { "", TankModule.Kerosene }));
        Assert.All(generic.Select(p => p.Module<EngineModule>()).OfType<EngineModule>(),
            e => Assert.Equal(e.AirBreathing ? TankModule.Kerosene : "", e.Fuel));
        Assert.True(new TankModule().Feeds("hypergolique"));
        var v = FuelStack("kerolox", out var kero, out _);
        Assert.True(kero.Feeds(""));
        Assert.True(new TankModule().Feeds("hydrolox"));
        Assert.Empty(StageStats.FuelProblems(v.Parts.Where(p => p.Module<TankModule>() is not { Fuel: "hydrolox" }).ToList()));
    }
}

using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Gemini 12 (projet gemini_cockpit) : pièces aux vraies cotes, poste et commandes, cible
/// Agena et amarrage nez dans le cône du TDA.
/// </summary>
[Collection("XDG_DATA_HOME")]
public class GeminiTests(ITestOutputHelper output)
{
    private static bool Has(Apoapsis.Game.Game game, string id) => game.Vessel.Parts.Any(p => p.Id == id);

    /// <summary>Pile empilée sans trou ni chevauchement entre pièces voisines (hauteurs réelles).</summary>
    [Fact]
    public void Gemini_Titan_Stack_Is_Contiguous_At_Real_Heights()
    {
        var entry = Craft.Catalog().First(c => c.Id == "gemini_titan");
        var catalog = PartCatalog.LoadEmbedded();
        var parts = entry.Craft.Parts.Where(p => p.PartId != "titan_lr91")
            .Select(p => (Id: p.PartId, Y: p.Pos.Y, H: catalog.Template(p.PartId)!.Height))
            .OrderByDescending(p => p.Y).ToList();
        for (var i = 1; i < parts.Count; i++)
        {
            var gap = parts[i - 1].Y - parts[i - 1].H / 2 - (parts[i].Y + parts[i].H / 2);
            Assert.True(Math.Abs(gap) < 0.002, $"{parts[i - 1].Id} / {parts[i].Id} : écart {gap:0.000} m");
        }
        var top = parts[0].Y + parts[0].H / 2;
        var bottom = parts[^1].Y - parts[^1].H / 2;
        output.WriteLine($"hauteur totale {top - bottom:0.00} m");
        Assert.InRange(top - bottom, 32.5, 33.5);          // GLV 90 ft + vaisseau 18,6 ft (nez d'orbite)
    }

    [Fact]
    public void Gemini12_Cockpit_Switches_Are_Found_And_The_Sequence_Flies()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("gemini_titan"));
        var part = game.Vessel.Parts.First(p => p.Module<CockpitModule>()?.Interior == "capsules/gemini12");
        var c = new CockpitInterior(part, part.Module<CockpitModule>()!);
        Assert.Equal(GeminiSwitchActions.Table, c.SwitchTableId);
        Assert.True(c.ModelSwitches.Count > 200, $"{c.ModelSwitches.Count} commandes");
        foreach (var (name, kind) in new[] { ("CENTER.SEP_SPCFT", "button"), ("ABORT.ABORT_HANDLE", "handle"),
                     ("PEDESTAL.CNTL_PWR_RCS_A", "lever"), ("OVERHEAD.ATT_THRUSTER_1", "lever") })
            Assert.Contains(c.ModelSwitches, s => s.Name == name && s.Kind == kind);

        GeminiSwitchActions.Apply(game, c, "CENTER.SEP_SPCFT", 1);
        Assert.False(Has(game, "titan_s2"));
        GeminiSwitchActions.Apply(game, c, "CENTER.SEP_ADAPT", 1);
        Assert.False(Has(game, "gemini_equipement"));
        GeminiSwitchActions.Apply(game, c, "CENTER.MAN_FIRE_RETRO", 1);
        Assert.True(game.Vessel.Parts.First(p => p.Id == "gemini_retro").Module<EngineModule>()!.Active);
        GeminiSwitchActions.Apply(game, c, "CENTER.JETT_RETRO", 1);
        Assert.False(Has(game, "gemini_retro"));
        GeminiSwitchActions.Apply(game, c, "PEDESTAL.PARA", 1);
        Assert.Equal(ParachuteState.Deployed,
            game.Vessel.Parts.Select(p => p.Module<ParachuteModule>()).First(m => m is not null)!.State);
    }

    /// <summary>Gemini séparé de son lanceur, Agena apparue devant : le pilote automatique de
    /// rendez-vous amarre le nez du Gemini dans le TDA.</summary>
    [Fact]
    public void Gemini_Docks_With_The_Agena_Target()
    {
        var game = new Apoapsis.Game.Game();
        game.System.Ut = 0.0;
        Assert.True(game.Launch("gemini_titan"));
        game.FirePart(game.Vessel.Parts.First(p => p.Id == "titan_decoupleur_gemini"));
        Assert.False(Has(game, "titan_s2"));
        var agena = game.SpawnStation("agena_cible", 600.0)!;
        Assert.Contains(agena.Parts, p => p.Id == "agena_tda");
        Assert.Contains(game.Vessel.Ports, p => p.Part.Id == "gemini_nez");
        Assert.True(game.Autopilot.StartRendezvous(game));
        var t = 0.0;
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1500.0)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
        }
        output.WriteLine($"fin {t:0} s : {game.Autopilot.Phase}, pièces {game.Vessel.Parts.Count}");
        Assert.Contains(game.Vessel.Ports, p => p.DockedTo is not null);
        Assert.Contains(game.Vessel.Parts, p => p.Id == "agena_moteur");
    }

    private static Apoapsis.Game.Game GeminiInOrbit()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("earth");
        game.LaunchHeight = 300e3;
        Assert.True(game.Launch("gemini_titan"));
        game.FirePart(game.Vessel.Parts.First(p => p.Id == "titan_decoupleur_gemini"));
        Assert.False(game.Vessel.Landed);
        return game;
    }

    private static void Press(Apoapsis.Game.Game game, CockpitInterior c, params string[] names)
    {
        foreach (var n in names)
            GeminiSwitchActions.Apply(game, c, n, 1);
    }

    private static string[] Keys(string digits) =>
        digits.Select(d => d == '0' ? "PLT.MDIU_ZERO" : "PLT.MDIU_KEYS.Key_" + d).ToArray();

    private static int Read(Apoapsis.Game.Game game, CockpitInterior c, string address)
    {
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys(address), "PLT.MDIU_READ_OUT"]);
        game.Update(0.02);
        return GeminiObc.Decode(game.Obc.Mdiu.Message);
    }

    /// <summary>Clavier et lecture de l'MDIU (adresses du Gemini Operations Handbook § 2.5.7) :
    /// insertion signée, relecture, adresse en lecture seule refusée.</summary>
    [Fact]
    public void Mdiu_Inserts_And_Reads_Out()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        Assert.Contains(c.ModelSwitches, s => s.Name == "PLT.MDIU_KEYS.Key_7" && s.Kind == "button");
        Assert.Contains(c.ModelSwitches, s => s.Name == "PEDESTAL.COMPUTER_MODE" && s.Kind == "rotary" && s.State == 1);
        Assert.Contains(c.ModelSwitches, s => s.Name == "PEDESTAL.ATTITUDE_CONTROL" && s.Kind == "rotary");
        Assert.Equal(0, c.SwitchState("CDR.IVI_SET_FWD_AFT"));

        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("2591234"), "PLT.MDIU_ENTER", "PLT.MDIU_CLEAR", .. Keys("25"), "PLT.MDIU_READ_OUT"]);
        game.Update(0.02);
        Assert.Equal(("25", "91234"), game.Obc.Mdiu);
        var speed = Read(game, c, "72");                                         // vitesse inertielle (ft/s)
        output.WriteLine($"vitesse lue {speed} ft/s");
        Assert.InRange(speed, game.Vessel.Velocity.Length() / 0.3048 - 2, game.Vessel.Velocity.Length() / 0.3048 + 2);
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("7212345"), "PLT.MDIU_ENTER"]);   // lecture seule
        Assert.Equal(("00", "00000"), game.Obc.Mdiu);
        // TR en minutes et secondes : 12 min 30 s
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("0201230"), "PLT.MDIU_ENTER"]);
        Assert.InRange(Read(game, c, "02"), 1229, 1230);
    }

    /// <summary>IVI en manuel : une poussée vers l'avant au RCS se lit en AFT (dépassement de zéro).</summary>
    [Fact]
    public void Ivi_Counts_Thrust_Along_The_Axes()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 0);                           // PRE LN : pas de calcul
        game.Update(0.02);
        Assert.Equal("000", game.Obc.IviText("FWD_AFT"));
        var v = game.Vessel;
        v.RcsOn = true;
        v.Translate = new DVec3(0, 1, 0);
        for (var t = 0.0; t < 20.0; t += 0.02)
            game.Update(0.02);
        v.Translate = DVec3.Zero;
        game.Update(0.02);
        output.WriteLine($"IVI {game.Obc.Ivi}");
        Assert.True(game.Obc.Ivi.Y < -0.5, $"{game.Obc.Ivi.Y}");
        Assert.True(Math.Abs(game.Obc.Ivi.X) < 0.2 * -game.Obc.Ivi.Y && Math.Abs(game.Obc.Ivi.Z) < 0.2 * -game.Obc.Ivi.Y);
        Assert.True(game.Obc.IviLamp("AFT"));
        Assert.False(game.Obc.IviLamp("FWD"));
    }

    /// <summary>RNDZ : radar accroché, START calcule l'interception de l'Agena sur 130° d'arc
    /// (adresse 83), chargée sur l'IVI ; appliquée d'un coup, elle amène le Gemini sur la cible.</summary>
    [Fact]
    public void Rendezvous_Computation_Intercepts_The_Agena()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        var agena = game.SpawnStation("agena_cible", 30000.0)!;
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 3);                           // RNDZ
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        game.Update(0.02);
        Assert.True(game.Obc.CompLight);
        Assert.False(game.Obc.MalfLight);
        var dv = game.Obc.LastDv;
        output.WriteLine($"ΔV {dv.Length() / 0.3048:0.0} ft/s, IVI {game.Obc.Ivi}");
        Assert.InRange(dv.Length() / 0.3048, 1.0, 999.0);
        Assert.InRange(Read(game, c, "71") / 10.0, dv.Length() / 0.3048 - 0.2, dv.Length() / 0.3048 + 0.2);
        Assert.InRange(Read(game, c, "69") / 100.0, 15.0, 17.0);                // 30 km ≈ 16,2 nmi

        var toGo = Read(game, c, "83") / 100.0;                                  // degrés
        var tof = toGo / 360.0 * agena.OsculatingOrbit.Period();
        var ut = game.System.Ut;
        var after = Orbit.FromState(game.Vessel.Position, game.Vessel.Velocity + dv, game.Vessel.RefBody.Mu, game.Vessel.Ut);
        var miss = (after.PositionAt(ut + tof) - agena.OsculatingOrbit.PositionAt(ut + tof)).Length();
        output.WriteLine($"arc restant {toGo:0.00}°, transfert {tof:0} s, écart à l'arrivée {miss:0} m");
        Assert.InRange(toGo, 129.0, 130.01);
        Assert.True(miss < 500.0, $"écart {miss:0} m");

        // radar coupé : MALF jusqu'à RESET
        c.SetSwitchState("PEDESTAL.RADAR", -1);
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        Assert.True(game.Obc.MalfLight);
        Press(game, c, "PEDESTAL.COMP_RESET");
        Assert.False(game.Obc.MalfLight);
    }

    /// <summary>TD PRE : TR à 10 min (adresse 02), START : conditions à la rétrofusée (03-08) et
    /// point d'amerrissage à demi-portance chargé comme cible (10, 11).</summary>
    [Fact]
    public void Touchdown_Predict_Loads_The_Landing_Target()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 4);                           // TD PRE
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        Assert.True(game.Obc.MalfLight);                                         // pas de TR
        Press(game, c, ["PEDESTAL.COMP_RESET", "PLT.MDIU_CLEAR", .. Keys("0201000"), "PLT.MDIU_ENTER", "PEDESTAL.COMP_START"]);
        Assert.False(game.Obc.MalfLight);
        var (lat, lon) = (Read(game, c, "10") / 100.0, Read(game, c, "11") / 100.0);
        var (x, y, z) = (Read(game, c, "03"), Read(game, c, "04"), Read(game, c, "05"));    // 100 yd
        var radius = Math.Sqrt((double)x * x + (double)y * y + (double)z * z) * 100 * 0.9144;
        output.WriteLine($"amerrissage {lat:0.00}° {lon:0.00}°, rayon à TR {radius / 1000:0} km ; ΔV rétro {GeminiObc.RetroDv(game.Vessel) / 0.3048:0} ft/s");
        Assert.InRange(Math.Abs(lat), 0.0, 60.0);
        Assert.InRange(lon, 0.0, 360.0);
        Assert.InRange(radius, 6.65e6, 6.71e6);                                    // 6 371 + 300 km
        Assert.InRange(GeminiObc.RetroDv(game.Vessel) / 0.3048, 200.0, 400.0);
    }

    /// <summary>
    /// Rentrée complète : TD PRE, AUTO RETRO armé, TR = 0 (rétrofusées et programme RE-ENT),
    /// section rétro larguée, ACME sur RE-ENT : le calculateur vole l'inclinaison et pose le
    /// module sur la cible (le point prévu, ou ce point déplacé de 0,5° vers l'est).
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    public void Guided_Reentry_Lands_On_The_Target(double shiftDeg)
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        GeminiSwitchActions.Apply(game, c, "CENTER.SEP_ADAPT", 1);
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 4);
        game.Update(0.02);
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("0200300"), "PLT.MDIU_ENTER", "PEDESTAL.COMP_START"]);
        var (lat, lon) = (Read(game, c, "10") / 100.0, Read(game, c, "11") / 100.0);
        // cible déplacée vers l'est (au MDIU, adresse 11) : le guidage doit la rattraper
        if (shiftDeg != 0.0)
        {
            lon += shiftDeg;
            Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("11" + ((int)Math.Round(lon * 100)).ToString("00000")), "PLT.MDIU_ENTER"]);
        }
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 5);                           // RE-ENT
        c.SetSwitchState("PEDESTAL.ATTITUDE_CONTROL", GeminiObc.AcmeReentry);
        GeminiSwitchActions.Apply(game, c, "CENTER.ARM_AUTO_RETRO", 1);         // attitude rétro + armement
        var t = 0.0;
        var jettisoned = false;
        var fired = 0.0;
        var minRoll = 0.0;
        while (t < 3600.0)
        {
            game.Update(0.05);
            t += 0.05;
            var v = game.Vessel;
            if (fired == 0.0 && v.Parts.FirstOrDefault(p => p.Id == "gemini_retro")?.Module<EngineModule>() is { Active: true })
                fired = t;
            if (!jettisoned && fired > 0.0 && t > fired + 45.0)
            {
                GeminiSwitchActions.Apply(game, c, "CENTER.JETT_RETRO", 1);
                jettisoned = true;
            }
            minRoll = Math.Min(minRoll, game.Obc.Needles(v, null, 2, 2).Roll);
            if (v.Position.Length() - v.RefBody.Radius < 15000.0 || v.Landed)
                break;
        }
        var end = game.Vessel;
        var fixedPos = BodyFrame.At(end.RefBody, game.System.Ut).ToBody(end.Position).Normalized();
        var miss = Math.Acos(Math.Clamp(fixedPos.Dot(GeminiEntry.FixedDirection(lat, lon)), -1.0, 1.0)) * end.RefBody.Radius / 1852.0;
        output.WriteLine($"rétro à {fired:0} s, fin à {t:0} s ; cible {lat:0.00}° {lon:0.00}°, écart {miss:0.0} nmi (à 15 km d'altitude)");
        Assert.True(fired is > 170.0 and < 190.0, $"rétro à {fired:0} s");
        Assert.True(jettisoned);
        Assert.True(miss < 15.0, $"écart {miss:0.0} nmi");
    }

    /// <summary>Aiguilles : RDR centré quand le nez vise la cible, COMP centré quand le nez suit
    /// le ΔV (tout passe alors sur FWD) ; sauvegarde de l'OBC relue.</summary>
    [Fact]
    public void Flight_Director_Needles_And_Obc_Save()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        var agena = game.SpawnStation("agena_cible", 30000.0)!;
        var v = game.Vessel;
        var rel = agena.Position - v.Position;
        v.Attitude = DQuat.FromTo(DVec3.UnitY, rel.Normalized());
        var (_, p0, y0) = game.Obc.Needles(v, agena, 0, 2);
        Assert.True(Math.Abs(p0) < 0.01 && Math.Abs(y0) < 0.01, $"RDR {p0} {y0}");
        v.Attitude = DQuat.FromTo(DVec3.UnitY, -rel.Normalized());
        var away = game.Obc.Needles(v, agena, 0, 2);
        Assert.True(Math.Abs(away.Pitch) == 1.0 || Math.Abs(away.Yaw) == 1.0);    // aiguille en butée

        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 3);
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        v.Attitude = DQuat.FromTo(DVec3.UnitY, game.Obc.LastDv.Normalized());
        game.Update(0.02);
        var (_, p1, y1) = game.Obc.Needles(v, agena, 2, 2);
        output.WriteLine($"COMP {p1} {y1}, IVI {game.Obc.Ivi}");
        Assert.True(Math.Abs(p1) < 0.02 && Math.Abs(y1) < 0.02);
        Assert.True(game.Obc.Ivi.Y > 0.95 * game.Obc.Ivi.Length());

        var saved = game.Obc.ToJson();
        var copy = new GeminiObc();
        copy.FromJson(saved);
        Assert.Equal(saved.ToJsonString(), copy.ToJson().ToJsonString());
    }
}

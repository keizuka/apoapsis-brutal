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

    /// <summary>Clavier et lecture de l'MDIU : insertion signée, relecture, adresse refusée.</summary>
    [Fact]
    public void Mdiu_Inserts_And_Reads_Out()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        Assert.Contains(c.ModelSwitches, s => s.Name == "PLT.MDIU_KEYS.Key_7" && s.Kind == "button");
        Assert.Contains(c.ModelSwitches, s => s.Name == "PEDESTAL.COMPUTER_MODE" && s.Kind == "rotary" && s.State == 1);
        Assert.Equal(0, c.SwitchState("CDR.IVI_SET_FWD_AFT"));

        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("2591234"), "PLT.MDIU_ENTER", "PLT.MDIU_CLEAR", .. Keys("25"), "PLT.MDIU_READ_OUT"]);
        game.Update(0.02);
        Assert.Equal(("25", "91234"), game.Obc.Mdiu);
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("10"), "PLT.MDIU_READ_OUT"]);
        game.Update(0.02);
        var alt = int.Parse(game.Obc.Mdiu.Message) / 10.0;                     // nmi
        output.WriteLine($"altitude lue {alt} nmi");
        Assert.InRange(alt, 300e3 / 1852 - 5, 300e3 / 1852 + 5);
        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("1012345"), "PLT.MDIU_ENTER"]);   // lecture seule
        Assert.Equal(("00", "00000"), game.Obc.Mdiu);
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

    /// <summary>RNDZ : START calcule le ΔV d'interception de l'Agena (arc de 130°), chargé sur
    /// l'IVI ; appliqué d'un coup, il amène le Gemini sur la cible à l'heure prévue.</summary>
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
        Assert.InRange((game.Obc.Ivi.Length() - dv.Length() / 0.3048), -2.0, 2.0);

        Press(game, c, ["PLT.MDIU_CLEAR", .. Keys("23"), "PLT.MDIU_READ_OUT"]);
        game.Update(0.02);
        var tof = double.Parse(game.Obc.Mdiu.Message);
        var ut = game.System.Ut;
        var after = Orbit.FromState(game.Vessel.Position, game.Vessel.Velocity + dv, game.Vessel.RefBody.Mu, game.Vessel.Ut);
        var miss = (after.PositionAt(ut + tof) - agena.OsculatingOrbit.PositionAt(ut + tof)).Length();
        output.WriteLine($"transfert {tof:0} s, écart à l'arrivée {miss:0} m");
        Assert.InRange(tof, 1000.0, 2500.0);
        Assert.True(miss < 500.0, $"écart {miss:0} m");

        // sans cible : MALF jusqu'à RESET
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 5);
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        Assert.False(game.Obc.MalfLight);                                        // RE-ENT : ΔV rétro de l'adresse 47
        Assert.InRange(game.Obc.LastDv.Length() / 0.3048, 299.0, 301.0);
    }

    /// <summary>TD PRE : rétrofusée tout de suite (300 ft/s) depuis 300 km : point d'amerrissage
    /// lu aux adresses 42-44.</summary>
    [Fact]
    public void Touchdown_Predict_Gives_A_Landing_Point()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = GeminiInOrbit();
        var c = game.Cockpit!;
        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 4);                           // TD PRE
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        Assert.False(game.Obc.MalfLight);
        int Read(string address)
        {
            Press(game, c, ["PLT.MDIU_CLEAR", .. Keys(address), "PLT.MDIU_READ_OUT"]);
            game.Update(0.02);
            return GeminiObc.Decode(game.Obc.Mdiu.Message);
        }
        var (lat, lon, dur) = (Read("42") / 100.0, Read("43") / 10.0, Read("44"));
        output.WriteLine($"amerrissage {lat:0.00}° {lon:0.0}° après {dur} s");
        Assert.InRange(Math.Abs(lat), 0.0, 60.0);
        Assert.InRange(Math.Abs(lon), 0.0, 180.0);
        Assert.InRange(dur, 600, 4000);
    }

    /// <summary>Directeur de vol : RDR centré quand le nez vise la cible, COMP centré quand le
    /// nez suit le ΔV (tout passe alors sur FWD) ; sauvegarde de l'OBC relue.</summary>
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
        var (_, p0, y0) = game.Obc.FlightDirector(v, agena, 0);
        Assert.True(Math.Abs(p0) < 0.01 && Math.Abs(y0) < 0.01, $"RDR {p0} {y0}");
        v.Attitude = DQuat.FromTo(DVec3.UnitY, -rel.Normalized());
        Assert.True(Math.Abs(game.Obc.FlightDirector(v, agena, 0).Yaw) + Math.Abs(game.Obc.FlightDirector(v, agena, 0).Pitch) > 1.0);

        c.SetSwitchState("PEDESTAL.COMPUTER_MODE", 3);
        game.Update(0.02);
        Press(game, c, "PEDESTAL.COMP_START");
        v.Attitude = DQuat.FromTo(DVec3.UnitY, game.Obc.LastDv.Normalized());
        game.Update(0.02);
        var (_, p1, y1) = game.Obc.FlightDirector(v, agena, 2);
        output.WriteLine($"COMP {p1} {y1}, IVI {game.Obc.Ivi}");
        Assert.True(Math.Abs(p1) < 0.02 && Math.Abs(y1) < 0.02);
        Assert.True(game.Obc.Ivi.Y > 0.95 * game.Obc.Ivi.Length());

        var saved = game.Obc.ToJson();
        var copy = new GeminiObc();
        copy.FromJson(saved);
        Assert.Equal(saved.ToJsonString(), copy.ToJson().ToJsonString());
    }
}


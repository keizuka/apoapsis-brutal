using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Personnages harmonisés : poses cuites sur les modèles articulés (scaphandre, tenue de ville).</summary>
public class CharactersTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("astronaute", Characters.Stance.Controls)]
    [InlineData("pieton", Characters.Stance.Desk)]
    [InlineData("pieton", Characters.Stance.Standing)]
    public void Baked_Poses_Have_Sensible_Proportions(string who, Characters.Stance stance)
    {
        var part = who == "pieton" ? Apoapsis.Game.Game.Civilian : Characters.Suit!;
        if (Characters.Baked(part, stance) is not { } figure)
            return;   // modèle absent (paquet de données)
        var p = figure.Positions;
        var (minY, maxY) = (p.Min(v => v.Y), p.Max(v => v.Y));
        var (minZ, maxZ) = (p.Min(v => v.Z), p.Max(v => v.Z));
        output.WriteLine($"{who} {stance} : {p.Count} sommets, Y {minY:0.00}…{maxY:0.00}, Z {minZ:0.00}…{maxZ:0.00}");
        if (Environment.GetEnvironmentVariable("APOAPSIS_OBJ") is { Length: > 0 } dir)
        {
            using var w = new StreamWriter(Path.Combine(dir, $"{who}_{stance}.xyz"));
            foreach (var v in p)
                w.WriteLine(FormattableString.Invariant($"{v.X:0.000} {v.Y:0.000} {v.Z:0.000}"));
        }
        switch (stance)
        {
            case Characters.Stance.Standing:
                Assert.InRange(minY, -0.02, 0.02);      // pieds à l'origine
                Assert.InRange(maxY, 1.6, 2.0);
                break;
            case Characters.Stance.Desk:
                Assert.InRange(minY, -0.02, 0.02);      // pieds au sol, sous les hanches
                Assert.InRange(maxY, 1.2, 1.5);         // assis : 1,2 à 1,5 m
                Assert.True(maxZ > 0.4, "genoux et mains devant le buste");
                break;
            default:
                Assert.InRange(maxY, 0.6, 1.2);         // tête (casque) au-dessus des hanches
                Assert.InRange(minY, -0.75, -0.35);     // pieds sous les hanches
                Assert.True(maxZ > 0.4, "genoux devant les hanches");
                break;
        }
    }

    /// <summary>Figures allégées : assez légères pour une salle pleine de collègues.</summary>
    [Fact]
    public void Light_Figures_Stay_Under_A_Budget()
    {
        if (Characters.Baked(Apoapsis.Game.Game.Civilian, Characters.Stance.Desk, 0.025) is not { } colleague)
            return;
        output.WriteLine($"collègue : {colleague.Positions.Count} sommets, {colleague.Indices.Count / 3} triangles");
        Assert.InRange(colleague.Positions.Count, 1000, 9000);
        var crew = Characters.Baked(Characters.Suit!, Characters.Stance.Controls, 0.012)!;
        output.WriteLine($"équipier : {crew.Positions.Count} sommets");
        Assert.InRange(crew.Positions.Count, 1000, 16000);
    }
}

using Apoapsis.Core;
using Apoapsis.Game.Models;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Astronautes assis aux postes de pilotage : le scaphandre articulé de l'astronaute à pied,
/// posé assis aux commandes (<see cref="Characters"/>). À défaut, l'ancien modèle NASA replié
/// à la main, puis une silhouette procédurale (combinaison, casque, visière dorée).
/// Repère de la figure : +Y vers la tête, +Z vers l'avant, origine aux hanches.
/// </summary>
public static class CrewFigure
{
    private static PartModel? _seated;
    private static readonly object Lock = new();

    public static PartModel Seated()
    {
        lock (Lock)
            return _seated ??= Build();
    }

    private static PartModel Build()
    {
        // Le scaphandre qui marche (même modèle et même squelette), assis aux commandes.
        if (Characters.Suit is { } suit && Characters.Baked(suit, Characters.Stance.Controls, 0.012) is { } seated)
            return seated;
        if (ModelLibrary.File("astronaut.glb") is not { } source)
            return Procedural();
        var m = new PartModel();
        var src = source.Mesh;
        for (var i = 0; i < src.Positions.Count; i++)
        {
            var (p, n) = Pose(src.Positions[i] * 0.0254, src.Normals[i]);
            var (u, v, layer) = src.Tex[i];
            m.AddVertex(p, n, src.Colors[i], u, v, layer, src.Materials[i]);
        }
        for (var i = 0; i + 2 < src.Indices.Count; i += 3)
            m.AddTriangle(src.Indices[i], src.Indices[i + 1], src.Indices[i + 2]);
        return m;
    }

    private const double Hip = -0.02, Thigh = 0.45, ShoulderY = 0.45, ShoulderX = 0.3;

    /// <summary>Repli d'un sommet de la pose debout vers la pose assise (et sa normale).</summary>
    private static (DVec3 P, DVec3 N) Pose(DVec3 p, DVec3 n)
    {
        var d = Hip - p.Y;                  // profondeur sous les hanches
        if (d > 0.0)
        {
            if (d <= Thigh)
                // Cuisse : tournée de 90° vers l'avant autour des hanches (−Y → +Z).
                return (new DVec3(p.X, Hip + p.Z, d), new DVec3(n.X, n.Z, -n.Y));
            // Jambe : pend sous le genou, décalée vers l'avant de la longueur de la cuisse.
            return (new DVec3(p.X, Hip - (d - Thigh), Thigh + p.Z), n);
        }
        var side = Math.Sign(p.X);
        if (Math.Abs(p.X) > ShoulderX + 0.06 && p.Y > ShoulderY - 0.25)
        {
            // Bras : abaissé de 70° autour de l'épaule, puis avancé vers les commandes.
            var a = -side * 70.0 * Math.PI / 180.0;
            var (s, c) = Math.SinCos(a);
            var rx = p.X - side * ShoulderX;
            var ry = p.Y - ShoulderY;
            var reach = Math.Abs(rx);
            var q = new DVec3(side * ShoulderX + rx * c - ry * s, ShoulderY + rx * s + ry * c, p.Z + reach * 0.45);
            return (q, new DVec3(n.X * c - n.Y * s, n.X * s + n.Y * c, n.Z).Normalized());
        }
        return (p, n);
    }

    /// <summary>Silhouette de secours (sans fichier) : boîtes et casque.</summary>
    private static PartModel Procedural()
    {
        var m = new PartModel();
        var suit = PartModel.Color(0.92, 0.92, 0.9, Finish.Matte);
        var visor = PartModel.Color(0.75, 0.6, 0.25, Finish.Metal);
        var axes = PartModel.Axes;
        m.Box(new DVec3(0.0, 0.25, 0.0), axes, new DVec3(0.5, 0.55, 0.3), suit);          // torse
        m.Box(new DVec3(0.0, 0.72, 0.0), axes, new DVec3(0.3, 0.3, 0.3), suit);           // casque
        m.Box(new DVec3(0.0, 0.72, 0.13), axes, new DVec3(0.22, 0.15, 0.06), visor);      // visière
        foreach (var x in new[] { -0.13, 0.13 })
        {
            m.Box(new DVec3(x, -0.02, 0.22), axes, new DVec3(0.17, 0.16, 0.45), suit);    // cuisses
            m.Box(new DVec3(x, -0.25, 0.45), axes, new DVec3(0.15, 0.45, 0.15), suit);    // jambes
            m.Box(new DVec3(x * 2.3, 0.2, 0.15), axes, new DVec3(0.11, 0.45, 0.12), suit); // bras
        }
        return m;
    }

    /// <summary>
    /// Places des astronautes d'un poste (repère de la pièce) : yeux et repère commun
    /// (X droite, Y tête, Z arrière), mêmes règles que <see cref="CockpitInterior"/>.
    /// </summary>
    public static (List<DVec3> Eyes, (DVec3 X, DVec3 Y, DVec3 Z) Frame) Seats(CockpitModule c)
    {
        var z = -c.Look.Normalized();
        var x = c.Up.Cross(z).Normalized();
        var y = z.Cross(x);
        var eyes = new List<DVec3>();
        var n = Math.Max(c.Seats, 1);
        switch (c.Style)
        {
            case "navette" or "lm" or "biplace":
                eyes.Add(c.Eye);
                if (n > 1)
                    eyes.Add(new DVec3(-c.Eye.X, c.Eye.Y, c.Eye.Z));
                break;
            case "avion" or "train":
                eyes.Add(c.Eye);
                if (n > 1)
                    eyes.Add(new DVec3(-c.Eye.X, c.Eye.Y, c.Eye.Z));
                break;
            default:
                for (var i = 0; i < n; i++)
                    eyes.Add(c.Eye + x * ((i - (n - 1) / 2.0) * 0.62));
                break;
        }
        return (eyes, (x, y, z));
    }

    /// <summary>Index du siège du pilote : celui dont on occupe l'œil en vue intérieure.</summary>
    public static int PilotSeat(CockpitModule c)
    {
        var n = Math.Max(c.Seats, 1);
        // Navette, LEM, avion, capsule biplace (Gemini) : le pilote est à gauche (à droite si le
        // joueur a changé de place) ; capsule : au milieu.
        if (c.Style == "biplace" && c.RightSeat && n > 1)
            return 1;
        return c.Style is "navette" or "lm" or "avion" or "train" or "biplace" ? 0 : (n - 1) / 2;
    }

    /// <summary>Position des hanches et rotation de la figure pour un œil donné (repère de la pièce).</summary>
    public static (DVec3 Hips, DQuat Rotation) Place(DVec3 eye, (DVec3 X, DVec3 Y, DVec3 Z) frame)
    {
        var (x, y, z) = frame;
        // La figure : +Y = tête (Y du poste), +Z = avant (−Z du poste), +X = Y × Z.
        var rotation = DQuat.FromBasis(-x, y, -z);
        var hips = eye - y * 0.76 + z * 0.06;
        return (hips, rotation);
    }
}

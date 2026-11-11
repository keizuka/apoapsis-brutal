namespace Apoapsis.Game.Models;

/// <summary>
/// Squelette d'un modèle glTF (peau n° 0) : nœuds articulés dans l'ordre du fichier,
/// matrices locales et matrices monde au repos, et pour chaque sommet du maillage les
/// quatre influences (indice d'articulation et poids) lues dans JOINTS_0 / WEIGHTS_0.
/// Les matrices sont des tableaux de 16 doubles en colonnes.
/// </summary>
public sealed class SkinRig
{
    public required string[] Names { get; init; }
    public required int[] Parent { get; init; }
    public required double[][] Local { get; init; }
    public required double[][] RestWorld { get; init; }

    /// <summary>Transformations des ancêtres hors squelette (racine du fichier) par articulation racine ; identité ailleurs.</summary>
    public required double[][] RootPrefix { get; init; }

    /// <summary>Quatre indices d'articulation par sommet (ordre du maillage).</summary>
    public int[] VertexJoints { get; set; } = [];

    /// <summary>Quatre poids par sommet, dans le même ordre.</summary>
    public float[] VertexWeights { get; set; } = [];

    /// <summary>Indice de l'articulation dont le nom contient <paramref name="fragment"/> (−1 sinon).</summary>
    public int Find(string fragment)
    {
        for (var i = 0; i < Names.Length; i++)
            if (Names[i].Contains(fragment, StringComparison.Ordinal))
                return i;
        return -1;
    }
}

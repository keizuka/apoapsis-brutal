namespace Apoapsis.Core;

/// <summary>
/// Noms d'action qu'une planche peut référencer (<c>Data/cockpit/*.json</c>).
/// Liste unique : l'éditeur la propose, les tests de données la valident, et
/// <c>CockpitActions</c> (côté jeu) lui associe un effet.
/// </summary>
public static class CockpitActionCatalog
{
    public static readonly string[] Names =
        ["none", "sas", "rcs", "gear", "brakes", "ap", "stage", "abort", "mfd", "dsky", "transfer"];

    public static bool IsKnown(string name) => Array.IndexOf(Names, name) >= 0;
}

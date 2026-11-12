using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>
/// Commande d'un poste modélisé : positions (levier 2 ou 3, glissière), libellés, cache,
/// type (« toggle », « button », « handle » : poignée en T à tirer, « slide » : glissière,
/// « rotary » : sélecteur rotatif), position de départ (glissière, sélecteur), course par cran
/// d'une glissière (m), crans nommés d'un sélecteur et leurs angles (degrés, horaire depuis le
/// haut ; null : 40° par cran autour du haut), levier à trois positions qui part du milieu.
/// </summary>
public sealed record SwitchSpec(int Positions, string Up, string Down, bool Guard, bool Button,
    string Kind = "toggle", int Initial = 0, double Travel = 0.0, IReadOnlyList<string>? Labels = null,
    bool Center = false, IReadOnlyList<double>? Angles = null);

/// <summary>
/// Table des commandes d'un poste modélisé (Data/switches/&lt;id&gt;.json, générée par
/// tools/apollo/interrupteurs.py) : clé = nom de la commande, préfixe des nœuds du
/// modèle (&lt;nom&gt;.Lever, &lt;nom&gt;.Cover, &lt;nom&gt;.Button).
/// </summary>
public static class SwitchTable
{
    public static IReadOnlyDictionary<string, SwitchSpec> LoadEmbedded(string id)
    {
        var table = new Dictionary<string, SwitchSpec>();
        var asm = typeof(SwitchTable).Assembly;
        var resource = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".switches." + id + ".json", StringComparison.Ordinal));
        if (resource is null)
            return table;
        using var stream = asm.GetManifestResourceStream(resource)!;
        using var doc = JsonDocument.Parse(stream);
        foreach (var item in doc.RootElement.EnumerateObject())
        {
            var e = item.Value;
            string Text(string key) => e.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
            var kind = Text("kind");
            table[item.Name] = new SwitchSpec(
                e.TryGetProperty("pos", out var pos) ? pos.GetInt32() : 2,
                Text("up"), Text("down"),
                e.TryGetProperty("guard", out var guard) && guard.GetBoolean(),
                kind == "button",
                kind.Length > 0 ? kind : "toggle",
                e.TryGetProperty("state", out var state) ? state.GetInt32() : 0,
                e.TryGetProperty("travel", out var travel) ? travel.GetDouble() : 0.0,
                e.TryGetProperty("labels", out var labels) ? labels.EnumerateArray().Select(l => l.GetString() ?? "").ToArray() : null,
                e.TryGetProperty("center", out var center) && center.GetBoolean(),
                e.TryGetProperty("angles", out var angles) ? angles.EnumerateArray().Select(a => a.GetDouble()).ToArray() : null);
        }
        return table;
    }
}

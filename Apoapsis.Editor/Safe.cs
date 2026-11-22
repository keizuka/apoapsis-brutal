using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Textes ImGui sans surprise : TextWrapped, TextColored, TextDisabled, BulletText et SetTooltip prennent leur texte
/// comme un format printf (« 0.0 % » faisait lire n'importe quoi après le %, d'où des bouts d'autres textes à
/// l'écran). Ces enveloppes doublent les % avant de passer la main ; sans %, le texte passe tel quel.
/// </summary>
public static class Safe
{
    /// <summary>Le texte avec ses « % » doublés (terminé par un zéro, comme les chaînes d'ImGui), ou tel quel s'il n'en a pas.</summary>
    private static ImString Escape(ImString text)
    {
        var bytes = text.AsSpan();
        var count = bytes.Count((byte)'%');
        if (count == 0)
            return text;
        var escaped = new byte[bytes.Length + count + 1];
        var j = 0;
        foreach (var b in bytes)
        {
            escaped[j++] = b;
            if (b == (byte)'%')
                escaped[j++] = b;
        }
        return new ImString(escaped.AsSpan(0, j));
    }

    public static void TextWrapped(ImString text) => ImGui.TextWrapped(Escape(text));

    public static void TextColored(in float4 color, ImString text) => ImGui.TextColored(color, Escape(text));

    public static void TextDisabled(ImString text) => ImGui.TextDisabled(Escape(text));

    public static void BulletText(ImString text) => ImGui.BulletText(Escape(text));

    public static void SetTooltip(ImString text) => ImGui.SetTooltip(Escape(text));
}

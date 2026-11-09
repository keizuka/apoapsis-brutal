using Apoapsis.Agc;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// DSKY (clavier-afficheur d'Apollo) en ImGui : voyants, afficheurs à sept
/// segments dessinés à la main, et les 19 touches qui envoient réellement les
/// codes à l'AGC émulé.
/// </summary>
public static class DskyUi
{
    public static bool Open;

    private const float DigitW = 21f;
    private const float DigitH = 34f;
    private const float DigitGap = 5f;
    private const float SignW = 15f;

    private static readonly ImColor8 Green = new(110, 255, 140, 255);
    private static readonly ImColor8 DimGreen = new(24, 58, 34, 255);
    private static readonly ImColor8 Panel = new(10, 18, 12, 255);
    private static readonly ImColor8 Amber = new(255, 190, 70, 255);
    private static readonly ImColor8 Gray = new(130, 140, 135, 255);

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;

        ImGui.SetNextWindowSize(new float2(500f, 690f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("DSKY - ordinateur de guidage Apollo"u8, ref Open))
        {
            ImGui.End();
            return;
        }

        var agc = game.Apollo;
        if (agc is null)
        {
            ImGui.TextWrapped("AGC non chargé."u8);
            ImGui.TextWrapped("Lance tools/setup_agc.sh : il compile yaAGC et assemble Luminary099 (LM) et Comanche055 (CM)."u8);
            ImGui.End();
            return;
        }

        var d = agc.Computer.Dsky;

        // — état du lien —
        ImGui.Text(agc.Computer.IsCommandModule
            ? "Comanche055 (module de commande)"
            : "Luminary099 (module lunaire)");
        ImGui.SameLine();
        ImGui.Text(agc.ClockRunning ? "horloge : marche" : "horloge : arrêtée (warp x1 seulement)");

        var engaged = agc.Engaged;
        if (ImGui.Checkbox("AGC aux commandes"u8, ref engaged))
            agc.Engaged = engaged;
        ImGui.SameLine();
        ImGui.Text(agc.DpsDriveOn ? "moteur armé" : "moteur coupé");
        ImGui.SameLine();
        ImGui.Text($"{agc.DpsThrottle * 100.0:0} %");
        ImGui.SameLine();
        ImGui.TextDisabled($"canal 055 : {agc.LastThrustWord}");

        ImGui.Separator();
        Lamps(d);
        ImGui.Separator();

        // — afficheurs —
        var origin = ImGui.GetCursorScreenPos();
        const float panelW = 468f;
        const float panelH = 214f;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, new float2(origin.X + panelW, origin.Y + panelH), Panel, 4f);
        dl.AddRect(origin, new float2(origin.X + panelW, origin.Y + panelH), new ImColor8(60, 80, 65, 255), 4f);

        var x0 = origin.X + 18f;
        var y0 = origin.Y + 26f;

        Label(dl, x0, origin.Y + 6f, "PROG");
        Label(dl, x0 + 118f, origin.Y + 6f, "VERB");
        Label(dl, x0 + 236f, origin.Y + 6f, "NOUN");
        DrawDigits(dl, x0, y0, d.Prog);
        DrawDigits(dl, x0 + 118f, y0, d.Verb);
        DrawDigits(dl, x0 + 236f, y0, d.Noun);

        var ry = origin.Y + 78f;
        Label(dl, x0, ry - 10f, "R1");
        DrawNumber(dl, x0 + 34f, ry, d.Register(0));
        Label(dl, x0, ry + 42f, "R2");
        DrawNumber(dl, x0 + 34f, ry + 52f, d.Register(1));
        Label(dl, x0, ry + 94f, "R3");
        DrawNumber(dl, x0 + 34f, ry + 104f, d.Register(2));

        ImGui.Dummy(new float2(panelW, panelH));
        ImGui.Separator();

        // — clavier —
        Keypad(agc, game.Checklist.NextKey);
        ImGui.Separator();
        ImGui.TextDisabled("Cliquer sur les touches : les codes partent vers l'AGC émulé."u8);

        ImGui.End();
    }

    // ------------------------------------------------------- planche du cockpit

    private static readonly (string Label, DskyKey? Key)[][] KeyRows =
    [
        [("VERB", DskyKey.Verb), ("NOUN", DskyKey.Noun), ("+", DskyKey.Plus), ("-", DskyKey.Minus), ("RST", DskyKey.Reset)],
        [("7", DskyKey.D7), ("8", DskyKey.D8), ("9", DskyKey.D9), ("CLR", DskyKey.Clear), ("ENT", DskyKey.Enter)],
        [("4", DskyKey.D4), ("5", DskyKey.D5), ("6", DskyKey.D6), ("KEY REL", DskyKey.KeyRel), ("PRO", DskyKey.Pro)],
        [("1", DskyKey.D1), ("2", DskyKey.D2), ("3", DskyKey.D3), ("0", DskyKey.D0), ("", null)],
    ];

    /// <summary>
    /// DSKY intégré à la planche (contexte ImGui de la toile) : voyants et afficheurs
    /// dans <paramref name="display"/>, clavier cliquable dans <paramref name="keypad"/>,
    /// chacun dans un cadre de <paramref name="size"/> pixels.
    /// </summary>
    public static void DrawPanel(Apoapsis.Game.Game game, ImDrawListPtr dl, float2 display, float2 keypad, float2 size)
    {
        var ink = new ImColor8(225, 228, 220, 255);
        dl.AddRectFilled(display, display + size, Panel, 8f);
        dl.AddRectFilled(keypad, keypad + size, new ImColor8(48, 50, 52, 255), 8f);

        var agc = game.Apollo;
        if (agc is null)
        {
            Text(dl, display + new float2(24f, 24f), "AGC NON CHARGE", 26f, Amber);
            Text(dl, display + new float2(24f, 64f), "tools/setup_agc.sh", 20f, Gray);
            return;
        }
        var d = agc.Computer.Dsky;

        // Voyants : deux rangées de pastilles étiquetées.
        (string, bool, ImColor8)[] lamps =
        [
            ("COMP", d.CompActy, Green), ("UPLINK", d.UplinkActy, Green), ("TEMP", d.Temp, Amber),
            ("KEY REL", d.KeyRel, Amber), ("OPR ERR", d.OprErr, Amber), ("RESTART", d.Restart, Amber),
            ("STBY", d.Stby, Amber), ("NO ATT", d.NoAtt, Amber),
            ("GIMBAL", d.GimbalLock, Amber), ("PROG", d.ProgAlarm, Amber), ("TRACKER", d.Tracker, Green),
            ("ALT", d.Alt, Green), ("VEL", d.Vel, Green), ("NO DAP", d.NoDap, Amber),
            ("PRIO", d.PrioDisp, Amber), (agc.Engaged ? "AGC CMD" : "MANUEL", agc.Engaged, Green),
        ];
        var lampW = (size.X - 24f) / 8f;
        for (var i = 0; i < lamps.Length; i++)
        {
            var (caption, on, color) = lamps[i];
            var p = display + new float2(12f + (i % 8) * lampW, 10f + (i / 8) * 34f);
            dl.AddRectFilled(p, p + new float2(lampW - 6f, 28f), on ? color : new ImColor8(36, 40, 38, 255), 3f);
            Text(dl, p + new float2(4f, 7f), caption, 14f, on ? new ImColor8(15, 15, 10, 255) : Gray);
        }

        // Afficheurs à sept segments, agrandis.
        const float s = 1.25f;
        var x0 = display.X + 22f;
        var y0 = display.Y + 104f;
        var label = new ImColor8(90, 130, 105, 255);
        Text(dl, new float2(x0, y0 - 22f), "PROG", 16f, label);
        Text(dl, new float2(x0 + 150f, y0 - 22f), "VERB", 16f, label);
        Text(dl, new float2(x0 + 300f, y0 - 22f), "NOUN", 16f, label);
        DrawDigits(dl, x0, y0, d.Prog, s);
        DrawDigits(dl, x0 + 150f, y0, d.Verb, s);
        DrawDigits(dl, x0 + 300f, y0, d.Noun, s);
        for (var i = 0; i < 3; i++)
        {
            var ry = y0 + 62f + i * 52f;
            Text(dl, new float2(x0, ry + 12f), $"R{i + 1}", 16f, label);
            DrawNumber(dl, x0 + 40f, ry, d.Register(i), s);
        }

        // Clavier : 5 × 4 touches cliquables.
        var keyW = (size.X - 36f) / 5f;
        var keyH = (size.Y - 30f) / 4f;
        for (var row = 0; row < KeyRows.Length; row++)
        {
            for (var col = 0; col < KeyRows[row].Length; col++)
            {
                var (text, key) = KeyRows[row][col];
                if (key is not { } k)
                    continue;
                var p = keypad + new float2(12f + col * (keyW + 3f), 12f + row * (keyH + 2f));
                ImGui.SetCursorScreenPos(p);
                var pressed = ImGui.InvisibleButton($"##dsky{row}{col}", new float2(keyW - 4f, keyH - 4f));
                var held = ImGui.IsItemActive();
                var hovered = ImGui.IsItemHovered();
                dl.AddRectFilled(p, p + new float2(keyW - 4f, keyH - 4f),
                    held ? new ImColor8(140, 145, 140, 255) : k == game.Checklist.NextKey ? new ImColor8(215, 150, 40, 255)
                    : hovered ? new ImColor8(110, 115, 112, 255) : new ImColor8(82, 86, 84, 255), 6f);
                var fontSize = text.Length > 3 ? 18f : 26f;
                var w = text.Length * fontSize * 0.55f;
                Text(dl, p + new float2((keyW - 4f - w) * 0.5f, (keyH - 4f - fontSize) * 0.5f), text, fontSize, ink);
                if (!pressed)
                    continue;
                if (k == DskyKey.Pro)
                    agc.PressPro();
                else
                    agc.Press(k);
            }
        }
    }

    private static void Text(ImDrawListPtr dl, float2 p, string text, float size, ImColor8 color) =>
        dl.AddText(ImGui.GetFont(), size, p, color, text);

    // ------------------------------------------------------------------ voyants

    private static void Lamps(Dsky d)
    {
        Lamp("COMP ACTY", d.CompActy, Green);
        ImGui.SameLine();
        Lamp("UPLINK", d.UplinkActy, Green);
        ImGui.SameLine();
        Lamp("TEMP", d.Temp, Amber);
        ImGui.SameLine();
        Lamp("KEY REL", d.KeyRel, Amber);
        ImGui.SameLine();
        Lamp("OPR ERR", d.OprErr, Amber);
        ImGui.SameLine();
        Lamp("RESTART", d.Restart, Amber);

        Lamp("STBY", d.Stby, Amber);
        ImGui.SameLine();
        Lamp("NO ATT", d.NoAtt, Amber);
        ImGui.SameLine();
        Lamp("GIMBAL", d.GimbalLock, Amber);
        ImGui.SameLine();
        Lamp("PROG", d.ProgAlarm, Amber);
        ImGui.SameLine();
        Lamp("TRACKER", d.Tracker, Green);
        ImGui.SameLine();
        Lamp("ALT", d.Alt, Green);
        ImGui.SameLine();
        Lamp("VEL", d.Vel, Green);
        ImGui.SameLine();
        Lamp("NO DAP", d.NoDap, Amber);
        ImGui.SameLine();
        Lamp("PRIO", d.PrioDisp, Amber);
    }

    private static void Lamp(string label, bool on, ImColor8 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, on ? color : Gray);
        ImGui.Text($"[{(on ? "X" : " ")}] {label}");
        ImGui.PopStyleColor();
    }

    // --------------------------------------------------------------- afficheurs

    private static void Label(ImDrawListPtr dl, float x, float y, string text)
    {
        var col = new ImColor8(90, 130, 105, 255);
        switch (text)
        {
            case "PROG": dl.AddText(new float2(x, y), col, "PROG"u8); break;
            case "VERB": dl.AddText(new float2(x, y), col, "VERB"u8); break;
            case "NOUN": dl.AddText(new float2(x, y), col, "NOUN"u8); break;
            case "R1": dl.AddText(new float2(x, y), col, "R1"u8); break;
            case "R2": dl.AddText(new float2(x, y), col, "R2"u8); break;
            case "R3": dl.AddText(new float2(x, y), col, "R3"u8); break;
        }
    }

    private static void DrawDigits(ImDrawListPtr dl, float x, float y, string text, float s = 1f)
    {
        var cx = x;
        foreach (var c in text)
        {
            DrawDigit(dl, cx, y, DigitW * s, DigitH * s, c);
            cx += (DigitW + DigitGap) * s;
        }
    }

    /// <summary>Signe puis chiffres (« +01234 ») : le signe occupe une demi-cellule.</summary>
    private static void DrawNumber(ImDrawListPtr dl, float x, float y, string text, float s = 1f)
    {
        var cx = x;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (i == 0 && (c == '+' || c == '-'))
            {
                DrawSign(dl, cx, y, SignW * s, DigitH * s, c);
                cx += (SignW + 3f) * s;
                continue;
            }
            DrawDigit(dl, cx, y, DigitW * s, DigitH * s, c);
            cx += (DigitW + DigitGap) * s;
        }
    }

    private static void DrawSign(ImDrawListPtr dl, float x, float y, float w, float h, char sign)
    {
        var mid = y + h * 0.5f;
        dl.AddRectFilled(new float2(x + 1f, mid - 1.5f), new float2(x + w - 1f, mid + 1.5f), Green);
        if (sign == '+')
            dl.AddRectFilled(new float2(x + w * 0.5f - 1.5f, mid - h * 0.22f),
                             new float2(x + w * 0.5f + 1.5f, mid + h * 0.22f), Green);
    }

    /// <summary>Un chiffre à sept segments (0 = éteint).</summary>
    private static void DrawDigit(ImDrawListPtr dl, float x, float y, float w, float h, char c)
    {
        if (c is < '0' or > '9')
        {
            DrawSegments(dl, x, y, w, h, 0);
            return;
        }

        // Bits : a=1, b=2, c=4, d=8, e=16, f=32, g=64.
        var mask = c switch
        {
            '0' => 0b0111111,
            '1' => 0b0000110,
            '2' => 0b1011011,
            '3' => 0b1001111,
            '4' => 0b1100110,
            '5' => 0b1101101,
            '6' => 0b1111101,
            '7' => 0b0000111,
            '8' => 0b1111111,
            '9' => 0b1101111,
            _ => 0,
        };
        DrawSegments(dl, x, y, w, h, mask);
    }

    private static void DrawSegments(ImDrawListPtr dl, float x, float y, float w, float h, int mask)
    {
        var t = MathF.Max(2f, w * 0.17f);
        var half = h * 0.5f;

        Segment(dl, 1, x + t, y, w - 2f * t, t, mask);                          // a
        Segment(dl, 2, x + w - t, y + t, t, half - 1.5f * t, mask);             // b
        Segment(dl, 4, x + w - t, y + half + 0.5f * t, t, half - 1.5f * t, mask); // c
        Segment(dl, 8, x + t, y + h - t, w - 2f * t, t, mask);                  // d
        Segment(dl, 16, x, y + half + 0.5f * t, t, half - 1.5f * t, mask);      // e
        Segment(dl, 32, x, y + t, t, half - 1.5f * t, mask);                    // f
        Segment(dl, 64, x + t, y + half - 0.5f * t, w - 2f * t, t, mask);       // g
    }

    private static void Segment(ImDrawListPtr dl, int bit, float x, float y, float w, float h, int mask)
    {
        if (w <= 0f || h <= 0f)
            return;
        var col = (mask & bit) != 0 ? Green : DimGreen;
        dl.AddRectFilled(new float2(x, y), new float2(x + w, y + h), col);
    }

    // ------------------------------------------------------------------ clavier

    /// <summary>Clavier ; <paramref name="next"/> = touche attendue par la procédure (surlignée).</summary>
    private static void Keypad(AgcPilot agc, DskyKey? next)
    {
        var size = new float2(86f, 32f);

        Row(agc, next, size,
            ("VERB", DskyKey.Verb), ("NOUN", DskyKey.Noun), ("+", DskyKey.Plus),
            ("-", DskyKey.Minus), ("RST", DskyKey.Reset));

        Row(agc, next, size,
            ("7", DskyKey.D7), ("8", DskyKey.D8), ("9", DskyKey.D9),
            ("CLR", DskyKey.Clear), ("ENT", DskyKey.Enter));

        Row(agc, next, size,
            ("4", DskyKey.D4), ("5", DskyKey.D5), ("6", DskyKey.D6),
            ("KEY REL", DskyKey.KeyRel), ("PRO", DskyKey.Pro));

        Row(agc, next, size,
            ("1", DskyKey.D1), ("2", DskyKey.D2), ("3", DskyKey.D3),
            ("0", DskyKey.D0), ("", (DskyKey?)null));
    }

    private static void Row(AgcPilot agc, DskyKey? next, float2 size, params (string Label, DskyKey? Key)[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();

            var (label, key) = keys[i];
            if (key is null)
            {
                ImGui.Dummy(size);
                continue;
            }

            var expected = key == next;
            if (expected)
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.85f, 0.6f, 0.15f, 1f));
            var clicked = ImGui.Button($"{label}##k{i}", size);
            if (expected)
                ImGui.PopStyleColor();
            if (!clicked)
                continue;

            if (key == DskyKey.Pro)
                agc.PressPro();
            else
                agc.Press(key.Value);
        }
    }
}

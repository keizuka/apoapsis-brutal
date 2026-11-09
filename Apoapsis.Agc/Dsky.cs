namespace Apoapsis.Agc;

/// <summary>Touches du DSKY : codes 5 bits envoyés sur le canal 015 (cf. yaDSKY2).</summary>
public enum DskyKey
{
    D0 = 16, D1 = 1, D2 = 2, D3 = 3, D4 = 4, D5 = 5, D6 = 6, D7 = 7, D8 = 8, D9 = 9,
    Verb = 17, Noun = 31, Plus = 26, Minus = 27, Enter = 28, Clear = 30, Reset = 18, KeyRel = 25,
    /// <summary>PRO (« proceed ») : pas un code clavier, c'est le bit 14 du canal 032.</summary>
    Pro = -1,
}

/// <summary>
/// État de l'afficheur DSKY reconstruit à partir des sorties de l'AGC
/// (canaux 010, 011, 0163), comme le fait yaDSKY2.
/// Les numéros de canaux et masques AGC sont en octal dans la doc ; C# n'a pas
/// de littéraux octaux, d'où l'hexadécimal ci-dessous (octal en commentaire).
/// </summary>
public sealed class Dsky
{
    /// <summary>Codes 7 segments 5 bits → chiffre ; 0 = éteint.</summary>
    private static char Digit(int code) => code switch
    {
        21 => '0', 3 => '1', 25 => '2', 27 => '3', 15 => '4',
        30 => '5', 28 => '6', 19 => '7', 29 => '8', 31 => '9',
        _ => ' ',
    };

    // Chiffres : PROG(2) VERB(2) NOUN(2) R1(5) R2(5) R3(5).
    private readonly char[] _prog = [' ', ' '], _verb = [' ', ' '], _noun = [' ', ' '];
    private readonly char[][] _reg = [[' ', ' ', ' ', ' ', ' '], [' ', ' ', ' ', ' ', ' '], [' ', ' ', ' ', ' ', ' ']];
    private readonly int[] _sign = new int[3]; // bit 1 = +, bit 0 = −

    public string Prog => new(_prog);
    public string Verb => new(_verb);
    public string Noun => new(_noun);

    /// <summary>Registre R1..R3 (index 0..2) avec son signe : « +12345 », « -00010 », « 12345 ».</summary>
    public string Register(int i) => (_sign[i] & 2) != 0 ? "+" + new string(_reg[i])
        : (_sign[i] & 1) != 0 ? "-" + new string(_reg[i])
        : " " + new string(_reg[i]);

    public bool CompActy { get; private set; }
    public bool UplinkActy { get; private set; }
    public bool Temp { get; private set; }
    public bool NoAtt { get; private set; }
    public bool Stby { get; private set; }
    public bool KeyRel { get; private set; }
    public bool OprErr { get; private set; }
    public bool PrioDisp { get; private set; }
    public bool NoDap { get; private set; }
    public bool GimbalLock { get; private set; }
    public bool ProgAlarm { get; private set; }
    public bool Restart { get; private set; }
    public bool Tracker { get; private set; }
    public bool Alt { get; private set; }
    public bool Vel { get; private set; }

    /// <summary>Phase du clignotement de VERB et NOUN (bit qui alterne quand l'AGC attend une réponse).</summary>
    public bool VerbNounFlash { get; private set; }

    /// <summary>
    /// VERB et NOUN clignotent : l'AGC attend une réponse de l'équipage. Contrairement à
    /// <see cref="VerbNounFlash"/>, reste vrai pendant la phase éteinte du clignotement.
    /// </summary>
    public bool Flashing => _sinceFlash < FlashHold;

    private const double FlashHold = 1.5;
    private double _sinceFlash = double.MaxValue;

    /// <summary>Temps simulé écoulé (s), pour <see cref="Flashing"/>.</summary>
    public void Advance(double seconds) => _sinceFlash = VerbNounFlash ? 0.0 : _sinceFlash + seconds;

    /// <summary>Nouveau verbe ou nom : le clignotement de l'affichage précédent ne vaut plus.</summary>
    private void NewRequest(char[] pair, char left, char right)
    {
        if ((pair[0], pair[1]) != (left, right) && !VerbNounFlash)
            _sinceFlash = double.MaxValue;
        (pair[0], pair[1]) = (left, right);
    }

    /// <summary>Applique une sortie de canal de l'AGC.</summary>
    public void Apply(int channel, int value)
    {
        switch (channel)
        {
            case 0x8: // 010
                ApplyRelay(value);
                break;
            case 0x9: // 011
                CompActy = (value & 0x2) != 0;
                UplinkActy = (value & 0x4) != 0;
                Temp = (value & 0x8) != 0;
                break;
            case 0x73: // 0163
                KeyRel = (value & 0x10) != 0;
                VerbNounFlash = (value & 0x20) != 0;
                if (VerbNounFlash)
                    _sinceFlash = 0.0;
                OprErr = (value & 0x40) != 0;
                Restart = (value & 0x80) != 0;
                Stby = (value & 0x100) != 0;
                break;
        }
    }

    private void ApplyRelay(int value)
    {
        var left = Digit((value >> 5) & 0x1f);
        var right = Digit(value & 0x1f);
        var signBit = (value & 0x400) != 0;
        switch ((value >> 11) & 0xf)
        {
            case 12: // voyants du LM
                PrioDisp = (value & 0x1) != 0;
                NoDap = (value & 0x2) != 0;
                Vel = (value & 0x4) != 0;
                NoAtt = (value & 0x8) != 0;
                Alt = (value & 0x10) != 0;
                GimbalLock = (value & 0x20) != 0;
                Tracker = (value & 0x80) != 0;
                ProgAlarm = (value & 0x100) != 0;
                break;
            case 11: _prog[0] = left; _prog[1] = right; break;
            case 10: NewRequest(_verb, left, right); break;
            case 9: NewRequest(_noun, left, right); break;
            case 8: _reg[0][0] = right; break;
            case 7: Sign(0, 2, signBit); _reg[0][1] = left; _reg[0][2] = right; break;
            case 6: Sign(0, 1, signBit); _reg[0][3] = left; _reg[0][4] = right; break;
            case 5: Sign(1, 2, signBit); _reg[1][0] = left; _reg[1][1] = right; break;
            case 4: Sign(1, 1, signBit); _reg[1][2] = left; _reg[1][3] = right; break;
            case 3: _reg[1][4] = left; _reg[2][0] = right; break;
            case 2: Sign(2, 2, signBit); _reg[2][1] = left; _reg[2][2] = right; break;
            case 1: Sign(2, 1, signBit); _reg[2][3] = left; _reg[2][4] = right; break;
        }
    }

    private void Sign(int reg, int bit, bool on) => _sign[reg] = on ? _sign[reg] | bit : _sign[reg] & ~bit;

    public override string ToString() =>
        $"PROG {Prog}  VERB {Verb}  NOUN {Noun}\nR1 {Register(0)}\nR2 {Register(1)}\nR3 {Register(2)}";
}

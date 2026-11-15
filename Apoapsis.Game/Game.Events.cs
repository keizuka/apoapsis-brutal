using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Événements des colonies sur les corps sans atmosphère épaisse (Lune, Mars, Mercure) :
/// éruptions solaires (annoncées 30 min avant, 2 h de particules : les astronautes dehors
/// prennent une dose, à l'abri à bord, sous un dôme ou dans un couloir ; le moral des colonies
/// sans dôme baisse), et micrométéorites qui endommagent parfois une machine.
/// </summary>
public sealed partial class Game
{
    /// <summary>Durée d'une éruption (s), préavis (s), période de tirage (s).</summary>
    public const double FlareDuration = 7200.0, FlareWarning = 1800.0, FlarePeriod = 15.0 * 86400.0;

    /// <summary>Débit de dose dehors pendant une éruption (mSv/h), seuils d'alerte et mortel (mSv).</summary>
    public const double FlareDoseRate = 400.0, DoseWarning = 500.0, DoseLethal = 3000.0;

    /// <summary>APOAPSIS_ERUPTION=1 : éruption en cours dès le départ (captures, essais).</summary>
    private static readonly bool ForceFlare = Environment.GetEnvironmentVariable("APOAPSIS_ERUPTION") == "1";

    /// <summary>
    /// Fenêtre d'éruption de la période de <paramref name="ut"/> (début, fin), ou null : trois
    /// périodes de 15 jours sur cinq en ont une, déterministe (même pour tous les joueurs).
    /// </summary>
    public static (double Start, double End)? FlareWindow(double ut)
    {
        if (ForceFlare)
            return (ut - 60.0, ut + FlareDuration);
        var index = Math.Floor(ut / FlarePeriod);
        var hash = Math.Sin(index * 91.7 + 13.37) * 24634.6345;
        hash -= Math.Floor(hash);
        if (hash < 0.4)
            return null;
        var start = index * FlarePeriod + (hash - 0.4) / 0.6 * (FlarePeriod - FlareDuration);
        return (start, start + FlareDuration);
    }

    /// <summary>Le corps n'arrête pas les particules solaires (pas d'atmosphère, ou moins de 10 kPa).</summary>
    public static bool Exposed(CelestialBody body) => !body.IsStar && (body.Atmosphere is null || body.Atmosphere.Pressure < 10_000.0);

    /// <summary>Éruption en cours (ou annoncée) : minutes avant le début (négatif : en cours), null sinon.</summary>
    public double? FlareCountdown()
    {
        if (!Exposed(Vessel.RefBody) || FlareAt(System.Ut) is not { } w || System.Ut > w.End || System.Ut < w.Start - FlareWarning)
            return null;
        return (w.Start - System.Ut) / 60.0;
    }

    public bool FlareActive => FlareCountdown() is <= 0.0;

    /// <summary>Doses reçues par les astronautes (mSv), par vaisseau.</summary>
    public Dictionary<string, double> Doses { get; } = [];

    private bool _flareAnnounced, _flareStarted;
    private readonly Random _meteors = new(2025);

    private void UpdateEvents(double delta)
    {
        if (delta <= 0.0)
            return;
        var countdown = FlareCountdown();
        if (countdown is > 0.0 && !_flareAnnounced)
        {
            _flareAnnounced = true;
            Log($"Éruption solaire dans {countdown:0} min : rentrez à bord, sous un dôme ou dans un couloir.");
            Say("eruption");
        }
        if (countdown is <= 0.0 && !_flareStarted)
        {
            _flareStarted = true;
            Log("Éruption solaire : particules pendant 2 h. Restez à l'abri.");
        }
        if (countdown is null && (_flareAnnounced || _flareStarted))
        {
            (_flareAnnounced, _flareStarted) = (false, false);
            Log("Fin de l'éruption solaire.");
        }

        // Dose des astronautes dehors pendant l'éruption.
        if (FlareActive)
            foreach (var v in Others.Append(Vessel))
            {
                if (v.Parts is not [{ Id: "astronaute", Crew: > 0 } part] || !Exposed(v.RefBody) || Pressurized(v))
                    continue;
                var before = Doses.GetValueOrDefault(v.Id);
                var dose = before + FlareDoseRate * delta / 3600.0;
                Doses[v.Id] = dose;
                if (before < DoseWarning && dose >= DoseWarning)
                    Log($"Dose de {dose:0} mSv : {v.Name} doit s'abriter !");
                if (dose >= DoseLethal)
                {
                    part.Crew = 0;
                    Log($"{v.Name} a reçu une dose mortelle ({dose:0} mSv).");
                }
            }

        // Micrométéorites : 0,1 % par heure et par module posé d'une colonie sans atmosphère.
        foreach (var colony in Colonies.Where(c => c.Landed && Exposed(c.RefBody) && !NoBreakdowns).ToList())
            foreach (var v in NetworkOf(colony, LinkKind.Pipe))
            {
                if (_meteors.NextDouble() >= 1.0 - Math.Exp(-0.001 * delta / 3600.0))
                    continue;
                var machines = v.Parts.Where(p => p.Module<DrillModule>() is { Broken: false } || p.Module<ConverterModule>() is { Broken: false }).ToList();
                if (machines.Count == 0)
                    continue;
                var hit = machines[_meteors.Next(machines.Count)];
                Impacts.Add((v.Id, v.Parts.IndexOf(hit)));
                if (hit.Module<DrillModule>() is { } d)
                    d.Broken = true;
                if (hit.Module<ConverterModule>() is { } c)
                    c.Broken = true;
                Log($"Micrométéorite : {hit.Name} de {v.Name} endommagée (réparation à pied).");
            }
    }
}

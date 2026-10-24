using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Science : mesures des instruments, transmission par le réseau, crédit à la récupération.</summary>
public sealed partial class Game
{
    /// <summary>Crédits par point de science (carrière).</summary>
    public const double CreditsPerScience = 2_000.0;

    public string Situation => Science.Situation(Vessel);

    /// <summary>Mesure avec l'instrument ; renvoie le message affiché.</summary>
    public string Measure(ScienceModule instrument)
    {
        var body = Vessel.RefBody;
        var situation = Science.Situation(Vessel);
        if (!Science.Works(instrument.Instrument, body, situation))
            return $"{Science.Label(instrument.Instrument)} : rien à mesurer {Science.SituationLabel(situation)}";
        var id = Science.Id(instrument.Instrument, body, situation);
        if (Vessel.ScienceData.Contains(id) || Missions.ScienceDone.Contains(id))
            return "Mesure déjà faite ici";
        Vessel.ScienceData.Add(id);
        var text = $"{Science.Label(instrument.Instrument)} : mesure {Science.SituationLabel(situation)} ({body.Name}), {Science.Value(instrument.Instrument, body, situation):0.#} pts";
        Log(text);
        return text;
    }

    public bool CanTransmit => Vessel.ScienceData.Count > 0 && Network.ConnectionOf(Vessel).Connected && Electric.Powered(Vessel);

    /// <summary>Envoie les mesures à bord par le réseau d'antennes.</summary>
    public double Transmit()
    {
        if (!CanTransmit)
            return 0.0;
        var points = Vessel.ScienceData.Sum(Credit);
        Log($"Données transmises : {points:0.#} points de science");
        Vessel.ScienceData.Clear();
        return points;
    }

    /// <summary>Crédite une mesure (une seule fois) ; renvoie ses points.</summary>
    private double Credit(string id)
    {
        if (!Missions.ScienceDone.Add(id))
            return 0.0;
        var points = Science.ValueOf(id, System.GetBody);
        Missions.Science += points;
        if (Career)
            Missions.Funds += points * CreditsPerScience;
        return points;
    }
}

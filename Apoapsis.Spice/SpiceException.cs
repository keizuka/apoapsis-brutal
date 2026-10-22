namespace Apoapsis.Spice;

/// <summary>Erreur signalée par CSPICE (message court + long de getmsg_c).</summary>
public sealed class SpiceException(string shortMessage, string longMessage)
    : Exception($"{shortMessage} — {longMessage}")
{
    public string ShortMessage { get; } = shortMessage;
}

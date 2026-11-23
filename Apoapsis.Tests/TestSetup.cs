using System.Runtime.CompilerServices;

namespace Apoapsis.Tests;

/// <summary>
/// Réglages communs aux essais : pas de sauvegarde automatique dans le dossier du joueur, et le carnet de vol dans un
/// fichier temporaire (pas celui du joueur).
/// </summary>
internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("APOAPSIS_AUTOSAVE", "0");
        Apoapsis.Game.MissionLog.PathOverride = Path.Combine(Path.GetTempPath(), $"apoapsis-carnet-{Environment.ProcessId}.json");
    }
}

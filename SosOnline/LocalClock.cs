using System.Diagnostics;

namespace SosOnline;

/// <summary>
/// This PC's own clock, in seconds since the mod loaded, for the mod's own timers (menu polls, refreshes, toasts,
/// animations). Never Unity's time getters for these: during co-op <see cref="Lockstep.GameClock"/> makes them read
/// the session's clock, which steps back at every load release by the time the game spent paused (2026-12-20: about
/// 141 s after a Return to Title, so the title check stayed "not at the title" that long, co-op didn't end there and
/// the Online page closed itself the frame it opened, findings §34).
/// </summary>
internal static class LocalClock
{
    private static readonly Stopwatch Watch = Stopwatch.StartNew();

    public static double SecondsD => Watch.Elapsed.TotalSeconds;
    public static float Seconds => (float)Watch.Elapsed.TotalSeconds;
}

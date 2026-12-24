using System;
using System.Collections.Generic;

namespace SosOnline;

/// <summary>
/// Thins out an error the game logs again and again. On 2026-12-20 one of Unity's errors, repeated every frame for
/// 13 minutes, filled 47 MB of log, and the start of both guests' logs was cut off when they were sent. The first few
/// copies of a message are kept, then the 10th, 100th, 1,000th…, with the count.
/// </summary>
internal sealed class RepeatedErrors
{
    public const int KeepFirst = 5;
    /// <summary>Different messages counted. Past this many the counts start again, so memory stays bounded.</summary>
    public const int MaxMessages = 500;

    private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);

    /// <summary>Whether this copy goes in the log; <paramref name="note"/> is what to add to it ("" for most).</summary>
    public bool Keep(string message, out string note)
    {
        note = "";
        message ??= "";
        if (_counts.Count >= MaxMessages && !_counts.ContainsKey(message)) _counts.Clear();
        _counts.TryGetValue(message, out long n);
        _counts[message] = ++n;
        if (n < KeepFirst) return true;
        if (n == KeepFirst) { note = " (repeated: from here only the 10th, 100th, 1,000th… copy is logged)"; return true; }
        if (!PowerOfTen(n)) return false;
        note = $" (copy {n})";
        return true;
    }

    private static bool PowerOfTen(long n)
    {
        while (n % 10 == 0) n /= 10;
        return n == 1;
    }
}

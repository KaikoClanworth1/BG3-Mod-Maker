using System.Collections.Concurrent;
using System.Diagnostics;

namespace ModMaker;

/// <summary>
/// Where the time goes: named stages add up their time and call count. A stage inside another counts in both.
/// Read with <see cref="Report"/> and cleared with <see cref="Reset"/> (a build does both).
/// </summary>
public static class Prof
{
    private static readonly ConcurrentDictionary<string, (long Ticks, int Calls)> Totals = new();

    public readonly struct Stage : IDisposable
    {
        private readonly string _name;
        private readonly long _start;
        public Stage(string name) { _name = name; _start = Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            var spent = Stopwatch.GetTimestamp() - _start;
            Totals.AddOrUpdate(_name, (spent, 1), (_, old) => (old.Ticks + spent, old.Calls + 1));
        }
    }

    public static Stage Time(string name) => new(name);

    public static void Reset() => Totals.Clear();

    /// <summary>Stage name -> "seconds (calls)", slowest first.</summary>
    public static Dictionary<string, string> Report() =>
        Totals.OrderByDescending(t => t.Value.Ticks)
            .ToDictionary(t => t.Key, t => $"{t.Value.Ticks / (double)Stopwatch.Frequency:0.00}s ({t.Value.Calls})");
}

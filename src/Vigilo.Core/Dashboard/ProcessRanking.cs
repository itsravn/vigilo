namespace Vigilo.Core.Dashboard;

/// <summary>A snapshot of a process: total CPU time and working set.</summary>
public readonly record struct ProcessSnapshot(int Id, string Name, TimeSpan CpuTime, long WorkingSetBytes);

/// <summary>
/// Builds the "top resource-using processes" list from the CPU time difference between two snapshots.
/// Runs only while copying diagnostics, never in the sampling loop.
/// </summary>
public static class ProcessRanking
{
    /// <param name="before">First snapshot.</param>
    /// <param name="after">Second snapshot; processes missing from the first are skipped.</param>
    /// <param name="elapsed">Time between the two snapshots.</param>
    /// <param name="processorCount">Logical core count; the percentage is relative to the whole machine.</param>
    /// <param name="count">How many processes the list holds.</param>
    public static IReadOnlyList<ProcessUsage> Top(
        IReadOnlyList<ProcessSnapshot> before,
        IReadOnlyList<ProcessSnapshot> after,
        TimeSpan elapsed,
        int processorCount,
        int count)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(elapsed, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(processorCount, 1);

        var start = new Dictionary<int, ProcessSnapshot>(before.Count);
        foreach (var p in before)
        {
            start[p.Id] = p;
        }

        var rows = new List<(ProcessUsage Usage, long WorkingSet)>();
        foreach (var p in after)
        {
            // PID 0 = "Idle": time spent idle, not usage.
            if (p.Id == 0 || !start.TryGetValue(p.Id, out var first) || !string.Equals(first.Name, p.Name, StringComparison.Ordinal))
            {
                continue;
            }

            double cpuMs = Math.Max(0, (p.CpuTime - first.CpuTime).TotalMilliseconds);
            double percent = Math.Min(100, cpuMs / elapsed.TotalMilliseconds / processorCount * 100.0);
            rows.Add((new ProcessUsage(p.Name, percent, p.WorkingSetBytes / 1024.0 / 1024.0), p.WorkingSetBytes));
        }

        rows.Sort(static (a, b) =>
        {
            int byCpu = b.Usage.CpuPercent.CompareTo(a.Usage.CpuPercent);
            return byCpu != 0 ? byCpu : b.WorkingSet.CompareTo(a.WorkingSet);
        });

        var result = new ProcessUsage[Math.Min(count, rows.Count)];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = rows[i].Usage;
        }

        return result;
    }
}

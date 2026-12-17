namespace Vigilo.Core.Dashboard;

/// <summary>Bir işlemin anlık görüntüsü: toplam CPU zamanı ve çalışma kümesi.</summary>
public readonly record struct ProcessSnapshot(int Id, string Name, TimeSpan CpuTime, long WorkingSetBytes);

/// <summary>
/// İki anlık görüntü arasındaki CPU zamanı farkından "en çok kaynak kullanan işlemler" listesini çıkarır.
/// Yalnızca tanı kopyalanırken çalışır, örnekleme döngüsünde değil.
/// </summary>
public static class ProcessRanking
{
    /// <param name="before">İlk görüntü.</param>
    /// <param name="after">İkinci görüntü; ilkinde olmayan işlemler atlanır.</param>
    /// <param name="elapsed">İki görüntü arası süre.</param>
    /// <param name="processorCount">Mantıksal çekirdek sayısı; yüzde tüm makineye göredir.</param>
    /// <param name="count">Listede kaç işlem olacağı.</param>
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
            // PID 0 = "Idle": boşta geçen süredir, kullanım değildir.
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

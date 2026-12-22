using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class ProcessRankingTests
{
    private static ProcessSnapshot P(int id, string name, double cpuMs, long wsMb) =>
        new(id, name, TimeSpan.FromMilliseconds(cpuMs), wsMb * 1024 * 1024);

    [Fact]
    public void Sorted_by_CPU_delta_and_converted_to_machine_percent()
    {
        var before = new[] { P(1, "a", 0, 100), P(2, "b", 0, 200), P(3, "c", 0, 50) };
        var after = new[] { P(1, "a", 800, 100), P(2, "b", 200, 200), P(3, "c", 400, 50) };

        var top = ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), processorCount: 8, count: 2);

        Assert.Equal(["a", "c"], top.Select(p => p.Name));
        Assert.Equal(10, top[0].CpuPercent, 3); // 800 ms / 1 s / 8 cores
        Assert.Equal(100, top[0].MemoryMb, 3);
    }

    [Fact]
    public void Equal_CPU_sorts_by_memory()
    {
        var before = new[] { P(1, "kucuk", 0, 10), P(2, "buyuk", 0, 900) };
        var top = ProcessRanking.Top(before, before, TimeSpan.FromSeconds(1), 4, 5);
        Assert.Equal(["buyuk", "kucuk"], top.Select(p => p.Name));
    }

    [Fact]
    public void Idle_new_and_PID_reused_processes_are_skipped()
    {
        var before = new[] { P(0, "Idle", 0, 0), P(5, "eski", 0, 10) };
        var after = new[] { P(0, "Idle", 7000, 0), P(5, "yeni", 500, 10), P(9, "taze", 900, 10) };
        Assert.Empty(ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), 8, 5));
    }

    [Fact]
    public void Percentage_stays_between_zero_and_hundred()
    {
        var before = new[] { P(1, "a", 0, 1), P(2, "b", 500, 1) };
        var after = new[] { P(1, "a", 50_000, 1), P(2, "b", 100, 1) };
        var top = ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), 1, 5);
        Assert.Equal(100, top[0].CpuPercent);
        Assert.Equal(0, top[1].CpuPercent);
    }

    [Fact]
    public void Grouped_CPU_sums_multi_process_apps_and_ranks_them()
    {
        var before = new[] { P(1, "chrome", 100, 200), P(2, "chrome", 50, 300), P(3, "game", 0, 1000) };
        var after = new[] { P(1, "chrome", 500, 250), P(2, "chrome", 450, 350), P(3, "game", 400, 1000) };

        var top = ProcessRanking.TopByCpuGrouped(before, after, TimeSpan.FromSeconds(1), processorCount: 4, count: 5);

        Assert.Equal(2, top.Count);
        Assert.Equal("chrome", top[0].Name);
        Assert.Equal(2, top[0].Instances);
        Assert.Equal(20, top[0].CpuPercent, 3); // (400 + 400) ms / 1 s / 4 cores
        Assert.Equal(600, top[0].MemoryMb, 3);
        Assert.Equal("game", top[1].Name);
        Assert.Equal(10, top[1].CpuPercent, 3);
    }

    [Fact]
    public void Grouped_memory_sums_working_set_and_skips_idle()
    {
        var snap = new[] { P(0, "Idle", 0, 9999), P(1, "chrome", 0, 400), P(2, "chrome", 0, 600), P(3, "Code", 0, 700) };
        var top = ProcessRanking.TopByMemoryGrouped(snap, count: 2);

        Assert.Equal(2, top.Count);
        Assert.Equal(("chrome", 1000.0, 2), (top[0].Name, top[0].MemoryMb, top[0].Instances));
        Assert.Equal(("Code", 700.0, 1), (top[1].Name, top[1].MemoryMb, top[1].Instances));
    }
}

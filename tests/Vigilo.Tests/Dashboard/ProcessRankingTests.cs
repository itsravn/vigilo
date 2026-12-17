using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class ProcessRankingTests
{
    private static ProcessSnapshot P(int id, string name, double cpuMs, long wsMb) =>
        new(id, name, TimeSpan.FromMilliseconds(cpuMs), wsMb * 1024 * 1024);

    [Fact]
    public void CPU_farkina_gore_siralanir_ve_makine_yuzdesine_cevrilir()
    {
        var before = new[] { P(1, "a", 0, 100), P(2, "b", 0, 200), P(3, "c", 0, 50) };
        var after = new[] { P(1, "a", 800, 100), P(2, "b", 200, 200), P(3, "c", 400, 50) };

        var top = ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), processorCount: 8, count: 2);

        Assert.Equal(["a", "c"], top.Select(p => p.Name));
        Assert.Equal(10, top[0].CpuPercent, 3); // 800 ms / 1 sn / 8 çekirdek
        Assert.Equal(100, top[0].MemoryMb, 3);
    }

    [Fact]
    public void Esit_CPUda_bellege_gore_siralanir()
    {
        var before = new[] { P(1, "kucuk", 0, 10), P(2, "buyuk", 0, 900) };
        var top = ProcessRanking.Top(before, before, TimeSpan.FromSeconds(1), 4, 5);
        Assert.Equal(["buyuk", "kucuk"], top.Select(p => p.Name));
    }

    [Fact]
    public void Idle_yeni_ve_PIDi_yeniden_kullanilan_islemler_atlanir()
    {
        var before = new[] { P(0, "Idle", 0, 0), P(5, "eski", 0, 10) };
        var after = new[] { P(0, "Idle", 7000, 0), P(5, "yeni", 500, 10), P(9, "taze", 900, 10) };
        Assert.Empty(ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), 8, 5));
    }

    [Fact]
    public void Yuzde_yuzu_gecmez_ve_negatif_olmaz()
    {
        var before = new[] { P(1, "a", 0, 1), P(2, "b", 500, 1) };
        var after = new[] { P(1, "a", 50_000, 1), P(2, "b", 100, 1) };
        var top = ProcessRanking.Top(before, after, TimeSpan.FromSeconds(1), 1, 5);
        Assert.Equal(100, top[0].CpuPercent);
        Assert.Equal(0, top[1].CpuPercent);
    }
}

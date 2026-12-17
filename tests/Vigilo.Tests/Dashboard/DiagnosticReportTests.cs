using Vigilo.Core.Dashboard;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class DiagnosticReportTests
{
    private static readonly DashboardLayout Layout = DashboardLayout.Resolve(DashboardCatalog.Full());

    private static DiagnosticInput Input(params ProcessUsage[] processes) => new()
    {
        LocalTime = new DateTime(2026, 12, 14, 21, 5, 0),
        Uptime = TimeSpan.FromMinutes(185),
        OsDescription = "Windows 11 (derleme 26100)",
        RamTotalGb = 31.8,
        AccessDescription = "PawnIO etkin (tam erişim)",
        AppVersion = "0.3.0",
        TopProcesses = processes,
    };

    private static FakeSeries Data() => new FakeSeries()
        .Set(Layout.CpuLoad, 6, 21, 64, 18)
        .Set(Layout.CpuTemp, 48, 55, 71, 54)
        .Set(Layout.CpuClocks[0], 4800)
        .Set(Layout.GpuTemp, 45, 61)
        .Set(Layout.GpuLoad, 34)
        .Set(Layout.VramUsed, 6246)
        .Set(Layout.VramTotal, 12282)
        .Set(Layout.RamUsed, 14.2f)
        .Set(Layout.RamAvailable, 17.6f)
        .Set(Layout.RamLoad, 44.6f)
        .Set(Layout.DiskActive, 3)
        .Set(Layout.NetDown, 762_500);

    [Fact]
    public void Has_header_system_and_summary_lines()
    {
        string text = DiagnosticReport.Build(Input(), Layout, Data());

        Assert.StartsWith("## Vigilo tanı özeti" + Environment.NewLine + "```text" + Environment.NewLine, text, StringComparison.Ordinal);
        Assert.EndsWith(Environment.NewLine + "```" + Environment.NewLine, text, StringComparison.Ordinal);
        Assert.Contains("Zaman: 14.12.2026 21:05 · Açık kalma: 3 sa 5 dk", text, StringComparison.Ordinal);
        Assert.Contains("Sistem: Windows 11 (derleme 26100) · AMD Ryzen 7 7800X3D · NVIDIA GeForce RTX 4070 · 32 GB RAM", text, StringComparison.Ordinal);
        Assert.Contains("Sensör erişimi: PawnIO etkin (tam erişim)", text, StringComparison.Ordinal);
        Assert.Contains("CPU   yük %18 (6 / 27 / 64) · 54 °C (48 / 57 / 71) · 4,8 GHz", text, StringComparison.Ordinal);
        Assert.Contains("GPU   61 °C (45 / 53 / 61) · yük %34 (34 / 34 / 34)", text, StringComparison.Ordinal);
        Assert.Contains("VRAM  6,1 / 12 GB (%51)", text, StringComparison.Ordinal);
        Assert.Contains("RAM   14,2 / 32 GB (%45) · kullanılabilir 17,6 GB", text, StringComparison.Ordinal);
        Assert.Contains("Ağ    ↓ 6,1 Mbit/s", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Contains_no_canned_question_or_prompt()
    {
        string text = DiagnosticReport.Build(Input(), Layout, Data());

        Assert.DoesNotContain("?", text, StringComparison.Ordinal);
        foreach (string phrase in (string[])["yapay zeka", "neden", "sorun ne", "yardım", "lütfen"])
        {
            Assert.DoesNotContain(phrase, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Contains_no_user_or_machine_name()
    {
        string text = DiagnosticReport.Build(Input(new ProcessUsage("game", 20, 3000)), Layout, Data());

        Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Process_list_is_added_when_present()
    {
        string text = DiagnosticReport.Build(
            Input(new ProcessUsage("eldenring", 22.4, 6656), new ProcessUsage("chrome", 3.1, 812)),
            Layout,
            Data());

        Assert.Contains("En çok kaynak kullanan 2 işlem", text, StringComparison.Ordinal);
        Assert.Contains("1. eldenring          CPU %22 · RAM 6,5 GB", text, StringComparison.Ordinal);
        Assert.Contains("2. chrome             CPU %3 · RAM 812 MB", text, StringComparison.Ordinal);
    }

    [Fact]
    public void No_section_when_process_list_is_empty()
    {
        string text = DiagnosticReport.Build(Input(), Layout, Data());
        Assert.DoesNotContain("işlem", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_are_skipped_without_data_and_nothing_crashes()
    {
        string text = DiagnosticReport.Build(Input(), new DashboardLayout(), new FakeSeries());
        Assert.Contains("Anlık değer", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CPU ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("–", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "0 dk")]
    [InlineData(59, "59 dk")]
    [InlineData(61, "1 sa 1 dk")]
    [InlineData(1500, "25 sa 0 dk")]
    public void Sure_bicimi(int minutes, string expected) =>
        Assert.Equal(expected, DiagnosticReport.Duration(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Markdown_characters_in_process_names_stay_in_code_block()
    {
        string text = DiagnosticReport.Build(Input(new ProcessUsage("my_game*x", 1, 10)), Layout, Data());
        int open = text.IndexOf("```text", StringComparison.Ordinal);
        int close = text.LastIndexOf("```", StringComparison.Ordinal);
        int name = text.IndexOf("my_game*x", StringComparison.Ordinal);
        Assert.True(open < name && name < close);
    }

    [Fact]
    public void Access_text_does_not_leak_exception_message()
    {
        Assert.Equal("PawnIO etkin (tam erişim)", DiagnosticReport.AccessText(SourceStatus.Full, null));
        Assert.Equal("Sınırlı mod: PawnIO kurulu değil.", DiagnosticReport.AccessText(SourceStatus.Limited, "Sınırlı mod: PawnIO kurulu değil."));

        string unavailable = DiagnosticReport.AccessText(SourceStatus.Unavailable, @"LibreHardwareMonitor açılamadı: C:\Users\ahmet\x.dll");
        Assert.DoesNotContain("ahmet", unavailable, StringComparison.Ordinal);
        Assert.DoesNotContain("ahmet", DiagnosticReport.AccessText(SourceStatus.Limited, @"C:\Users\ahmet"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 0, 19045, "Windows 10 (derleme 19045)")]
    [InlineData(10, 0, 22000, "Windows 11 (derleme 22000)")]
    [InlineData(10, 0, 26100, "Windows 11 (derleme 26100)")]
    public void Isletim_sistemi_adi_derlemeden_cikarilir(int major, int minor, int build, string expected) =>
        Assert.Equal(expected, DiagnosticReport.OsName(new Version(major, minor, build)));

    [Theory]
    [InlineData("0.3.0+4f2a9c1", "0.3.0")]
    [InlineData("0.3.0", "0.3.0")]
    [InlineData("", "?")]
    [InlineData(null, "?")]
    public void Surum_derleme_kimligi_olmadan_yazilir(string? input, string expected) =>
        Assert.Equal(expected, DiagnosticReport.ShortVersion(input));
}

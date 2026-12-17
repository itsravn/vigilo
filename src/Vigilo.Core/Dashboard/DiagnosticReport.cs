using Vigilo.Core.Sampling;
using System.Globalization;
using System.Text;
using Vigilo.Core.Sensors;

namespace Vigilo.Core.Dashboard;

/// <summary>A process line in the diagnostic text.</summary>
public sealed record ProcessUsage(string Name, double CpuPercent, double MemoryMb);

/// <summary>Inputs of the diagnostic text. User name, machine name and serial numbers are deliberately absent.</summary>
public sealed record DiagnosticInput
{
    public required DateTime LocalTime { get; init; }
    public required TimeSpan Uptime { get; init; }
    public required string OsDescription { get; init; }
    public required double RamTotalGb { get; init; }
    public required string AccessDescription { get; init; }
    public required string AppVersion { get; init; }
    public IReadOnlyList<ProcessUsage> TopProcesses { get; init; } = [];
}

/// <summary>
/// The "Copy diagnostics" text: Markdown, a summary of the last 10 minutes. Data only; no canned question or
/// prompt is added for wherever the user pastes it (an AI, a forum, a friend).
/// </summary>
public static class DiagnosticReport
{
    public static string Build(DiagnosticInput input, DashboardLayout layout, ISeriesReader data)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(data);
        var sb = new StringBuilder();
        sb.AppendLine("## Vigilo tanı özeti");

        // Data goes in a code block: on forums, chats or GitHub lines do not merge, alignment is kept,
        // and _ or * in process names do not turn into formatting.
        sb.AppendLine(Fence + "text");
        sb.Append("Zaman: ").Append(input.LocalTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture))
          .Append(" · Açık kalma: ").AppendLine(Duration(input.Uptime));

        var system = new List<string> { input.OsDescription };
        if (layout.CpuName.Length > 0)
        {
            system.Add(layout.CpuName);
        }

        if (layout.GpuName.Length > 0)
        {
            system.Add(layout.GpuName);
        }

        if (input.RamTotalGb > 0)
        {
            system.Add(TrFormat.Number(Math.Round(input.RamTotalGb), 0) + " GB RAM");
        }

        sb.Append("Sistem: ").AppendLine(string.Join(" · ", system));
        sb.Append("Sensör erişimi: ").AppendLine(input.AccessDescription);
        sb.Append("Vigilo: ").AppendLine(input.AppVersion);
        sb.AppendLine();

        sb.AppendLine("Anlık değer (son 10 dk: min / ort / maks)");
        Line(sb, "CPU", Part("yük", "%", data.Stats(layout.CpuLoad), percent: true),
            Part("", "°C", data.Stats(layout.CpuTemp)),
            Single(DashboardCards.AverageOf(layout.CpuClocks, data) / 1000.0, "GHz", 1),
            Single(data.Latest(layout.CpuPower), "W", 0));
        Line(sb, "GPU", Part("", "°C", data.Stats(layout.GpuTemp)),
            Part("yük", "%", data.Stats(layout.GpuLoad), percent: true),
            Single(data.Latest(layout.GpuClock), "MHz", 0),
            Single(data.Latest(layout.GpuPower), "W", 0));

        float vramUsed = data.Latest(layout.VramUsed), vramTotal = data.Latest(layout.VramTotal);
        if (!float.IsNaN(vramUsed))
        {
            string total = float.IsNaN(vramTotal) ? "" : " / " + TrFormat.Number(Math.Round(vramTotal / 1024.0), 0);
            string pct = float.IsNaN(vramTotal) || vramTotal <= 0 ? "" : " (" + TrFormat.Percent(vramUsed * 100.0 / vramTotal) + ")";
            Line(sb, "VRAM", TrFormat.Number(vramUsed / 1024.0, 1) + total + " GB" + pct);
        }

        float ramUsed = data.Latest(layout.RamUsed), ramAvail = data.Latest(layout.RamAvailable);
        if (!float.IsNaN(ramUsed))
        {
            var ramStats = data.Stats(layout.RamLoad);
            string pct = float.IsNaN(ramStats.Last) ? "" : " (" + TrFormat.Percent(ramStats.Last) + ")";
            Line(sb, "RAM", TrFormat.Number(ramUsed, 1) + (float.IsNaN(ramAvail) ? "" : " / " + TrFormat.Number(Math.Round(ramUsed + ramAvail), 0)) + " GB" + pct,
                float.IsNaN(ramAvail) ? "" : "kullanılabilir " + TrFormat.Number(ramAvail, 1) + " GB");
        }

        Line(sb, "Disk", Part("", "% etkin", data.Stats(layout.DiskActive), percent: true),
            Single(data.Latest(layout.DiskRead) / 1_000_000.0, "MB/s okuma", 1),
            Single(data.Latest(layout.DiskWrite) / 1_000_000.0, "MB/s yazma", 1));
        Line(sb, "Ağ", Prefixed("↓", data.Latest(layout.NetDown) * 8.0 / 1_000_000.0, "Mbit/s"),
            Prefixed("↑", data.Latest(layout.NetUp) * 8.0 / 1_000_000.0, "Mbit/s"));

        if (input.TopProcesses.Count > 0)
        {
            sb.AppendLine();
            sb.Append("En çok kaynak kullanan ").Append(input.TopProcesses.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(" işlem");
            for (int i = 0; i < input.TopProcesses.Count; i++)
            {
                var p = input.TopProcesses[i];
                sb.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(". ").Append(p.Name.PadRight(18))
                  .Append(" CPU ").Append(TrFormat.Percent(p.CpuPercent))
                  .Append(" · RAM ").AppendLine(p.MemoryMb >= 1024 ? TrFormat.Number(p.MemoryMb / 1024.0, 1) + " GB" : TrFormat.Number(p.MemoryMb, 0) + " MB");
            }
        }

        sb.AppendLine(Fence);
        return sb.ToString();
    }

    private const string Fence = "```";

    /// <summary>
    /// The "Sensör erişimi" (sensor access) line. The reason for limited mode comes from LhmSource's fixed texts; when
    /// opening fails, the exception message (which may contain a path with the user name) is deliberately left out.
    /// </summary>
    public static string AccessText(SourceStatus status, string? limitedDetail) => status switch
    {
        SourceStatus.Full => "PawnIO etkin (tam erişim)",
        SourceStatus.Limited when limitedDetail is not null && limitedDetail.StartsWith("Sınırlı mod:", StringComparison.Ordinal) => limitedDetail,
        SourceStatus.Limited => "Sınırlı mod: CPU sıcaklığı ve anakart sensörleri okunamaz.",
        _ => "Donanım sensörleri açılamadı; yalnızca Windows sayaçları (yük, disk, ağ) okunuyor.",
    };

    /// <summary>"Windows 11 (derleme 22631)". Windows 11 also reports version 10.0; the build number tells them apart.</summary>
    public static string OsName(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        string name = version.Major == 10 && version.Build >= 22000 ? "Windows 11"
            : version.Major == 10 ? "Windows 10"
            : "Windows " + version.Major.ToString(CultureInfo.InvariantCulture);
        return name + " (derleme " + version.Build.ToString(CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>"0.3.0+abc123" → "0.3.0" (the build id is not included).</summary>
    public static string ShortVersion(string? informationalVersion)
    {
        if (string.IsNullOrEmpty(informationalVersion))
        {
            return "?";
        }

        int plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? informationalVersion[..plus] : informationalVersion;
    }

    internal static string Duration(TimeSpan span)
    {
        int hours = (int)span.TotalHours;
        return hours > 0
            ? $"{hours.ToString(CultureInfo.InvariantCulture)} sa {span.Minutes.ToString(CultureInfo.InvariantCulture)} dk"
            : $"{Math.Max(0, span.Minutes).ToString(CultureInfo.InvariantCulture)} dk";
    }

    private static void Line(StringBuilder sb, string title, params string[] parts)
    {
        var present = parts.Where(p => p.Length > 0).ToArray();
        if (present.Length == 0)
        {
            return;
        }

        sb.Append(title.PadRight(6)).AppendLine(string.Join(" · ", present));
    }

    /// <summary>"yük %18 (6 / 21 / 64)" or "54 °C (48 / 55 / 71)".</summary>
    private static string Part(string label, string unit, SeriesStats stats, bool percent = false)
    {
        if (stats.Count == 0)
        {
            return "";
        }

        string Fmt(float v) => TrFormat.Number(Math.Round(v), 0);
        string value = percent && unit == "%" ? "%" + Fmt(stats.Last) : Fmt(stats.Last) + " " + unit;
        string head = label.Length == 0 ? value : label + " " + value;
        return head + " (" + Fmt(stats.Min) + " / " + Fmt(stats.Average) + " / " + Fmt(stats.Max) + ")";
    }

    private static string Single(double value, string unit, int decimals) =>
        double.IsNaN(value) ? "" : TrFormat.Number(value, decimals) + " " + unit;

    private static string Prefixed(string prefix, double value, string unit) =>
        double.IsNaN(value) ? "" : prefix + " " + TrFormat.Number(value, 1) + " " + unit;
}

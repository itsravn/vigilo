using System.Globalization;
using System.Text;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Sensors;

namespace Vigilo.Core.SelfTest;

public enum CheckResult
{
    Passed = 0,
    Warning,
    Failed,
    NotMeasured,
}

public sealed record SelfTestCheck(string Name, CheckResult Result, string Detail);

/// <summary>Bir sensörün öz testteki okuması. Value NaN = bulunamadı veya okunamadı.</summary>
public sealed record SensorProbe(string Label, string Unit, float Value, float Min, float Max, bool NeedsFullAccess);

/// <summary>
/// Bir ölçüm döneminin (panel kapalı veya açık) süreç ölçümleri. RAM bütçesi Görev Yöneticisi'nin "Bellek"
/// sütunuyla aynı olan özel çalışma kümesine (PeakPrivateWorkingSetMb) göre değerlendirilir; toplam çalışma kümesi
/// (paylaşılan DLL sayfaları dahil) bilgi olarak yazılır. Disk: sürecin mantıksal G/Ç yazması
/// (NaN = ölçülemedi). Interrupted: dönem içinde duraklatma veya panelin erken kapanması oldu; bütçe kontrolleri geçersiz.
/// </summary>
public sealed record PhaseMeasurement(
    double Minutes,
    double AverageCpuPercent,
    double PeakCorePercent,
    double AverageWorkingSetMb,
    double PeakWorkingSetMb,
    double PrivateMb,
    double DiskWriteMbPerHour,
    int GdiStart,
    int GdiEnd,
    bool Interrupted = false,
    double PeakPrivateWorkingSetMb = double.NaN,
    double ManagedHeapMb = double.NaN)
{
    /// <summary>En yüksek CPU'lu 2 sn penceresinde neler oldu; null = ölçülmedi.</summary>
    public PeakWindow? Peak { get; init; }

    /// <summary>2 sn pencerelerinin %95'inin altında kaldığı tek çekirdek CPU yüzdesi (tipik yük).</summary>
    public double Percentile95CorePercent { get; init; } = double.NaN;

    /// <summary>Tepe bütçesini aşan pencere sayısı ve toplam pencere sayısı.</summary>
    public int WindowsOverPeakBudget { get; init; }

    public int Windows { get; init; }
}

/// <summary>
/// Tepe penceresinin dökümü: sürecin harcadığı CPU, bu sırada JIT derlemesine giden süre, çöp toplama
/// sayısı ve o pencerede diske yazma/bakım olup olmadığı. Tepeyi neyin yaptığını gösterir.
/// </summary>
public sealed record PeakWindow(double CpuMs, double JitMs, int GcCount, int Flushes, int Maintenances);

/// <summary>Bileşenlerin ölçüm boyunca en uzun süreleri (ms). CPU tepesinin kaynağını bulmak için raporda gösterilir.</summary>
public sealed record ComponentTimings(double SampleMs, double FlushMs, double MaintenanceMs, int MaintenanceRuns, double UiTickMs, double PanelRefreshMs = double.NaN)
{
    /// <summary>Örnekleme turunun parçaları (kaynaklar ve tek tek donanımlar); hangisinin turu uzattığını gösterir.</summary>
    public IReadOnlyList<PartTiming> Parts { get; init; } = [];

    // Aynı bileşenlerin en çok harcadığı işlemci süresi (bekleme sayılmaz). CPU tepesini asıl bunlar belirler;
    // yukarıdaki duvar saati süreleri öncelik düşük olduğu için beklemeyi de içerir.
    public double SampleCpuMs { get; init; } = double.NaN;
    public double FlushCpuMs { get; init; } = double.NaN;
    public double MaintenanceCpuMs { get; init; } = double.NaN;
    public double UiTickCpuMs { get; init; } = double.NaN;
}

/// <summary>
/// Bir panel açılışının aşamaları, tıklamadan itibaren ms: pencere nesnesi kuruldu, yüklendi (yerleşim bitti),
/// ilk kare çizildi. Yavaş açılışın nerede zaman kaybettiğini gösterir.
/// </summary>
public sealed record PanelOpenPhases(double BuiltMs, double LoadedMs, double RenderedMs);

/// <summary>Bir örnekleme parçasının (kaynak veya donanım) en uzun süresi ve en çok harcadığı işlemci süresi.</summary>
public sealed record PartTiming(string Name, double Ms, double CpuMs = double.NaN);

public sealed record SelfTestInput
{
    public required DateTime LocalTime { get; init; }
    public required string OsDescription { get; init; }
    public required string AppVersion { get; init; }
    public required SourceStatus AccessStatus { get; init; }
    public required string AccessDescription { get; init; }
    public required IReadOnlyList<SensorProbe> Sensors { get; init; }
    public required PhaseMeasurement PanelClosed { get; init; }
    public PhaseMeasurement? PanelOpen { get; init; }
    public IReadOnlyList<double> PanelOpenMs { get; init; } = [];

    /// <summary>Her açılışın aşamaları (PanelOpenMs ile aynı sırada).</summary>
    public IReadOnlyList<PanelOpenPhases> PanelOpenPhases { get; init; } = [];

    /// <summary>5 sn içinde çizilemeyen panel açılışı sayısı.</summary>
    public int PanelOpenTimeouts { get; init; }

    /// <summary>Tam ekran uygulama 5 dk içinde kapanmadığı için panel ölçümleri atlandı.</summary>
    public bool PanelSkippedForFullScreen { get; init; }

    /// <summary>Kısa CPU testi (--cputest): yalnız panel kapalı ölçüldü, panel adımları bilerek yapılmadı.</summary>
    public bool CpuOnly { get; init; }

    /// <summary>İlk ölçülen açılış, bu süreçte panelin ilk açılışı mı (soğuk açılış)?</summary>
    public bool FirstOpenIsCold { get; init; }

    /// <summary>Panel başlangıçta ekran dışında bir kez çizildi (uygulamanın normal davranışı); ilk açılış ısınmış olur.</summary>
    public bool PanelPrewarmed { get; init; }
    public double FullScreenMinutes { get; init; }
    public long DroppedTicks { get; init; }
    public long FailedTicks { get; init; }
    public string? LastError { get; init; }

    /// <summary>Veritabanındaki en uzun kesintisiz kayıt (saat). Null = veritabanı okunamadı.</summary>
    public double? LongestRunHours { get; init; }

    /// <summary>İlk ve son ham örnek arası süre (saat); 24 saatlik boyut payını hesaplamak için.</summary>
    public double RawSpanHours { get; init; }

    /// <summary>Veritabanı dosyalarının (db + wal + shm) toplam boyutu.</summary>
    public double DatabaseMb { get; init; }

    /// <summary>NVMe sağlık okuması (null = denenmedi; boş = disk okunamadı).</summary>
    public IReadOnlyList<Health.DiskSnapshot>? Disks { get; init; }

    /// <summary>Disk okunamadıysa nedenleri (disk numarası, veri yolu, Windows hata kodu; kişisel bilgi yok).</summary>
    public IReadOnlyList<string> DiskNotes { get; init; } = [];

    /// <summary>Panel kapalı dönemdeki bileşen süreleri.</summary>
    public ComponentTimings? Timings { get; init; }

    /// <summary>Panel açık dönemdeki bileşen süreleri (panel yenileme dahil).</summary>
    public ComponentTimings? OpenTimings { get; init; }
}

/// <summary>
/// Öz testin ölçümlerini docs/PLAN.md'deki bütçe ve kabul kriterleriyle karşılaştırır ve paylaşılabilir
/// bir rapor üretir. FPS gibi Vigilo'nun dışarıdan ölçemeyeceği şeyler "ölçülemedi" olarak açıkça yazılır.
/// </summary>
public static class SelfTestReport
{
    public const double ClosedCpuBudget = 0.3;
    public const double ClosedPeakCoreBudget = 1.0;
    public const double ClosedRamBudgetMb = 60;
    public const double DiskBudgetMbPerHour = 2;
    public const double OpenCpuBudget = 2.0;
    public const double OpenRamBudgetMb = 120;
    public const double PanelOpenBudgetMs = 150;
    public const double RequiredRunHours = 24;
    public const double DatabaseBudgetMb = 50;
    public const int GdiLeakTolerance = 5;
    public const double OpenPeakCoreBudget = 5.0;
    public const double ReliableDiskMinutes = 60;

    public static IReadOnlyList<SelfTestCheck> Evaluate(SelfTestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var checks = new List<SelfTestCheck>
        {
            input.AccessStatus switch
            {
                SourceStatus.Full => new("Sensör erişimi", CheckResult.Passed, input.AccessDescription),
                SourceStatus.Limited => new("Sensör erişimi", CheckResult.Warning, input.AccessDescription),
                _ => new("Sensör erişimi", CheckResult.Failed, input.AccessDescription),
            },
        };

        foreach (var probe in input.Sensors)
        {
            checks.Add(Probe(probe, input.AccessStatus));
        }

        var closed = input.PanelClosed;
        if (closed.Interrupted)
        {
            checks.Add(new("Panel kapalı ölçümü", CheckResult.NotMeasured, "test sırasında Vigilo duraklatıldı; CPU, RAM ve disk ölçümü geçersiz"));
        }
        else
        {
            checks.Add(Budget("CPU, panel kapalı (ortalama)", closed.AverageCpuPercent, ClosedCpuBudget, "%", 2));
            checks.Add(Budget("CPU, panel kapalı (tek çekirdek tepe, 2 sn pencere)", closed.PeakCorePercent, ClosedPeakCoreBudget, "%", 1));
            checks.Add(Ram("RAM, panel kapalı", closed, ClosedRamBudgetMb));
            checks.Add(Disk(closed));
        }

        int gdiGrowth = closed.GdiEnd - closed.GdiStart;
        checks.Add(gdiGrowth <= GdiLeakTolerance
            ? new("Simge sızıntısı (GDI)", CheckResult.Passed, "başta " + Inv(closed.GdiStart) + ", sonda " + Inv(closed.GdiEnd))
            : new("Simge sızıntısı (GDI)", CheckResult.Warning, "başta " + Inv(closed.GdiStart) + ", sonda " + Inv(closed.GdiEnd) + ", artış var"));

        if (input.Disks is { } disks)
        {
            checks.Add(DiskHealth(disks, input.DiskNotes));
        }

        checks.Add(input.DroppedTicks == 0 && input.FailedTicks == 0 && input.LastError is null
            ? new("Kayıt hataları", CheckResult.Passed, "atılan 0, hatalı 0")
            : new("Kayıt hataları", CheckResult.Failed,
                "atılan " + Inv(input.DroppedTicks) + ", hatalı " + Inv(input.FailedTicks) + (input.LastError is null ? "" : ", son hata: " + input.LastError)));

        if (!input.CpuOnly)
        {
            checks.Add(PanelOpening(input));

            if (input.PanelOpen is { Interrupted: false } open)
            {
                checks.Add(Budget("CPU, panel açık (ortalama)", open.AverageCpuPercent, OpenCpuBudget, "%", 2));
                checks.Add(Budget("CPU, panel açık (tek çekirdek tepe, 2 sn pencere)", open.PeakCorePercent, OpenPeakCoreBudget, "%", 1));
                checks.Add(Ram("RAM, panel açık", open, OpenRamBudgetMb));
            }
            else
            {
                checks.Add(new("Panel açıkken yük", CheckResult.NotMeasured,
                    input.PanelSkippedForFullScreen ? "tam ekran uygulama kapanmadığı için atlandı"
                    : input.PanelOpen is null ? "panel açık ölçülemedi"
                    : "panel ölçüm bitmeden kapandı veya Vigilo duraklatıldı"));
            }
        }

        if (input.LongestRunHours is not { } run)
        {
            checks.Add(new("24 saat kesintisiz kayıt", CheckResult.NotMeasured, "veritabanı okunamadı"));
        }
        else if (run < RequiredRunHours && input.RawSpanHours >= 1)
        {
            // Bilgisayarı 24 saat açık bırakmak gerekmesin: veritabanı büyümesi eldeki kayıttan 24 saate oranlanır.
            double estimate = input.DatabaseMb * RequiredRunHours / input.RawSpanHours;
            checks.Add(new("Veritabanı boyutu (24 saat, tahmini)", estimate < DatabaseBudgetMb ? CheckResult.Passed : CheckResult.Failed,
                TrFormat.Number(input.RawSpanHours, 1) + " saatlik kayıttan oranlandı: 24 saat başına " + TrFormat.Number(estimate, 1)
                + " MB (bütçe < 50 MB)"));
        }
        else if (run < RequiredRunHours)
        {
            checks.Add(new("24 saat kesintisiz kayıt", CheckResult.NotMeasured,
                "en uzun kesintisiz kayıt " + TrFormat.Number(run, 1) + " saat; Vigilo 24 saat açık kaldıktan sonra testi tekrarla"));
        }
        else
        {
            // Ham kayıt 7 gün tutulduğu için toplam boyut 24 saati aşan veriyi de içerir; 24 saatlik pay hesaplanır.
            double perDay = input.DatabaseMb * RequiredRunHours / Math.Max(RequiredRunHours, input.RawSpanHours);
            checks.Add(new("24 saat kesintisiz kayıt", perDay < DatabaseBudgetMb ? CheckResult.Passed : CheckResult.Failed,
                TrFormat.Number(run, 1) + " saat, veritabanı 24 saat başına " + TrFormat.Number(perDay, 1) + " MB (bütçe < 50 MB; toplam "
                + TrFormat.Number(input.DatabaseMb, 1) + " MB)"));
        }

        checks.Add(new("Oyunda FPS", CheckResult.NotMeasured,
            input.FullScreenMinutes > 0
                ? "test sırasında " + TrFormat.Number(input.FullScreenMinutes, 1) + " dk tam ekran uygulama açıktı ve yukarıdaki CPU değerleri bunu kapsıyor; FPS'i Vigilo ölçemez (oyuna dokunmaz)"
                : "test sırasında tam ekran oyun algılanmadı; FPS'i Vigilo ölçemez (oyuna dokunmaz)"));
        return checks;
    }

    public static string Build(SelfTestInput input, IReadOnlyList<SelfTestCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(checks);
        int passed = 0, failed = 0, warned = 0, missing = 0;
        foreach (var c in checks)
        {
            switch (c.Result)
            {
                case CheckResult.Passed: passed++; break;
                case CheckResult.Failed: failed++; break;
                case CheckResult.Warning: warned++; break;
                default: missing++; break;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("## Vigilo öz test raporu");
        sb.AppendLine("```text");
        sb.Append("Zaman: ").AppendLine(input.LocalTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
        sb.Append("Sistem: ").Append(input.OsDescription).Append(" · Vigilo ").AppendLine(input.AppVersion);
        sb.Append("Süre: panel kapalı ").Append(TrFormat.Number(input.PanelClosed.Minutes, 1)).Append(" dk");
        if (input.PanelOpen is { } open)
        {
            sb.Append(", panel açık ").Append(TrFormat.Number(open.Minutes, 1)).Append(" dk");
        }

        if (input.CpuOnly)
        {
            sb.Append(" (kısa CPU testi; panel adımları yok)");
        }

        sb.AppendLine();
        sb.Append("Sonuç: ").Append(Inv(passed)).Append(" geçti, ").Append(Inv(failed)).Append(" kaldı, ")
          .Append(Inv(warned)).Append(" uyarı, ").Append(Inv(missing)).AppendLine(" ölçülemedi");
        sb.AppendLine();
        foreach (var c in checks)
        {
            sb.Append(Mark(c.Result)).Append(' ').Append(c.Name).Append(": ").AppendLine(c.Detail);
        }

        sb.AppendLine();
        sb.AppendLine("Ayrıntı");
        sb.Append("Bellek, panel kapalı: ").AppendLine(Memory(input.PanelClosed));
        AppendPeak(sb, "Tepe penceresi, panel kapalı: ", input.PanelClosed);
        if (input.PanelOpen is { } openPhase)
        {
            sb.Append("Bellek, panel açık: ").AppendLine(Memory(openPhase));
            AppendPeak(sb, "Tepe penceresi, panel açık: ", openPhase);
        }

        if (input.PanelOpenPhases.Count > 0)
        {
            sb.Append("Panel açılış aşamaları (kuruldu / yüklendi / çizildi): ");
            for (int i = 0; i < input.PanelOpenPhases.Count; i++)
            {
                var p = input.PanelOpenPhases[i];
                sb.Append(i == 0 ? "" : " · ").Append(Inv(i + 1)).Append(") ")
                    .Append(Whole(p.BuiltMs)).Append(" / ").Append(Whole(p.LoadedMs)).Append(" / ").Append(Whole(p.RenderedMs)).Append(" ms");
            }

            sb.AppendLine();
        }

        if (input.Timings is { } t)
        {
            sb.Append("En uzun süreler: ").AppendLine(Timings(t));
            AppendParts(sb, "Örnekleme parçaları: ", t);
        }

        if (input.OpenTimings is { } ot)
        {
            sb.Append("En uzun süreler, panel açık: ").Append(Timings(ot)).Append(" · panel yenileme ").AppendLine(Ms(ot.PanelRefreshMs));
            AppendParts(sb, "Örnekleme parçaları, panel açık: ", ot);
        }

        sb.AppendLine("```");
        return sb.ToString();
    }

    private static string FirstOpenNote(SelfTestInput input) => (input.FirstOpenIsCold, input.PanelPrewarmed) switch
    {
        (true, true) => " (kullanıcının ilk açılışı; panel başlangıçta arka planda hazırlanmıştı)",
        (true, false) => " (soğuk açılış)",
        _ => " (panel daha önce açılmıştı, ilk açılış ölçülmedi)",
    };

    /// <summary>En yavaş <see cref="MaxParts"/> parçayı yavaştan hızlıya yazar.</summary>
    private static void AppendParts(StringBuilder sb, string label, ComponentTimings t)
    {
        if (t.Parts.Count == 0)
        {
            return;
        }

        var parts = new List<PartTiming>(t.Parts);
        parts.Sort(static (a, b) => SortKey(b).CompareTo(SortKey(a)));
        sb.Append(label);
        for (int i = 0; i < parts.Count && i < MaxParts; i++)
        {
            if (i > 0)
            {
                sb.Append(" · ");
            }

            sb.Append(parts[i].Name).Append(' ').Append(WithCpu(parts[i].Ms, parts[i].CpuMs));
        }

        sb.AppendLine();
    }

    private const int MaxParts = 6;

    /// <summary>
    /// İşlemci süresi ölçüldüyse ona, yoksa duvar saatine göre sıralanır. Pratikte ya hepsi ölçülür
    /// (Windows) ya hiçbiri, bu yüzden iki birim aynı sıralamada karışmaz.
    /// </summary>
    private static double SortKey(PartTiming p) => double.IsNaN(p.CpuMs) ? p.Ms : p.CpuMs;

    private static string WithCpu(double ms, double cpuMs) =>
        double.IsNaN(cpuMs) ? Ms(ms) : Ms(ms) + " (CPU " + Ms(cpuMs) + ")";

    private static string Timings(ComponentTimings t) =>
        "örnekleme " + WithCpu(t.SampleMs, t.SampleCpuMs) + " · diske yazma " + WithCpu(t.FlushMs, t.FlushCpuMs)
        + " · bakım " + (t.MaintenanceRuns == 0 ? "çalışmadı" : WithCpu(t.MaintenanceMs, t.MaintenanceCpuMs) + ", " + Inv(t.MaintenanceRuns) + " kez")
        + " · simge güncelleme " + WithCpu(t.UiTickMs, t.UiTickCpuMs);

    private static void AppendPeak(StringBuilder sb, string label, PhaseMeasurement p)
    {
        if (p.Peak is not { } w)
        {
            return;
        }

        sb.Append(label).Append(Ms(w.CpuMs)).Append(" CPU · JIT ").Append(Ms(w.JitMs))
            .Append(" · GC ").Append(Inv(w.GcCount)).Append(" · diske yazma ").Append(Inv(w.Flushes))
            .Append(" · bakım ").Append(Inv(w.Maintenances));
        if (p.Windows > 0)
        {
            sb.Append(" · pencerelerin %95'i en çok ").Append(TrFormat.Number(p.Percentile95CorePercent, 2)).Append(" %")
                .Append(" · bütçeyi aşan pencere ").Append(Inv(p.WindowsOverPeakBudget)).Append('/').Append(Inv(p.Windows));
        }

        sb.AppendLine();
    }

    private static string Whole(double ms) => double.IsNaN(ms) ? "?" : Inv(Math.Round(ms));

    private static string Ms(double ms) => double.IsNaN(ms) ? TrFormat.Missing : TrFormat.Number(ms, 1) + " ms";

    private static string Memory(PhaseMeasurement p) =>
        "özel çalışma kümesi " + Mb(p.PeakPrivateWorkingSetMb) + ", toplam çalışma kümesi " + Mb(p.PeakWorkingSetMb)
        + ", özel bayt " + Mb(p.PrivateMb) + ", yönetilen yığın " + Mb(p.ManagedHeapMb);

    private static string Mb(double mb) => double.IsNaN(mb) ? TrFormat.Missing : TrFormat.Number(mb, 0) + " MB";

    /// <summary>RAM: özel çalışma kümesi ölçülebildiyse ona, yoksa toplam çalışma kümesine göre.</summary>
    private static SelfTestCheck Ram(string name, PhaseMeasurement phase, double budget)
    {
        bool hasPrivate = !double.IsNaN(phase.PeakPrivateWorkingSetMb);
        return hasPrivate
            ? Budget(name + " (Görev Yöneticisi'ndeki bellek, tepe)", phase.PeakPrivateWorkingSetMb, budget, "MB", 0,
                "paylaşılan DLL'ler dahil toplam " + Mb(phase.PeakWorkingSetMb))
            : Budget(name + " (tepe çalışma kümesi)", phase.PeakWorkingSetMb, budget, "MB", 0);
    }

    public static string Summary(IReadOnlyList<SelfTestCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        int failed = 0, passed = 0, warned = 0, missing = 0;
        foreach (var c in checks)
        {
            failed += c.Result == CheckResult.Failed ? 1 : 0;
            passed += c.Result == CheckResult.Passed ? 1 : 0;
            warned += c.Result == CheckResult.Warning ? 1 : 0;
            missing += c.Result == CheckResult.NotMeasured ? 1 : 0;
        }

        return Inv(passed) + " geçti, " + Inv(failed) + " kaldı, " + Inv(warned) + " uyarı, " + Inv(missing) + " ölçülemedi";
    }

    /// <summary>
    /// Plan: panel ilk açılışta da 150 ms'nin altında. Karar en yavaş açılışa göre verilir; zaman aşımı varsa kalır.
    /// </summary>
    private static SelfTestCheck PanelOpening(SelfTestInput input)
    {
        const string name = "Panel açılışı";
        if (input.PanelSkippedForFullScreen)
        {
            return new(name, CheckResult.NotMeasured, "tam ekran uygulama kapanmadığı için atlandı; tam ekran bir şey açık değilken testi tekrarla");
        }

        if (input.PanelOpenMs.Count == 0 && input.PanelOpenTimeouts == 0)
        {
            return new(name, CheckResult.NotMeasured, "panel açılamadı");
        }

        if (input.PanelOpenTimeouts > 0)
        {
            return new(name, CheckResult.Failed, Inv(input.PanelOpenTimeouts) + " açılış 5 sn içinde çizilemedi");
        }

        double slowest = 0;
        foreach (double ms in input.PanelOpenMs)
        {
            slowest = Math.Max(slowest, ms);
        }

        string detail = "en yavaş " + Inv(Math.Round(slowest)) + " ms, ortanca " + Inv(Math.Round(Median(input.PanelOpenMs)))
            + " ms, ilk " + Inv(Math.Round(input.PanelOpenMs[0])) + " ms" + FirstOpenNote(input)
            + ", " + Inv(input.PanelOpenMs.Count) + " deneme, bütçe < 150 ms";
        return new(name, slowest < PanelOpenBudgetMs ? CheckResult.Passed : CheckResult.Failed, detail);
    }

    /// <summary>
    /// Disk: sürecin mantıksal G/Ç yazması saate oranlanır. 60 dk'dan kısa ölçümde saatlik bakımın (rollup,
    /// checkpoint) pencereye düşüp düşmemesi sonucu oynatır; bu yüzden bütçe aşımı orada uyarıdır.
    /// </summary>
    private static SelfTestCheck Disk(PhaseMeasurement phase)
    {
        const string name = "Disk yazma";
        if (double.IsNaN(phase.DiskWriteMbPerHour))
        {
            return new(name, CheckResult.NotMeasured, "G/Ç sayaçları okunamadı");
        }

        bool shortWindow = phase.Minutes < ReliableDiskMinutes;
        string detail = TrFormat.Number(phase.DiskWriteMbPerHour, 2) + " MB/saat (bütçe < 2 MB/saat"
            + (shortWindow ? ", " + TrFormat.Number(phase.Minutes, 0) + " dk ölçümden tahmini" : "") + ")";
        return phase.DiskWriteMbPerHour < DiskBudgetMbPerHour
            ? new(name, CheckResult.Passed, detail)
            : new(name, shortWindow ? CheckResult.Warning : CheckResult.Failed, detail + (shortWindow ? "; kesin sonuç için 60 dk ile tekrarla" : ""));
    }

    internal static double Median(IReadOnlyList<double> values)
    {
        var sorted = new double[values.Count];
        for (int i = 0; i < sorted.Length; i++)
        {
            sorted[i] = values[i];
        }

        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private static SelfTestCheck Probe(SensorProbe probe, SourceStatus access)
    {
        string name = "Sensör: " + probe.Label;
        if (float.IsNaN(probe.Value))
        {
            // Sınırlı modda CPU sıcaklığının okunmaması beklenen durum; hata değil uyarı.
            return probe.NeedsFullAccess && access != SourceStatus.Full
                ? new(name, CheckResult.Warning, "okunamadı (sınırlı mod; PawnIO ve yönetici yetkisi gerekir)")
                : new(name, CheckResult.Failed, "bulunamadı veya okunamadı");
        }

        string value = TrFormat.Number(probe.Value, 1) + " " + probe.Unit;
        return probe.Value >= probe.Min && probe.Value <= probe.Max
            ? new(name, CheckResult.Passed, value)
            : new(name, CheckResult.Failed, value + ", beklenen aralık " + TrFormat.Number(probe.Min, 0) + "–" + TrFormat.Number(probe.Max, 0) + " " + probe.Unit);
    }

    private static SelfTestCheck Budget(string name, double value, double budget, string unit, int decimals, string? extra = null)
    {
        if (double.IsNaN(value))
        {
            return new(name, CheckResult.NotMeasured, "ölçülemedi");
        }

        string detail = TrFormat.Number(value, decimals) + " " + unit + " (bütçe < " + TrFormat.Number(budget, budget < 1 ? 1 : 0) + " " + unit + ")"
            + (extra is null ? "" : ", " + extra);
        return new(name, value < budget ? CheckResult.Passed : CheckResult.Failed, detail);
    }

    private static string Mark(CheckResult result) => result switch
    {
        CheckResult.Passed => "[GEÇTİ]",
        CheckResult.Failed => "[KALDI]",
        CheckResult.Warning => "[UYARI]",
        _ => "[ÖLÇÜLEMEDİ]",
    };

    private static SelfTestCheck DiskHealth(IReadOnlyList<Health.DiskSnapshot> disks, IReadOnlyList<string> notes)
    {
        if (disks.Count == 0)
        {
            return new("Disk sağlığı (NVMe)", CheckResult.Warning, "NVMe disk okunamadı"
                + (notes.Count == 0 ? " (disk bulunamadı)" : ": " + string.Join("; ", notes)));
        }

        var parts = new List<string>(disks.Count);
        foreach (var d in disks)
        {
            parts.Add(d.Name + ": ömür kullanımı %" + TrFormat.Number(d.PercentageUsed, 0) + ", yedek alan %"
                + TrFormat.Number(d.AvailableSpare, 0) + " (eşik %" + TrFormat.Number(d.SpareThreshold, 0) + "), "
                + TrFormat.Number(d.Temperature, 0) + " °C (uyarı " + TrFormat.Number(d.WarningTemperature, 0) + " °C)");
        }

        return new("Disk sağlığı (NVMe)", CheckResult.Passed, string.Join("; ", parts));
    }

    private static string Inv(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Inv(double value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Öz testte kontrol edilen sensörler ve makul aralıkları.</summary>
public static class SelfTestProbes
{
    public static IReadOnlyList<SensorProbe> From(DashboardLayout layout, Sampling.ISeriesReader data)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(data);
        float L(int i) => i < 0 ? float.NaN : data.Latest(i);
        float vramTotal = L(layout.VramTotal);
        float ramTotal = L(layout.RamUsed) + L(layout.RamAvailable);
        return
        [
            new("CPU sıcaklığı", "°C", L(layout.CpuTemp), 15, 110, NeedsFullAccess: true),
            new("CPU yükü", "%", L(layout.CpuLoad), 0, 100, NeedsFullAccess: false),
            new("GPU sıcaklığı", "°C", L(layout.GpuTemp), 15, 110, NeedsFullAccess: false),
            new("GPU yükü", "%", L(layout.GpuLoad), 0, 100, NeedsFullAccess: false),
            new("VRAM kullanılan", "MB", L(layout.VramUsed), 0, float.IsNaN(vramTotal) ? 200_000 : vramTotal, NeedsFullAccess: false),
            new("RAM kullanılan", "GB", L(layout.RamUsed), 0.1f, float.IsNaN(ramTotal) ? 4096 : ramTotal, NeedsFullAccess: false),
        ];
    }
}

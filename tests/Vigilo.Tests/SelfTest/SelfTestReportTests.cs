using Vigilo.Core.Dashboard;
using Vigilo.Core.SelfTest;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.SelfTest;

public sealed class SelfTestReportTests
{
    private static readonly DashboardLayout Layout = DashboardLayout.Resolve(DashboardCatalog.Full());

    private static PhaseMeasurement Phase(double cpu = 0.1, double peakCore = 0.5, double ws = 45, double disk = 1.2, int gdiStart = 20, int gdiEnd = 22) =>
        new(Minutes, cpu, peakCore, ws - 3, ws, 30, disk, gdiStart, gdiEnd);

    private const double Minutes = 60;

    private static SelfTestInput Input(Func<SelfTestInput, SelfTestInput>? change = null)
    {
        var data = new FakeSeries()
            .Set(Layout.CpuTemp, 54).Set(Layout.CpuLoad, 12).Set(Layout.GpuTemp, 48).Set(Layout.GpuLoad, 3)
            .Set(Layout.VramUsed, 900).Set(Layout.VramTotal, 12282).Set(Layout.RamUsed, 14).Set(Layout.RamAvailable, 18);
        var input = new SelfTestInput
        {
            LocalTime = new DateTime(2026, 12, 14, 20, 0, 0),
            OsDescription = "Windows 11 (derleme 26100)",
            AppVersion = "0.3.0",
            AccessStatus = SourceStatus.Full,
            AccessDescription = "PawnIO etkin (tam erişim)",
            Sensors = SelfTestProbes.From(Layout, data),
            PanelClosed = Phase(),
            PanelOpen = Phase(cpu: 0.8, ws: 85),
            PanelOpenMs = [120, 60, 55, 58, 62],
            FirstOpenIsCold = true,
            LongestRunHours = 26.5,
            RawSpanHours = 26.5,
            DatabaseMb = 31,
        };
        return change is null ? input : change(input);
    }

    private static CheckResult Result(IReadOnlyList<SelfTestCheck> checks, string name) =>
        checks.Single(c => c.Name == name).Result;

    [Fact]
    public void Butce_icindeki_saglikli_sistemde_kalan_yok()
    {
        var checks = SelfTestReport.Evaluate(Input());
        Assert.DoesNotContain(checks, c => c.Result is CheckResult.Failed or CheckResult.Warning);
        Assert.Equal(CheckResult.NotMeasured, Result(checks, "Oyunda FPS"));
        Assert.Equal(CheckResult.Passed, Result(checks, "Panel açılışı"));
        Assert.Contains("(soğuk açılış)", checks.Single(c => c.Name == "Panel açılışı").Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.31, 0.5, 45, 1.2, "CPU, panel kapalı (ortalama)")]
    [InlineData(0.1, 1.5, 45, 1.2, "CPU, panel kapalı (tek çekirdek tepe, 2 sn pencere)")]
    [InlineData(0.1, 0.5, 61, 1.2, "RAM, panel kapalı (tepe çalışma kümesi)")]
    [InlineData(0.1, 0.5, 45, 2.5, "Disk yazma")]
    public void Butce_asiminda_ilgili_kontrol_kalir(double cpu, double peak, double ws, double disk, string name)
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = Phase(cpu, peak, ws, disk) }));
        Assert.Equal(CheckResult.Failed, Result(checks, name));
    }

    [Fact]
    public void Yavas_panel_ve_panel_acik_butcesi()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelOpenMs = [400, 60, 70], PanelOpen = Phase(cpu: 2.5, peakCore: 6, ws: 130) }));
        Assert.Equal(CheckResult.Failed, Result(checks, "CPU, panel açık (tek çekirdek tepe, 2 sn pencere)"));
        Assert.Equal(CheckResult.Failed, Result(checks, "Panel açılışı"));
        Assert.Equal(CheckResult.Failed, Result(checks, "CPU, panel açık (ortalama)"));
        Assert.Equal(CheckResult.Failed, Result(checks, "RAM, panel açık (tepe çalışma kümesi)"));
    }

    [Fact]
    public void Sinirli_modda_CPU_sicakligi_uyari_tam_erisimde_hata()
    {
        var noCpuTemp = SelfTestProbes.From(Layout, new FakeSeries().Set(Layout.CpuLoad, 10));
        var limited = SelfTestReport.Evaluate(Input(i => i with { AccessStatus = SourceStatus.Limited, AccessDescription = "Sınırlı mod: x", Sensors = noCpuTemp }));
        Assert.Equal(CheckResult.Warning, Result(limited, "Sensör erişimi"));
        Assert.Equal(CheckResult.Warning, Result(limited, "Sensör: CPU sıcaklığı"));
        Assert.Equal(CheckResult.Failed, Result(limited, "Sensör: GPU sıcaklığı"));

        var full = SelfTestReport.Evaluate(Input(i => i with { Sensors = noCpuTemp }));
        Assert.Equal(CheckResult.Failed, Result(full, "Sensör: CPU sıcaklığı"));
    }

    [Fact]
    public void Mantiksiz_sensor_degeri_kalir()
    {
        var data = new FakeSeries().Set(Layout.CpuTemp, 255).Set(Layout.CpuLoad, 10);
        var checks = SelfTestReport.Evaluate(Input(i => i with { Sensors = SelfTestProbes.From(Layout, data) }));
        Assert.Equal(CheckResult.Failed, Result(checks, "Sensör: CPU sıcaklığı"));
    }

    [Theory]
    [InlineData(0.5, 1, CheckResult.NotMeasured)]
    [InlineData(24.1, 40, CheckResult.Passed)]
    [InlineData(30, 70, CheckResult.Failed)]
    public void Yirmi_dort_saat_kriteri(double runHours, double dbMb, CheckResult expected)
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { LongestRunHours = runHours, RawSpanHours = runHours, DatabaseMb = dbMb }));
        Assert.Equal(expected, Result(checks, "24 saat kesintisiz kayıt"));
    }

    [Fact]
    public void Kayit_hatasi_ve_GDI_artisi_raporlanir()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { FailedTicks = 3, LastError = "disk dolu", PanelClosed = Phase(gdiStart: 20, gdiEnd: 90) }));
        Assert.Equal(CheckResult.Failed, Result(checks, "Kayıt hataları"));
        Assert.Contains("disk dolu", checks.Single(c => c.Name == "Kayıt hataları").Detail, StringComparison.Ordinal);
        Assert.Equal(CheckResult.Warning, Result(checks, "Simge sızıntısı (GDI)"));
    }

    [Fact]
    public void Rapor_kod_blogunda_ozet_ve_tum_kontrolleri_icerir()
    {
        var input = Input(i => i with { PanelClosed = Phase(cpu: 0.5) });
        var checks = SelfTestReport.Evaluate(input);
        string text = SelfTestReport.Build(input, checks);

        Assert.StartsWith("## Vigilo öz test raporu" + Environment.NewLine + "```text", text, StringComparison.Ordinal);
        Assert.EndsWith("```" + Environment.NewLine, text, StringComparison.Ordinal);
        Assert.Contains("Sonuç: ", text, StringComparison.Ordinal);
        Assert.Contains("[KALDI] CPU, panel kapalı (ortalama): 0,50 % (bütçe < 0,3 %)", text, StringComparison.Ordinal);
        Assert.Contains("[ÖLÇÜLEMEDİ] Oyunda FPS", text, StringComparison.Ordinal);
        Assert.Equal(checks.Count, text.Split('\n').Count(l => l.StartsWith('[')));
        Assert.Equal(checks.Count(c => c.Result == CheckResult.Passed) + " geçti, 1 kaldı, 0 uyarı, 1 ölçülemedi", SelfTestReport.Summary(checks));
    }

    [Fact]
    public void Oyun_algilandiysa_raporda_belirtilir()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { FullScreenMinutes = 7.5 }));
        Assert.Contains("7,5 dk tam ekran", checks.Single(c => c.Name == "Oyunda FPS").Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new double[] { 3, 1, 2 }, 2)]
    [InlineData(new double[] { 4, 1, 3, 2 }, 2.5)]
    public void Ortanca(double[] values, double expected) => Assert.Equal(expected, SelfTestReport.Median(values));

    [Fact]
    public void Yedi_gunluk_veritabaninda_24_saatlik_pay_degerlendirilir()
    {
        // 7 days of raw data can be 280 MB; the 24-hour share is 40 MB → passes.
        var checks = SelfTestReport.Evaluate(Input(i => i with { LongestRunHours = 168, RawSpanHours = 168, DatabaseMb = 280 }));
        Assert.Equal(CheckResult.Passed, Result(checks, "24 saat kesintisiz kayıt"));
    }

    [Fact]
    public void Yavas_ilk_acilis_ortanca_iyi_olsa_da_kalir()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelOpenMs = [180, 60, 55, 58, 62], FirstOpenIsCold = false }));
        Assert.Equal(CheckResult.Failed, Result(checks, "Panel açılışı"));
        Assert.Contains("ilk açılış ölçülmedi", checks.Single(c => c.Name == "Panel açılışı").Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Zaman_asimina_ugrayan_acilis_kalir()
    {
        var onlyTimeouts = SelfTestReport.Evaluate(Input(i => i with { PanelOpenMs = [], PanelOpenTimeouts = 5 }));
        Assert.Equal(CheckResult.Failed, Result(onlyTimeouts, "Panel açılışı"));
        var oneTimeout = SelfTestReport.Evaluate(Input(i => i with { PanelOpenTimeouts = 1 }));
        Assert.Equal(CheckResult.Failed, Result(oneTimeout, "Panel açılışı"));
    }

    [Fact]
    public void Duraklatma_veya_erken_kapanma_olcumu_gecersiz_kilar()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with
        {
            PanelClosed = Phase() with { Interrupted = true },
            PanelOpen = Phase() with { Interrupted = true },
        }));
        Assert.Equal(CheckResult.NotMeasured, Result(checks, "Panel kapalı ölçümü"));
        Assert.Equal(CheckResult.NotMeasured, Result(checks, "Panel açıkken yük"));
        Assert.DoesNotContain(checks, c => c.Name.StartsWith("CPU,", StringComparison.Ordinal));
    }

    [Fact]
    public void Kisa_olcumde_disk_asimi_uyari_uzun_olcumde_kalir()
    {
        var shortRun = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = Phase(disk: 3) with { Minutes = 10 } }));
        Assert.Equal(CheckResult.Warning, Result(shortRun, "Disk yazma"));
        Assert.Contains("10 dk ölçümden tahmini", shortRun.Single(c => c.Name == "Disk yazma").Detail, StringComparison.Ordinal);

        var longRun = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = Phase(disk: 3) }));
        Assert.Equal(CheckResult.Failed, Result(longRun, "Disk yazma"));

        var unknown = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = Phase(disk: double.NaN) }));
        Assert.Equal(CheckResult.NotMeasured, Result(unknown, "Disk yazma"));
    }

    [Fact]
    public void Tam_ekran_kapanmadiysa_panel_olcumleri_olculemedi_olur()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelSkippedForFullScreen = true, PanelOpenMs = [], PanelOpen = null }));
        Assert.Equal(CheckResult.NotMeasured, Result(checks, "Panel açılışı"));
        Assert.Contains("tam ekran", checks.Single(c => c.Name == "Panel açılışı").Detail, StringComparison.Ordinal);
        Assert.Equal(CheckResult.NotMeasured, Result(checks, "Panel açıkken yük"));
        Assert.DoesNotContain(checks, c => c.Result == CheckResult.Failed);
    }

    [Fact]
    public void RAM_ozel_calisma_kumesine_gore_degerlendirilir_toplam_bilgi_olarak_yazilir()
    {
        var closed = Phase(ws: 118) with { PeakPrivateWorkingSetMb = 42 };
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = closed }));
        var ram = checks.Single(c => c.Name == "RAM, panel kapalı (Görev Yöneticisi'ndeki bellek, tepe)");
        Assert.Equal(CheckResult.Passed, ram.Result);
        Assert.Contains("toplam 118 MB", ram.Detail, StringComparison.Ordinal);

        var heavy = SelfTestReport.Evaluate(Input(i => i with { PanelClosed = closed with { PeakPrivateWorkingSetMb = 75 } }));
        Assert.Equal(CheckResult.Failed, heavy.Single(c => c.Name.StartsWith("RAM, panel kapalı", StringComparison.Ordinal)).Result);
    }

    [Fact]
    public void Ayrinti_bolumu_bellek_ve_bilesen_surelerini_gosterir()
    {
        var input = Input(i => i with
        {
            PanelClosed = Phase() with { PeakPrivateWorkingSetMb = 40, ManagedHeapMb = 6 },
            Timings = new ComponentTimings(12.5, 30, 140, 1, 3.2),
        });
        string text = SelfTestReport.Build(input, SelfTestReport.Evaluate(input));
        Assert.Contains("Bellek, panel kapalı: özel çalışma kümesi 40 MB, toplam çalışma kümesi 45 MB, özel bayt 30 MB, yönetilen yığın 6 MB", text, StringComparison.Ordinal);
        Assert.Contains("En uzun süreler: örnekleme 12,5 ms · diske yazma 30,0 ms · bakım 140,0 ms, 1 kez · simge güncelleme 3,2 ms", text, StringComparison.Ordinal);

        var withOpen = input with { OpenTimings = new ComponentTimings(2, 3, 0, 0, 1, 8.5) };
        Assert.Contains("En uzun süreler, panel açık: örnekleme 2,0 ms · diske yazma 3,0 ms · bakım çalışmadı · simge güncelleme 1,0 ms · panel yenileme 8,5 ms",
            SelfTestReport.Build(withOpen, SelfTestReport.Evaluate(withOpen)), StringComparison.Ordinal);

        var noMaintenance = input with { Timings = new ComponentTimings(1, 1, 0, 0, 1) };
        Assert.Contains("bakım çalışmadı", SelfTestReport.Build(noMaintenance, SelfTestReport.Evaluate(noMaintenance)), StringComparison.Ordinal);
    }

    [Fact]
    public void Isitilmis_ilk_acilis_raporda_belirtilir()
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { PanelOpenMs = [90, 60, 55, 58, 62], FirstOpenIsCold = true, PanelPrewarmed = true }));
        var panel = checks.Single(c => c.Name == "Panel açılışı");
        Assert.Equal(CheckResult.Passed, panel.Result);
        Assert.Contains("panel başlangıçta arka planda hazırlanmıştı", panel.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Ornekleme_parcalari_yavastan_hizliya_en_fazla_alti_yazilir()
    {
        PartTiming[] parts =
        [
            new("PDH (toplam)", 2), new("LHM (toplam)", 300), new("NVIDIA GeForce RTX 4070", 280),
            new("Generic Memory", 0.5), new("CPU", 10), new("A", 1), new("B", 0.1),
        ];
        var input = Input(i => i with
        {
            Timings = new ComponentTimings(305, 30, 0, 0, 3) { Parts = parts },
            OpenTimings = new ComponentTimings(2, 3, 0, 0, 1, 8.5),
        });
        string text = SelfTestReport.Build(input, SelfTestReport.Evaluate(input));

        Assert.Contains("Örnekleme parçaları: LHM (toplam) 300,0 ms · NVIDIA GeForce RTX 4070 280,0 ms · CPU 10,0 ms · PDH (toplam) 2,0 ms · A 1,0 ms · Generic Memory 0,5 ms" + Environment.NewLine, text, StringComparison.Ordinal);
        Assert.DoesNotContain("B 0,1 ms", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Örnekleme parçaları, panel açık", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Islemci_suresi_olculduyse_sureyle_birlikte_yazilir_ve_parcalar_ona_gore_siralanir()
    {
        var input = Input(i => i with
        {
            Timings = new ComponentTimings(675, 77, 35, 1, 29)
            {
                SampleCpuMs = 12.5,
                FlushCpuMs = 3,
                MaintenanceCpuMs = 20,
                UiTickCpuMs = 1,
                Parts = [new("PDH (toplam)", 411, 0.5), new("GPU", 120, 6)],
            },
        });
        string text = SelfTestReport.Build(input, SelfTestReport.Evaluate(input));

        Assert.Contains("En uzun süreler: örnekleme 675,0 ms (CPU 12,5 ms) · diske yazma 77,0 ms (CPU 3,0 ms) · bakım 35,0 ms (CPU 20,0 ms), 1 kez · simge güncelleme 29,0 ms (CPU 1,0 ms)", text, StringComparison.Ordinal);
        Assert.Contains("Örnekleme parçaları: GPU 120,0 ms (CPU 6,0 ms) · PDH (toplam) 411,0 ms (CPU 0,5 ms)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Panel_acilis_asamalari_ayrintida_yazilir()
    {
        var input = Input(i => i with
        {
            PanelOpenPhases = [new PanelOpenPhases(80.4, 150, 297), new PanelOpenPhases(30, double.NaN, 60)],
        });
        string text = SelfTestReport.Build(input, SelfTestReport.Evaluate(input));

        Assert.Contains("Panel açılış aşamaları (kuruldu / yüklendi / çizildi): 1) 80 / 150 / 297 ms · 2) 30 / ? / 60 ms", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5.2, 8, CheckResult.Passed)] // 24 saate oranla ~37 MB
    [InlineData(2, 5, CheckResult.Failed)] // ~60 MB
    public void Kisa_kayittan_veritabani_boyutu_oranlanir(double hours, double dbMb, CheckResult expected)
    {
        var checks = SelfTestReport.Evaluate(Input(i => i with { LongestRunHours = hours, RawSpanHours = hours, DatabaseMb = dbMb }));
        Assert.Equal(expected, Result(checks, "Veritabanı boyutu (24 saat, tahmini)"));
        Assert.DoesNotContain(checks, c => c.Name == "24 saat kesintisiz kayıt");
    }

    [Fact]
    public void Disk_sagligi_satiri()
    {
        var disk = new Vigilo.Core.Health.DiskSnapshot("/nvme/0", "SAMSUNG", 7f, 100f, 10f, 42f, 80f);
        var ok = SelfTestReport.Evaluate(Input(i => i with { Disks = [disk] })).Single(c => c.Name == "Disk sağlığı (NVMe)");
        Assert.Equal(CheckResult.Passed, ok.Result);
        Assert.Contains("SAMSUNG: ömür kullanımı %7, yedek alan %100 (eşik %10), 42 °C (uyarı 80 °C)", ok.Detail, StringComparison.Ordinal);
        Assert.Equal(CheckResult.Warning, Result(SelfTestReport.Evaluate(Input(i => i with { Disks = [] })), "Disk sağlığı (NVMe)"));
        Assert.DoesNotContain(SelfTestReport.Evaluate(Input()), c => c.Name == "Disk sağlığı (NVMe)");
    }

    [Fact]
    public void Kisa_CPU_testinde_panel_kontrolleri_yapilmaz_ve_baslikta_belirtilir()
    {
        var input = Input(i => i with { CpuOnly = true, PanelOpen = null, PanelOpenMs = [] });
        var checks = SelfTestReport.Evaluate(input);

        Assert.DoesNotContain(checks, c => c.Name.StartsWith("Panel", StringComparison.Ordinal));
        Assert.Contains(checks, c => c.Name == "24 saat kesintisiz kayıt");
        Assert.Contains(checks, c => c.Name.StartsWith("CPU, panel kapalı (tek çekirdek", StringComparison.Ordinal));
        Assert.Contains("(kısa CPU testi; panel adımları yok)", SelfTestReport.Build(input, checks), StringComparison.Ordinal);
    }

    [Fact]
    public void Tepe_penceresi_dokumu_ayrintida_yazilir()
    {
        var input = Input(i => i with
        {
            PanelClosed = Phase(peakCore: 6.8) with
            {
                Peak = new PeakWindow(136, 40.5, 1, 1, 0),
                Percentile95CorePercent = 0.62,
                WindowsOverPeakBudget = 3,
                Windows = 90,
            },
        });
        string text = SelfTestReport.Build(input, SelfTestReport.Evaluate(input));

        Assert.Contains("Tepe penceresi, panel kapalı: 136,0 ms CPU · JIT 40,5 ms · GC 1 · diske yazma 1 · bakım 0 · pencerelerin %95'i en çok 0,62 % · bütçeyi aşan pencere 3/90", text, StringComparison.Ordinal);
    }
}

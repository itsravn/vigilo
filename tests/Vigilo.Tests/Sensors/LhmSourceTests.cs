using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sensors;

public sealed class LhmSourceTests
{
    private static (FakeLhmHost Host, FakeHardware Cpu, FakeHardware Gpu) Machine()
    {
        var host = new FakeLhmHost();
        var cpu = new FakeHardware("/amdcpu/0", "AMD Ryzen 7 7800X3D", HardwareType.Cpu);
        cpu.AddSensor("CPU Total", SensorType.Load, 0, 12.5f);
        cpu.AddSensor("Core (Tctl/Tdie)", SensorType.Temperature, 2, 54f);
        var gpu = new FakeHardware("/gpu-nvidia/0", "NVIDIA GeForce RTX 4070", HardwareType.GpuNvidia);
        gpu.AddSensor("GPU Core", SensorType.Temperature, 0, 61f);
        gpu.AddSensor("GPU Memory Used", SensorType.SmallData, 1, 3120f);
        host.Items.Add(cpu);
        host.Items.Add(gpu);
        return (host, cpu, gpu);
    }

    private static LhmSource Source(FakeLhmHost host, bool pawnIo = true, bool elevated = true) =>
        new(host, () => pawnIo, () => elevated);

    [Fact]
    public void Open_tum_kosullar_varken_tam_modda_acilir_ve_sensorleri_listeler()
    {
        var (host, _, _) = Machine();
        using var source = Source(host);

        source.Open();

        Assert.Equal(SourceStatus.Full, source.Status);
        Assert.Null(source.StatusDetail);
        Assert.Equal(4, source.Sensors.Count);
        Assert.Equal("/amdcpu/0/temperature/2", source.Sensors[1].Id);
        Assert.Equal(HardwareKind.Cpu, source.Sensors[1].Hardware);
        Assert.Equal(SensorKind.Temperature, source.Sensors[1].Kind);
        Assert.Equal("°C", source.Sensors[1].Unit);
        Assert.Equal(HardwareKind.Gpu, source.Sensors[3].Hardware);
        Assert.Equal("MB", source.Sensors[3].Unit);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void PawnIO_veya_yonetici_yoksa_sinirli_moda_duser_ve_cokmez(bool pawnIo, bool elevated)
    {
        var (host, cpu, _) = Machine();
        // Without PawnIO, LHM returns null for CPU temperature.
        cpu.SensorList[1].Value = null;
        using var source = Source(host, pawnIo, elevated);

        source.Open();
        var readings = new SensorReading[source.Sensors.Count];
        int n = source.Poll(readings);

        Assert.Equal(SourceStatus.Limited, source.Status);
        Assert.Contains("Sınırlı mod", source.StatusDetail, StringComparison.Ordinal);
        Assert.Equal(4, n);
        Assert.False(readings[1].IsAvailable);
        Assert.Equal(61f, readings[2].Value);
    }

    [Fact]
    public void Open_istisna_firlatirsa_kullanilamaz_olur_ve_Poll_sifir_doner()
    {
        var host = new FakeLhmHost { ThrowOnOpen = true };
        using var source = Source(host);

        source.Open();

        Assert.Equal(SourceStatus.Unavailable, source.Status);
        Assert.Contains("sürücü yok", source.StatusDetail, StringComparison.Ordinal);
        Assert.Empty(source.Sensors);
        Assert.Equal(0, source.Poll(new SensorReading[4]));
    }

    [Fact]
    public void Poll_her_donanimi_bir_kez_gunceller_alt_donanim_dahil()
    {
        var (host, cpu, gpu) = Machine();
        var sub = cpu.AddSub(new FakeHardware("/amdcpu/0/ccd/0", "CCD 0", HardwareType.Cpu));
        sub.AddSensor("CCD Temp", SensorType.Temperature, 0, 50f);
        using var source = Source(host);
        source.Open();
        int afterOpen = cpu.UpdateCount;

        source.Poll(new SensorReading[source.Sensors.Count]);

        Assert.Equal(afterOpen + 1, cpu.UpdateCount);
        Assert.Equal(afterOpen + 1, gpu.UpdateCount);
        Assert.Equal(afterOpen + 1, sub.UpdateCount);
        Assert.Equal(5, source.Sensors.Count);
        Assert.Equal(HardwareKind.Cpu, source.Sensors[2].Hardware);
    }

    [Fact]
    public void Bir_donanimin_Update_hatasi_digerlerini_durdurmaz()
    {
        var (host, cpu, _) = Machine();
        using var source = Source(host);
        source.Open();
        cpu.ThrowOnUpdate = true;
        var readings = new SensorReading[source.Sensors.Count];

        int n = source.Poll(readings);

        Assert.Equal(4, n);
        Assert.Equal(61f, readings[2].Value);
    }

    [Fact]
    public void Poll_degerleri_Sensors_sirasiyla_yazar_ve_yeni_degerleri_okur()
    {
        var (host, cpu, _) = Machine();
        using var source = Source(host);
        source.Open();
        var readings = new SensorReading[source.Sensors.Count];

        cpu.SensorList[0].Value = 97f;
        source.Poll(readings);

        Assert.Equal([97f, 54f, 61f, 3120f], readings.Select(r => r.Value));
    }

    [Fact]
    public void Open_LHM_nin_bellekteki_deger_gecmisini_kapatir()
    {
        var (host, cpu, gpu) = Machine();
        using var source = Source(host);

        source.Open();

        Assert.All(cpu.SensorList.Concat(gpu.SensorList), s => Assert.Equal(TimeSpan.Zero, s.ValuesTimeWindow));
    }

    [Fact]
    public void Poll_kisa_hedefte_ArgumentException_firlatir()
    {
        var (host, _, _) = Machine();
        using var source = Source(host);
        source.Open();

        Assert.Throws<ArgumentException>(() => source.Poll(new SensorReading[2]));
    }

    [Fact]
    public void Poll_kararli_durumda_bellek_ayirmaz()
    {
        var host = new FakeLhmHost();
        var cpu = new FakeHardware("/intelcpu/0", "Intel", HardwareType.Cpu);
        cpu.AddSensor("CPU Total", SensorType.Load, 0, 5f);
        host.Items.Add(cpu);
        using var source = Source(host);
        source.Open();
        var readings = new SensorReading[source.Sensors.Count];
        source.Poll(readings); // warm-up

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            source.Poll(readings);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Close_hosti_kapatir_ve_tekrar_acilabilir()
    {
        var (host, _, _) = Machine();
        var source = Source(host);
        source.Open();

        source.Dispose();

        Assert.Equal(SourceStatus.Closed, source.Status);
        Assert.Equal(1, host.CloseCount);
        Assert.Empty(source.Sensors);

        source.Open();
        Assert.Equal(SourceStatus.Full, source.Status);
        Assert.Equal(2, host.OpenCount);
    }

    [Fact]
    public void UpdateTimings_donanim_basina_en_uzun_sureyi_yavastan_hizliya_verir_ve_sifirlanir()
    {
        var (host, _, gpu) = Machine();
        gpu.UpdateDelay = TimeSpan.FromMilliseconds(40);
        using var source = Source(host);
        source.Open();
        var readings = new SensorReading[source.Sensors.Count];

        source.Poll(readings);
        var timings = source.UpdateTimings();

        Assert.Equal(2, timings.Count);
        Assert.Equal("NVIDIA GeForce RTX 4070", timings[0].Name);
        Assert.True(timings[0].Max >= TimeSpan.FromMilliseconds(35), timings[0].Max.ToString());
        Assert.True(timings[1].Max < timings[0].Max);

        source.ResetUpdateTimings();
        Assert.All(source.UpdateTimings(), t => Assert.Equal(TimeSpan.Zero, t.Max));
    }

    [Fact]
    public void UpdateTimings_hata_firlatan_donanimi_da_olcer()
    {
        var (host, cpu, _) = Machine();
        cpu.ThrowOnUpdate = true;
        cpu.UpdateDelay = TimeSpan.FromMilliseconds(30);
        using var source = Source(host);
        source.Open();

        source.Poll(new SensorReading[source.Sensors.Count]);

        Assert.Equal("AMD Ryzen 7 7800X3D", source.UpdateTimings()[0].Name);
    }

    [Fact]
    public void Sinirli_modda_CPU_donanimi_guncellenmez_ve_degerleri_okunamadi_olur()
    {
        var (host, cpu, gpu) = Machine();
        var sub = cpu.AddSub(new FakeHardware("/amdcpu/0/ccd/0", "CCD 0", HardwareType.Cpu));
        using var source = Source(host, pawnIo: false);
        source.Open();
        Assert.Equal(0, cpu.UpdateCount); // the warm-up round at open skips the CPU too
        Assert.Equal(0, sub.UpdateCount);
        int gpuUpdatesAfterOpen = gpu.UpdateCount;
        var readings = new SensorReading[source.Sensors.Count];

        source.Poll(readings);
        source.Poll(readings);

        Assert.Equal(0, cpu.UpdateCount);
        Assert.Equal(0, sub.UpdateCount);
        Assert.Equal(gpuUpdatesAfterOpen + 2, gpu.UpdateCount);
        Assert.False(readings[0].IsAvailable); // CPU Total: load comes from PDH
        Assert.Equal(61f, readings[2].Value);
        Assert.DoesNotContain(source.UpdateTimings(), t => t.Name == "AMD Ryzen 7 7800X3D");
    }

    [Fact]
    public void Tam_modda_CPU_donanimi_her_turda_guncellenir()
    {
        var (host, cpu, _) = Machine();
        using var source = Source(host);
        source.Open();
        int before = cpu.UpdateCount;
        var readings = new SensorReading[source.Sensors.Count];

        source.Poll(readings);

        Assert.Equal(before + 1, cpu.UpdateCount);
        Assert.Equal(12.5f, readings[0].Value);
    }
}

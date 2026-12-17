using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Sessions;

/// <summary>Bir oyun oturumunun özeti. Okunamayan değer NaN. Incomplete: uygulama oturum sürerken beklenmedik şekilde kapandı (çökme, elektrik); özet yok.</summary>
public sealed record SessionSummary(
    long Start,
    long End,
    string? Process,
    float CpuTempAvg,
    float CpuTempMax,
    float CpuLoadAvg,
    float GpuTempAvg,
    float GpuTempMax,
    float GpuLoadAvg,
    int Throttles,
    bool Incomplete = false)
{
    public static SessionSummary Unfinished(long start, long end, string? process) =>
        new(start, end, process, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, 0, Incomplete: true);
}

/// <summary>Oturum boyunca değerleri biriktirir (sabit alanlar; örnek başına bellek ayırmaz). NaN atlanır.</summary>
public sealed class SessionAccumulator
{
    private Stat _cpuTemp, _cpuLoad, _gpuTemp, _gpuLoad;

    public void Reset() => (_cpuTemp, _cpuLoad, _gpuTemp, _gpuLoad) = (default, default, default, default);

    public void Add(float cpuTemp, float cpuLoad, float gpuTemp, float gpuLoad)
    {
        _cpuTemp.Add(cpuTemp);
        _cpuLoad.Add(cpuLoad);
        _gpuTemp.Add(gpuTemp);
        _gpuLoad.Add(gpuLoad);
    }

    public SessionSummary Build(long start, long end, string? process, int throttles) =>
        new(start, end, process, _cpuTemp.Avg, _cpuTemp.Max, _cpuLoad.Avg, _gpuTemp.Avg, _gpuTemp.Max, _gpuLoad.Avg, throttles);

    private struct Stat
    {
        private double _sum;
        private int _n;
        private float _max;

        public readonly float Avg => _n == 0 ? float.NaN : (float)(_sum / _n);

        public readonly float Max => _n == 0 ? float.NaN : _max;

        public void Add(float v)
        {
            if (float.IsNaN(v))
            {
                return;
            }

            _max = _n == 0 ? v : Math.Max(_max, v);
            _sum += v;
            _n++;
        }
    }
}

/// <summary>Panel metinleri (Türkçe).</summary>
public static class SessionFormat
{
    /// <summary>"1 sa 42 dk", "8 dk".</summary>
    public static string Duration(long seconds)
    {
        long minutes = Math.Max(0, seconds) / 60;
        return minutes >= 60 ? (minutes / 60) + " sa " + (minutes % 60) + " dk" : minutes + " dk";
    }

    /// <summary>"1 sa 42 dk · GPU ort. 68 °C (en çok 79) · yük %92 · 2 yavaşlama".</summary>
    public static string Line(SessionSummary s)
    {
        string text = Duration(s.End - s.Start);
        if (s.Incomplete)
        {
            return text + " · özet yok (uygulama kapandı)";
        }

        if (!float.IsNaN(s.GpuTempAvg))
        {
            text += " · GPU ort. " + TrFormat.Number(s.GpuTempAvg, 0) + " °C (en çok " + TrFormat.Number(s.GpuTempMax, 0) + ")";
        }

        if (!float.IsNaN(s.GpuLoadAvg))
        {
            text += " · yük %" + TrFormat.Number(s.GpuLoadAvg, 0);
        }

        if (!float.IsNaN(s.CpuTempAvg))
        {
            text += " · CPU ort. " + TrFormat.Number(s.CpuTempAvg, 0) + " °C";
        }

        return s.Throttles > 0 ? text + " · " + s.Throttles + " yavaşlama" : text;
    }
}

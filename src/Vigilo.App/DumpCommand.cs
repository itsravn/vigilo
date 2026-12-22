using System.IO;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using Vigilo.Core.Sensors;

namespace Vigilo.App;

/// <summary>
/// --dump: opens all sources, takes two samples and writes the sensor table to the console (and optionally a file).
/// Usage: Vigilo.App.exe --dump [--out file.txt] [--storage]
/// </summary>
internal static class DumpCommand
{
    public static int Run(string[] args)
    {
        NativeConsole.AttachToParentOrCreate();

        string? outPath = ValueAfter(args, "--out");
        bool storage = args.Contains("--storage", StringComparer.OrdinalIgnoreCase);
        bool elevated = IsElevated();

        var nvml = new NvmlSource();
        var options = LhmOptions.FastTier with
        {
            Storage = storage,
            SkipNvidiaGpu = () => nvml.Status == SourceStatus.Full,
        };
        var sources = new ISensorSource[] { nvml, new LhmSource(options, IsElevated), new PdhSource(), new NetSource() };

        var buffer = new StringWriter(CultureInfo.InvariantCulture);
        buffer.WriteLine("Vigilo sensör dökümü | " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        buffer.WriteLine("Yönetici: " + (elevated ? "evet" : "hayır") + " | Makine: " + Environment.MachineName + " | OS: " + Environment.OSVersion.VersionString);
        buffer.WriteLine();

        try
        {
            foreach (var source in sources)
            {
                source.Open();
            }

            // Rate counters (PDH) and some LHM values only make sense from the second sample on.
            var readings = new SensorReading[sources.Max(s => s.Sensors.Count)];
            foreach (var source in sources)
            {
                source.Poll(readings);
            }

            Thread.Sleep(1000);

            foreach (var source in sources)
            {
                int n = source.Poll(readings);
                DumpReport.WriteSource(buffer, source, readings.AsSpan(0, n));
            }
        }
        finally
        {
            foreach (var source in sources)
            {
                source.Dispose();
            }
        }

        string text = buffer.ToString();
        Console.Out.Write(text);
        Console.Out.Flush();

        if (outPath is not null)
        {
            File.WriteAllText(outPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.Out.WriteLine("Yazıldı: " + Path.GetFullPath(outPath));
        }

        return 0;
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string? ValueAfter(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

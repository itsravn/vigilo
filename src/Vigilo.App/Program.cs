namespace Vigilo.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--dump", StringComparer.OrdinalIgnoreCase))
        {
            return DumpCommand.Run(args);
        }

        if (args.Contains("--collect", StringComparer.OrdinalIgnoreCase))
        {
            return CollectCommand.Run(args);
        }

        if (args.Contains(Autostart.Argument, StringComparer.OrdinalIgnoreCase))
        {
            return Autostart.RunElevatedCommand(args);
        }

        // --selftest [dakika]: uygulamayı açar ve 30 sn sonra öz testi başlatır.
        // --cputest [dakika]: kısa test; yalnız panel kapalı CPU/RAM/disk (varsayılan 3 dk), panel adımları yok.
        int st = Array.FindIndex(args, a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase));
        int ct = Array.FindIndex(args, a => string.Equals(a, "--cputest", StringComparison.OrdinalIgnoreCase));
        if (st >= 0 || ct >= 0)
        {
            bool cpuOnly = st < 0;
            int at = cpuOnly ? ct : st;
            int minutes = at + 1 < args.Length && int.TryParse(args[at + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int m) && m is > 0 and <= 1440
                ? m
                : cpuOnly ? SelfTest.SelfTestRunner.DefaultCpuOnlyMinutes : SelfTest.SelfTestRunner.DefaultClosedMinutes;
            int expected = cpuOnly ? minutes + 1 : minutes + 3;
            // Isınma + ölçüm + panel aşamaları + tam ekran beklemesi için pay; aşılırsa bekçi testi kapatır.
            SelfTest.SelfTestWatchdog.Start(TimeSpan.FromMinutes(minutes + 12));
            SelfTest.SelfTestWatchdog.Step("Vigilo " + (cpuOnly ? "kısa CPU testi" : "öz test") + " başlatılıyor (~" + expected + " dk). Bu pencereyi kapatma; her 30 sn'de durum yazılacak.");
            // --no-nvml: tanı deneyi; ekran kartı okumasının CPU maliyetinin NVML'den gelip gelmediğini ölçmek için.
            bool noNvml = Array.Exists(args, a => string.Equals(a, "--no-nvml", StringComparison.OrdinalIgnoreCase));
            return TrayApp.Run(minutes, cpuOnly, noNvml);
        }

        return TrayApp.Run();
    }
}

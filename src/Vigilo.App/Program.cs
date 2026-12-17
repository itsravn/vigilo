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

        // --selftest [minutes]: starts the app and begins the self-test after 30 s.
        // --cputest [minutes]: short test; panel-closed CPU/RAM/disk only (default 3 min), no panel steps.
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
            // Headroom for warm-up + measurement + panel phases + waiting for fullscreen; if exceeded, the watchdog ends the test.
            SelfTest.SelfTestWatchdog.Start(TimeSpan.FromMinutes(minutes + 12));
            SelfTest.SelfTestWatchdog.Step("Vigilo " + (cpuOnly ? "kısa CPU testi" : "öz test") + " başlatılıyor (~" + expected + " dk). Bu pencereyi kapatma; her 30 sn'de durum yazılacak.");
            // --no-nvml: diagnostic experiment; measures whether the CPU cost of reading the GPU comes from NVML.
            bool noNvml = Array.Exists(args, a => string.Equals(a, "--no-nvml", StringComparison.OrdinalIgnoreCase));
            return TrayApp.Run(minutes, cpuOnly, noNvml);
        }

        return TrayApp.Run();
    }
}

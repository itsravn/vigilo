using System.Globalization;
using System.IO;
using System.Security.Principal;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;
using Vigilo.Storage;

namespace Vigilo.App;

/// <summary>
/// --collect: tepsi arayüzü gelene kadar (Faz 3) toplayıcıyı ve kaydı konsoldan çalıştırır.
/// Faz 2 kabul testi (24 saat kesintisiz çalışma, veritabanı &lt; 50 MB) ve PerfProbe ölçümü için kullanılır.
/// Kullanım: Vigilo.App.exe --collect [--db yol\vigilo.db]
/// </summary>
internal static class CollectCommand
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    public static int Run(string[] args)
    {
        NativeConsole.AttachToParentOrCreate();
        string dbPath = ValueAfter(args, "--db") ?? VigiloDatabase.DefaultPath;

        ProcessTuning.ApplyBackgroundMode();

        using var db = VigiloDatabase.Open(dbPath);
        var ring = RingBuffer.ForWindow(TimeSpan.FromMinutes(10), Tick);
        var writer = new BatchWriter(db);

        // Sıra önemli: storage önce kurulur, sampler sonra; kapanışta sampler önce durur, storage son flush'ı yapar.
        using var storage = new StorageWorker(writer, db, TimeProvider.System);
        using var sampler = new SamplerService(
            [
                new SourceRegistration(new LhmSource(LhmOptions.FastTier, IsElevated), Tick),
                new SourceRegistration(new PdhSource(), Tick),
                new SourceRegistration(new NetSource(), Tick),
            ],
            [ring, writer],
            TimeProvider.System,
            Tick);

        using var exit = new ManualResetEventSlim(false);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            exit.Set();
        };

        // Konsol penceresi kapatılır veya oturum kapanırsa CancelKeyPress gelmez; ProcessExit'te de son flush yapılır.
        EventHandler onExit = (_, _) =>
        {
            sampler.Stop();
            storage.Stop();
        };
        Console.CancelKeyPress += onCancel;
        AppDomain.CurrentDomain.ProcessExit += onExit;

        try
        {
            sampler.Start();
            storage.Start();
            Console.Out.WriteLine($"Vigilo toplayıcı çalışıyor. Veritabanı: {db.Path}");
            Console.Out.WriteLine($"Sensör: {sampler.Sensors.Count}, diske kaydedilen: {writer.RecordedSensorCount}. Durdurmak için Ctrl+C.");

            while (!exit.Wait(TimeSpan.FromMinutes(1)))
            {
                long size = DatabaseSize(db.Path);
                string? error = storage.LastError ?? sampler.LastError;
                Console.Out.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{DateTime.Now:HH:mm} | yazılan tik: {writer.WrittenTicks} | atılan: {writer.DroppedTicks} | hatalı: {writer.FailedTicks} | db: {size / 1024.0 / 1024.0:0.00} MB{(error is null ? "" : " | son hata: " + error)}"));
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            AppDomain.CurrentDomain.ProcessExit -= onExit;
            sampler.Stop();
            storage.Stop();
        }

        Console.Out.WriteLine("Durduruldu, kalan örnekler yazıldı.");
        return 0;
    }

    private static long DatabaseSize(string path)
    {
        long total = 0;
        foreach (string suffix in (string[])["", "-wal", "-shm"])
        {
            var file = new FileInfo(path + suffix);
            if (file.Exists)
            {
                total += file.Length;
            }
        }

        return total;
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

using System.Diagnostics;
using System.IO;

namespace Vigilo.App.SelfTest;

/// <summary>
/// --selftest için güvenlik ağı. Her adımı konsola ve %LOCALAPPDATA%\Vigilo\oz-test.log dosyasına yazar,
/// 30 sn'de bir "hâlâ çalışıyor" satırı basar ve UI iş parçacığının yanıt verip vermediğini söyler.
/// Test süre sınırını aşarsa son adımı yazıp süreci kapatır: test asla sessizce sonsuza kadar sürmez.
/// Ayrı bir iş parçacığında çalışır; UI veya sensör okuması takılsa bile çalışmaya devam eder.
/// </summary>
internal static class SelfTestWatchdog
{
    private static readonly Lock Gate = new();
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);
    private static string _step = "başlatılıyor";
    private static long _started;
    private static long _uiPing;
    private static string? _logPath;
    private static bool _console;
    private static volatile bool _done;

    public static string LogPath => _logPath ?? "";

    /// <summary>Konsola bağlanır (yoksa yeni konsol penceresi açar) ve bekçi iş parçacığını başlatır.</summary>
    public static void Start(TimeSpan deadline)
    {
        _console = NativeConsole.TryAttachParent() || NativeConsole.CreateOwn();
        _started = Stopwatch.GetTimestamp();
        _uiPing = _started;
        try
        {
            string dir = Path.GetDirectoryName(Core.Platform.AppSettings.DefaultPath)!;
            Directory.CreateDirectory(dir);
            _logPath = Path.Combine(dir, "oz-test.log");
            File.WriteAllText(_logPath, "", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logPath = null;
        }

        var thread = new Thread(() => Loop(deadline)) { Name = "Vigilo.SelfTestWatchdog", IsBackground = true };
        thread.Start();
    }

    /// <summary>Yeni adıma geçildiğini yazar.</summary>
    public static void Step(string message)
    {
        lock (Gate)
        {
            _step = message;
        }

        Write(message);
    }

    /// <summary>Adımı değiştirmeden bilgi satırı yazar.</summary>
    public static void Write(string message)
    {
        string line = DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + message;
        lock (Gate)
        {
            if (_console)
            {
                try
                {
                    Console.Out.WriteLine(line);
                }
                catch (IOException)
                {
                    _console = false;
                }
            }

            if (_logPath is not null)
            {
                try
                {
                    File.AppendAllText(_logPath, line + Environment.NewLine);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Günlük yazılamasa da konsol çıktısı sürer.
                }
            }
        }
    }

    /// <summary>Rapor gibi çok satırlı metni olduğu gibi yazar.</summary>
    public static void WriteBlock(string text)
    {
        lock (Gate)
        {
            if (_console)
            {
                try
                {
                    Console.Out.WriteLine();
                    Console.Out.Write(text);
                    Console.Out.WriteLine();
                }
                catch (IOException)
                {
                    _console = false;
                }
            }
        }
    }

    /// <summary>UI iş parçacığı bir zamanlayıcıyla düzenli çağırır; bekçi UI'nin donup donmadığını buradan anlar.</summary>
    public static void PingFromUi() => Interlocked.Exchange(ref _uiPing, Stopwatch.GetTimestamp());

    public static void Done() => _done = true;

    private static void Loop(TimeSpan deadline)
    {
        while (!_done)
        {
            Thread.Sleep(Heartbeat);
            if (_done)
            {
                return;
            }

            var elapsed = Stopwatch.GetElapsedTime(_started);
            var uiSilent = Stopwatch.GetElapsedTime(Interlocked.Read(ref _uiPing));
            string step;
            lock (Gate)
            {
                step = _step;
            }

            string ui = uiSilent > TimeSpan.FromSeconds(20)
                ? " · UYARI: arayüz " + (int)uiSilent.TotalSeconds + " sn'dir yanıt vermiyor"
                : "";
            Write("… çalışıyor (" + (int)elapsed.TotalMinutes + " dk " + elapsed.Seconds + " sn) · adım: " + step + ui);

            if (uiSilent > TimeSpan.FromMinutes(3))
            {
                Write("HATA: arayüz 3 dk'dır donuk. Takıldığı adım: " + step);
                Write("Bu satırları (ya da " + (_logPath ?? "oz-test.log") + " dosyasını) hata bildirimine ekle. Vigilo kapatılıyor.");
                Environment.Exit(4);
            }

            if (elapsed > deadline)
            {
                Write("HATA: öz test " + (int)deadline.TotalMinutes + " dk içinde bitmedi. Takıldığı adım: " + step + ui);
                Write("Bu satırları (ya da " + (_logPath ?? "oz-test.log") + " dosyasını) hata bildirimine ekle. Vigilo kapatılıyor.");
                Environment.Exit(3);
            }
        }
    }
}

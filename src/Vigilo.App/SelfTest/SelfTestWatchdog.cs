using System.Diagnostics;
using System.IO;

namespace Vigilo.App.SelfTest;

/// <summary>
/// Safety net for --selftest. Writes every step to the console and to %LOCALAPPDATA%\Vigilo\oz-test.log,
/// prints a "still running" line every 30 s and reports whether the UI thread is responding.
/// If the test exceeds its time limit it writes the last step and ends the process: the test never runs silently forever.
/// Runs on its own thread; keeps working even if the UI or a sensor read hangs.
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

    /// <summary>Attaches to the console (opens a new console window if there is none) and starts the watchdog thread.</summary>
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

    /// <summary>Logs that a new step has started.</summary>
    public static void Step(string message)
    {
        lock (Gate)
        {
            _step = message;
        }

        Write(message);
    }

    /// <summary>Writes an info line without changing the step.</summary>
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
                    // Console output continues even if the log cannot be written.
                }
            }
        }
    }

    /// <summary>Writes multi-line text, such as the report, as is.</summary>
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

    /// <summary>Called regularly by the UI thread from a timer; this is how the watchdog knows whether the UI is frozen.</summary>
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

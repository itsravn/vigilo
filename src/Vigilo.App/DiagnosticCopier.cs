using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;

namespace Vigilo.App;

/// <summary>
/// "Tanı verisini kopyala": son 10 dakikanın özetini ve en çok kaynak kullanan işlemleri panoya yazar.
/// İşlem ölçümü 1 sn sürdüğü için arka planda yapılır; pano UI (STA) iş parçacığında yazılır.
/// Metin yalnızca veri içerir; kullanıcı adı, bilgisayar adı ve hazır soru yoktur.
/// </summary>
internal sealed class DiagnosticCopier(Dispatcher dispatcher, RingBuffer ring, Func<DashboardLayout> layout, Func<string> access)
{
    private const int TopProcessCount = 5;
    private const int ClipboardAttempts = 3;
    private static readonly TimeSpan ProcessWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ClipboardRetry = TimeSpan.FromMilliseconds(150);

    // Yalnızca UI iş parçacığında okunur/yazılır.
    private readonly List<Action<bool>> _waiting = [];

    /// <summary>
    /// Kopyalamayı başlatır. Zaten sürüyorsa yeni bir ölçüm başlatmaz; <paramref name="completed"/> sürenin sonunda
    /// onunla birlikte çağrılır. UI iş parçacığından çağrılmalıdır.
    /// </summary>
    public void Start(Action<bool> completed)
    {
        _waiting.Add(completed);
        if (_waiting.Count > 1)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            string? text;
            try
            {
                text = BuildText();
            }
#pragma warning disable CA1031 // Tanı metni üretilemezse uygulama çökmemeli; kullanıcıya "Kopyalanamadı" gösterilir.
            catch (Exception)
#pragma warning restore CA1031
            {
                text = null;
            }

            dispatcher.BeginInvoke(() =>
            {
                if (text is null)
                {
                    Finish(false);
                }
                else
                {
                    SetClipboard(text, ClipboardAttempts);
                }
            });
        })
        {
            Name = "Vigilo.Diagnostics",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();
    }

    /// <summary>
    /// Pano başka bir uygulamada kısa süre kilitli olabilir. WPF zaten içeride birkaç kez dener; biz UI'yi
    /// uyutmadan, zamanlayıcıyla birkaç kez daha deneriz.
    /// </summary>
    private void SetClipboard(string text, int attemptsLeft)
    {
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            Finish(true);
        }
        catch (ExternalException) when (attemptsLeft > 1)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = ClipboardRetry };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                SetClipboard(text, attemptsLeft - 1);
            };
            timer.Start();
        }
        catch (ExternalException)
        {
            Finish(false);
        }
    }

    private void Finish(bool ok)
    {
        var callbacks = _waiting.ToArray();
        _waiting.Clear();
        foreach (var callback in callbacks)
        {
            callback(ok);
        }
    }

    private string BuildText()
    {
        var before = Snapshot();
        var clock = Stopwatch.StartNew();
        Thread.Sleep(ProcessWindow);
        var after = Snapshot();
        var top = ProcessRanking.Top(before, after, clock.Elapsed, Environment.ProcessorCount, TopProcessCount);

        var input = new DiagnosticInput
        {
            LocalTime = DateTime.Now,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            OsDescription = DiagnosticReport.OsName(Environment.OSVersion.Version),
            RamTotalGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024.0 / 1024.0 / 1024.0,
            AccessDescription = access(),
            AppVersion = DiagnosticReport.ShortVersion(
                typeof(DiagnosticCopier).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion),
            TopProcesses = top,
        };
        return DiagnosticReport.Build(input, layout(), ring);
    }

    private static List<ProcessSnapshot> Snapshot()
    {
        var processes = Process.GetProcesses();
        var list = new List<ProcessSnapshot>(processes.Length);
        foreach (var p in processes)
        {
            try
            {
                list.Add(new ProcessSnapshot(p.Id, p.ProcessName, p.TotalProcessorTime, p.WorkingSet64));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Erişim reddedilen (korumalı) veya bu arada kapanan işlem: atlanır.
            }
            finally
            {
                p.Dispose();
            }
        }

        return list;
    }
}

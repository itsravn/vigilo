using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;

namespace Vigilo.App;

/// <summary>
/// "Copy diagnostics": copies a summary of the last 10 minutes and the top resource-using processes to the clipboard.
/// Measuring processes takes 1 s, so it runs in the background; the clipboard is written on the UI (STA) thread.
/// The text contains data only; no user name, machine name or canned question.
/// </summary>
internal sealed class DiagnosticCopier(Dispatcher dispatcher, RingBuffer ring, Func<DashboardLayout> layout, Func<string> access)
{
    private const int TopProcessCount = 5;
    private const int ClipboardAttempts = 3;
    private static readonly TimeSpan ProcessWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ClipboardRetry = TimeSpan.FromMilliseconds(150);

    // Read/written only on the UI thread.
    private readonly List<Action<bool>> _waiting = [];

    /// <summary>
    /// Starts copying. If one is already running, no new measurement starts; <paramref name="completed"/> is called
    /// together with it when it finishes. Must be called from the UI thread.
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
#pragma warning disable CA1031 // If the diagnostic text cannot be built the app must not crash; the user sees "Kopyalanamadı" (copy failed).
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
    /// The clipboard can be locked briefly by another app. WPF already retries a few times internally; we retry a few
    /// more times with a timer, without blocking the UI.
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

    internal static List<ProcessSnapshot> Snapshot()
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
                // Access denied (protected) or a process that exited meanwhile: skipped.
            }
            finally
            {
                p.Dispose();
            }
        }

        return list;
    }
}

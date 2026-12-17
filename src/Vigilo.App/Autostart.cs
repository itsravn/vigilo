using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using Vigilo.Core.Platform;

namespace Vigilo.App;

internal enum AutostartResult
{
    Ok = 0,
    Cancelled,
    NotInstalled,
    Failed,
}

/// <summary>
/// "Start with Windows": creates/deletes the Task Scheduler task with schtasks. Because the task runs with highest
/// privileges:
/// <list type="bullet">
/// <item>It is only created for the exe under Program Files (a user-writable folder would be a privilege escalation hole).</item>
/// <item>If the app is not elevated it restarts itself through UAC with "--autostart on|off"; the elevated process
/// generates the task XML and writes it with a random name, using CreateNew, into the exe folder that only administrators can write. %TEMP% is not used.</item>
/// </list>
/// Only called from the menu; it has nothing to do with the sampling loop.
/// </summary>
internal static class Autostart
{
    public const string Argument = "--autostart";
    private const int ErrorCancelled = 1223;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("Uygulama yolu bulunamadı.");

    private static string[] ProtectedRoots =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    ];

    public static bool IsInstalledLocation => AutostartTask.IsTrustedLocation(ExePath, ProtectedRoots);

    /// <summary>True if the task exists and runs this exe (false if the app was moved).</summary>
    public static bool IsEnabled()
    {
        var (exit, output) = Schtasks(["/Query", "/TN", AutostartTask.TaskName, "/XML"], captureOutput: true);
        return exit == 0 && AutostartTask.CommandMatches(output, ExePath);
    }

    public static AutostartResult SetEnabled(bool enabled)
    {
        if (enabled && !IsInstalledLocation)
        {
            return AutostartResult.NotInstalled;
        }

        if (IsElevated())
        {
            return ApplyElevated(enabled) ? AutostartResult.Ok : AutostartResult.Failed;
        }

        var info = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = Argument + (enabled ? " on" : " off"), // constant text, no user input
        };
        try
        {
            using var process = Process.Start(info);
            if (process is null || !process.WaitForExit(Timeout))
            {
                return AutostartResult.Failed;
            }

            return process.ExitCode == 0 ? AutostartResult.Ok : AutostartResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return AutostartResult.Cancelled;
        }
    }

    /// <summary>Runs in the elevated copy started through UAC with "--autostart on|off".</summary>
    public static int RunElevatedCommand(string[] args)
    {
        int i = Array.FindIndex(args, a => string.Equals(a, Argument, StringComparison.OrdinalIgnoreCase));
        string? mode = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (!IsElevated() || mode is not ("on" or "off"))
        {
            return 2;
        }

        return ApplyElevated(mode == "on") ? 0 : 1;
    }

    private static bool ApplyElevated(bool enabled)
    {
        if (!enabled)
        {
            return Schtasks(["/Delete", "/TN", AutostartTask.TaskName, "/F"], captureOutput: false).Exit == 0;
        }

        string exe = ExePath;
        if (!AutostartTask.IsTrustedLocation(exe, ProtectedRoots))
        {
            return false;
        }

        string xmlPath = Path.Combine(Path.GetDirectoryName(exe)!, "autostart-" + Guid.NewGuid().ToString("N") + ".xml");
        bool created = false;
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var stream = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(Encoding.Unicode.GetPreamble());
                stream.Write(Encoding.Unicode.GetBytes(AutostartTask.BuildXml(exe, identity.Name)));
            }

            return Schtasks(["/Create", "/TN", AutostartTask.TaskName, "/XML", xmlPath, "/F"], captureOutput: false).Exit == 0;
        }
        catch (IOException)
        {
            return false;
        }
        finally
        {
            if (created)
            {
                File.Delete(xmlPath);
            }
        }
    }

    private static (int Exit, string Output) Schtasks(string[] arguments, bool captureOutput)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = captureOutput,
        };
        foreach (string a in arguments)
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info);
        if (process is null)
        {
            return (-1, "");
        }

        string output = captureOutput ? process.StandardOutput.ReadToEnd() : "";
        return process.WaitForExit(Timeout) ? (process.ExitCode, output) : (-1, output);
    }

    internal static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

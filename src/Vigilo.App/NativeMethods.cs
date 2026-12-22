using System.Runtime.InteropServices;

// Ensure all OS P/Invokes in Vigilo.App load strictly from System32 (prevents DLL sideloading when elevated).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Vigilo.App;

internal static partial class NativeMethods
{
    // SHQueryUserNotificationState: detects fullscreen games / presentations. No WMI or process scan needed.
    public const int QunsBusy = 2;
    public const int QunsRunningD3DFullScreen = 3;
    public const int QunsPresentationMode = 4;

    public const int SmCxSmIcon = 49;

    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwcpRound = 2;

    [LibraryImport("shell32.dll")]
    public static partial int SHQueryUserNotificationState(out int state);

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyIcon(nint icon);

    private const uint MsgFltAdd = 1;

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeWindowMessageFilter(uint message, uint dwFlag);

    /// <summary>
    /// Allows the non-elevated shell (explorer.exe) to deliver TaskbarCreated to an elevated Vigilo process
    /// across UIPI, so the tray icon is recreated after Explorer restarts or late taskbar startup.
    /// </summary>
    public static void AllowTaskbarCreatedMessage()
    {
        try
        {
            uint msg = RegisterWindowMessage("TaskbarCreated");
            if (msg != 0)
            {
                _ = ChangeWindowMessageFilter(msg, MsgFltAdd);
            }
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint CbSize;
        public uint DwTime;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Seconds since the last keyboard/mouse input. 0 if it cannot be read (user counts as present).</summary>
    public static double UserIdleSeconds()
    {
        var info = new LastInputInfo { CbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info))
        {
            return 0;
        }

        // Both are millisecond ticks; the uint difference stays correct across the 49.7-day wraparound.
        uint elapsed = unchecked((uint)Environment.TickCount - info.DwTime);
        return elapsed / 1000.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [LibraryImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint XInputGetState(uint userIndex, out XInputState state);

    private static readonly uint[] s_lastPackets = new uint[4];

    /// <summary>
    /// Whether any gamepad had input since the last call (the XInput packet number changed). False if no gamepad is
    /// connected or XInput is missing. Only called from the UI thread during health evaluation.
    /// </summary>
    public static bool GamepadUsedSinceLastCheck()
    {
        bool used = false;
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out var state) != 0)
                {
                    continue; // not connected
                }

                used |= s_lastPackets[i] != 0 && state.PacketNumber != s_lastPackets[i];
                s_lastPackets[i] = state.PacketNumber;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }

        return used;
    }

    public const uint GrGdiObjects = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("user32.dll")]
    public static partial uint GetGuiResources(nint process, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessIoCounters(nint process, out IoCounters counters);

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessMemoryCountersEx2
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [LibraryImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessMemoryInfo(nint process, ref ProcessMemoryCountersEx2 counters, uint size);

    /// <summary>
    /// Private working set (MB): Task Manager's "Memory" column. NaN before Windows 10 1809 or on error.
    /// </summary>
    public static double PrivateWorkingSetMb()
    {
        var counters = new ProcessMemoryCountersEx2 { Cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>() };
        return GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Cb) && counters.PrivateWorkingSetSize > 0
            ? counters.PrivateWorkingSetSize / 1024.0 / 1024.0
            : double.NaN;
    }

    /// <summary>Bytes the process has written so far (logical I/O writes); null if it cannot be read.</summary>
    public static ulong? WrittenBytes() =>
        GetProcessIoCounters(GetCurrentProcess(), out var c) ? c.WriteTransferCount : null;

    public static int GdiObjects() => (int)GetGuiResources(GetCurrentProcess(), GrGdiObjects);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>True when running on laptop battery power (ACLineStatus == 0). False on AC power or unknown.</summary>
    public static bool IsOnBattery()
    {
        try
        {
            return GetSystemPowerStatus(out var s) && s.AcLineStatus == 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Opens Windows Task Manager from System32 by full path (user-clicked action only).</summary>
    public static void OpenTaskManager()
    {
        try
        {
            string path = System.IO.Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = false,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException)
        {
        }
    }

    /// <summary>Opens a fixed HTTPS URL in the user's default browser (user-clicked action only).</summary>
    public static void OpenHttpsUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException)
        {
        }
    }

    /// <summary>True if a fullscreen app (game, presentation) is in the foreground.</summary>
    public static bool IsFullScreenAppRunning()
    {
        try
        {
            return SHQueryUserNotificationState(out int state) == 0
                && state is QunsBusy or QunsRunningD3DFullScreen or QunsPresentationMode;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(nint process, uint flags, char* buffer, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>
    /// File name of the foreground window's process (e.g. "game.exe"); called once at the start of a game session.
    /// The full path is not kept because it may contain the user name. Null if it cannot be read (protected process, desktop).
    /// </summary>
    public static unsafe string? ForegroundProcessName()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0 || GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == 0)
            {
                return null;
            }

            nint process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == 0)
            {
                return null;
            }

            try
            {
                char* buffer = stackalloc char[1024];
                uint size = 1024;
                if (!QueryFullProcessImageName(process, 0, buffer, ref size) || size == 0)
                {
                    return null;
                }

                string name = System.IO.Path.GetFileName(new string(buffer, 0, (int)size));
                return name.Length == 0 ? null : name;
            }
            finally
            {
                CloseHandle(process);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }
}

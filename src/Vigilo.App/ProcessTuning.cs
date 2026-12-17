using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vigilo.App;

/// <summary>Process rules from the plan: BelowNormal process priority, EcoQoS (Efficiency Mode) on Windows 11.</summary>
internal static partial class ProcessTuning
{
    private const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling
    private const uint PowerThrottlingCurrentVersion = 1;
    private const uint PowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    public static void ApplyBackgroundMode() => SetBackgroundMode(true);

    /// <summary>
    /// While the panel is open the user is interacting: like Windows does for foreground apps, efficiency mode and low
    /// priority are lifted, and restored when the panel closes. In efficiency mode the UI thread ran on efficiency cores
    /// at a low clock, which made the panel slow to open.
    /// </summary>
    public static void SetBackgroundMode(bool background)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = background ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;

            // EcoQoS: setting the ExecutionSpeed bit in ControlMask and in StateMask turns efficiency mode on;
            // clearing it in StateMask turns it off explicitly.
            var state = new PowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = background ? PowerThrottlingExecutionSpeed : 0,
            };
            _ = SetProcessInformation(
                self.Handle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
#pragma warning disable CA1031 // If the priority cannot be changed it just runs a little slower/faster; must not crash.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(
        nint process, int processInformationClass, ref PowerThrottlingState processInformation, uint size);
}

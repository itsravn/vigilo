using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vigilo.App;

/// <summary>Planın uygulama kuralları: süreç önceliği BelowNormal, Windows 11'de EcoQoS (Efficiency Mode).</summary>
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
    /// Panel açıkken kullanıcı etkileşimdedir: Windows'un ön plandaki uygulamalara yaptığı gibi verimlilik
    /// modu ve düşük öncelik kaldırılır, panel kapanınca geri konur. Verimlilik modunda arayüz iş parçacığı
    /// düşük saat hızında verimlilik çekirdeklerinde çalıştığı için panelin açılışı uzuyordu.
    /// </summary>
    public static void SetBackgroundMode(bool background)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = background ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;

            // EcoQoS: ExecutionSpeed bitini ControlMask'te açıp StateMask'te açmak verimlilik modunu açar,
            // StateMask'te kapatmak açıkça kapatır.
            var state = new PowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = background ? PowerThrottlingExecutionSpeed : 0,
            };
            _ = SetProcessInformation(
                self.Handle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
#pragma warning disable CA1031 // Öncelik değiştirilemezse yalnızca biraz yavaş/hızlı çalışır; çökmemeli.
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

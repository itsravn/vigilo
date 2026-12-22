using System.Runtime.InteropServices;

// Ensure all OS P/Invokes in Vigilo.Core (pdh.dll, iphlpapi.dll, kernel32.dll) load strictly from System32.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Vigilo.Core.Sensors;

/// <summary>pdh.dll P/Invoke definitions. Used only by PdhSource.</summary>
internal static partial class PdhNative
{
    public const uint ErrorSuccess = 0;
    public const uint PdhCstatusValidData = 0x0;
    public const uint PdhCstatusNewData = 0x1;
    public const uint PdhFmtDouble = 0x00000200;
    public const uint PdhFmtNoCap100 = 0x00008000;

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct FmtCounterValue
    {
        [FieldOffset(0)]
        public uint CStatus;

        [FieldOffset(8)]
        public double DoubleValue;
    }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(nint query, string fullCounterPath, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out FmtCounterValue value);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(nint query);
}

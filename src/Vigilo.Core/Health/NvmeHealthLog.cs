using System.Buffers.Binary;

namespace Vigilo.Core.Health;

/// <summary>
/// Parsing of the standard NVMe pages (NVM Express Base Specification):
/// - SMART / Health Information log page (02h): bytes 1–2 composite temperature (Kelvin), 3 available spare (%),
///   4 spare threshold (%), 5 percentage used (%, up to 255).
/// - Identify Controller (CNS 01h): bytes 266–267 WCTEMP (warning temperature, Kelvin; 0 = not reported).
/// Same fields for every vendor; no vendor-specific attributes.
/// </summary>
public static class NvmeHealthLog
{
    public const int LogSize = 512;
    public const int IdentifySize = 4096;

    public static DiskSnapshot Parse(string key, string name, ReadOnlySpan<byte> log, ReadOnlySpan<byte> identify)
    {
        if (log.Length < 6)
        {
            return new DiskSnapshot(key, name, float.NaN, float.NaN, float.NaN, float.NaN);
        }

        float temp = Celsius(BinaryPrimitives.ReadUInt16LittleEndian(log[1..]));
        float warning = identify.Length >= 268 ? Celsius(BinaryPrimitives.ReadUInt16LittleEndian(identify[266..])) : float.NaN;
        return new DiskSnapshot(key, name, log[5], log[3], log[4], temp, warning);
    }

    private static float Celsius(ushort kelvin) => kelvin == 0 ? float.NaN : kelvin - 273f;
}

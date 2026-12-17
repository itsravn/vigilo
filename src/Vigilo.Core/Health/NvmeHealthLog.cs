using System.Buffers.Binary;

namespace Vigilo.Core.Health;

/// <summary>
/// NVMe standart sayfalarının ayrıştırılması (NVM Express Base Specification):
/// - SMART / Health Information log sayfası (02h): bayt 1–2 bileşik sıcaklık (Kelvin), 3 yedek alan (%),
///   4 yedek alan eşiği (%), 5 ömür tüketimi (%, 255'e kadar).
/// - Identify Controller (CNS 01h): bayt 266–267 WCTEMP (uyarı sıcaklığı, Kelvin; 0 = bildirilmiyor).
/// Tüm üreticilerde aynı alanlar; satıcıya özel öznitelik yok.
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

using System.Globalization;

namespace Vigilo.Core.Sensors;

/// <summary>Produces the --dump output: source status and sensor table.</summary>
public static class DumpReport
{
    private const string Missing = "—";

    public static void WriteSource(TextWriter writer, ISensorSource source, ReadOnlySpan<SensorReading> readings)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(source);

        writer.Write("== ");
        writer.Write(source.Name);
        writer.Write(" | durum: ");
        writer.Write(StatusText(source.Status));
        writer.Write(" | sensör: ");
        writer.WriteLine(source.Sensors.Count.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(source.StatusDetail))
        {
            writer.Write("   ");
            writer.WriteLine(source.StatusDetail);
        }

        string? lastHardware = null;
        var sensors = source.Sensors;
        for (int i = 0; i < sensors.Count; i++)
        {
            var info = sensors[i];
            if (!string.Equals(info.HardwareName, lastHardware, StringComparison.Ordinal))
            {
                writer.Write("-- [");
                writer.Write(info.Hardware.ToString());
                writer.Write("] ");
                writer.WriteLine(info.HardwareName);
                lastHardware = info.HardwareName;
            }

            var value = i < readings.Length ? readings[i] : SensorReading.Unavailable;
            writer.Write("   ");
            writer.Write(info.Kind.ToString().PadRight(12));
            writer.Write(info.Name.PadRight(32));
            writer.Write(FormatValue(value, info.Unit).PadLeft(14));
            writer.Write("  ");
            writer.WriteLine(info.Id);
        }

        writer.WriteLine();
    }

    public static string FormatValue(SensorReading reading, string unit)
    {
        if (!reading.IsAvailable)
        {
            return Missing;
        }

        string number = reading.Value.ToString("0.0", CultureInfo.InvariantCulture);
        return unit.Length == 0 ? number : number + " " + unit;
    }

    public static string StatusText(SourceStatus status) => status switch
    {
        SourceStatus.Full => "tam",
        SourceStatus.Limited => "sınırlı mod",
        SourceStatus.Unavailable => "kullanılamıyor",
        _ => "kapalı",
    };
}

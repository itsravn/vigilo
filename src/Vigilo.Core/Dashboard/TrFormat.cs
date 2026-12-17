using System.Globalization;

namespace Vigilo.Core.Dashboard;

/// <summary>
/// Turkish number format (decimal comma, dot as thousands separator). The app runs with InvariantGlobalization,
/// so there is no tr-TR culture data; the format is applied here by hand.
/// </summary>
public static class TrFormat
{
    public const string Missing = "–";

    public static string Number(double value, int decimals)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return Missing;
        }

        // When -0.3 rounds to zero .NET writes "-0"; the screen should show "0".
        value = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        if (value == 0)
        {
            value = 0;
        }

        string invariant = value.ToString("N" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        // "1,920.5" → "1.920,5"
        var chars = invariant.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                ',' => '.',
                '.' => ',',
                _ => chars[i],
            };
        }

        return new string(chars);
    }

    /// <summary>0–1 decimals depending on magnitude: 6,1 below 10; otherwise 14 / 164.</summary>
    public static string Compact(double value) =>
        double.IsNaN(value) ? Missing : Number(value, Math.Abs(Math.Round(value, 1, MidpointRounding.AwayFromZero)) < 10 ? 1 : 0);

    /// <summary>Percentage: "%18".</summary>
    public static string Percent(double value, int decimals = 0) => double.IsNaN(value) ? Missing : "%" + Number(value, decimals);

    private static readonly string[] Months = ["Oca", "Şub", "Mar", "Nis", "May", "Haz", "Tem", "Ağu", "Eyl", "Eki", "Kas", "Ara"];

    /// <summary>Short date in local time: "17 Ara 21:04".</summary>
    public static string DateTime(long unixSeconds, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var t = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unixSeconds), zone);
        return t.Day.ToString(CultureInfo.InvariantCulture) + " " + Months[t.Month - 1] + " "
            + t.Hour.ToString("00", CultureInfo.InvariantCulture) + ":" + t.Minute.ToString("00", CultureInfo.InvariantCulture);
    }
}

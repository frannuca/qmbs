using System.Globalization;

namespace Qmbs.Core.Time;

/// <summary>A tenor such as "3M", "2Y", "18M" expressed in years (months / 12).</summary>
public static class Tenor
{
    public static double ToYears(string tenor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenor);
        string t = tenor.Trim().ToUpperInvariant();
        char unit = t[^1];
        if (!double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n <= 0)
            throw new FormatException($"Invalid tenor '{tenor}'.");
        return unit switch
        {
            'D' => n / 365.0,
            'W' => 7.0 * n / 365.0,
            'M' => n / 12.0,
            'Y' => n,
            _ => throw new FormatException($"Invalid tenor unit in '{tenor}'. Use D, W, M or Y."),
        };
    }
}

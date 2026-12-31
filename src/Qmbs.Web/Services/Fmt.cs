using System.Globalization;

namespace Qmbs.Web.Services;

/// <summary>Number formatting in desk conventions.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Num(double? v, int decimals = 2) => v is double x && double.IsFinite(x) ? x.ToString("N" + decimals, Inv) : "–";

    /// <summary>Decimal rate as a percentage: 0.0525 → "5.25%".</summary>
    public static string Pct(double? v, int decimals = 2) => v is double x && double.IsFinite(x) ? (x * 100).ToString("F" + decimals, Inv) + "%" : "–";

    /// <summary>Decimal rate in basis points: 0.0042 → "42".</summary>
    public static string Bp(double? v, int decimals = 0) => v is double x && double.IsFinite(x) ? (x * 1e4).ToString("F" + decimals, Inv) : "–";

    public static string Signed(double? v, int decimals = 2) => v is double x && double.IsFinite(x) ? (x >= 0 ? "+" : "") + x.ToString("N" + decimals, Inv) : "–";

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Inv) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", Inv) + " MB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0", Inv) + " KB",
        _ => bytes.ToString(Inv) + " B",
    };

    public static string Money(double? value) => Compact(value, false);
    public static string SignedMoney(double? value) => Compact(value, true);
    public static string MoneyAxis(double value) => Money(value);

    private static string Compact(double? value, bool signed)
    {
        if (value is not double x || !double.IsFinite(x)) return "–";
        double magnitude = Math.Abs(x);
        int unit = 0;
        // Promote after rounding too, so 999,999 reads 1.00M instead of 1000.00K.
        while (unit < 3 && Math.Round(magnitude, 2, MidpointRounding.AwayFromZero) >= 1000)
        {
            magnitude /= 1000;
            unit++;
        }
        double rounded = Math.Round(magnitude, 2, MidpointRounding.AwayFromZero);
        string sign = rounded == 0 ? "" : x < 0 ? "-" : signed ? "+" : "";
        string suffix = unit switch { 1 => "K", 2 => "M", 3 => "B", _ => "" };
        return sign + rounded.ToString("F2", Inv) + suffix;
    }

    /// <summary>
    /// Price in 32nds as quoted for agency MBS: 100.515625 → "100-16+" (16.5/32). A trailing "+" is half a 32nd and a
    /// trailing digit is eighths of a 32nd.
    /// </summary>
    public static string Ticks(double? v)
    {
        if (v is not double x || !double.IsFinite(x)) return "–";
        bool negative = x < 0;
        x = Math.Abs(x);
        double eighths = Math.Round(x * 256);
        long handle = (long)(eighths / 256);
        double rem = eighths - handle * 256;
        int ticks = (int)(rem / 8), frac = (int)(rem % 8);
        string tail = frac switch { 0 => "", 4 => "+", _ => frac.ToString(Inv) };
        return $"{(negative ? "-" : "")}{handle}-{ticks:D2}{tail}";
    }

    public static string Months(int m) => m % 12 == 0 ? $"{m / 12}y" : $"{m}m";

    /// <summary>Parses "1, 2.5, 3" into numbers; invalid entries are skipped.</summary>
    public static List<double> ParseList(string? text) =>
        (text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.TryParse(s, NumberStyles.Float, Inv, out double d) ? (double?)d : null)
            .Where(d => d is not null).Select(d => d!.Value).ToList();

    /// <summary>Inclusive range FROM:TO:STEP, or a plain list.</summary>
    public static List<double> ParseRange(string? text)
    {
        var parts = (text ?? "").Split(':');
        if (parts.Length == 3 && double.TryParse(parts[0], NumberStyles.Float, Inv, out double a)
            && double.TryParse(parts[1], NumberStyles.Float, Inv, out double b)
            && double.TryParse(parts[2], NumberStyles.Float, Inv, out double s) && s > 0 && b >= a)
        {
            var list = new List<double>();
            for (int i = 0; a + i * s <= b + 1e-9 && i < 500; i++) list.Add(Math.Round(a + i * s, 10));
            return list;
        }
        return ParseList(text);
    }
}

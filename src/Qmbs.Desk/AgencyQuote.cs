using System.Globalization;

namespace Qmbs.Desk;

/// <summary>Price per 100 face. A tick is 1/32 and its optional suffix is in eighths of a tick.</summary>
public static class AgencyQuote
{
    public static bool TryParse(string text, out double price)
    {
        price = 0;
        text = text.Trim();
        int dash = text.IndexOf('-');
        if (dash < 0)
            return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out price)
                && double.IsFinite(price) && price > 0;

        var ticks = text.AsSpan(dash + 1);
        if (ticks.Length is not (2 or 3) ||
            !int.TryParse(text.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out int handle) ||
            !int.TryParse(ticks[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int whole) || whole > 31)
            return false;
        int eighths = ticks.Length == 2 ? 0 : ticks[2] == '+' ? 4 : ticks[2] - '0';
        if (eighths is < 0 or > 7) return false;
        price = handle + whole / 32d + eighths / 256d;
        return price > 0;
    }
}

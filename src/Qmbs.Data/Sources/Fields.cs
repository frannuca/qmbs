using System.Globalization;

namespace Qmbs.Data.Sources;

/// <summary>
/// Typed access to one pipe-delimited record. Empty fields and the agencies' "not available" sentinels map to null.
/// </summary>
internal readonly struct Fields
{
    private readonly string[] _values;

    public Fields(string line, int minimumCount, string layout)
    {
        _values = line.Split('|');
        if (_values.Length < minimumCount)
            throw new FormatException($"{layout}: expected at least {minimumCount} fields, found {_values.Length}.");
    }

    /// <summary>The trimmed field, or null when blank or beyond the end of the record (optional trailing fields).</summary>
    public string? Text(int i)
    {
        if (i >= _values.Length) return null;
        var s = _values[i].Trim();
        return s.Length == 0 ? null : s;
    }

    public string Required(int i, string name) => Text(i) ?? throw new FormatException($"Missing {name} (field {i + 1}).");

    public double? Number(int i, double? missingSentinel = null)
    {
        var s = Text(i);
        if (s is null) return null;
        double v = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        return missingSentinel is double m && v == m ? null : v;
    }

    public int? Integer(int i, int? missingSentinel = null)
    {
        var s = Text(i);
        if (s is null) return null;
        int v = int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return missingSentinel is int m && v == m ? null : v;
    }

    /// <summary>A rate published in percent, returned as a decimal.</summary>
    public double? Rate(int i) => Number(i) / 100.0;

    public int? YyyyMm(int i) => Text(i) is { } s ? YearMonth.ParseYyyyMm(s) : null;

    public int? MmYyyy(int i) => Text(i) is { } s ? YearMonth.ParseMmYyyy(s) : null;

    /// <summary>The year-month of a ccyymmdd (or ccyymm) date; null when blank or all zeros.</summary>
    public int? YyyyMmFromDate(int i) => Text(i) is { } s && s.Trim('0').Length > 0
        ? YearMonth.ParseYyyyMm(s.Length >= 6 ? s.AsSpan(0, 6) : s)
        : null;

    /// <summary>
    /// A number published with a fixed number of decimals (layout "13.2", "2.3"): taken as written when it contains a
    /// decimal point, otherwise the decimals are implied (<c>06500</c> with 3 decimals = 6.5).
    /// </summary>
    public double? Implied(int i, int decimals)
    {
        var s = Text(i);
        if (s is null) return null;
        double v = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        return s.Contains('.') ? v : v / Math.Pow(10, decimals);
    }

    /// <summary>Delinquency status: months past due, 999 for REO acquisition ("RA"), null when unknown ("XX", blank).</summary>
    public int? Delinquency(int i) => Text(i) switch
    {
        null or "XX" or "X" => null,
        "RA" => 999,
        var s => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
    };
}

/// <summary>Shared logic for monthly balances, including the masked first months.</summary>
internal static class Balances
{
    /// <summary>
    /// Returns the balance to store and whether it was reported. Agencies leave the current UPB blank (Fannie Mae) or
    /// zero (Freddie Mac) for roughly the first six months; an active loan cannot have a zero balance, so in that case
    /// the scheduled balance is used. Terminated loans (zero balance code present) keep the reported value, or 0.
    /// </summary>
    public static (double Upb, bool Reported) Resolve(double? reported, string? zeroBalanceCode, LoanTerms? terms,
        int? remainingMonths, int? loanAge, string loanId)
    {
        if (zeroBalanceCode is not null) return (reported ?? 0, reported is not null);
        if (reported is double r && r > 0) return (r, true);
        if (terms is not { } t)
            throw new FormatException($"Balance of {loanId} is masked and its origination record is unknown; import the origination file first.");
        int paid = remainingMonths is int rem ? t.OriginalTerm - rem : loanAge ?? 0;
        return (Amortization.ScheduledBalance(t.OriginalUpb, t.OriginalRate, t.OriginalTerm, paid), false);
    }
}

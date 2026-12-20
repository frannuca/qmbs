using System.Globalization;

namespace Qmbs.Data;

/// <summary>Agency codes used as the prefix of every stored loan id.</summary>
public static class Agencies
{
    /// <summary>Freddie Mac (Single-Family Loan-Level Dataset).</summary>
    public const string Freddie = "FRE";

    /// <summary>Fannie Mae (Single-Family Loan Performance Data).</summary>
    public const string Fannie = "FNM";

    /// <summary>Ginnie Mae (MBS single-family loan-level monthly disclosure).</summary>
    public const string Ginnie = "GNM";

    public static IReadOnlyList<string> All { get; } = [Freddie, Fannie, Ginnie];

    public static string LoanId(string agency, string sourceId) => $"{agency}:{sourceId.Trim()}";

    public static string Normalize(string agency) => agency.Trim().ToUpperInvariant() switch
    {
        "FRE" or "FREDDIE" or "FHLMC" => Freddie,
        "FNM" or "FANNIE" or "FNMA" => Fannie,
        "GNM" or "GINNIE" or "GNMA" => Ginnie,
        var other => throw new ArgumentException($"Unknown agency '{other}'. Use FRE, FNM or GNM."),
    };

    public static string Name(string agency) => Normalize(agency) switch
    {
        Freddie => "Freddie Mac",
        Fannie => "Fannie Mae",
        _ => "Ginnie Mae",
    };

    /// <summary>Investor payment delay of the agency's pools: UMBS for the GSEs, Ginnie Mae II for Ginnie Mae.</summary>
    public static int PaymentDelayDays(string? agency) =>
        agency is not null && Normalize(agency) == Ginnie ? Qmbs.Instruments.PaymentDelays.GinnieII : Qmbs.Instruments.PaymentDelays.Umbs;
}

/// <summary>
/// Static, origination-time attributes of one loan. Rates are decimals (0.065 = 6.5%); LTV, CLTV, DTI and MI are in
/// percent as published by the agencies. Dates are year-months (yyyymm, see <see cref="YearMonth"/>).
/// </summary>
public sealed record LoanRecord(
    string LoanId, string Agency, int FirstPayment, int? OriginationDate, int? Maturity,
    double OriginalUpb, double OriginalRate, int OriginalTerm,
    double? Ltv, double? Cltv, double? Dti, int? CreditScore, int? Borrowers, string? FirstTimeBuyer,
    string? Purpose, string? Occupancy, string? PropertyType, int? Units, string? Channel,
    string? State, string? Zip3, string? Msa, double? MiPercent, string? Amortization, string? InterestOnly,
    string? Seller, string? Servicer);

/// <summary>
/// One monthly performance observation. <see cref="Upb"/> is always populated: when the agency masks the balance
/// (both agencies hide it for the first six months) it is replaced by the scheduled amortized balance and
/// <see cref="UpbReported"/> is false. <see cref="Delinquency"/> is months past due, 999 for REO acquisition, null if unknown.
/// </summary>
public sealed record LoanMonthRecord(
    string LoanId, int Period, double Upb, bool UpbReported, double Rate, int? LoanAge, int? RemainingMonths,
    int? Delinquency, string? ModificationFlag, string? ZeroBalanceCode, int? ZeroBalanceDate, double? RemovalUpb);

/// <summary>The origination terms needed to estimate a masked balance.</summary>
public readonly record struct LoanTerms(double OriginalUpb, double OriginalRate, int OriginalTerm);

/// <summary>Zero balance codes shared by both agencies' disclosure files.</summary>
public static class ZeroBalanceCodes
{
    /// <summary>Prepaid in full or matured: the voluntary payoff that drives prepayment speeds.</summary>
    public const string Prepaid = "01";

    public static bool IsVoluntary(string? code) => code == Prepaid;
}

/// <summary>Year-month periods stored as integers yyyymm (e.g. 202406), which sort and compare naturally.</summary>
public static class YearMonth
{
    public static int Of(int year, int month)
    {
        if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be 1–12.");
        return year * 100 + month;
    }

    public static int Of(DateOnly date) => Of(date.Year, date.Month);

    public static int Year(int ym) => ym / 100;

    public static int Month(int ym) => ym % 100;

    public static int AddMonths(int ym, int months)
    {
        int index = Year(ym) * 12 + Month(ym) - 1 + months;
        return Of(index / 12, index % 12 + 1);
    }

    public static int MonthsBetween(int from, int to) => (Year(to) - Year(from)) * 12 + Month(to) - Month(from);

    public static DateOnly FirstDay(int ym) => new(Year(ym), Month(ym), 1);

    /// <summary>Parses "yyyymm" (Freddie Mac layout).</summary>
    public static int ParseYyyyMm(ReadOnlySpan<char> s) =>
        s.Length == 6 ? Of(int.Parse(s[..4], CultureInfo.InvariantCulture), int.Parse(s[4..], CultureInfo.InvariantCulture))
            : throw new FormatException($"Expected yyyymm, got '{s}'.");

    /// <summary>Parses "mmyyyy" (Fannie Mae layout).</summary>
    public static int ParseMmYyyy(ReadOnlySpan<char> s) =>
        s.Length == 6 ? Of(int.Parse(s[2..], CultureInfo.InvariantCulture), int.Parse(s[..2], CultureInfo.InvariantCulture))
            : throw new FormatException($"Expected mmyyyy, got '{s}'.");

    /// <summary>Parses user input: "2024-06", "202406" or "2024-06-28".</summary>
    public static int Parse(string s)
    {
        s = s.Trim();
        if (s.Length == 6 && s.All(char.IsAsciiDigit)) return ParseYyyyMm(s);
        if (s.Length == 7 && s[4] == '-') return Of(int.Parse(s[..4], CultureInfo.InvariantCulture), int.Parse(s[5..], CultureInfo.InvariantCulture));
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return Of(d);
        throw new FormatException($"Cannot parse year-month '{s}'. Use yyyy-mm or yyyymm.");
    }

    public static string Format(int ym) => $"{Year(ym):D4}-{Month(ym):D2}";
}

/// <summary>Level-payment amortization used to fill masked balances and to split scheduled from unscheduled principal.</summary>
public static class Amortization
{
    /// <summary>Balance after <paramref name="paymentsMade"/> scheduled payments of a level-pay loan.</summary>
    public static double ScheduledBalance(double originalBalance, double annualRate, int term, int paymentsMade)
    {
        if (paymentsMade <= 0) return originalBalance;
        if (paymentsMade >= term) return 0;
        double i = annualRate / 12.0;
        if (i <= 0) return originalBalance * (term - paymentsMade) / term;
        double growthN = Math.Pow(1 + i, term), growthK = Math.Pow(1 + i, paymentsMade);
        return originalBalance * (growthN - growthK) / (growthN - 1);
    }

    /// <summary>Scheduled principal due this month on <paramref name="balance"/> with <paramref name="remaining"/> payments left.</summary>
    public static double ScheduledPrincipal(double balance, double annualRate, int remaining)
    {
        if (balance <= 0) return 0;
        if (remaining <= 1) return balance;
        double i = annualRate / 12.0;
        if (i <= 0) return balance / remaining;
        double payment = balance * i / (1 - Math.Pow(1 + i, -remaining));
        return Math.Min(balance, payment - balance * i);
    }
}

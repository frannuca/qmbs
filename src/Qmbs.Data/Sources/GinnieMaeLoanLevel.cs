using System.Globalization;

namespace Qmbs.Data.Sources;

/// <summary>
/// Parser for Ginnie Mae's MBS single-family loan-level monthly portfolio disclosure, layout version 2.0
/// (<c>llmon_YYYYMM.zip</c>, from the July 2026 reporting period; free Disclosure Data Download account at
/// ginniemae.gov). The file is pipe-delimited: one <c>HH</c> header, one <c>LL</c> record per loan in a Ginnie Mae
/// pool that month, one <c>TT</c> trailer. Unlike the GSE datasets it is a monthly snapshot rather than a loan history,
/// so a loan's history is built by importing consecutive months; a loan leaving its pool is reported once more with
/// the liquidation flag and a removal reason. Positions follow the published "MBS Loan Level Disclosure File
/// Layout" (data element LL-n is field n − 1). The older fixed-width layouts (<c>llmon1_</c>/<c>llmon2_</c>) are not read.
/// </summary>
public static class GinnieMaeLoanLevel
{
    /// <summary>0-based positions in the <c>LL</c> record (LL-n → n − 1).</summary>
    public static class Layout
    {
        public const int RecordType = 0, Cusip = 1, PoolId = 2, PoolIndicator = 3, PoolType = 4, PoolIssueDate = 5,
            SequenceNumber = 6, IssuerId = 7, InsuringAgency = 8, LoanPurpose = 9, RefinanceType = 10, FirstPaymentDate = 11,
            MaturityDate = 12, InterestRate = 13, OriginalUpb = 14, UpbAtIssuance = 15, Upb = 16, OriginalTerm = 17, LoanAge = 18,
            RemainingMonths = 19, MonthsDelinquent = 20, MonthsPrepaid = 21, GrossMargin = 22, Ltv = 23, Cltv = 24, Dti = 25,
            CreditScore = 26, DownPaymentAssistance = 27, BuyDown = 28, UpfrontMip = 29, AnnualMip = 30, Borrowers = 31,
            FirstTimeBuyer = 32, Units = 33, State = 34, Msa = 35, OriginationType = 36, LiquidationFlag = 37,
            RemovalReason = 38, AsOfDate = 39, OriginationDate = 40, SellerIssuerId = 41, IndexType = 42;

        public const int MinimumFields = 40;
    }

    /// <summary>Removal reasons (LL-39) of a liquidated loan.</summary>
    public static class RemovalReasons
    {
        public const int MortgagorPayoff = 1, DelinquentBuyout = 2, Foreclosure = 3, LossMitigation = 4, Substitution = 5,
            Other = 6, SpecialAssistance = 7;
    }

    /// <summary>
    /// The zero balance code stored for a removal reason: a mortgagor payoff is the voluntary prepayment
    /// (<see cref="ZeroBalanceCodes.Prepaid"/>); every other removal is stored as <c>G</c> + reason and counts as involuntary.
    /// </summary>
    public static string ZeroBalanceCode(int removalReason) =>
        removalReason == RemovalReasons.MortgagorPayoff ? ZeroBalanceCodes.Prepaid : "G" + removalReason.ToString(CultureInfo.InvariantCulture);

    /// <summary>True for a v2.0 file: the first line is an <c>HH</c> header (or, for a fragment, an <c>LL</c> record).</summary>
    public static bool IsSupportedFirstLine(string? line) =>
        line is not null && (line.StartsWith("HH|", StringComparison.Ordinal) || line.StartsWith("LL|", StringComparison.Ordinal));

    /// <summary>True when the header marks a monthly portfolio file (file type <c>MO</c>).</summary>
    public static bool IsMonthlyPortfolioHeader(string? line) =>
        line is not null && line.StartsWith("HH|", StringComparison.Ordinal) && line.Split('|') is { Length: >= 3 } f && f[2].Trim() == "MO";

    /// <summary>Reporting period (yyyymm) of an <c>HH</c> header line.</summary>
    public static int HeaderPeriod(string line)
    {
        var f = new Fields(line, 2, "Ginnie Mae header");
        return f.YyyyMm(1) ?? throw new FormatException("Header without reporting period.");
    }

    /// <summary>Parses an <c>LL</c> record into the (repeated) origination record and the monthly observation.</summary>
    /// <param name="reportingPeriod">Period from the file header, used when the record's as-of date is blank.</param>
    public static (LoanRecord Loan, LoanMonthRecord Month) Parse(string line, int? reportingPeriod = null)
    {
        var f = new Fields(line, Layout.MinimumFields, "Ginnie Mae loan level");
        if (f.Text(Layout.RecordType) != "LL") throw new FormatException($"Not an LL record: '{f.Text(Layout.RecordType)}'.");
        string pool = f.Required(Layout.PoolId, "pool id");
        string loanId = Agencies.LoanId(Agencies.Ginnie, $"{pool}-{f.Required(Layout.SequenceNumber, "disclosure sequence number")}");
        double rate = f.Implied(Layout.InterestRate, 3) is double pct ? pct / 100.0 : throw new FormatException("Missing loan interest rate.");
        double originalUpb = f.Implied(Layout.OriginalUpb, 2) ?? throw new FormatException("Missing original principal balance.");
        int term = f.Integer(Layout.OriginalTerm) ?? throw new FormatException("Missing original loan term.");
        int? purposeCode = f.Integer(Layout.LoanPurpose);

        var loan = new LoanRecord(
            LoanId: loanId,
            Agency: Agencies.Ginnie,
            FirstPayment: f.YyyyMmFromDate(Layout.FirstPaymentDate) ?? throw new FormatException("Missing first payment date."),
            OriginationDate: f.YyyyMmFromDate(Layout.OriginationDate),
            Maturity: f.YyyyMmFromDate(Layout.MaturityDate),
            OriginalUpb: originalUpb,
            OriginalRate: rate,
            OriginalTerm: term,
            Ltv: Positive(f.Implied(Layout.Ltv, 2)), Cltv: Positive(f.Implied(Layout.Cltv, 2)), Dti: Positive(f.Implied(Layout.Dti, 2)),
            CreditScore: f.Integer(Layout.CreditScore) is int fico and > 0 ? fico : null,
            Borrowers: f.Integer(Layout.Borrowers) is int b and > 0 ? b : null,
            FirstTimeBuyer: f.Text(Layout.FirstTimeBuyer),
            Purpose: Purpose(purposeCode),
            Occupancy: null,
            PropertyType: null,
            Units: f.Integer(Layout.Units) is int u and > 0 ? u : null,
            Channel: f.Text(Layout.OriginationType) switch { "1" => "B", "2" => "C", "3" => "R", _ => null },
            State: f.Text(Layout.State),
            Zip3: null,
            Msa: f.Text(Layout.Msa) is { } msa && msa.Trim('0').Length > 0 ? msa : null,
            MiPercent: f.Implied(Layout.AnnualMip, 3),
            Amortization: f.Text(Layout.IndexType) is null ? "FRM" : "ARM",
            InterestOnly: null,
            Seller: f.Text(Layout.SellerIssuerId),
            Servicer: f.Text(Layout.IssuerId));

        int period = f.YyyyMm(Layout.AsOfDate) ?? reportingPeriod ?? throw new FormatException("Missing as-of date.");
        bool liquidated = f.Text(Layout.LiquidationFlag) == "Y";
        double? reported = f.Implied(Layout.Upb, 2);
        string? zbc = liquidated ? ZeroBalanceCode(f.Integer(Layout.RemovalReason) ?? RemovalReasons.Other) : null;
        int? remaining = f.Integer(Layout.RemainingMonths);
        int? age = f.Integer(Layout.LoanAge);
        var (upb, isReported) = liquidated
            ? (0.0, true)
            : Balances.Resolve(reported, null, new LoanTerms(originalUpb, rate, term), remaining, age, loanId);
        var month = new LoanMonthRecord(loanId, period, upb, isReported, rate, age, remaining,
            Delinquency: f.Integer(Layout.MonthsDelinquent) ?? 0,
            ModificationFlag: purposeCode is 3 or 4 ? "Y" : null,
            ZeroBalanceCode: zbc,
            ZeroBalanceDate: liquidated ? period : null,
            RemovalUpb: liquidated && reported > 0 ? reported : null);
        return (loan, month);
    }

    /// <summary>LL-10 loan purpose in the GSE letters where they exist: P purchase, R refinance, M modification, L re-performing.</summary>
    private static string? Purpose(int? code) => code switch
    {
        1 => "P",
        2 => "R",
        3 or 4 => "M",
        5 => "L",
        _ => null,
    };

    private static double? Positive(double? v) => v > 0 ? v : null;
}

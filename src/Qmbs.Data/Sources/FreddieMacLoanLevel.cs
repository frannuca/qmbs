namespace Qmbs.Data.Sources;

/// <summary>
/// Parser for the Freddie Mac Single-Family Loan-Level Dataset (free registration at freddiemac.com/research/datasets).
/// Two pipe-delimited files without headers per vintage: origination ("orig_YYYYQn.txt")
/// and monthly servicing ("perf_YYYYQn.txt"). Field positions follow the
/// published "File Layout &amp; Data Dictionary"; only fields the pricer uses are mapped, so additions appended by
/// Freddie Mac at the end of a record do not break parsing.
/// </summary>
public static class FreddieMacLoanLevel
{
    /// <summary>0-based positions in the origination record.</summary>
    public static class Origination
    {
        public const int CreditScore = 0, FirstPaymentDate = 1, FirstTimeBuyer = 2, MaturityDate = 3, Msa = 4,
            MiPercent = 5, Units = 6, Occupancy = 7, Cltv = 8, Dti = 9, OriginalUpb = 10, Ltv = 11, OriginalRate = 12,
            Channel = 13, AmortizationType = 15, State = 16, PropertyType = 17, PostalCode = 18, LoanSequence = 19,
            Purpose = 20, OriginalTerm = 21, Borrowers = 22, Seller = 23;

        // Legacy fields 25 and 31. Release 47 dropped the origination servicer and appended VantageScore.
        public const int Servicer = 24, InterestOnly = 30;
        public const int Release47InterestOnly = 29;

        public const int MinimumFields = 25;
    }

    /// <summary>0-based positions in the monthly servicing ("performance") record.</summary>
    public static class Performance
    {
        public const int LoanSequence = 0, Period = 1, CurrentUpb = 2, Delinquency = 3, LoanAge = 4, RemainingMonths = 5,
            ModificationFlag = 7, ZeroBalanceCode = 8, ZeroBalanceDate = 9, CurrentRate = 10, RemovalUpb = 26;

        public const int MinimumFields = 11;
    }

    public static LoanRecord ParseOrigination(string line)
    {
        var f = new Fields(line, Origination.MinimumFields, "Freddie Mac origination");
        // Both layouts have 31 columns, including historical vintages republished under Release 47.
        // Field 30 is a numeric valuation method in legacy rows and a Y/N flag in Release 47.
        bool release47 = f.Text(Origination.Release47InterestOnly) is "Y" or "N";
        string postal = f.Text(Origination.PostalCode) ?? "";
        return new LoanRecord(
            LoanId: Agencies.LoanId(Agencies.Freddie, f.Required(Origination.LoanSequence, "loan sequence number")),
            Agency: Agencies.Freddie,
            FirstPayment: f.YyyyMm(Origination.FirstPaymentDate) ?? throw new FormatException("Missing first payment date."),
            OriginationDate: null,
            Maturity: f.YyyyMm(Origination.MaturityDate),
            OriginalUpb: f.Number(Origination.OriginalUpb) ?? throw new FormatException("Missing original UPB."),
            OriginalRate: f.Rate(Origination.OriginalRate) ?? throw new FormatException("Missing original interest rate."),
            OriginalTerm: f.Integer(Origination.OriginalTerm) ?? throw new FormatException("Missing original term."),
            Ltv: f.Number(Origination.Ltv, 999), Cltv: f.Number(Origination.Cltv, 999), Dti: f.Number(Origination.Dti, 999),
            CreditScore: f.Integer(Origination.CreditScore, 9999), Borrowers: f.Integer(Origination.Borrowers, 99),
            FirstTimeBuyer: f.Text(Origination.FirstTimeBuyer), Purpose: f.Text(Origination.Purpose),
            Occupancy: f.Text(Origination.Occupancy), PropertyType: f.Text(Origination.PropertyType),
            Units: f.Integer(Origination.Units, 99), Channel: f.Text(Origination.Channel), State: f.Text(Origination.State),
            Zip3: postal.Length >= 3 ? postal[..3] : null, Msa: f.Text(Origination.Msa),
            MiPercent: f.Number(Origination.MiPercent, 999), Amortization: f.Text(Origination.AmortizationType),
            InterestOnly: f.Text(release47 ? Origination.Release47InterestOnly : Origination.InterestOnly),
            Seller: f.Text(Origination.Seller), Servicer: release47 ? null : f.Text(Origination.Servicer));
    }

    /// <param name="terms">Looks up origination terms to estimate masked balances (see <see cref="Balances.Resolve"/>).</param>
    public static LoanMonthRecord ParsePerformance(string line, Func<string, LoanTerms?> terms)
    {
        var f = new Fields(line, Performance.MinimumFields, "Freddie Mac servicing");
        string loanId = Agencies.LoanId(Agencies.Freddie, f.Required(Performance.LoanSequence, "loan sequence number"));
        string? zbc = f.Text(Performance.ZeroBalanceCode);
        int? remaining = f.Integer(Performance.RemainingMonths);
        int? age = f.Integer(Performance.LoanAge);
        double? reported = f.Number(Performance.CurrentUpb);
        bool masked = zbc is null && !(reported > 0);
        var loanTerms = masked ? terms(loanId) : null;
        var (upb, isReported) = Balances.Resolve(reported, zbc, loanTerms, remaining, age, loanId);
        double rate = f.Rate(Performance.CurrentRate) ?? loanTerms?.OriginalRate ?? terms(loanId)?.OriginalRate
            ?? throw new FormatException($"Missing current interest rate for {loanId}.");
        return new LoanMonthRecord(loanId,
            f.YyyyMm(Performance.Period) ?? throw new FormatException("Missing reporting period."),
            upb, isReported, rate, age, remaining, f.Delinquency(Performance.Delinquency),
            f.Text(Performance.ModificationFlag), zbc, f.YyyyMm(Performance.ZeroBalanceDate),
            f.Number(Performance.RemovalUpb));
    }
}

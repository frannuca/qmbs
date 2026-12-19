namespace Qmbs.Data.Sources;

/// <summary>
/// Parser for the Fannie Mae Single-Family Loan Performance Data (free registration at capitalmarkets.fanniemae.com,
/// Data Dynamics). Since the 2020 release each acquisition quarter is one pipe-delimited file without header
/// ("2020Q1.csv") of 108 fields in which every monthly row repeats the origination attributes. Positions follow the
/// published "Single-Family Loan Performance Dataset File Layout"; dates are mmyyyy.
/// </summary>
public static class FannieMaeLoanPerformance
{
    /// <summary>0-based field positions.</summary>
    public static class Layout
    {
        public const int LoanId = 1, Period = 2, Channel = 3, Seller = 4, Servicer = 5, OriginalRate = 7, CurrentRate = 8,
            OriginalUpb = 9, CurrentUpb = 11, OriginalTerm = 12, OriginationDate = 13, FirstPaymentDate = 14, LoanAge = 15,
            RemainingMonths = 16, MaturityDate = 18, Ltv = 19, Cltv = 20, Borrowers = 21, Dti = 22, CreditScore = 23,
            FirstTimeBuyer = 25, Purpose = 26, PropertyType = 27, Units = 28, Occupancy = 29, State = 30, Msa = 31, Zip3 = 32,
            MiPercent = 33, AmortizationType = 34, InterestOnly = 36, Delinquency = 39, ModificationFlag = 41,
            ZeroBalanceCode = 43, ZeroBalanceDate = 44, RemovalUpb = 45;

        public const int MinimumFields = 46;
    }

    /// <summary>Parses one row into the (repeated) origination record and the monthly observation.</summary>
    public static (LoanRecord Loan, LoanMonthRecord Month) Parse(string line)
    {
        var f = new Fields(line, Layout.MinimumFields, "Fannie Mae loan performance");
        string loanId = Agencies.LoanId(Agencies.Fannie, f.Required(Layout.LoanId, "loan identifier"));
        double originalRate = f.Rate(Layout.OriginalRate) ?? throw new FormatException("Missing original interest rate.");
        var loan = new LoanRecord(
            LoanId: loanId,
            Agency: Agencies.Fannie,
            FirstPayment: f.MmYyyy(Layout.FirstPaymentDate) ?? throw new FormatException("Missing first payment date."),
            OriginationDate: f.MmYyyy(Layout.OriginationDate),
            Maturity: f.MmYyyy(Layout.MaturityDate),
            OriginalUpb: f.Number(Layout.OriginalUpb) ?? throw new FormatException("Missing original UPB."),
            OriginalRate: originalRate,
            OriginalTerm: f.Integer(Layout.OriginalTerm) ?? throw new FormatException("Missing original term."),
            Ltv: f.Number(Layout.Ltv), Cltv: f.Number(Layout.Cltv), Dti: f.Number(Layout.Dti),
            CreditScore: f.Integer(Layout.CreditScore), Borrowers: f.Integer(Layout.Borrowers),
            FirstTimeBuyer: f.Text(Layout.FirstTimeBuyer), Purpose: f.Text(Layout.Purpose), Occupancy: f.Text(Layout.Occupancy),
            PropertyType: f.Text(Layout.PropertyType), Units: f.Integer(Layout.Units), Channel: f.Text(Layout.Channel),
            State: f.Text(Layout.State), Zip3: f.Text(Layout.Zip3), Msa: f.Text(Layout.Msa), MiPercent: f.Number(Layout.MiPercent),
            Amortization: f.Text(Layout.AmortizationType), InterestOnly: f.Text(Layout.InterestOnly),
            Seller: f.Text(Layout.Seller), Servicer: f.Text(Layout.Servicer));

        string? zbc = f.Text(Layout.ZeroBalanceCode);
        int? remaining = f.Integer(Layout.RemainingMonths);
        int? age = f.Integer(Layout.LoanAge);
        var terms = new LoanTerms(loan.OriginalUpb, originalRate, loan.OriginalTerm);
        var (upb, reported) = Balances.Resolve(f.Number(Layout.CurrentUpb), zbc, terms, remaining, age, loanId);
        var month = new LoanMonthRecord(loanId,
            f.MmYyyy(Layout.Period) ?? throw new FormatException("Missing reporting period."),
            upb, reported, f.Rate(Layout.CurrentRate) ?? originalRate, age, remaining, f.Delinquency(Layout.Delinquency),
            f.Text(Layout.ModificationFlag), zbc, f.MmYyyy(Layout.ZeroBalanceDate), f.Number(Layout.RemovalUpb));
        return (loan, month);
    }
}

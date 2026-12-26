using Qmbs.Core;
using Qmbs.Kernels;

namespace Qmbs.Instruments;

/// <summary>Standard investor payment delays in days beyond the end of the accrual month (stated delay − 31).</summary>
public static class PaymentDelays
{
    /// <summary>UMBS / Fannie Mae / Freddie Mac (55-day stated delay).</summary>
    public const int Umbs = 24;

    /// <summary>Ginnie Mae I (45-day stated delay).</summary>
    public const int GinnieI = 14;

    /// <summary>Ginnie Mae II (50-day stated delay).</summary>
    public const int GinnieII = 19;
}

/// <summary>
/// A mortgage pool summarized as one representative loan (Sec. 3.2).
/// </summary>
/// <param name="Id">Identifier (CUSIP, pool number, …).</param>
/// <param name="Balance">Current outstanding balance.</param>
/// <param name="Wac">Weighted average (gross) coupon, decimal.</param>
/// <param name="NetCoupon">Pass-through rate paid to investors, decimal (≤ WAC).</param>
/// <param name="Wam">Weighted average remaining maturity in months.</param>
/// <param name="Wala">Weighted average loan age in months.</param>
/// <param name="PaymentDelayDays">Investor payment delay beyond month end (see <see cref="PaymentDelays"/>).</param>
public sealed record MortgagePool(string Id, double Balance, double Wac, double NetCoupon, int Wam, int Wala = 0, int PaymentDelayDays = 0)
{
    /// <summary>Positive refinance incentive accumulated before projection, in rate-years.</summary>
    public double? InitialBurnout { get; init; }

    /// <summary>Nonempty cohort list selects dynamic WAC; null selects the original aggregate model.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LoanCohort>? Cohorts { get; init; }

    /// <summary>WAM remains a weighted statistic; projection extends to the longest cohort maturity.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ProjectionMonths => Cohorts is { Count: > 0 } ? Cohorts.Max(c => c.RemainingTerm) : Wam;

    public static MortgagePool FromCohorts(string id, double netCoupon, int paymentDelayDays, IReadOnlyList<LoanCohort> cohorts)
    {
        ArgumentNullException.ThrowIfNull(cohorts);
        if (cohorts.Count == 0) throw new ArgumentException("Dynamic WAC requires nonempty cohorts.");
        foreach (var c in cohorts) c.Validate();
        double balance = Guard.Positive(cohorts.Sum(c => c.Balance));
        double Weighted(Func<LoanCohort, double> selector) => cohorts.Sum(c => c.Balance / balance * selector(c));
        var pool = new MortgagePool(id, balance, Weighted(c => c.NoteRate), netCoupon,
            (int)Math.Round(Weighted(c => c.RemainingTerm)), (int)Math.Round(Weighted(c => c.Age)), paymentDelayDays)
        {
            Cohorts = Array.AsReadOnly(cohorts.ToArray()),
            InitialBurnout = cohorts.All(c => c.InitialBurnout.HasValue) ? Weighted(c => c.InitialBurnout!.Value) : null,
        };
        pool.Validate();
        return pool;
    }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Id);
        Guard.Positive(Balance);
        Guard.InRange(Wac, 0, 0.5);
        Guard.InRange(NetCoupon, 0, Wac);
        if (Wam is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(Wam), Wam, "WAM must be between 1 and 600 months.");
        Guard.NonNegative(Wala);
        if (InitialBurnout is double b) Guard.NonNegative(b);
        Guard.NonNegative(PaymentDelayDays);
    }

    /// <summary>Servicing + guarantee fee strip, WAC − net coupon.</summary>
    public double Fees => Wac - NetCoupon;

    public double PaymentDelayYears => PaymentDelayDays / 365.0;

    public PoolSpec ToSpec()
    {
        Validate();
        return new PoolSpec(Balance, Wac, NetCoupon, ProjectionMonths, Wala) { InitialBurnout = InitialBurnout, Cohorts = Cohorts };
    }
}

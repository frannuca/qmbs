using Qmbs.Core;

namespace Qmbs.Kernels;

/// <summary>A homogeneous group of surviving fixed-rate loans; no investor coupon override.</summary>
public sealed record LoanCohort(double Balance, double NoteRate, int RemainingTerm, int Age, double? InitialBurnout = null)
{
    public void Validate()
    {
        Guard.Positive(Balance);
        Guard.InRange(NoteRate, 0, 0.5);
        if (RemainingTerm is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(RemainingTerm));
        Guard.NonNegative(Age);
        if (InitialBurnout is double b) Guard.NonNegative(b);
    }
}

/// <summary>Representative-loan description of a pool (Section 3.2 / 4.5 of the theory notes).</summary>
/// <param name="Balance">Current pool balance B₀.</param>
/// <param name="GrossRate">WAC as a decimal; drives amortization and the refinancing incentive.</param>
/// <param name="NetCoupon">Pass-through rate c paid to investors (WAC − servicing − g-fee).</param>
/// <param name="RemainingTerm">WAM in months; also the number of simulated monthly steps.</param>
/// <param name="Age">WALA in months; used for the seasoning ramp.</param>
public readonly record struct PoolSpec(double Balance, double GrossRate, double NetCoupon, int RemainingTerm, int Age)
{
    public double? InitialBurnout { get; init; }
    /// <summary>Null preserves representative-loan mode; nonempty enables cohort projection.</summary>
    public IReadOnlyList<LoanCohort>? Cohorts { get; init; }

    public void ValidateBurnout(PrepaymentSpec prepayment)
    {
        if (Cohorts is { } cohorts)
        {
            foreach (var c in cohorts)
                if (c.Age > 0 && prepayment.BurnoutBeta > 0 && prepayment.RefiMaxCpr > 0 && c.InitialBurnout is null)
                    throw new InvalidDataException("Each seasoned cohort needs initialBurnout in rate-years (zero only for an intentional reset).");
            return;
        }
        if (Age > 0 && prepayment.BurnoutBeta > 0 && prepayment.RefiMaxCpr > 0 && InitialBurnout is null)
            throw new InvalidDataException("Seasoned refinance collateral requires collateral.initialBurnout in rate-years. Supply zero only for an intentional reset.");
    }

    public void Validate()
    {
        if (InitialBurnout is double b) Guard.NonNegative(b);
        Guard.Positive(Balance);
        Guard.InRange(GrossRate, 0, 1);
        Guard.InRange(NetCoupon, 0, 1);
        Guard.Positive(RemainingTerm);
        Guard.NonNegative(Age);
        if (Cohorts is { } cohorts)
        {
            if (cohorts.Count == 0) throw new ArgumentException("Dynamic WAC requires nonempty cohorts.");
            foreach (var c in cohorts) c.Validate();
            if (Math.Abs(cohorts.Sum(c => c.Balance) - Balance) > 1e-10 * Balance)
                throw new ArgumentException("Cohort balances must sum to pool balance.");
            if (cohorts.Max(c => c.RemainingTerm) != RemainingTerm)
                throw new ArgumentException("Projection term must equal longest cohort maturity.");
            if (Math.Abs(cohorts.Sum(c => c.Balance / Balance * c.NoteRate) - GrossRate) > 1e-10)
                throw new ArgumentException("Pool WAC must equal the balance-weighted cohort note rate.");
        }
    }
}

/// <summary>
/// Parametric prepayment model evaluated inside the kernel:
/// CPR = ramp(age) · ( turnover · seasonality[month] + refiMax / (1 + exp(−slope·(WAC − R_mkt − midpoint))) · exp(−burnoutBeta · burn) ),
/// with burn = Σ max(WAC − R_mkt, 0)·Δt the accumulated in-the-money exposure (path dependence).
/// PSA and constant-CPR models are special cases (refiMax = 0).
/// </summary>
public sealed record PrepaymentSpec(
    double TurnoverCpr,
    double RefiMaxCpr,
    double RefiMidpoint,
    double RefiSlope,
    double RampMonths,
    double BurnoutBeta,
    double[] Seasonality,
    int StartCalendarMonth)
{
    public static double[] FlatSeasonality() => [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1];

    public void Validate()
    {
        Guard.InRange(TurnoverCpr, 0, 1);
        Guard.InRange(RefiMaxCpr, 0, 1);
        Guard.Finite(RefiMidpoint);
        Guard.NonNegative(RefiSlope);
        Guard.NonNegative(RampMonths);
        Guard.NonNegative(BurnoutBeta);
        if (Seasonality is null || Seasonality.Length != 12) throw new ArgumentException("Seasonality must have 12 entries.");
        foreach (double s in Seasonality) Guard.NonNegative(s);
        if (StartCalendarMonth is < 0 or > 11) throw new ArgumentOutOfRangeException(nameof(StartCalendarMonth));
    }
}

/// <summary>
/// Discretized Gaussian short-rate model on a uniform grid t_i = i·Dt.
/// The state x follows an exact Ornstein–Uhlenbeck transition x_{i+1} = e^{−κΔt} x_i + σ√((1−e^{−2κΔt})/2κ) Z_i, x₀ = 0.
/// Short rate r_i = Alpha[i] + x_i; market mortgage rate R_i = MortgageIntercept[i] + MortgageSlope · x_i.
/// Both affine maps are produced by the rate model (see Qmbs.Models), so the kernel stays model-agnostic.
/// </summary>
public sealed record RatePathSpec(
    int Steps,
    double Dt,
    double Kappa,
    double Sigma,
    double[] Alpha,
    double[] MortgageIntercept,
    double MortgageSlope,
    DiscountConvention Discounting)
{
    public SecondFactor? Second { get; init; }

    public void Validate()
    {
        if (Second is { } f)
        {
            Guard.Positive(f.B);
            Guard.NonNegative(f.Eta);
            Guard.InRange(f.InnovationCorrelation, -1, 1);
            Guard.Finite(f.MortgageSlope);
        }
        Guard.Positive(Steps);
        Guard.Positive(Dt);
        Guard.NonNegative(Kappa);
        Guard.NonNegative(Sigma);
        Guard.Finite(MortgageSlope);
        if (Alpha is null || Alpha.Length < Steps) throw new ArgumentException("Alpha must cover all steps.");
        if (MortgageIntercept is null || MortgageIntercept.Length < Steps) throw new ArgumentException("MortgageIntercept must cover all steps.");
    }
}

/// <summary>Correlation of exact discrete OU innovations, distinct from Brownian correlation.</summary>
public sealed record SecondFactor(double B, double Eta, double InnovationCorrelation, double MortgageSlope);

/// <summary>Monte Carlo controls.</summary>
/// <param name="Paths">Number of paths (even when antithetic).</param>
/// <param name="Seed">Master seed; path k uses stream k (or k/2 with antithetics).</param>
/// <param name="Antithetic">Pair each path driven by Z with one driven by −Z (Prop. 8.2).</param>
/// <param name="MaxDegreeOfParallelism">0 = use all cores.</param>
public sealed record SimulationSpec(int Paths = 4096, ulong Seed = 20261219UL, bool Antithetic = true, int MaxDegreeOfParallelism = 0)
{
    public void Validate()
    {
        Guard.Positive(Paths);
        if (Antithetic && Paths % 2 != 0) throw new ArgumentException("Antithetic sampling requires an even number of paths.");
        Guard.NonNegative(MaxDegreeOfParallelism);
    }

    public int EffectiveThreads => MaxDegreeOfParallelism > 0 ? MaxDegreeOfParallelism : Environment.ProcessorCount;
}

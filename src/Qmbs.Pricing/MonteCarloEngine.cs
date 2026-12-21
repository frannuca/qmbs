using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;
using Qmbs.Solvers;

namespace Qmbs.Pricing;

/// <summary>A simulated collateral scenario set plus the securities' path-wise cash flows.</summary>
public sealed record Scenario(PathSet Paths, RatePathSpec RateSpec, IReadOnlyList<TrancheCashflows> Securities, double PaymentDelayYears)
{
    public TrancheCashflows Security(string name)
        => Securities.FirstOrDefault(s => s.Name == name) ?? throw new KeyNotFoundException($"Unknown security '{name}'.");
}

/// <param name="Price">Price per 100 of face (PV in currency when face is 0).</param>
/// <param name="StdError">Monte Carlo standard error of <see cref="Price"/> (Prop. 8.1; antithetic pairs averaged first). Null below two independent samples.</param>
/// <param name="PresentValue">Mean path present value in currency.</param>
public readonly record struct PriceEstimate(double Price, double? StdError, double PresentValue);

/// <summary>
/// Monte Carlo valuation (Sec. 8): simulate rates and collateral cash flows with a kernel, allocate them to
/// securities, and discount path-wise. Discounting is separate from simulation, so OAS search re-uses the paths.
/// </summary>
public sealed class MonteCarloEngine(IMbsKernel kernel)
{
    public IMbsKernel Kernel { get; } = kernel ?? throw new ArgumentNullException(nameof(kernel));

    public Scenario Simulate(ICashflowStructure structure, IPrepaymentModel prepayment, MarketEnvironment market, PricingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(prepayment);
        ArgumentNullException.ThrowIfNull(market);
        settings.Validate();
        var pool = structure.Collateral;
        var poolSpec = pool.ToSpec();
        var rateSpec = market.RateModel.BuildPathSpec(poolSpec.RemainingTerm, 1.0 / 12.0, market.MortgageRate, settings.Discounting);
        // The first cash-flow period is the month after the valuation date.
        int startMonth = market.ValuationDate.Month % 12;
        var paths = Kernel.Simulate(poolSpec, rateSpec, prepayment.ToSpec(startMonth), settings.Simulation);
        return new Scenario(paths, rateSpec, structure.Allocate(paths), pool.PaymentDelayYears);
    }

    /// <summary>Path present values of a security at a given spread over the simulated short rates.</summary>
    public double[] PathValues(Scenario scenario, TrancheCashflows security, double spread)
    {
        var pv = new double[scenario.Paths.Paths];
        Kernel.PresentValues(scenario.Paths, security.Total(), spread, scenario.PaymentDelayYears, pv);
        return pv;
    }

    public PriceEstimate Price(Scenario scenario, TrancheCashflows security, double spread, bool antithetic)
    {
        var pv = new double[scenario.Paths.Paths];
        Kernel.PresentValues(scenario.Paths, security.Total(), spread, scenario.PaymentDelayYears, pv);
        return Estimate(pv, security.Face, antithetic);
    }

    public static PriceEstimate Estimate(double[] pathValues, double face, bool antithetic)
    {
        int n = pathValues.Length;
        if (antithetic && n % 2 != 0) throw new ArgumentException("Incomplete antithetic pair.");
        double mean = pathValues.Average();
        double? stderr;
        if ((antithetic ? n / 2 : n) < 2) stderr = null;
        else if (antithetic)
        {
            int pairs = n / 2;
            double m = 0, s2 = 0;
            for (int k = 0; k < pairs; k++)
            {
                double v = 0.5 * (pathValues[2 * k] + pathValues[2 * k + 1]);
                double d = v - m;
                m += d / (k + 1);
                s2 += d * (v - m);
            }
            stderr = Math.Sqrt(s2 / (pairs - 1) / pairs);
        }
        else
        {
            double s2 = pathValues.Sum(v => (v - mean) * (v - mean)) / (n - 1);
            stderr = Math.Sqrt(s2 / n);
        }
        double scale = face > 0 ? 100.0 / face : 1.0;
        return new PriceEstimate(mean * scale, stderr * scale, mean);
    }

    /// <summary>
    /// Option-adjusted spread (Def. 9.3): the constant spread over every simulated short-rate path that reprices the
    /// security to <paramref name="marketPrice"/> (per 100). Unique by Theorem 9.6; solved with Brent on fixed paths.
    /// </summary>
    public double SolveSpread(Scenario scenario, TrancheCashflows security, double marketPrice)
    {
        if (!(security.Face > 0)) throw new ArgumentException("Spreads are defined only for securities with a face amount.");
        Guard.Positive(marketPrice);
        var cf = security.Total();
        var pv = new double[scenario.Paths.Paths];
        double scale = 100.0 / security.Face;
        double Residual(double s)
        {
            Kernel.PresentValues(scenario.Paths, cf, s, scenario.PaymentDelayYears, pv);
            return pv.Average() * scale - marketPrice;
        }
        var (lo, hi) = Bracketing.Expand(Residual, -0.02, 0.05);
        var root = BrentRootFinder.Instance.Solve(Residual, lo, hi, new SolverOptions(1e-10, 1e-10));
        if (!root.Converged) throw new QmbsException($"Spread solve did not converge for {security.Name}.");
        return root.Root;
    }

    /// <summary>Path-averaged weighted average life of a security in years.</summary>
    public static double WeightedAverageLife(Scenario scenario, TrancheCashflows security)
    {
        int steps = scenario.Paths.Steps, n = scenario.Paths.Paths;
        double sum = 0;
        int counted = 0;
        for (int p = 0; p < n; p++)
        {
            double num = 0, den = 0;
            for (int i = 0; i < steps; i++)
            {
                double pr = security.Principal[p * steps + i];
                num += (i + 1) * pr;
                den += pr;
            }
            if (den > 1e-8)
            {
                sum += num / den / 12.0;
                counted++;
            }
        }
        return counted > 0 ? sum / counted : 0;
    }

    /// <summary>Mean across paths of a [path, step] matrix, per step.</summary>
    public static double[] MeanByStep(PathSet paths, double[] matrix)
    {
        var mean = new double[paths.Steps];
        for (int p = 0; p < paths.Paths; p++)
            for (int i = 0; i < paths.Steps; i++) mean[i] += matrix[p * paths.Steps + i];
        for (int i = 0; i < mean.Length; i++) mean[i] /= paths.Paths;
        return mean;
    }
}

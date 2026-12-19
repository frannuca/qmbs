using Qmbs.Core;
using Qmbs.Solvers;

namespace Qmbs.MarketData;

public enum RateInstrumentKind
{
    /// <summary>Money-market deposit: P(T) = 1 / (1 + r·T).</summary>
    Deposit,

    /// <summary>Par swap (e.g. SOFR OIS), single-curve, fixed leg at the given frequency.</summary>
    Swap,
}

/// <param name="MaturityYears">Instrument maturity in years.</param>
/// <param name="Rate">Quoted rate as a decimal (0.045 = 4.5%).</param>
/// <param name="FixedFrequency">Fixed payments per year for swaps.</param>
public sealed record RateQuote(RateInstrumentKind Kind, double MaturityYears, double Rate, int FixedFrequency = 1);

/// <summary>
/// Sequential bootstrap: each quote adds one pillar whose discount factor is solved (Brent) so that the
/// instrument reprices exactly, given the pillars already built.
/// </summary>
public static class CurveBootstrapper
{
    public static ZeroCurve Bootstrap(DateOnly referenceDate, IEnumerable<RateQuote> quotes,
        CurveInterpolation interpolation = CurveInterpolation.LogLinearDiscount)
    {
        var sorted = quotes.OrderBy(q => q.MaturityYears).ToList();
        if (sorted.Count == 0) throw new ArgumentException("No quotes supplied.");
        var times = new List<double>();
        var dfs = new List<double>();

        foreach (var q in sorted)
        {
            Guard.Positive(q.MaturityYears);
            Guard.Finite(q.Rate);
            if (times.Count > 0 && q.MaturityYears <= times[^1] + 1e-9)
                throw new ArgumentException($"Duplicate quote maturity {q.MaturityYears}.");

            double Residual(double zero)
            {
                var curve = ZeroCurve.FromDiscountFactors(referenceDate, [.. times, q.MaturityYears],
                    [.. dfs, Math.Exp(-zero * q.MaturityYears)], interpolation);
                return q.Kind switch
                {
                    RateInstrumentKind.Deposit => curve.DiscountFactor(q.MaturityYears) - 1.0 / (1.0 + q.Rate * q.MaturityYears),
                    RateInstrumentKind.Swap => curve.ParSwapRate(0, q.MaturityYears, q.FixedFrequency) - q.Rate,
                    _ => throw new ArgumentOutOfRangeException(nameof(quotes)),
                };
            }

            var result = BrentRootFinder.Instance.Solve(Residual, -0.2, 0.5, new SolverOptions(1e-14, 1e-15));
            if (!result.Converged) throw new QmbsException($"Bootstrap failed at {q.MaturityYears}Y.");
            times.Add(q.MaturityYears);
            dfs.Add(Math.Exp(-result.Root * q.MaturityYears));
        }
        return ZeroCurve.FromDiscountFactors(referenceDate, times, dfs, interpolation);
    }
}

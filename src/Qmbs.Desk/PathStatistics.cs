using Qmbs.Kernels;
using Qmbs.Pricing;

namespace Qmbs.Desk;

/// <summary>Cross-sectional percentiles of a [paths, months] quantity, month by month.</summary>
public sealed record PercentileBand(double[] P5, double[] P25, double[] P50, double[] P75, double[] P95, double[] Mean);

/// <summary>A histogram over equal-width bins; <see cref="Edges"/> has one more entry than <see cref="Counts"/>.</summary>
public sealed record Histogram(double[] Edges, int[] Counts);

/// <summary>Distributions of a simulated scenario: where rates, speeds and the pool balance can go.</summary>
/// <param name="BalanceFactor">Remaining collateral balance as a fraction of the starting balance.</param>
/// <param name="PathPrices">Price implied by each path on its own (per 100 face) for <paramref name="Security"/>.</param>
public sealed record PathAnalysis(
    int Paths, int Months, PercentileBand ShortRate, PercentileBand MortgageRate, PercentileBand Cpr,
    PercentileBand BalanceFactor, double[][] SampleShortRates, string Security, double[] PathPrices, Histogram PriceHistogram)
{
    public double[][] SampleMortgageRates { get; init; } = [];
    public double[][] SampleCpr { get; init; } = [];
    public double[][] SampleFactors { get; init; } = [];
    public double?[]? MeanWac { get; init; }
}

public sealed record PathPnl(double Mean, double LossFraction, double P05, double Median, double P95,
    double WorstFivePercentMean, Histogram Distribution);

public static class PathStatistics
{
    /// <summary>Lifetime discounted cash flows less entry cost for a long position, in dollars.</summary>
    public static PathPnl ProfitLoss(double[] prices, double entry, double face)
    {
        if (prices.Length == 0) throw new ArgumentException("At least one path is required.");
        if (!double.IsFinite(entry) || entry < 0) throw new ArgumentOutOfRangeException(nameof(entry));
        if (!double.IsFinite(face) || face <= 0) throw new ArgumentOutOfRangeException(nameof(face));
        var pnl = prices.Select(price => (price - entry) * face / 100).ToArray();
        if (pnl.Any(v => !double.IsFinite(v))) throw new ArgumentException("Non-finite path P&L.");
        Array.Sort(pnl);
        // Weight the boundary observation fractionally for a tail of exactly 5% probability.
        double mass = pnl.Length / 20d;
        int whole = (int)mass;
        double tail = (pnl.Take(whole).Sum() + (mass - whole) * pnl[whole]) / mass;
        return new(pnl.Average(), pnl.Count(v => v < 0) / (double)pnl.Length, Quantile(pnl, .05),
            Quantile(pnl, .50), Quantile(pnl, .95), tail, Bin(pnl, 40));
    }

    public static PathAnalysis Analyze(Scenario scenario, double balance, string security, double[] pathPrices, int samples = 5)
    {
        var ps = scenario.Paths;
        int n = ps.Paths, steps = ps.Steps;
        var spec = scenario.RateSpec;
        var mortgage = new double[n * steps];
        var cpr = new double[n * steps];
        var factor = new double[n * steps];
        for (int p = 0; p < n; p++)
        {
            double b = balance;
            for (int i = 0; i < steps; i++)
            {
                int k = p * steps + i;
                // The kernel's mortgage rate is affine in the OU state x = r − α.
                mortgage[k] = ps.MortgageRate?[k] ?? spec.MortgageIntercept[i] + spec.MortgageSlope * (ps.ShortRate[k] - spec.Alpha[i]);
                double net = b - ps.ScheduledPrincipal[k];
                double smm = net > 1e-9 * balance ? ps.Prepayment[k] / net : 0;
                cpr[k] = 1 - Math.Pow(1 - smm, 12);
                factor[k] = b / balance;
                b -= ps.ScheduledPrincipal[k] + ps.Prepayment[k];
            }
        }
        double[][] Sample(double[] values) => Enumerable.Range(0, Math.Min(samples, n)).Select(p => values.AsSpan(p * steps, steps).ToArray()).ToArray();
        return new PathAnalysis(n, steps, Band(ps.ShortRate, n, steps), Band(mortgage, n, steps), Band(cpr, n, steps),
            Band(factor, n, steps), Sample(ps.ShortRate), security, pathPrices, Bin(pathPrices, 40))
        {
            MeanWac = ps.MeanWac(), SampleMortgageRates = Sample(mortgage),
            SampleCpr = Sample(cpr), SampleFactors = Sample(factor)
        };
    }

    /// <summary>
    /// Pooled CPR of the collateral over the first <paramref name="months"/> months: total prepayment over total
    /// prepayable balance across all paths, as a monthly SMM annualized.
    /// </summary>
    public static double PooledCpr(PathSet ps, double balance, int months)
    {
        int steps = ps.Steps, horizon = Math.Min(months, steps);
        double prepaid = 0, exposed = 0;
        for (int p = 0; p < ps.Paths; p++)
        {
            double b = balance;
            for (int i = 0; i < horizon; i++)
            {
                int k = p * steps + i;
                prepaid += ps.Prepayment[k];
                exposed += b - ps.ScheduledPrincipal[k];
                b -= ps.ScheduledPrincipal[k] + ps.Prepayment[k];
            }
        }
        return exposed > 0 ? 1 - Math.Pow(1 - prepaid / exposed, 12) : 0;
    }

    public static PercentileBand Band(double[] values, int paths, int steps)
    {
        var p5 = new double[steps]; var p25 = new double[steps]; var p50 = new double[steps];
        var p75 = new double[steps]; var p95 = new double[steps]; var mean = new double[steps];
        var column = new double[paths];
        for (int i = 0; i < steps; i++)
        {
            for (int p = 0; p < paths; p++) column[p] = values[p * steps + i];
            Array.Sort(column);
            p5[i] = Quantile(column, 0.05); p25[i] = Quantile(column, 0.25); p50[i] = Quantile(column, 0.50);
            p75[i] = Quantile(column, 0.75); p95[i] = Quantile(column, 0.95); mean[i] = column.Average();
        }
        return new PercentileBand(p5, p25, p50, p75, p95, mean);
    }

    /// <summary>Linear-interpolated quantile of sorted data.</summary>
    public static double Quantile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return double.NaN;
        double h = (sorted.Length - 1) * q;
        int lo = (int)Math.Floor(h);
        int hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (h - lo) * (sorted[hi] - sorted[lo]);
    }

    public static Histogram Bin(double[] values, int bins)
    {
        double min = values.Min(), max = values.Max();
        if (max - min < 1e-12) max = min + 1;
        double width = (max - min) / bins;
        var edges = Enumerable.Range(0, bins + 1).Select(i => min + i * width).ToArray();
        var counts = new int[bins];
        foreach (double v in values) counts[Math.Min((int)((v - min) / width), bins - 1)]++;
        return new Histogram(edges, counts);
    }
}

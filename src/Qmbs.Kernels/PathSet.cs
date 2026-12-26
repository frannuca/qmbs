using Qmbs.Core;

namespace Qmbs.Kernels;

/// <summary>
/// Output of a simulation: row-major [path, step] matrices. Period i covers (t_i, t_{i+1}]; its cash flows
/// are paid at t_{i+1}; ShortRate[i] is r(t_i), the rate used to discount over that period.
/// </summary>
public sealed class PathSet
{
    public PathSet(int paths, int steps, double dt, DiscountConvention discounting)
    {
        Paths = paths;
        Steps = steps;
        Dt = dt;
        Discounting = discounting;
        long size = (long)paths * steps;
        if (size > Array.MaxLength) throw new ArgumentException("Path set too large; reduce paths or steps.");
        ShortRate = new double[size];
        Interest = new double[size];
        ScheduledPrincipal = new double[size];
        Prepayment = new double[size];
    }

    public int Paths { get; }
    public int Steps { get; }
    public double Dt { get; }
    public DiscountConvention Discounting { get; }

    public double[] ShortRate { get; }
    // Two different factor loadings prevent reconstruction from the short rate alone.
    public double[]? MortgageRate { get; internal set; }
    /// <summary>Opening balance-weighted WAC per path/month; NaN after full redemption. Null in aggregate mode.</summary>
    public double[]? Wac { get; internal set; }

    /// <summary>Mean opening WAC conditional on a live pool; null when no paths remain or mode is aggregate.</summary>
    public double?[]? MeanWac()
    {
        if (Wac is not { } wac) return null;
        var mean = new double?[Steps];
        for (int i = 0; i < Steps; i++)
        {
            double sum = 0;
            int count = 0;
            for (int p = 0; p < Paths; p++)
            {
                double value = wac[p * Steps + i];
                if (double.IsFinite(value)) { sum += value; count++; }
            }
            if (count > 0) mean[i] = sum / count;
        }
        return mean;
    }

    /// <summary>Net interest to investors, c/12 · B_{i}.</summary>
    public double[] Interest { get; }

    public double[] ScheduledPrincipal { get; }

    public double[] Prepayment { get; }

    public ReadOnlySpan<double> Row(double[] matrix, int path) => new(matrix, path * Steps, Steps);

    /// <summary>Total principal (scheduled + prepaid).</summary>
    public double[] TotalPrincipal()
    {
        var p = new double[ScheduledPrincipal.Length];
        for (int k = 0; k < p.Length; k++) p[k] = ScheduledPrincipal[k] + Prepayment[k];
        return p;
    }

    /// <summary>Total pass-through cash flow (interest + principal).</summary>
    public double[] TotalCashflow()
    {
        var c = new double[Interest.Length];
        for (int k = 0; k < c.Length; k++) c[k] = Interest[k] + ScheduledPrincipal[k] + Prepayment[k];
        return c;
    }
}

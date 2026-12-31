using Qmbs.Core;
using Qmbs.Kernels;

namespace Qmbs.Desk;

/// <summary>Unfunded long-position total P&amp;L in USD under the pricing measure, at constant OAS.</summary>
public sealed record HorizonRisk(int Months, double Confidence, int Paths, double Entry, double MeanCash,
    double MeanMark, double MeanPnl, double Median, double LossFraction, double VaR, double ExpectedShortfall,
    Histogram Distribution)
{
    public static HorizonRisk Calculate(DeskEngine desk, PricedDeal deal, double face, int months, double confidence)
    {
        var request = deal.Request;
        if (months < 1 || months > request.Structure.Collateral.ProjectionMonths)
            throw new ArgumentException("Choose a horizon from one month through the last projected month.");
        if (confidence is not (.95 or .975 or .99)) throw new ArgumentException("Choose 95%, 97.5% or 99% confidence.");
        if (request.Settings.Simulation.Paths < 128) throw new ArgumentException("Use at least 128 paths for horizon risk.");
        var sec = deal.Quoted.Single();
        var sc = desk.Service.Engine.Simulate(request.Structure, request.Prepayment, request.Market, request.Settings);
        var t = sc.Security(sec.Name);
        var ps = sc.Paths;
        var spread = deal.Spreads[sec.Name];
        var cf = t.Total();
        int n = ps.Paths;
        var known = new double[n];
        var paid = new double[n];
        var balance = new double[n];
        var future = new double[n];
        var features = new double[n][];
        for (int p = 0; p < n; p++)
        {
            int offset = p * ps.Steps;
            double outstanding = t.Face, cumulativeRate = 0;
            for (int i = 0; i < months; i++)
            {
                int k = offset + i;
                outstanding -= t.Principal[k];
                cumulativeRate += ps.ShortRate[k];
                double wait = sc.PaymentDelayYears - (months - i - 1) * ps.Dt;
                if (wait <= 1e-12) paid[p] += cf[k];
                else
                {
                    // Already determined but not yet remitted. Use the originating period's delay convention.
                    double r = ps.ShortRate[k] + spread;
                    known[p] += cf[k] * (ps.Discounting == DiscountConvention.Continuous
                        ? Math.Exp(-r * wait) : 1 / (1 + r * wait));
                }
            }
            if (months == ps.Steps || outstanding <= 1e-10 * t.Face)
            {
                features[p] = [];
                continue;
            }
            int h = offset + months;
            balance[p] = outstanding;
            future[p] = ManagedKernel.PathPresentValue(ps.ShortRate.AsSpan(h, ps.Steps - months),
                cf.AsSpan(h, ps.Steps - months), ps.Dt, ps.Discounting, spread, sc.PaymentDelayYears) / outstanding;
            double rH = ps.ShortRate[h], mH = ps.MortgageRate?[h] ?? rH;
            double wac = ps.Wac?[h] ?? request.Structure.Collateral.Wac;
            features[p] = [rH, mH, rH * rH, mH * mH, rH * mH, outstanding / t.Face, wac, cumulativeRate / months];
        }

        var continuation = CrossFit(features, future, request.Settings.Simulation.Antithetic);
        var pnl = new double[n];
        double scale = face / t.Face, entry = sec.MarketPrice ?? sec.Price;
        double totalMark = 0;
        for (int p = 0; p < n; p++)
        {
            double mark = known[p] + balance[p] * Math.Max(0, continuation[p]);
            totalMark += mark;
            pnl[p] = (paid[p] + mark) * scale - entry * face / 100;
        }
        Array.Sort(pnl);
        double tail = n * (1 - confidence);
        int whole = (int)tail;
        double es = -(pnl.Take(whole).Sum() + (tail - whole) * pnl[whole]) / tail;
        return new(months, confidence, n, entry, paid.Average() * scale, totalMark / n * scale, pnl.Average(),
            PathStatistics.Quantile(pnl, .5), pnl.Count(x => x < 0) / (double)n,
            -PathStatistics.Quantile(pnl, 1 - confidence), es, PathStatistics.Bin(pnl, 40));
    }

    // Predict each path from the opposite fold only. Keep antithetic pairs together.
    private static double[] CrossFit(double[][] x, double[] y, bool paired)
    {
        var result = new double[y.Length];
        var live = Enumerable.Range(0, y.Length).Where(i => x[i].Length > 0).ToArray();
        if (live.Length == 0) return result;
        int d = x[live[0]].Length;
        int Fold(int i) => (paired ? i / 2 : i) % 2;
        for (int fold = 0; fold < 2; fold++)
        {
            var train = live.Where(i => Fold(i) != fold).ToArray();
            if (train.Length <= d) throw new InvalidOperationException("Insufficient surviving paths. Increase paths or shorten the horizon.");
            double avg = train.Average(i => y[i]);
            var center = new double[d];
            var sd = new double[d];
            for (int j = 0; j < d; j++)
            {
                center[j] = train.Average(i => x[i][j]);
                sd[j] = Math.Sqrt(train.Average(i => Math.Pow(x[i][j] - center[j], 2)));
            }
            double Z(int i, int j) => sd[j] < 1e-12 ? 0 : (x[i][j] - center[j]) / sd[j];
            var a = new double[d,d];
            var b = new double[d];
            foreach (int i in train)
                for (int j = 0; j < d; j++)
                {
                    double z = Z(i, j);
                    b[j] += z * (y[i] - avg);
                    for (int k = 0; k < d; k++) a[j,k] += z * Z(i,k);
                }
            for (int j = 0; j < d; j++) a[j,j] += 1e-5 * train.Length;
            var beta = PositiveDefinite.Solve(a, b);
            foreach (int i in live.Where(i => Fold(i) == fold))
            {
                result[i] = avg;
                for (int j = 0; j < d; j++) result[i] += beta[j] * Z(i, j);
            }
        }
        return result;
    }
}

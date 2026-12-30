using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Prepayment;
using Qmbs.Solvers;

namespace Qmbs.Desk;

/// <summary>Observed speed in one refinance-incentive bucket, balance-weighted over all months that fell in it.</summary>
public sealed record SCurveBucket(double IncentiveBp, double Cpr, double Balance, int Months);

/// <summary>An S-curve fitted to history, with the observed and fitted CPR month by month.</summary>
/// <param name="RmseCpr">Balance-weighted root-mean-square CPR error (decimal).</param>
public sealed record SCurveFit(RefinanceModel Model, double RmseCpr, int Observations, bool Converged, IReadOnlyList<(int Period, double Observed, double Fitted)> Series);

/// <summary>
/// Turns historical cohort speeds (<see cref="PrepaymentSpeeds"/>) into what a trader compares a prepayment model with:
/// the empirical S-curve, and a least-squares fit of the model's S-curve parameters to the cohort's history.
/// </summary>
public static class PrepaymentHistory
{
    public static IReadOnlyList<SCurveBucket> EmpiricalSCurve(IEnumerable<SpeedObservation> observations, double bucketBp = 25)
    {
        return observations
            .Where(o => o.Incentive is not null && o.StartBalance > 0)
            .GroupBy(o => Math.Floor(o.Incentive!.Value * 1e4 / bucketBp))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                double balance = g.Sum(o => o.StartBalance);
                // Pool the SMMs by balance before annualizing, as a pool's own speed would be measured.
                double smm = g.Sum(o => o.Smm * o.StartBalance) / balance;
                return new SCurveBucket((g.Key + 0.5) * bucketBp, 1 - Math.Pow(1 - smm, 12), balance, g.Count());
            })
            .ToList();
    }

    /// <summary>
    /// CPR the model predicts for one historical month: seasoning ramp × (turnover × seasonality + S-curve at the
    /// observed incentive). Burnout is left out because a cohort's monthly aggregate does not carry it.
    /// </summary>
    public static double ModelCpr(RefinanceModel m, SpeedObservation o)
    {
        double ramp = m.RampMonths > 0 ? Math.Min(o.Wala / m.RampMonths, 1.0) : 1.0;
        double season = m.Seasonality[YearMonth.Month(o.Period) - 1];
        double refi = m.RefiMaxCpr / (1 + Math.Exp(-m.RefiSlope * ((o.Incentive ?? 0) - m.RefiMidpoint)));
        return Math.Clamp(ramp * (m.TurnoverCpr * season + refi), 0, 0.9999);
    }

    /// <summary>
    /// Fits turnover, refinancing maximum, midpoint and slope to the months with a known incentive, minimizing
    /// balance-weighted squared CPR errors (Nelder–Mead). Ramp, seasonality and burnout are kept from <paramref name="start"/>.
    /// </summary>
    /// <param name="priorWeight">
    /// Weight of a quadratic pull toward <paramref name="start"/>, per typical parameter scale (2% turnover, 10% refi max,
    /// 25bp midpoint, slope 100). A cohort's history rarely spans the whole S-curve: one that was never deep in the money
    /// says nothing about the plateau, and an unpenalized fit would send it to a bound. The pull keeps unidentified
    /// parameters near the desk's model while identified ones follow the data (0 disables it).
    /// </param>
    public static SCurveFit Fit(IReadOnlyList<SpeedObservation> observations, RefinanceModel start, double priorWeight = 1e-4,
        bool fitTurnover = true, bool fitSCurve = true)
    {
        var obs = observations.Where(o => o.Incentive is not null && o.StartBalance > 0).ToList();
        if (obs.Count < 4) throw new InvalidOperationException("At least four months with a known refinance incentive are needed to fit an S-curve.");
        double total = obs.Sum(o => o.StartBalance);

        RefinanceModel Model(double[] x) => start with { TurnoverCpr = x[0], RefiMaxCpr = x[1], RefiMidpoint = x[2], RefiSlope = x[3] };
        double[] origin = [start.TurnoverCpr, start.RefiMaxCpr, start.RefiMidpoint, start.RefiSlope];
        double[] scale = [0.02, 0.10, 0.0025, 100];
        int[] free = Enumerable.Range(0, 4).Where(i => i == 0 ? fitTurnover : fitSCurve).ToArray();
        if (free.Length == 0) throw new ArgumentException("Select Fit turnover or Fit refinancing to estimate monthly CPR.");
        double[] Expand(double[] values)
        {
            var x = origin.ToArray();
            for (int i = 0; i < free.Length; i++) x[free[i]] = values[i];
            return x;
        }
        double Loss(double[] values)
        {
            var x = Expand(values);
            // Outside the admissible box the loss is infinite, which keeps the simplex inside it.
            if ((fitTurnover && x[0] is < 0 or > 0.5) ||
                (fitSCurve && (x[1] is < 0 or > 0.9 || x[2] is < -0.03 or > 0.04 || x[3] is < 5 or > 2000))) return double.PositiveInfinity;
            var m = Model(x);
            double prior = 0;
            for (int i = 0; i < 4; i++) prior += Math.Pow((x[i] - origin[i]) / scale[i], 2);
            return obs.Sum(o => o.StartBalance / total * Math.Pow(ModelCpr(m, o) - o.Cpr, 2)) + priorWeight * prior;
        }

        double[] steps = [0.01, 0.05, 0.0025, 50];
        var result = NelderMead.Minimize(Loss, free.Select(i => origin[i]).ToArray(),
            free.Select(i => steps[i]).ToArray(), 1e-12, 5000);
        var fitted = Model(Expand(result.Arguments));
        var series = observations.Where(o => o.Incentive is not null)
            .Select(o => (o.Period, o.Cpr, ModelCpr(fitted, o))).ToList();
        double mse = obs.Sum(o => o.StartBalance / total * Math.Pow(ModelCpr(fitted, o) - o.Cpr, 2));
        return new SCurveFit(fitted, Math.Sqrt(mse), obs.Count, result.Converged, series);
    }
}

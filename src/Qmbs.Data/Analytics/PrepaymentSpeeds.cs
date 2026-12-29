using System.Text;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Analytics;

/// <summary>Observed voluntary prepayment speed of a cohort in one month.</summary>
/// <param name="Period">Performance month (yyyymm).</param>
/// <param name="Loans">Loans active at the start of the month (involuntary terminations excluded).</param>
/// <param name="StartBalance">Balance at the start of the month.</param>
/// <param name="Smm">Single monthly mortality: unscheduled principal / (start balance − scheduled principal).</param>
/// <param name="Cpr">Annualized: 1 − (1 − SMM)^12.</param>
/// <param name="Wac">Balance-weighted note rate at the start of the month.</param>
/// <param name="Wala">Balance-weighted loan age.</param>
/// <param name="MarketRate">Monthly-average PMMS rate (decimal), when collected.</param>
/// <param name="Incentive">WAC − market rate: the refinance incentive of the S-curve.</param>
public sealed record SpeedObservation(
    int Period, long Loans, double StartBalance, double Smm, double Cpr, double Wac, double Wala,
    long Payoffs, double Curtailments, double? MarketRate, double? Incentive);

/// <summary>
/// Historical prepayment speeds (SMM/CPR) of a cohort computed from consecutive loan-month rows. Unscheduled
/// principal = full payoffs (zero balance code 01) + curtailments (balance paid down faster than the amortization
/// schedule). Defaults, short sales, REO and repurchases are involuntary and excluded from both numerator and
/// denominator. Together with the PMMS rate this yields the empirical S-curve used to fit <c>RefinanceModel</c>.
/// </summary>
public static class PrepaymentSpeeds
{
    public static IReadOnlyList<SpeedObservation> Compute(LoanDatabase db, CohortFilter filter, int? from = null, int? to = null,
        string mortgageRateSeries = "MORTGAGE30US") =>
        Compute(db, filter, from, to, mortgageRateSeries, onPartial: null, CancellationToken.None);

    /// <summary>
    /// Computes the speeds while streaming the cohort vintage by vintage (<see cref="LoanMonthStream"/>), calling
    /// <paramref name="onPartial"/> about once a second with the speeds of the loans read so far and the progress. The
    /// partial speeds cover every month but only the vintages already read, so they converge to the final ones.
    /// </summary>
    public static IReadOnlyList<SpeedObservation> Compute(LoanDatabase db, CohortFilter filter, int? from, int? to,
        string mortgageRateSeries, Action<IReadOnlyList<SpeedObservation>, StreamProgress>? onPartial, CancellationToken ct,
        TimeSpan? progressInterval = null)
    {
        var acc = new SortedDictionary<int, Accumulator>();
        var pmms = db.MonthlyAverages(mortgageRateSeries);
        LoanMonthStream.Read(db, filter, row =>
        {
            if (row.Previous is not { } prev) return;
            int period = row.Period;
            if (YearMonth.AddMonths(prev.Period, 1) != period) return; // gap in the history
            if (from is int f && period < f || to is int t && period > t) return;
            string? zbc = row.ZeroBalanceCode;
            if (zbc is not null && !ZeroBalanceCodes.IsVoluntary(zbc)) return;

            double startUpb = prev.Upb;
            if (startUpb <= 0) return;
            double rate = prev.Rate;
            int remaining = prev.RemainingMonths ?? 1;
            double scheduled = Amortization.ScheduledPrincipal(startUpb, rate, remaining);
            double exposure = startUpb - scheduled;
            double unscheduled, curtailment = 0;
            if (zbc is not null) unscheduled = exposure;
            else if (row.UpbReported && prev.UpbReported)
                unscheduled = curtailment = Math.Max(0, Math.Min(exposure, exposure - row.Upb));
            else unscheduled = 0; // masked balances follow the schedule by construction

            var a = acc.TryGetValue(period, out var existing) ? existing : acc[period] = new Accumulator();
            a.Loans++;
            a.Start += startUpb;
            a.Exposure += exposure;
            a.Unscheduled += unscheduled;
            a.Curtailments += curtailment;
            a.RateWeighted += startUpb * rate;
            a.AgeWeighted += startUpb * (prev.LoanAge ?? 0);
            if (zbc is not null) a.Payoffs++;
        }, onPartial is null ? null : p => onPartial(Snapshot(acc, pmms), p), ct, progressInterval);
        return Snapshot(acc, pmms);
    }

    private static List<SpeedObservation> Snapshot(SortedDictionary<int, Accumulator> acc, IReadOnlyDictionary<int, double> pmms) =>
        acc.Select(kv =>
        {
            var a = kv.Value;
            double smm = a.Exposure > 0 ? a.Unscheduled / a.Exposure : 0;
            double wac = a.RateWeighted / a.Start;
            double? market = pmms.TryGetValue(kv.Key, out var p) ? p / 100.0 : null;
            return new SpeedObservation(kv.Key, a.Loans, a.Start, smm, 1 - Math.Pow(1 - smm, 12), wac, a.AgeWeighted / a.Start,
                a.Payoffs, a.Curtailments, market, market is double m ? wac - m : null);
        }).ToList();

    private sealed class Accumulator
    {
        public long Loans, Payoffs;
        public double Start, Exposure, Unscheduled, Curtailments, RateWeighted, AgeWeighted;
    }
}

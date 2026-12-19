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
        string mortgageRateSeries = "MORTGAGE30US")
    {
        // WHERE runs before the window functions, so LAG sees each loan's full history within the cohort.
        var inner = new StringBuilder("""
            SELECT m.period, m.upb, m.upb_reported, m.zero_balance_code,
                   LAG(m.period) OVER w, LAG(m.upb) OVER w, LAG(m.upb_reported) OVER w, LAG(m.rate) OVER w,
                   LAG(m.remaining_months) OVER w, LAG(m.loan_age) OVER w
            FROM loan_month m JOIN loan l ON l.loan_id = m.loan_id
            WHERE 1 = 1
            """);
        var parameters = new List<(string, object?)>();
        filter.AppendSql(inner, parameters);
        inner.Append(" WINDOW w AS (PARTITION BY m.loan_id ORDER BY m.period)");

        var acc = new SortedDictionary<int, Accumulator>();
        using (var r = db.Reader(inner.ToString(), [.. parameters]))
        {
            while (r.Read())
            {
                if (r.IsDBNull(4)) continue;
                int period = r.GetInt32(0), previous = r.GetInt32(4);
                if (YearMonth.AddMonths(previous, 1) != period) continue; // gap in the history
                if (from is int f && period < f || to is int t && period > t) continue;
                string? zbc = r.IsDBNull(3) ? null : r.GetString(3);
                if (zbc is not null && !ZeroBalanceCodes.IsVoluntary(zbc)) continue;

                double startUpb = r.GetDouble(5);
                if (startUpb <= 0) continue;
                double rate = r.GetDouble(7);
                int remaining = r.IsDBNull(8) ? 1 : r.GetInt32(8);
                double scheduled = Amortization.ScheduledPrincipal(startUpb, rate, remaining);
                double exposure = startUpb - scheduled;
                double unscheduled, curtailment = 0;
                if (zbc is not null) unscheduled = exposure;
                else if (r.GetInt64(2) == 1 && r.GetInt64(6) == 1)
                    unscheduled = curtailment = Math.Max(0, Math.Min(exposure, exposure - r.GetDouble(1)));
                else unscheduled = 0; // masked balances follow the schedule by construction

                var a = acc.TryGetValue(period, out var existing) ? existing : acc[period] = new Accumulator();
                a.Loans++;
                a.Start += startUpb;
                a.Exposure += exposure;
                a.Unscheduled += unscheduled;
                a.Curtailments += curtailment;
                a.RateWeighted += startUpb * rate;
                a.AgeWeighted += startUpb * (r.IsDBNull(9) ? 0 : r.GetInt32(9));
                if (zbc is not null) a.Payoffs++;
            }
        }

        var pmms = db.MonthlyAverages(mortgageRateSeries);
        return acc.Select(kv =>
        {
            var a = kv.Value;
            double smm = a.Exposure > 0 ? a.Unscheduled / a.Exposure : 0;
            double wac = a.RateWeighted / a.Start;
            double? market = pmms.TryGetValue(kv.Key, out var p) ? p / 100.0 : null;
            return new SpeedObservation(kv.Key, a.Loans, a.Start, smm, 1 - Math.Pow(1 - smm, 12), wac, a.AgeWeighted / a.Start,
                a.Payoffs, a.Curtailments, market, market is double m ? wac - m : null);
        }).ToList();
    }

    private sealed class Accumulator
    {
        public long Loans, Payoffs;
        public double Start, Exposure, Unscheduled, Curtailments, RateWeighted, AgeWeighted;
    }
}

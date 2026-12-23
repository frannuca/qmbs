using System.Text;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Analytics;

/// <summary>How loan-months are grouped into calibration cells.</summary>
public sealed record CellOptions
{
    /// <summary>Width of the note-rate buckets (decimal); 1/8 point by default, the agencies' coupon grid.</summary>
    public double RateBucket { get; init; } = 0.00125;

    /// <summary>Width of the loan-age buckets in months.</summary>
    public int AgeBucketMonths { get; init; } = 3;

    /// <summary>
    /// Months between the market rate and the prepayment it drives. Borrowers lock a refinancing rate 30–60 days
    /// before the old loan pays off, so a lag of 1–2 often fits better; 0 matches the pricing kernel, which reacts to
    /// the simulated rate of the same month.
    /// </summary>
    public int IncentiveLagMonths { get; init; }

    /// <summary>Market mortgage rate series (monthly average of the FRED observations).</summary>
    public string MortgageRateSeries { get; init; } = "MORTGAGE30US";
}

/// <summary>
/// One calibration cell: the loan-months of one performance month whose note rate and age fall in the same bucket.
/// Rates are decimals. <see cref="NoteRate"/>, <see cref="Age"/> and <see cref="Burnout"/> are exposure-weighted.
/// </summary>
/// <param name="Period">Performance month (yyyymm).</param>
/// <param name="NoteRate">Note rate at the start of the month.</param>
/// <param name="Age">Loan age in the month (the age the pricing kernel uses for that month).</param>
/// <param name="Burnout">Accumulated positive incentive since the first payment, in rate-years (the kernel's burnout state).</param>
/// <param name="MarketRate">Monthly-average primary mortgage rate driving the month (after the incentive lag).</param>
/// <param name="Exposure">Balance that could prepay: start balance minus scheduled principal.</param>
/// <param name="Unscheduled">Voluntary unscheduled principal: payoffs plus curtailments.</param>
/// <param name="Loans">Loan-months in the cell (involuntary exits excluded).</param>
/// <param name="Payoffs">Voluntary payoffs in full.</param>
public sealed record PrepaymentCell(
    int Period, double NoteRate, double Age, double Burnout, double MarketRate,
    double Exposure, double Unscheduled, double StartBalance, long Loans, long Payoffs)
{
    /// <summary>Refinancing incentive: note rate − market rate.</summary>
    public double Incentive => NoteRate - MarketRate;

    /// <summary>Observed single monthly mortality, unscheduled / exposure.</summary>
    public double Smm => Exposure > 0 ? Unscheduled / Exposure : 0;

    /// <summary>Calendar month, 1 = January.</summary>
    public int CalendarMonth => YearMonth.Month(Period);
}

/// <summary>
/// Builds the data the prepayment model is calibrated on. A cohort's monthly aggregate (<see cref="PrepaymentSpeeds"/>)
/// mixes loans with different incentives and ages, which blurs the S-curve; here the same loan-months are kept apart
/// by note rate and age, and each loan carries its own burnout state, so that every cell is close to one point of the
/// model's inputs. Measurement follows <see cref="PrepaymentSpeeds"/>: unscheduled principal = voluntary payoffs plus
/// curtailments, involuntary exits leave numerator and denominator, masked balances never count as curtailments.
/// </summary>
public static class PrepaymentCells
{
    public static IReadOnlyList<PrepaymentCell> Compute(LoanDatabase db, CohortFilter filter, int? from = null, int? to = null,
        CellOptions? options = null, CancellationToken ct = default)
    {
        var o = options ?? new CellOptions();
        if (o.RateBucket <= 0 || o.AgeBucketMonths <= 0 || o.IncentiveLagMonths < 0)
            throw new ArgumentException("Rate and age buckets must be positive and the incentive lag non-negative.");
        var pmms = db.MonthlyAverages(o.MortgageRateSeries);
        if (pmms.Count == 0)
            throw new InvalidDataException($"No {o.MortgageRateSeries} observations in the database: fetch market data from FRED first.");
        double? Market(int period) => pmms.TryGetValue(YearMonth.AddMonths(period, -o.IncentiveLagMonths), out var v) ? v / 100.0 : null;

        var sql = new StringBuilder("""
            SELECT m.loan_id, m.period, m.upb, m.upb_reported, m.zero_balance_code, m.loan_age, l.first_payment,
                   LAG(m.period) OVER w, LAG(m.upb) OVER w, LAG(m.upb_reported) OVER w, LAG(m.rate) OVER w,
                   LAG(m.remaining_months) OVER w, LAG(m.loan_age) OVER w
            FROM loan_month m JOIN loan l ON l.loan_id = m.loan_id
            WHERE 1 = 1
            """);
        var parameters = new List<(string, object?)>();
        filter.AppendSql(sql, parameters);
        sql.Append(" WINDOW w AS (PARTITION BY m.loan_id ORDER BY m.period) ORDER BY m.loan_id, m.period");

        var cells = new Dictionary<(int Period, long Rate, int Age), Accumulator>();
        string? loan = null;
        double burnout = 0;
        int burnoutThrough = 0; // last month included in the running burnout of the current loan

        using (var r = db.Reader(sql.ToString(), [.. parameters]))
        {
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                string loanId = r.GetString(0);
                int period = r.GetInt32(1);
                if (loanId != loan)
                {
                    loan = loanId;
                    burnout = 0;
                    burnoutThrough = YearMonth.AddMonths(r.GetInt32(6), -1);
                }
                if (r.IsDBNull(7)) continue;
                int previous = r.GetInt32(7);
                if (YearMonth.AddMonths(previous, 1) != period) continue; // gap in the history
                double rate = r.GetDouble(10);

                // Burnout entering this month: positive incentive accumulated over every earlier month of the loan's life.
                for (int s = YearMonth.AddMonths(burnoutThrough, 1); s < period; s = YearMonth.AddMonths(s, 1))
                {
                    if (Market(s) is double ms) burnout += Math.Max(rate - ms, 0) / 12.0;
                    burnoutThrough = s;
                }

                if (from is int f && period < f || to is int t && period > t) continue;
                if (Market(period) is not double market) continue;
                string? zbc = r.IsDBNull(4) ? null : r.GetString(4);
                if (zbc is not null && !ZeroBalanceCodes.IsVoluntary(zbc)) continue;
                double startUpb = r.GetDouble(8);
                if (startUpb <= 0) continue;

                int remaining = r.IsDBNull(11) ? 1 : r.GetInt32(11);
                double scheduled = Amortization.ScheduledPrincipal(startUpb, rate, remaining);
                double exposure = startUpb - scheduled;
                if (exposure <= 0) continue;
                double unscheduled;
                if (zbc is not null) unscheduled = exposure;
                else if (r.GetInt64(3) == 1 && r.GetInt64(9) == 1) unscheduled = Math.Max(0, Math.Min(exposure, exposure - r.GetDouble(2)));
                else unscheduled = 0;

                int age = !r.IsDBNull(5) ? r.GetInt32(5)
                    : !r.IsDBNull(12) ? r.GetInt32(12) + 1
                    : YearMonth.MonthsBetween(r.GetInt32(6), period);
                var key = (period, (long)Math.Round(rate / o.RateBucket), Math.Max(age - 1, 0) / o.AgeBucketMonths);
                if (!cells.TryGetValue(key, out var a)) cells[key] = a = new Accumulator { Market = market };
                a.Loans++;
                if (zbc is not null) a.Payoffs++;
                a.Start += startUpb;
                a.Exposure += exposure;
                a.Unscheduled += unscheduled;
                a.Rate += exposure * rate;
                a.Age += exposure * age;
                a.Burnout += exposure * burnout;
            }
        }

        return cells.OrderBy(kv => kv.Key.Period).ThenBy(kv => kv.Key.Rate).ThenBy(kv => kv.Key.Age)
            .Select(kv =>
            {
                var a = kv.Value;
                return new PrepaymentCell(kv.Key.Period, a.Rate / a.Exposure, a.Age / a.Exposure, a.Burnout / a.Exposure, a.Market,
                    a.Exposure, a.Unscheduled, a.Start, a.Loans, a.Payoffs);
            })
            .ToList();
    }

    private sealed class Accumulator
    {
        public long Loans, Payoffs;
        public double Start, Exposure, Unscheduled, Rate, Age, Burnout, Market;
    }
}


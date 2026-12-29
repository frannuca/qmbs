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
        CellOptions? options = null, CancellationToken ct = default) => Compute(db, filter, from, to, options, progress: null, ct);

    /// <param name="progress">Reported about once a second while the cohort streams (<see cref="LoanMonthStream"/>).</param>
    public static IReadOnlyList<PrepaymentCell> Compute(LoanDatabase db, CohortFilter filter, int? from, int? to,
        CellOptions? options, Action<StreamProgress>? progress, CancellationToken ct)
    {
        var o = options ?? new CellOptions();
        if (o.RateBucket <= 0 || o.AgeBucketMonths <= 0 || o.IncentiveLagMonths < 0)
            throw new ArgumentException("Rate and age buckets must be positive and the incentive lag non-negative.");
        var pmms = db.MonthlyAverages(o.MortgageRateSeries);
        if (pmms.Count == 0)
            throw new InvalidDataException($"No {o.MortgageRateSeries} observations in the database: fetch market data from FRED first.");
        double? Market(int period) => pmms.TryGetValue(YearMonth.AddMonths(period, -o.IncentiveLagMonths), out var v) ? v / 100.0 : null;

        var cells = new Dictionary<(int Period, long Rate, int Age), Accumulator>();
        string? loan = null;
        double burnout = 0;
        int burnoutThrough = 0; // last month included in the running burnout of the current loan

        LoanMonthStream.Read(db, filter, row =>
        {
            int period = row.Period;
            if (row.LoanId != loan)
            {
                loan = row.LoanId;
                burnout = 0;
                burnoutThrough = YearMonth.AddMonths(row.FirstPayment, -1);
            }
            if (row.Previous is not { } prev) return;
            if (YearMonth.AddMonths(prev.Period, 1) != period) return; // gap in the history
            double rate = prev.Rate;

            // Burnout entering this month: positive incentive accumulated over every earlier month of the loan's life.
            for (int s = YearMonth.AddMonths(burnoutThrough, 1); s < period; s = YearMonth.AddMonths(s, 1))
            {
                if (Market(s) is double ms) burnout += Math.Max(rate - ms, 0) / 12.0;
                burnoutThrough = s;
            }

            if (from is int f && period < f || to is int t && period > t) return;
            if (Market(period) is not double market) return;
            string? zbc = row.ZeroBalanceCode;
            if (zbc is not null && !ZeroBalanceCodes.IsVoluntary(zbc)) return;
            double startUpb = prev.Upb;
            if (startUpb <= 0) return;

            int remaining = prev.RemainingMonths ?? 1;
            double scheduled = Amortization.ScheduledPrincipal(startUpb, rate, remaining);
            double exposure = startUpb - scheduled;
            if (exposure <= 0) return;
            double unscheduled;
            if (zbc is not null) unscheduled = exposure;
            else if (row.UpbReported && prev.UpbReported) unscheduled = Math.Max(0, Math.Min(exposure, exposure - row.Upb));
            else unscheduled = 0;

            int age = row.LoanAge ?? (prev.LoanAge is int pa ? pa + 1 : YearMonth.MonthsBetween(row.FirstPayment, period));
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
        }, progress, ct);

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


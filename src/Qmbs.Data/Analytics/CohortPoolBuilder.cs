using System.Globalization;
using System.Text;
using Qmbs.Data.Storage;
using Qmbs.Instruments;
using Qmbs.Kernels;

namespace Qmbs.Data.Analytics;

/// <summary>How a cohort is turned into a priceable pool.</summary>
/// <param name="AsOf">Period (yyyymm) of the balances; null = latest period in the database not after <paramref name="NotAfter"/>.</param>
/// <param name="NotAfter">Upper bound for the automatic as-of period (typically the valuation month).</param>
/// <param name="NetCoupon">Pass-through coupon; when null, WAC − <paramref name="FeeStrip"/>.</param>
/// <param name="FeeStrip">Servicing + guarantee fee used when <paramref name="NetCoupon"/> is not given.</param>
/// <param name="MaxDelinquencyMonths">
/// Loans more delinquent than this are excluded; agencies buy loans out of pools at 4 months (120 days), so the default 3
/// keeps the loans that still back a pool. Null keeps all.
/// </param>
public sealed record PoolOptions(
    int? AsOf = null, int? NotAfter = null, double? NetCoupon = null, double FeeStrip = 0.0075,
    int? MaxDelinquencyMonths = 3, int PaymentDelayDays = PaymentDelays.Umbs, string? Id = null)
{
    public DateOnly? BurnoutThrough { get; init; }
    public bool DynamicWac { get; init; }
    public double? InitialBurnoutOverride { get; init; }
}

/// <summary>A cohort aggregated into one representative loan, with descriptive statistics.</summary>
public sealed record CohortPool(
    MortgagePool Pool, int AsOf, long Loans, double OriginalBalance, double? WaCreditScore, double? WaLtv,
    double ReportedBalanceShare, string Description);

/// <summary>
/// Aggregates the active loans of a cohort at an as-of month into a <see cref="MortgagePool"/>: balance-weighted
/// current rate (WAC), remaining term (WAM) and loan age (WALA), exactly the representative-loan summary of Sec. 3.2.
/// </summary>
public static class CohortPoolBuilder
{
    public static CohortPool Build(LoanDatabase db, CohortFilter filter, PoolOptions? options = null)
    {
        options ??= new PoolOptions();
        int asOf = options.AsOf ?? LatestPeriod(db, filter, options.NotAfter)
            ?? throw new InvalidDataException($"No performance data for cohort '{filter.Describe()}'.");

        if (options.NotAfter is int limit && asOf > limit)
            throw new InvalidDataException("Cohort as-of is later than valuation.");
        const string aggregates = """
            SELECT COUNT(*), SUM(m.upb), SUM(m.upb * m.rate), SUM(m.upb * m.remaining_months), SUM(m.upb * m.loan_age),
                   SUM(l.orig_upb), SUM(CASE WHEN l.fico IS NOT NULL THEN m.upb * l.fico END), SUM(CASE WHEN l.fico IS NOT NULL THEN m.upb END),
                   SUM(CASE WHEN l.ltv IS NOT NULL THEN m.upb * l.ltv END), SUM(CASE WHEN l.ltv IS NOT NULL THEN m.upb END),
                   SUM(CASE WHEN m.upb_reported = 1 THEN m.upb ELSE 0 END)
            """;
        var sql = new StringBuilder("""
            FROM loan_month m JOIN loan l ON l.loan_id = m.loan_id
            WHERE m.period = $asof AND m.zero_balance_code IS NULL AND m.upb > 0 AND m.remaining_months > 0
            """);
        var parameters = new List<(string, object?)> { ("$asof", asOf) };
        if (options.MaxDelinquencyMonths is int maxDlq)
        {
            sql.Append(" AND (m.dlq IS NULL OR m.dlq <= $maxdlq)");
            parameters.Add(("$maxdlq", maxDlq));
        }
        filter.AppendSql(sql, parameters);

        using var r = db.Reader(aggregates + " " + sql, [.. parameters]);
        r.Read();
        long loans = r.GetInt64(0);
        if (loans == 0) throw new InvalidDataException($"Cohort '{filter.Describe()}' has no active loans in {YearMonth.Format(asOf)}.");
        double balance = r.GetDouble(1);
        double wac = r.GetDouble(2) / balance;
        int wam = (int)Math.Round(r.GetDouble(3) / balance);
        int wala = r.IsDBNull(4) ? 0 : (int)Math.Round(r.GetDouble(4) / balance);
        double? Ratio(int num, int den) => r.IsDBNull(num) || r.IsDBNull(den) || r.GetDouble(den) <= 0 ? null : r.GetDouble(num) / r.GetDouble(den);

        string description = filter.Describe();
        string id = options.Id ?? $"{description} @{YearMonth.Format(asOf)}";
        double netCoupon = options.NetCoupon ?? Math.Max(0, wac - options.FeeStrip);
        var pool = new MortgagePool(id, balance, wac, netCoupon, wam, wala, options.PaymentDelayDays);
        if (options.DynamicWac)
        {
            if (options.InitialBurnoutOverride is double initial && (!double.IsFinite(initial) || initial < 0))
                throw new ArgumentOutOfRangeException(nameof(options.InitialBurnoutOverride));
            // Exact remaining term, 25 bp coupon bucket, 12-month age bucket. Preserve the
            // balance-weighted actual coupon and historical incentive, not the bucket midpoint.
            var history = options.BurnoutThrough is DateOnly through ? db.MonthlyAverages("MORTGAGE30US", through) : null;
            var groups = new SortedDictionary<(int Coupon, int Term, int Age), (double Balance, double Rate, double Age, double Burn)>();
            using var rows = db.Reader("SELECT l.first_payment, m.rate, m.remaining_months, COALESCE(m.loan_age, 0), SUM(m.upb) " +
                sql + " GROUP BY l.first_payment, m.rate, m.remaining_months, COALESCE(m.loan_age, 0) ORDER BY 1,2,3,4", [.. parameters]);
            var exposures = new Dictionary<(int First, double Rate), double>();
            while (rows.Read())
            {
                int first = rows.GetInt32(0), term = rows.GetInt32(2), age = rows.GetInt32(3);
                double rate = rows.GetDouble(1), b = rows.GetDouble(4), exposure = options.InitialBurnoutOverride ?? 0;
                if (history is not null && options.InitialBurnoutOverride is null && !exposures.TryGetValue((first, rate), out exposure))
                {
                    for (int month = first; month <= asOf; month = YearMonth.AddMonths(month, 1))
                    {
                        if (!history.TryGetValue(month, out double pmms))
                            throw new InvalidDataException($"Missing MORTGAGE30US for {month}. Supply collateral.initialBurnout explicitly.");
                        exposure += Math.Max(rate - pmms / 100, 0) / 12;
                    }
                    exposures[(first, rate)] = exposure;
                }
                var key = ((int)Math.Floor(rate * 400 + 1e-9), term, age / 12);
                var g = groups.GetValueOrDefault(key);
                groups[key] = (g.Balance + b, g.Rate + b * rate, g.Age + b * age, g.Burn + b * exposure);
            }
            var cohorts = groups.Select(kv =>
            {
                var g = kv.Value;
                return new LoanCohort(g.Balance, g.Rate / g.Balance, kv.Key.Term, (int)Math.Round(g.Age / g.Balance),
                    history is not null || options.InitialBurnoutOverride.HasValue ? g.Burn / g.Balance : null);
            }).ToArray();
            pool = MortgagePool.FromCohorts(id, netCoupon, options.PaymentDelayDays, cohorts);
        }
        else if (options.BurnoutThrough is DateOnly cutoff)
        {
            // Same active loans and filters as the pool. Group fixed-rate loans before replaying PMMS.
            var rates = db.MonthlyAverages("MORTGAGE30US", cutoff);
            var groups = "SELECT l.first_payment, m.rate, SUM(m.upb) " +
                sql +
                " GROUP BY l.first_payment, m.rate";
            using var rows = db.Reader(groups, [.. parameters]);
            double weighted = 0;
            while (rows.Read())
            {
                int first = rows.GetInt32(0);
                double rate = rows.GetDouble(1), exposure = 0;
                for (int month = first; month <= asOf; month = YearMonth.AddMonths(month, 1))
                {
                    if (!rates.TryGetValue(month, out double pmms))
                        throw new InvalidDataException($"Missing MORTGAGE30US for {month}. Supply collateral.initialBurnout explicitly.");
                    exposure += Math.Max(rate - pmms / 100, 0) / 12;
                }
                weighted += rows.GetDouble(2) * exposure;
            }
            pool = pool with { InitialBurnout = weighted / balance };
        }
        pool.Validate();
        return new CohortPool(pool, asOf, loans, r.GetDouble(5), Ratio(6, 7), Ratio(8, 9), r.GetDouble(10) / balance, description);
    }

    /// <summary>The most recent performance month of the cohort, optionally not after <paramref name="notAfter"/>.</summary>
    public static int? LatestPeriod(LoanDatabase db, CohortFilter filter, int? notAfter = null)
    {
        var sql = new StringBuilder("SELECT MAX(m.period) FROM loan_month m JOIN loan l ON l.loan_id = m.loan_id WHERE 1 = 1");
        var parameters = new List<(string, object?)>();
        if (notAfter is int na)
        {
            sql.Append(" AND m.period <= $notafter");
            parameters.Add(("$notafter", na));
        }
        filter.AppendSql(sql, parameters);
        var value = db.Scalar(sql.ToString(), [.. parameters]);
        return value is null or DBNull ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }
}

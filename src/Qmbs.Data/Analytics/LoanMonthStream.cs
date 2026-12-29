using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Analytics;

/// <summary>One stored loan-month with the previous month of the same loan, as the speed and calibration code needs it.</summary>
/// <param name="Previous">The loan's previous stored month (null for its first one).</param>
public readonly record struct LoanMonthPair(
    string LoanId, int FirstPayment, int Period, double Upb, bool UpbReported, string? ZeroBalanceCode, int? LoanAge,
    LoanMonthState? Previous);

/// <summary>The fields of a loan-month that the following month needs.</summary>
public readonly record struct LoanMonthState(int Period, double Upb, bool UpbReported, double Rate, int? RemainingMonths, int? LoanAge);

/// <summary>How far a <see cref="LoanMonthStream"/> read has got.</summary>
/// <param name="Chunk">Index (0-based) of the vintage being read; equals <paramref name="Chunks"/> when finished.</param>
/// <param name="Current">The vintage being read, e.g. "FRE 2021-03".</param>
public sealed record StreamProgress(int Chunk, int Chunks, string? Current, long Rows, long Loans, TimeSpan Elapsed)
{
    /// <summary>Fraction of vintages finished, 0–1.</summary>
    public double Fraction => Chunks == 0 ? 1 : Math.Min(1, (double)Chunk / Chunks);

    public bool Finished => Chunk >= Chunks;
}

/// <summary>
/// Streams a cohort's loan-months loan by loan, in period order, one origination vintage (agency × first-payment month)
/// at a time. Each vintage is read through the <c>loan_cohort</c> index and the <c>loan_month</c> primary key in an order
/// SQLite can deliver without sorting, so the first rows arrive at once and memory stays flat, however large the
/// database. The same query with a window function over the whole cohort makes SQLite sort every row before returning
/// the first one, which on a full agency dataset takes many minutes with nothing to show.
/// </summary>
public static class LoanMonthStream
{
    /// <summary>The vintages a cohort spans, in order: (agency, first-payment month).</summary>
    public static IReadOnlyList<(string Agency, int FirstPayment)> Chunks(LoanDatabase db, CohortFilter filter)
    {
        var agencies = filter.Agency is { } a ? [Agencies.Normalize(a)] : Agencies.All;
        var chunks = new List<(string, int)>();
        foreach (var agency in agencies)
        {
            // Separate MIN and MAX subqueries: each is a single index probe; together in one SELECT SQLite scans the index.
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT (SELECT MIN(first_payment) FROM loan WHERE agency = $a), (SELECT MAX(first_payment) FROM loan WHERE agency = $a)";
            cmd.Parameters.AddWithValue("$a", agency);
            using var r = cmd.ExecuteReader();
            if (!r.Read() || r.IsDBNull(0)) continue;
            int lo = r.GetInt32(0), hi = r.GetInt32(1);
            if (filter.VintageFrom is int vf) lo = Math.Max(lo, YearMonth.Of(vf, 1));
            if (filter.VintageTo is int vt) hi = Math.Min(hi, YearMonth.Of(vt, 12));
            for (int fp = lo; fp <= hi; fp = YearMonth.AddMonths(fp, 1)) chunks.Add((agency, fp));
        }
        return chunks;
    }

    /// <summary>
    /// Calls <paramref name="onRow"/> for every loan-month of the cohort, loan by loan in period order. Reports progress
    /// at most every <paramref name="progressInterval"/> (default 1 s) and after each vintage. Stops with
    /// <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled, also inside a long query.
    /// </summary>
    public static void Read(LoanDatabase db, CohortFilter filter, Action<LoanMonthPair> onRow, Action<StreamProgress>? progress = null,
        CancellationToken ct = default, TimeSpan? progressInterval = null)
    {
        var chunks = Chunks(db, filter);
        var clock = Stopwatch.StartNew();
        var interval = progressInterval ?? TimeSpan.FromSeconds(1);
        var nextReport = interval;
        long rows = 0, loans = 0;
        progress?.Invoke(new StreamProgress(0, chunks.Count, chunks.Count > 0 ? Label(chunks[0]) : null, 0, 0, clock.Elapsed));

        var sql = new StringBuilder("""
            SELECT m.loan_id, m.period, m.upb, m.upb_reported, m.zero_balance_code, m.rate, m.remaining_months, m.loan_age, l.first_payment
            FROM loan l JOIN loan_month m ON m.loan_id = l.loan_id
            WHERE l.agency = $chunk_agency AND l.first_payment = $chunk_fp
            """);
        var parameters = new List<(string, object?)>();
        filter.AppendSql(sql, parameters);
        // The order of the loan_cohort index (orig_rate, then rowid, for one agency and month) followed by the primary key
        // of loan_month: SQLite satisfies it without a sort, and every loan's months arrive together and in order.
        sql.Append(" ORDER BY l.orig_rate, l.rowid, m.period");

        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = sql.ToString();
        var agencyParam = cmd.Parameters.Add(new SqliteParameter("$chunk_agency", null));
        var fpParam = cmd.Parameters.Add(new SqliteParameter("$chunk_fp", null));
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var cancel = ct.Register(() =>
        {
            try { cmd.Cancel(); }
            catch (InvalidOperationException) { }
        });

        for (int c = 0; c < chunks.Count; c++)
        {
            ct.ThrowIfCancellationRequested();
            agencyParam.Value = chunks[c].Agency;
            fpParam.Value = chunks[c].FirstPayment;
            string? loan = null;
            LoanMonthState? previous = null;
            try
            {
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string id = r.GetString(0);
                    if (id != loan)
                    {
                        loan = id;
                        previous = null;
                        loans++;
                    }
                    var state = new LoanMonthState(r.GetInt32(1), r.GetDouble(2), r.GetInt64(3) == 1, r.GetDouble(5),
                        r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetInt32(7));
                    onRow(new LoanMonthPair(id, r.GetInt32(8), state.Period, state.Upb, state.UpbReported,
                        r.IsDBNull(4) ? null : r.GetString(4), state.LoanAge, previous));
                    previous = state;
                    if ((++rows & 0x3FFF) == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (progress is not null && clock.Elapsed >= nextReport)
                        {
                            progress(new StreamProgress(c, chunks.Count, Label(chunks[c]), rows, loans, clock.Elapsed));
                            nextReport = clock.Elapsed + interval;
                        }
                    }
                }
            }
            catch (SqliteException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            progress?.Invoke(new StreamProgress(c + 1, chunks.Count, c + 1 < chunks.Count ? Label(chunks[c + 1]) : null, rows, loans, clock.Elapsed));
        }
    }

    private static string Label((string Agency, int FirstPayment) chunk) => $"{chunk.Agency} {YearMonth.Format(chunk.FirstPayment)}";
}

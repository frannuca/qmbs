using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Qmbs.Data.Storage;

/// <summary>Row counts of the loan tables; <see cref="Exact"/> is false for estimates read from the import log.</summary>
public sealed record LoanCounts(long Loans, long LoanMonths, IReadOnlyList<(string Agency, long Loans, double OriginalUpb)> ByAgency, bool Exact);

/// <summary>
/// Makes the database summary cheap on a large database. Exact row counts need a full pass over the tables (hundreds of
/// millions of loan-months: minutes), so <see cref="Quick"/> returns at once with counts estimated from the import log, or
/// with exact counts cached by an earlier <see cref="CountExact"/>; <see cref="CountExact"/> counts in steps it reports,
/// and stores the result in the <c>summary_cache</c> table keyed by the state of the import log.
/// </summary>
public static class DatabaseCounts
{
    private const string CacheKey = "loan_counts";

    /// <summary>The summary without any full table pass: coverage, market series, imports, and cached or estimated counts.</summary>
    public static DatabaseSummary Quick(LoanDatabase db, out bool exact)
    {
        var counts = Cached(db) ?? Estimate(db);
        exact = counts.Exact;
        return WithCounts(db, counts);
    }

    /// <summary>The summary's cheap parts with the given counts.</summary>
    public static DatabaseSummary WithCounts(LoanDatabase db, LoanCounts counts)
    {
        var series = new List<(string, long, DateOnly, DateOnly)>();
        using (var r = db.Reader("SELECT series_id, COUNT(*), MIN(obs_date), MAX(obs_date) FROM market_series GROUP BY series_id ORDER BY series_id;"))
            while (r.Read())
                series.Add((r.GetString(0), r.GetInt64(1), DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateOnly.ParseExact(r.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var imports = new List<(string, string, long, long, string)>();
        using (var r = db.Reader("SELECT file_name, kind, rows, rejected, imported_utc FROM import_log ORDER BY id;"))
            while (r.Read()) imports.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4)));
        var (first, last) = PeriodRange(db);
        return new DatabaseSummary(db.Path, counts.Loans, counts.LoanMonths, first, last, counts.ByAgency, series, imports);
    }

    /// <summary>First and last performance month, each one probe of the period index.</summary>
    public static (int? First, int? Last) PeriodRange(LoanDatabase db)
    {
        // Two subqueries: SQLite answers MIN or MAX alone from the index, but MIN and MAX in one SELECT scan all of it.
        using var r = db.Reader("SELECT (SELECT MIN(period) FROM loan_month), (SELECT MAX(period) FROM loan_month);");
        return r.Read() && !r.IsDBNull(0) ? (r.GetInt32(0), r.GetInt32(1)) : (null, null);
    }

    /// <summary>Counts implied by the import log: origination rows for loans, performance rows for loan-months.</summary>
    public static LoanCounts Estimate(LoanDatabase db)
    {
        long loans = 0, months = 0;
        var byAgency = new Dictionary<string, long>();
        using (var r = db.Reader("SELECT kind, SUM(rows) FROM import_log GROUP BY kind;"))
            while (r.Read())
            {
                long rows = r.IsDBNull(1) ? 0 : r.GetInt64(1);
                switch (r.GetString(0))
                {
                    case "FreddieOrigination":
                        loans += rows;
                        byAgency[Agencies.Freddie] = byAgency.GetValueOrDefault(Agencies.Freddie) + rows;
                        break;
                    case "FreddiePerformance" or "FannieMaePerformance" or "GinnieMaeLoanLevel":
                        months += rows;
                        break;
                }
            }
        return new LoanCounts(loans, months, byAgency.Select(kv => (kv.Key, kv.Value, 0.0)).ToList(), Exact: false);
    }

    /// <summary>Exact counts cached for the current state of the database, if any.</summary>
    public static LoanCounts? Cached(LoanDatabase db)
    {
        if (db.Scalar("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'summary_cache';") is null) return null;
        if (db.Scalar("SELECT value FROM summary_cache WHERE key = $k AND signature = $s;", ("$k", CacheKey), ("$s", Signature(db))) is not string json)
            return null;
        try
        {
            var c = JsonSerializer.Deserialize<Stored>(json);
            return c is null ? null : new LoanCounts(c.Loans, c.LoanMonths, c.ByAgency.Select(a => (a.Agency, a.Loans, a.OriginalUpb)).ToList(), Exact: true);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Counts loans per agency and loan-months year by year through the indexes, calling <paramref name="progress"/> with
    /// the counts so far (loan-months still partial) and a description of the step after each one, then caches the
    /// result. Cancellable at any point.
    /// </summary>
    public static LoanCounts CountExact(LoanDatabase db, Action<LoanCounts, string>? progress = null, CancellationToken ct = default)
    {
        string signature = Signature(db);
        using var cmd = db.Connection.CreateCommand();
        using var cancel = ct.Register(() =>
        {
            try { cmd.Cancel(); }
            catch (InvalidOperationException) { }
        });
        long Count(string sql, params (string, object)[] args)
        {
            ct.ThrowIfCancellationRequested();
            cmd.CommandText = sql;
            cmd.Parameters.Clear();
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
            try { return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture); }
            catch (SqliteException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        }

        var byAgency = new List<(string, long, double)>();
        long loans = 0, months = 0;
        foreach (var agency in Agencies.All)
        {
            progress?.Invoke(new LoanCounts(loans, months, [.. byAgency], false), $"counting {Agencies.Name(agency)} loans");
            long n = Count("SELECT COUNT(*) FROM loan WHERE agency = $a;", ("$a", agency));
            if (n == 0) continue;
            byAgency.Add((agency, n, 0.0));
            loans += n;
        }

        var (first, last) = PeriodRange(db);
        if (first is int f && last is int l)
            for (int year = YearMonth.Year(f); year <= YearMonth.Year(l); year++)
            {
                progress?.Invoke(new LoanCounts(loans, months, [.. byAgency], false), $"counting loan-months of {year}");
                months += Count("SELECT COUNT(*) FROM loan_month WHERE period BETWEEN $a AND $b;", ("$a", year * 100 + 1), ("$b", year * 100 + 12));
            }

        // Original balance needs the loan rows themselves, not only the index: the slowest step, last.
        for (int i = 0; i < byAgency.Count; i++)
        {
            progress?.Invoke(new LoanCounts(loans, months, [.. byAgency], false), $"adding up {Agencies.Name(byAgency[i].Item1)} original balances");
            ct.ThrowIfCancellationRequested();
            cmd.CommandText = "SELECT COALESCE(SUM(orig_upb), 0) FROM loan WHERE agency = $a;";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$a", byAgency[i].Item1);
            double upb;
            try { upb = Convert.ToDouble(cmd.ExecuteScalar() ?? 0.0, CultureInfo.InvariantCulture); }
            catch (SqliteException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            byAgency[i] = (byAgency[i].Item1, byAgency[i].Item2, upb);
        }

        var counts = new LoanCounts(loans, months, byAgency, Exact: true);
        Store(db.Path, signature, counts);
        return counts;
    }

    /// <summary>Identifies the database contents cheaply: the import log and the newest loan row.</summary>
    internal static string Signature(LoanDatabase db)
    {
        using var r = db.Reader("""
            SELECT (SELECT COUNT(*) FROM import_log), (SELECT COALESCE(MAX(id), 0) FROM import_log),
                   (SELECT COALESCE(MAX(imported_utc), '') FROM import_log), (SELECT COALESCE(MAX(rowid), 0) FROM loan);
            """);
        r.Read();
        return string.Create(CultureInfo.InvariantCulture, $"{r.GetInt64(0)}|{r.GetInt64(1)}|{r.GetString(2)}|{r.GetInt64(3)}");
    }

    /// <summary>Writes the cache through its own connection (the caller's may be read-only). A failure only loses the cache.</summary>
    private static void Store(string path, string signature, LoanCounts counts)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5,
            }.ToString());
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS summary_cache (key TEXT PRIMARY KEY, signature TEXT NOT NULL, value TEXT NOT NULL);
                INSERT OR REPLACE INTO summary_cache (key, signature, value) VALUES ($k, $s, $v);
                """;
            cmd.Parameters.AddWithValue("$k", CacheKey);
            cmd.Parameters.AddWithValue("$s", signature);
            cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(new Stored(counts.Loans, counts.LoanMonths,
                counts.ByAgency.Select(a => new StoredAgency(a.Agency, a.Loans, a.OriginalUpb)).ToList())));
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record Stored(long Loans, long LoanMonths, List<StoredAgency> ByAgency);

    private sealed record StoredAgency(string Agency, long Loans, double OriginalUpb);
}

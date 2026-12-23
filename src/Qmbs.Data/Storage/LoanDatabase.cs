using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Qmbs.Data.Storage;

/// <summary>Row counts and coverage of a loan database.</summary>
public sealed record DatabaseSummary(
    string Path, long Loans, long LoanMonths, int? FirstPeriod, int? LastPeriod,
    IReadOnlyList<(string Agency, long Loans, double OriginalUpb)> ByAgency,
    IReadOnlyList<(string Series, long Observations, DateOnly First, DateOnly Last)> MarketSeries,
    IReadOnlyList<(string File, string Kind, long Rows, long Rejected, string ImportedUtc)> Imports);

/// <summary>
/// The local SQLite store for agency loan data and market series. Open one instance per unit of work; it is not
/// thread-safe (SQLite connections are not). Writes go through <see cref="BeginWrite"/>.
/// </summary>
public sealed class LoanDatabase : IDisposable
{
    private LoanDatabase(string path, SqliteConnection connection)
    {
        Path = path;
        Connection = connection;
    }

    public string Path { get; }

    public SqliteConnection Connection { get; }

    /// <summary>Opens (and, unless read-only, creates and migrates) the database at <paramref name="path"/>.</summary>
    public static LoanDatabase Open(string path, bool readOnly = false)
    {
        path = System.IO.Path.GetFullPath(path);
        if (readOnly && !File.Exists(path))
            throw new FileNotFoundException($"Loan database '{path}' does not exist. Create it with 'qmbs data init'.", path);
        if (!readOnly) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        var connection = new SqliteConnection(cs);
        connection.Open();
        var db = new LoanDatabase(path, connection);
        try
        {
            if (!readOnly)
            {
                db.Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
                db.Execute(Schema.Ddl);
                db.Execute("INSERT OR IGNORE INTO schema_info (key, value) VALUES ('version', $v);", ("$v", Schema.Version));
            }
            int version = Convert.ToInt32(db.Scalar("SELECT value FROM schema_info WHERE key = 'version';"), CultureInfo.InvariantCulture);
            if (version != Schema.Version)
                throw new InvalidDataException($"Loan database '{path}' has schema version {version}; this build expects {Schema.Version}.");
        }
        catch (SqliteException ex) when (readOnly)
        {
            db.Dispose();
            throw new InvalidDataException($"'{path}' is not a qmbs loan database: {ex.Message}", ex);
        }
        catch
        {
            db.Dispose();
            throw;
        }
        return db;
    }

    public void Dispose()
    {
        Connection.Dispose();
    }

    /// <summary>Starts a batched, transactional writer. Call <see cref="LoanWriter.Complete"/> to commit the tail.</summary>
    public LoanWriter BeginWrite(int batchSize = 50_000) => new(Connection, batchSize);

    public bool IsImported(string fileName, string sha256) =>
        Convert.ToInt64(Scalar("SELECT COUNT(*) FROM import_log WHERE file_name = $f AND sha256 = $h;", ("$f", fileName), ("$h", sha256)),
            CultureInfo.InvariantCulture) > 0;

    public bool IsImportedName(string fileName) =>
        Convert.ToInt64(Scalar("SELECT COUNT(*) FROM import_log WHERE file_name = $f;", ("$f", fileName)), CultureInfo.InvariantCulture) > 0;

    public void LogImport(string fileName, string kind, string sha256, long rows, long rejected) =>
        Execute("""
            INSERT INTO import_log (file_name, kind, sha256, rows, rejected, imported_utc) VALUES ($f, $k, $h, $r, $x, $t)
            ON CONFLICT (file_name, sha256) DO UPDATE SET kind = $k, rows = $r, rejected = $x, imported_utc = $t;
            """,
            ("$f", fileName), ("$k", kind), ("$h", sha256), ("$r", rows), ("$x", rejected),
            ("$t", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));

    public void MarkImportPending(string name, string hash) =>
        Execute("INSERT OR IGNORE INTO pending_import VALUES ($n,$h)", ("$n", name), ("$h", hash));

    public void ClearImportPending(string name, string hash) =>
        Execute("DELETE FROM pending_import WHERE file_name=$n AND sha256=$h", ("$n", name), ("$h", hash));

    public bool IsImportPending(string name, string hash) =>
        Convert.ToInt64(Scalar("SELECT COUNT(*) FROM pending_import WHERE file_name=$n AND sha256=$h", ("$n", name), ("$h", hash)), CultureInfo.InvariantCulture) > 0;

    public string ImportManifest()
    {
        using var r = Reader("SELECT file_name, sha256, imported_utc FROM import_log ORDER BY id");
        var lines = new System.Text.StringBuilder();
        while (r.Read()) lines.AppendLine($"{r.GetString(0)} | {r.GetString(1)} | {r.GetString(2)}");
        return lines.ToString();
    }

    public long DataVersion => Convert.ToInt64(Scalar("PRAGMA data_version"), CultureInfo.InvariantCulture);

    public bool HasPendingImports => Convert.ToInt64(Scalar("SELECT COUNT(*) FROM pending_import"), CultureInfo.InvariantCulture) > 0;

    public void SavePipelineSnapshot(string id, string createdUtc, string payload) =>
        Execute("INSERT INTO pipeline_snapshot VALUES ($id,$utc,$payload)", ("$id", id), ("$utc", createdUtc), ("$payload", payload));

    public IReadOnlyList<string> PipelineSnapshots()
    {
        using var r = Reader("SELECT payload FROM pipeline_snapshot ORDER BY created_utc DESC");
        var result = new List<string>();
        while (r.Read()) result.Add(r.GetString(0));
        return result;
    }

    /// <summary>Inserts or replaces market observations (values in percent, as published).</summary>
    public int UpsertSeries(string seriesId, IEnumerable<(DateOnly Date, double Value)> observations, string source)
    {
        using var tx = Connection.BeginTransaction();
        using var cmd = Prepare("INSERT OR REPLACE INTO market_series (series_id, obs_date, value, source) VALUES ($s, $d, $v, $src);",
            "$s", "$d", "$v", "$src");
        cmd.Transaction = tx;
        int n = 0;
        foreach (var (date, value) in observations)
        {
            cmd.Parameters[0].Value = seriesId;
            cmd.Parameters[1].Value = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            cmd.Parameters[2].Value = value;
            cmd.Parameters[3].Value = source;
            cmd.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        return n;
    }

    /// <summary>The latest observation of a series on or before <paramref name="date"/>, at most <paramref name="maxLagDays"/> old.</summary>
    public (DateOnly Date, double Value)? Observation(string seriesId, DateOnly date, int maxLagDays = 10)
    {
        using var cmd = Prepare("""
            SELECT obs_date, value FROM market_series
            WHERE series_id = $s AND obs_date <= $d AND obs_date >= $from ORDER BY obs_date DESC LIMIT 1;
            """, "$s", "$d", "$from");
        cmd.Parameters[0].Value = seriesId;
        cmd.Parameters[1].Value = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        cmd.Parameters[2].Value = date.AddDays(-maxLagDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetDouble(1)) : null;
    }

    /// <summary>Monthly averages of a series keyed by yyyymm (e.g. the PMMS rate for each performance month).</summary>
    public IReadOnlyDictionary<int, double> MonthlyAverages(string seriesId, DateOnly? through = null)
    {
        using var cmd = Prepare("""
            SELECT CAST(substr(obs_date, 1, 4) || substr(obs_date, 6, 2) AS INTEGER) AS ym, AVG(value)
            FROM market_series WHERE series_id = $s AND obs_date <= $end GROUP BY ym;
            """, "$s", "$end");
        cmd.Parameters[1].Value = (through ?? DateOnly.MaxValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        cmd.Parameters[0].Value = seriesId;
        using var r = cmd.ExecuteReader();
        var result = new Dictionary<int, double>();
        while (r.Read()) result[r.GetInt32(0)] = r.GetDouble(1);
        return result;
    }

    public DatabaseSummary Summary()
    {
        var byAgency = new List<(string, long, double)>();
        using (var r = Reader("SELECT agency, COUNT(*), SUM(orig_upb) FROM loan GROUP BY agency ORDER BY agency;"))
            while (r.Read()) byAgency.Add((r.GetString(0), r.GetInt64(1), r.GetDouble(2)));

        var series = new List<(string, long, DateOnly, DateOnly)>();
        using (var r = Reader("SELECT series_id, COUNT(*), MIN(obs_date), MAX(obs_date) FROM market_series GROUP BY series_id ORDER BY series_id;"))
            while (r.Read())
                series.Add((r.GetString(0), r.GetInt64(1), DateOnly.ParseExact(r.GetString(2), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateOnly.ParseExact(r.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture)));

        var imports = new List<(string, string, long, long, string)>();
        using (var r = Reader("SELECT file_name, kind, rows, rejected, imported_utc FROM import_log ORDER BY id;"))
            while (r.Read()) imports.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4)));

        int? first = null, last = null;
        using (var r = Reader("SELECT MIN(period), MAX(period) FROM loan_month;"))
            if (r.Read() && !r.IsDBNull(0)) (first, last) = (r.GetInt32(0), r.GetInt32(1));

        return new DatabaseSummary(Path,
            Convert.ToInt64(Scalar("SELECT COUNT(*) FROM loan;"), CultureInfo.InvariantCulture),
            Convert.ToInt64(Scalar("SELECT COUNT(*) FROM loan_month;"), CultureInfo.InvariantCulture),
            first, last, byAgency, series, imports);
    }

    internal SqliteCommand Prepare(string sql, params string[] parameterNames)
    {
        var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var name in parameterNames) cmd.Parameters.Add(new SqliteParameter(name, null));
        return cmd;
    }

    /// <summary>Executes a query; the command's statements are released when the returned reader is disposed.</summary>
    internal SqliteDataReader Reader(string sql, params (string Name, object? Value)[] parameters) =>
        Command(sql, parameters).ExecuteReader();

    internal object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql, parameters);
        return cmd.ExecuteScalar();
    }

    internal void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(sql, parameters);
        cmd.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
}


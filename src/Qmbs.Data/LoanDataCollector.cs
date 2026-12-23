using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;

namespace Qmbs.Data;

public enum LoanFileKind
{
    FreddieOrigination,
    FreddiePerformance,
    FannieMaePerformance,
    GinnieMaeLoanLevel,
    MarketSeriesCsv,
}

/// <summary>Outcome of one input file.</summary>
public sealed record ImportedFile(string Name, LoanFileKind? Kind, long Rows, long Rejected, string Status);

/// <summary>A file found by <see cref="LoanDataCollector.Scan"/>.</summary>
/// <param name="Source">Path on disk; for a zip entry "archive.zip!entry".</param>
/// <param name="Length">Uncompressed size in bytes, when known.</param>
/// <param name="Imported">Whether this name and content are already in <c>import_log</c>; null when unrecognized or not checked.</param>
public sealed record ScannedFile(string Name, string Source, LoanFileKind? Kind, long? Length, bool? Imported);

/// <summary>
/// Imports downloaded agency files into a <see cref="LoanDatabase"/>. Accepts files, directories (searched recursively)
/// and .zip archives as distributed by the agencies; recognizes each file by name (or, for CSVs, by header), imports
/// Freddie Mac origination files before servicing files, and records every file in <c>import_log</c> by SHA-256 so
/// repeated runs only pick up new downloads.
/// </summary>
public sealed partial class LoanDataCollector(LoanDatabase db, TextWriter? log = null)
{
    private const int MaxReportedErrors = 5;

    /// <summary>
    /// Recognizes a file by name; other text files are probed: a FRED header makes a market-series CSV and a Ginnie Mae
    /// monthly-portfolio header (<c>HH|yyyymm|MO</c>) a Ginnie Mae loan-level file, whatever the file is called.
    /// </summary>
    public static LoanFileKind? Classify(string fileName, Func<string?>? firstLine = null)
    {
        string name = Path.GetFileName(fileName);
        if (FreddieOriginationName().IsMatch(name)) return LoanFileKind.FreddieOrigination;
        if (FreddiePerformanceName().IsMatch(name)) return LoanFileKind.FreddiePerformance;
        if (FannieQuarterName().IsMatch(name)) return LoanFileKind.FannieMaePerformance;
        if (GinnieMonthlyName().IsMatch(name)) return LoanFileKind.GinnieMaeLoanLevel;
        if (!ProbedExtension().IsMatch(name) || firstLine?.Invoke() is not { } header) return null;
        if (GinnieMaeLoanLevel.IsMonthlyPortfolioHeader(header)) return LoanFileKind.GinnieMaeLoanLevel;
        if (name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && FredCollector.IsDateHeader(header.Split(',')[0].Trim().Trim('"')))
            return LoanFileKind.MarketSeriesCsv;
        return null;
    }

    /// <summary>
    /// Lists the files that <see cref="Import"/> would see under <paramref name="paths"/> (folders recursively, zips by
    /// entry), with their kind and whether a file of that name and content was already imported. Hashing reads every
    /// file, so pass <paramref name="checkImported"/> = false for a quick listing.
    /// </summary>
    public IReadOnlyList<ScannedFile> Scan(IEnumerable<string> paths, bool checkImported = true)
    {
        var list = new List<ScannedFile>();
        foreach (var input in paths.SelectMany(Expand))
        {
            var kind = Classify(input.Name, () => FirstLine(input));
            // Hash only files whose name is in the log: a new name cannot have been imported.
            bool? imported = kind is null || !checkImported ? null : db.IsImportedName(input.Name) && db.IsImported(input.Name, Hash(input));
            list.Add(new ScannedFile(input.Name, input.Source, kind, input.Length, imported));
        }
        return list;
    }

    /// <param name="ct">
    /// Stops between rows. Batches already committed stay (re-importing upserts the same rows); the interrupted file is
    /// not logged, so the next run imports it again.
    /// </param>
    public IReadOnlyList<ImportedFile> Import(IEnumerable<string> paths, bool force = false, CancellationToken ct = default)
    {
        var inputs = paths.SelectMany(Expand).ToList();
        var classified = inputs.Select(i => (Input: i, Kind: Classify(i.Name, () => FirstLine(i)))).ToList();
        var results = classified.Where(c => c.Kind is null)
            .Select(c => new ImportedFile(c.Input.Name, null, 0, 0, "skipped: unrecognized file name")).ToList();
        // Origination before performance: masked Freddie balances are estimated from the stored origination terms.
        foreach (var (input, kind) in classified.Where(c => c.Kind is not null).OrderBy(c => c.Kind).ThenBy(c => c.Input.Name, StringComparer.Ordinal))
            results.Add(ImportOne(input, kind!.Value, force, ct));
        return results;
    }

    private ImportedFile ImportOne(Input input, LoanFileKind kind, bool force, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string sha = Hash(input, ct);
        if (!force && db.IsImported(input.Name, sha) && !db.IsImportPending(input.Name, sha))
        {
            log?.WriteLine($"  {input.Name}: already imported (use --force to re-import)");
            return new ImportedFile(input.Name, kind, 0, 0, "skipped: already imported");
        }
        if (kind == LoanFileKind.GinnieMaeLoanLevel && !GinnieMaeLoanLevel.IsSupportedFirstLine(FirstLine(input)))
        {
            log?.WriteLine($"  {input.Name}: not the pipe-delimited layout 2.0; files before the July 2026 period are not supported");
            return new ImportedFile(input.Name, kind, 0, 0, "skipped: legacy Ginnie Mae fixed-width layout");
        }
        log?.WriteLine($"  {input.Name}: importing as {kind}…");
        db.MarkImportPending(input.Name, sha);
        var (rows, rejected) = kind == LoanFileKind.MarketSeriesCsv ? ImportSeries(input) : ImportLoans(input, kind, ct);
        ct.ThrowIfCancellationRequested();
        if (rows == 0)
        {
            log?.WriteLine($"  {input.Name}: no valid rows; import remains pending ({rejected:N0} rejected)");
            return new ImportedFile(input.Name, kind, rows, rejected, "rejected: no valid rows");
        }
        db.LogImport(input.Name, kind.ToString(), sha, rows, rejected);
        db.ClearImportPending(input.Name, sha);
        log?.WriteLine($"  {input.Name}: {rows:N0} rows" + (rejected > 0 ? $", {rejected:N0} rejected" : ""));
        return new ImportedFile(input.Name, kind, rows, rejected, "imported");
    }

    private (long Rows, long Rejected) ImportLoans(Input input, LoanFileKind kind, CancellationToken ct)
    {
        using var writer = db.BeginWrite();
        using var reader = new StreamReader(input.Open());
        long rows = 0, rejected = 0, lineNo = 0;
        string? lastFannieLoan = null;
        int? ginniePeriod = null;
        (string Id, LoanTerms? Terms) cached = ("", null);
        LoanTerms? Terms(string id)
        {
            if (cached.Id != id) cached = (id, writer.GetTerms(id));
            return cached.Terms;
        }

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            if (line.Length == 0) continue;
            if ((lineNo & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (lineNo % 2_000_000 == 0) log?.WriteLine($"    {lineNo:N0} lines");
            try
            {
                switch (kind)
                {
                    case LoanFileKind.FreddieOrigination:
                        writer.Write(FreddieMacLoanLevel.ParseOrigination(line));
                        break;
                    case LoanFileKind.FreddiePerformance:
                        writer.Write(FreddieMacLoanLevel.ParsePerformance(line, Terms));
                        break;
                    case LoanFileKind.FannieMaePerformance:
                        var (loan, month) = FannieMaeLoanPerformance.Parse(line);
                        if (loan.LoanId != lastFannieLoan) writer.Write(loan); // rows are grouped by loan
                        lastFannieLoan = loan.LoanId;
                        writer.Write(month);
                        break;
                    case LoanFileKind.GinnieMaeLoanLevel:
                        if (line.StartsWith("HH|", StringComparison.Ordinal))
                        {
                            ginniePeriod = GinnieMaeLoanLevel.HeaderPeriod(line);
                            continue;
                        }
                        if (line.StartsWith("TT|", StringComparison.Ordinal)) continue;
                        // A snapshot file: each loan appears once, so its attributes are refreshed every month.
                        var (gLoan, gMonth) = GinnieMaeLoanLevel.Parse(line, ginniePeriod);
                        writer.Write(gLoan);
                        writer.Write(gMonth);
                        break;
                }
                rows++;
            }
            catch (FormatException ex)
            {
                if (++rejected <= MaxReportedErrors) log?.WriteLine($"    line {lineNo}: {ex.Message}");
            }
        }
        ct.ThrowIfCancellationRequested();
        writer.Complete();
        return (rows, rejected);
    }

    private (long Rows, long Rejected) ImportSeries(Input input)
    {
        using var reader = new StreamReader(input.Open());
        long rows = 0;
        foreach (var (series, observations) in FredCollector.ParseCsv(reader))
            rows += db.UpsertSeries(series, observations, $"file:{input.Name}");
        return (rows, 0);
    }

    private sealed record Input(string Name, string Source, long? Length, Func<Stream> Open);

    private static IEnumerable<Input> Expand(string path)
    {
        if (Directory.Exists(path))
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).SelectMany(Expand);
        if (!File.Exists(path)) throw new FileNotFoundException($"Input '{path}' does not exist.", path);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return [new Input(Path.GetFileName(path), path, new FileInfo(path).Length, () => File.OpenRead(path))];

        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/'))
            .Select(e => new Input(Path.GetFileName(e.FullName), $"{path}!{e.FullName}", e.Length, () => OpenEntry(path, e.FullName)))
            .ToList();
    }

    /// <summary>Opens a zip entry; the archive is closed together with the returned stream.</summary>
    private static Stream OpenEntry(string zipPath, string entry)
    {
        var archive = ZipFile.OpenRead(zipPath);
        return new OwningStream(archive.GetEntry(entry)!.Open(), archive);
    }

    private static string? FirstLine(Input input)
    {
        using var reader = new StreamReader(input.Open());
        return reader.ReadLine();
    }

    private static string Hash(Input input, CancellationToken ct = default)
    {
        using var stream = input.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Freddie Mac names: sample_orig_YYYY / orig_YYYYQn (current Clarity downloads), historical_data_YYYYQn (older
    // downloads) and historical_data_excl_YYYYQn (non-standard dataset); performance files likewise.
    [GeneratedRegex(@"^(sample_orig_\d{4}|orig_\d{4}Q[1-4]|historical_data_\d{4}(Q[1-4])?|historical_data_excl_\d{4}Q[1-4])\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FreddieOriginationName();

    [GeneratedRegex(@"^(sample_svcg_\d{4}|sample_perf_\d{4}|perf_\d{4}Q[1-4]|historical_data_time_\d{4}(Q[1-4])?|historical_data_excl_time_\d{4}Q[1-4])\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FreddiePerformanceName();

    [GeneratedRegex(@"^\d{4}Q[1-4]\.(csv|txt)$", RegexOptions.IgnoreCase)]
    private static partial Regex FannieQuarterName();

    [GeneratedRegex(@"^llmon[12]?_\d{6}\.(txt|dat|csv)$", RegexOptions.IgnoreCase)]
    private static partial Regex GinnieMonthlyName();

    [GeneratedRegex(@"\.(txt|dat|csv)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProbedExtension();

    private sealed class OwningStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                owner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}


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
    MarketSeriesCsv,
}

/// <summary>Outcome of one input file.</summary>
public sealed record ImportedFile(string Name, LoanFileKind? Kind, long Rows, long Rejected, string Status);

/// <summary>
/// Imports downloaded agency files into a <see cref="LoanDatabase"/>. Accepts files, directories (searched recursively)
/// and .zip archives as distributed by the agencies; recognizes each file by name (or, for CSVs, by header), imports
/// Freddie Mac origination files before servicing files, and records every file in <c>import_log</c> by SHA-256 so
/// repeated runs only pick up new downloads.
/// </summary>
public sealed partial class LoanDataCollector(LoanDatabase db, TextWriter? log = null)
{
    private const int MaxReportedErrors = 5;

    /// <summary>Recognizes a file by name; CSVs that are not Fannie Mae quarters are probed for a FRED header.</summary>
    public static LoanFileKind? Classify(string fileName, Func<string?>? firstLine = null)
    {
        string name = Path.GetFileName(fileName);
        if (FreddieOriginationName().IsMatch(name)) return LoanFileKind.FreddieOrigination;
        if (FreddiePerformanceName().IsMatch(name)) return LoanFileKind.FreddiePerformance;
        if (FannieQuarterName().IsMatch(name)) return LoanFileKind.FannieMaePerformance;
        if (name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && firstLine?.Invoke() is { } header
            && FredCollector.IsDateHeader(header.Split(',')[0].Trim().Trim('"')))
            return LoanFileKind.MarketSeriesCsv;
        return null;
    }

    public IReadOnlyList<ImportedFile> Import(IEnumerable<string> paths, bool force = false)
    {
        var inputs = paths.SelectMany(Expand).ToList();
        var classified = inputs.Select(i => (Input: i, Kind: Classify(i.Name, () => FirstLine(i)))).ToList();
        var results = classified.Where(c => c.Kind is null)
            .Select(c => new ImportedFile(c.Input.Name, null, 0, 0, "skipped: unrecognized file name")).ToList();
        // Origination before performance: masked Freddie balances are estimated from the stored origination terms.
        foreach (var (input, kind) in classified.Where(c => c.Kind is not null).OrderBy(c => c.Kind).ThenBy(c => c.Input.Name, StringComparer.Ordinal))
            results.Add(ImportOne(input, kind!.Value, force));
        return results;
    }

    private ImportedFile ImportOne(Input input, LoanFileKind kind, bool force)
    {
        string sha = Hash(input);
        if (!force && db.IsImported(input.Name, sha))
        {
            log?.WriteLine($"  {input.Name}: already imported (use --force to re-import)");
            return new ImportedFile(input.Name, kind, 0, 0, "skipped: already imported");
        }
        log?.WriteLine($"  {input.Name}: importing as {kind}…");
        var (rows, rejected) = kind == LoanFileKind.MarketSeriesCsv ? ImportSeries(input) : ImportLoans(input, kind);
        db.LogImport(input.Name, kind.ToString(), sha, rows, rejected);
        log?.WriteLine($"  {input.Name}: {rows:N0} rows" + (rejected > 0 ? $", {rejected:N0} rejected" : ""));
        return new ImportedFile(input.Name, kind, rows, rejected, "imported");
    }

    private (long Rows, long Rejected) ImportLoans(Input input, LoanFileKind kind)
    {
        using var writer = db.BeginWrite();
        using var reader = new StreamReader(input.Open());
        long rows = 0, rejected = 0, lineNo = 0;
        string? lastFannieLoan = null;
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
                }
                rows++;
            }
            catch (FormatException ex)
            {
                if (++rejected <= MaxReportedErrors) log?.WriteLine($"    line {lineNo}: {ex.Message}");
            }
        }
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

    private sealed record Input(string Name, Func<Stream> Open);

    private static IEnumerable<Input> Expand(string path)
    {
        if (Directory.Exists(path))
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).SelectMany(Expand);
        if (!File.Exists(path)) throw new FileNotFoundException($"Input '{path}' does not exist.", path);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return [new Input(Path.GetFileName(path), () => File.OpenRead(path))];

        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/'))
            .Select(e => e.FullName)
            .Select(entry => new Input(Path.GetFileName(entry), () => OpenEntry(path, entry)))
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

    private static string Hash(Input input)
    {
        using var stream = input.Open();
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    [GeneratedRegex(@"^(sample_orig_\d{4}|historical_data_\d{4}(Q[1-4])?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FreddieOriginationName();

    [GeneratedRegex(@"^(sample_svcg_\d{4}|historical_data_time_\d{4}(Q[1-4])?)\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex FreddiePerformanceName();

    [GeneratedRegex(@"^\d{4}Q[1-4]\.(csv|txt)$", RegexOptions.IgnoreCase)]
    private static partial Regex FannieQuarterName();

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

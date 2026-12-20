using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Instruments;

namespace Qmbs.Tests;

/// <summary>Synthetic Ginnie Mae loan-level files (layout 2.0, pipe-delimited).</summary>
internal static class GinnieFiles
{
    /// <param name="impliedDecimals">Write amounts without a decimal point, as fixed-format numbers ("06500" = 6.500).</param>
    public static string Loan(string seq, int period, double upb, int age, bool liquidated = false, int removalReason = 1,
        bool impliedDecimals = true, int purpose = 1)
    {
        var f = Enumerable.Repeat("", 55).ToArray();
        string Amount(double v, int decimals, int width) => impliedDecimals
            ? Math.Round(v * Math.Pow(10, decimals)).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')
            : v.ToString("F" + decimals, CultureInfo.InvariantCulture);
        f[0] = "LL"; f[1] = "36179ABC1"; f[2] = "MA1234"; f[3] = "M"; f[4] = "SF"; f[5] = "20260701"; f[6] = seq;
        f[7] = "4321"; f[8] = "F"; f[9] = purpose.ToString(CultureInfo.InvariantCulture); f[10] = "";
        f[11] = "20260201"; f[12] = "20560101"; f[13] = Amount(6.5, 3, 5); f[14] = Amount(300_000, 2, 15); f[15] = Amount(299_000, 2, 15);
        f[16] = Amount(upb, 2, 15); f[17] = "360"; f[18] = age.ToString(CultureInfo.InvariantCulture);
        f[19] = (360 - age).ToString(CultureInfo.InvariantCulture); f[20] = "0"; f[23] = Amount(96.5, 2, 5); f[24] = Amount(96.5, 2, 5);
        f[25] = Amount(43.2, 2, 5); f[26] = "680"; f[30] = Amount(0.55, 3, 5); f[31] = "2"; f[32] = "Y"; f[33] = "1"; f[34] = "TX";
        f[35] = "19100"; f[36] = "3"; f[37] = liquidated ? "Y" : "N"; f[38] = liquidated ? removalReason.ToString(CultureInfo.InvariantCulture) : "";
        f[39] = period.ToString(CultureInfo.InvariantCulture); f[40] = "20251215"; f[41] = "4321";
        return string.Join('|', f);
    }

    public static string File(int period, params string[] loans)
    {
        var lines = new List<string> { $"HH|{period}|MO|{period}06" };
        lines.AddRange(loans);
        lines.Add($"TT|{period}|{loans.Length:D9}");
        return string.Join('\n', lines) + "\n";
    }

    public static string Zip(string dir, int period, string content)
    {
        string zip = Path.Combine(dir, $"llmon_{period}.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        using var w = new StreamWriter(archive.CreateEntry($"llmon_{period}.txt").Open());
        w.Write(content);
        return zip;
    }
}

public sealed class DataSourcesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-sources-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Inputs => Directory.CreateDirectory(Path.Combine(_dir, "in")).FullName;

    private string DbPath => Path.Combine(_dir, "db", "loans.db");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GinnieRecordMapsLayoutWithImpliedOrExplicitDecimals(bool implied)
    {
        var (loan, month) = GinnieMaeLoanLevel.Parse(GinnieFiles.Loan("0000000007", 202607, 297_512.34, 5, impliedDecimals: implied));
        Assert.Equal("GNM:MA1234-0000000007", loan.LoanId);
        Assert.Equal(Agencies.Ginnie, loan.Agency);
        Assert.Equal((202602, 202512, 205601), (loan.FirstPayment, loan.OriginationDate!.Value, loan.Maturity!.Value));
        Assert.Equal(0.065, loan.OriginalRate, 12);
        Assert.Equal(300_000, loan.OriginalUpb, 6);
        Assert.Equal(96.5, loan.Ltv!.Value, 9);
        Assert.Equal(43.2, loan.Dti!.Value, 9);
        Assert.Equal((680, 2, "P", "R", "TX"), (loan.CreditScore!.Value, loan.Borrowers!.Value, loan.Purpose, loan.Channel, loan.State));
        Assert.Equal("FRM", loan.Amortization);

        Assert.Equal(202607, month.Period);
        Assert.Equal(297_512.34, month.Upb, 6);
        Assert.True(month.UpbReported);
        Assert.Equal((5, 355, 0), (month.LoanAge!.Value, month.RemainingMonths!.Value, month.Delinquency!.Value));
        Assert.Null(month.ZeroBalanceCode);
    }

    [Fact]
    public void GinnieRemovalReasonsMapToZeroBalanceCodes()
    {
        var (_, payoff) = GinnieMaeLoanLevel.Parse(GinnieFiles.Loan("1", 202608, 296_000, 6, liquidated: true, removalReason: 1));
        Assert.Equal((ZeroBalanceCodes.Prepaid, 0.0, 296_000.0), (payoff.ZeroBalanceCode, payoff.Upb, payoff.RemovalUpb!.Value));
        Assert.True(ZeroBalanceCodes.IsVoluntary(payoff.ZeroBalanceCode));

        var (_, buyout) = GinnieMaeLoanLevel.Parse(GinnieFiles.Loan("1", 202608, 296_000, 6, liquidated: true, removalReason: 2));
        Assert.Equal("G2", buyout.ZeroBalanceCode);
        Assert.False(ZeroBalanceCodes.IsVoluntary(buyout.ZeroBalanceCode));

        Assert.Throws<FormatException>(() => GinnieMaeLoanLevel.Parse("LL|too|short"));
    }

    [Fact]
    public void GinnieMonthsImportIntoACohortWithSpeedsAndGinnieDelay()
    {
        double a7 = 297_000, b7 = 198_000;
        double b8 = Amortization.ScheduledBalance(b7, 0.065, 355, 1);
        GinnieFiles.Zip(Inputs, 202607, GinnieFiles.File(202607,
            GinnieFiles.Loan("1", 202607, a7, 5), GinnieFiles.Loan("2", 202607, b7, 5)));
        GinnieFiles.Zip(Inputs, 202608, GinnieFiles.File(202608,
            GinnieFiles.Loan("1", 202608, a7, 6, liquidated: true), GinnieFiles.Loan("2", 202608, Math.Round(b8, 2), 6)));

        using var db = LoanDatabase.Open(DbPath);
        var results = new LoanDataCollector(db).Import([Inputs]);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal((LoanFileKind.GinnieMaeLoanLevel, "imported", 2L, 0L), (r.Kind!.Value, r.Status, r.Rows, r.Rejected)));
        var s = db.Summary();
        Assert.Equal((2L, 4L), (s.Loans, s.LoanMonths));
        Assert.Equal(Agencies.Ginnie, Assert.Single(s.ByAgency).Agency);

        var filter = new CohortFilter { Agency = "gnma" };
        var aug = Assert.Single(PrepaymentSpeeds.Compute(db, filter));
        Assert.Equal((202608, 1L), (aug.Period, aug.Payoffs));
        double expA = a7 - Amortization.ScheduledPrincipal(a7, 0.065, 355);
        double expB = b7 - Amortization.ScheduledPrincipal(b7, 0.065, 355);
        Assert.Equal(expA / (expA + expB), aug.Smm, 6);

        var pool = CohortPoolBuilder.Build(db, filter, new PoolOptions(AsOf: 202607, PaymentDelayDays: Agencies.PaymentDelayDays(filter.Agency)));
        Assert.Equal((2L, PaymentDelays.GinnieII), (pool.Loans, pool.Pool.PaymentDelayDays));
        Assert.Equal(PaymentDelays.Umbs, Agencies.PaymentDelayDays("FRE"));
    }

    [Fact]
    public void LegacyGinnieLayoutIsSkippedWithAReason()
    {
        File.WriteAllText(Path.Combine(Inputs, "llmon1_202512.txt"), "H201512" + new string(' ', 185) + "\n");
        using var db = LoanDatabase.Open(DbPath);
        var r = Assert.Single(new LoanDataCollector(db).Import([Inputs]));
        Assert.Equal(LoanFileKind.GinnieMaeLoanLevel, r.Kind);
        Assert.StartsWith("skipped: legacy", r.Status);
    }

    [Theory]
    [InlineData("orig_2021Q1.txt", LoanFileKind.FreddieOrigination)]
    [InlineData("sample_orig_2021.txt", LoanFileKind.FreddieOrigination)]
    [InlineData("historical_data_2019Q4.txt", LoanFileKind.FreddieOrigination)]
    [InlineData("historical_data_excl_2021Q1.txt", LoanFileKind.FreddieOrigination)]
    [InlineData("perf_2021Q1.txt", LoanFileKind.FreddiePerformance)]
    [InlineData("sample_perf_2021.txt", LoanFileKind.FreddiePerformance)]
    [InlineData("sample_svcg_2021.txt", LoanFileKind.FreddiePerformance)]
    [InlineData("historical_data_time_2019Q4.txt", LoanFileKind.FreddiePerformance)]
    [InlineData("historical_data_excl_time_2021Q1.txt", LoanFileKind.FreddiePerformance)]
    [InlineData("2023Q1.csv", LoanFileKind.FannieMaePerformance)]
    [InlineData("llmon_202607.txt", LoanFileKind.GinnieMaeLoanLevel)]
    public void ClassifiesAgencyFileNames(string name, LoanFileKind kind) =>
        Assert.Equal(kind, LoanDataCollector.Classify(name));

    [Fact]
    public void ClassifiesUnnamedFilesByTheirHeader()
    {
        Assert.Equal(LoanFileKind.GinnieMaeLoanLevel, LoanDataCollector.Classify("whatever.txt", () => "HH|202607|MO|20260810"));
        Assert.Null(LoanDataCollector.Classify("whatever.txt", () => "HH|202607|NI|20260810")); // new issuance, not the portfolio
        Assert.Equal(LoanFileKind.MarketSeriesCsv, LoanDataCollector.Classify("rates.csv", () => "observation_date,DGS10"));
        Assert.Null(LoanDataCollector.Classify("notes.pdf", () => "HH|202607|MO|20260810"));
    }

    [Fact]
    public void ScanListsKindsAndWhatIsAlreadyImported()
    {
        string zip = GinnieFiles.Zip(Inputs, 202607, GinnieFiles.File(202607, GinnieFiles.Loan("1", 202607, 297_000, 5)));
        File.WriteAllText(Path.Combine(Inputs, "readme.txt"), "hello\n");
        using var db = LoanDatabase.Open(DbPath);
        var collector = new LoanDataCollector(db);

        var before = collector.Scan([Inputs]);
        var entry = Assert.Single(before, f => f.Kind is not null);
        Assert.Equal($"{zip}!llmon_202607.txt", entry.Source);
        Assert.False(entry.Imported);
        Assert.Contains(before, f => f.Name == "readme.txt" && f.Kind is null && f.Imported is null);

        collector.Import([zip]);
        Assert.True(Assert.Single(collector.Scan([Inputs]), f => f.Kind is not null).Imported);
        Assert.Null(Assert.Single(collector.Scan([Inputs], checkImported: false), f => f.Kind is not null).Imported);
    }

    [Theory]
    [InlineData("me@example.com:12345")]
    [InlineData("me@example.com 12345")]
    [InlineData("e=me@example.com&i=12345")]
    [InlineData("GMProfileInfo=e=me@example.com&i=12345")]
    public void GinnieProfileParsesTheUsualForms(string text)
    {
        var p = GinnieProfile.Parse(text);
        Assert.Equal(("me@example.com", "12345", "e=me@example.com&i=12345"), (p.Email, p.ProfileId, p.CookieValue));
    }

    [Fact]
    public void GinnieMonthsStartAtLayoutTwo()
    {
        Assert.Equal([202611, 202612, 202701], GinnieMaeDownloader.Months(202611, 202701));
        Assert.Throws<ArgumentException>(() => GinnieMaeDownloader.Months(202512, 202607));
        Assert.Throws<ArgumentException>(() => GinnieMaeDownloader.Months(202609, 202608));
        Assert.Throws<ArgumentException>(() => GinnieProfile.Parse("not-an-email:1"));
    }

    [Fact]
    public async Task GinnieDownloaderSendsTheProfileCookieAndKeepsCompleteFiles()
    {
        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            using (var w = new StreamWriter(archive.CreateEntry("llmon_202607.txt").Open()))
                w.Write(GinnieFiles.File(202607, GinnieFiles.Loan("1", 202607, 297_000, 5)));
            zipBytes = ms.ToArray();
        }
        var handler = new Handler(req => req.RequestUri!.Query.Contains("llmon_202608", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });
        using var http = new HttpClient(handler);
        var downloader = new GinnieMaeDownloader(http, GinnieProfile.Parse("me@example.com:12345"));
        string dir = Path.Combine(_dir, "downloads");

        var files = await downloader.DownloadMonthsAsync([202607, 202608], dir);
        Assert.Equal(["downloaded", "not published"], files.Select(f => f.Status));
        Assert.Equal(zipBytes, File.ReadAllBytes(Path.Combine(dir, "llmon_202607.zip")));
        Assert.False(File.Exists(Path.Combine(dir, "llmon_202608.zip")));
        Assert.Equal("https://bulk.ginniemae.gov/protectedfiledownload.aspx?dlfile=data_bulk/llmon_202607.zip", handler.Uris[0]);
        Assert.Equal("GMProfileInfo=e=me@example.com&i=12345", handler.Cookies[0]);

        var again = await downloader.DownloadAsync("llmon_202607.zip", dir);
        Assert.Equal("already downloaded", again.Status);
        Assert.Equal(2, handler.Uris.Count);

        using var db = LoanDatabase.Open(DbPath);
        var imported = Assert.Single(new LoanDataCollector(db).Import([files[0].Path]));
        Assert.Equal(1, imported.Rows);
    }

    [Fact]
    public async Task GinnieDownloaderRejectsTheSignInPage()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Please log in</body></html>", Encoding.UTF8, "text/html"),
        });
        using var http = new HttpClient(handler);
        var downloader = new GinnieMaeDownloader(http, GinnieProfile.Parse("me@example.com:1"));
        string dir = Path.Combine(_dir, "downloads");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => downloader.DownloadAsync("llmon_202607.zip", dir));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public void AgencyCodesNormalizeAndAreNamed()
    {
        Assert.Equal(Agencies.Ginnie, Agencies.Normalize("ginnie"));
        Assert.Equal("Ginnie Mae", Agencies.Name("GNMA"));
        Assert.Equal(3, AgencySources.All.Count);
        Assert.Single(AgencySources.All, s => s.AutomaticDownload);
        Assert.Throws<ArgumentException>(() => Agencies.Normalize("FHLB"));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Uris { get; } = [];
        public List<string> Cookies { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!.ToString());
            Cookies.Add(request.Headers.TryGetValues("Cookie", out var v) ? string.Join("; ", v) : "");
            return Task.FromResult(respond(request));
        }
    }
}

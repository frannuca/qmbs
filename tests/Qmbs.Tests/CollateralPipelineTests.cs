using System.IO.Compression;
using System.Net;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Prepayment;
using Qmbs.Requests;

namespace Qmbs.Tests;

public sealed class CollateralPipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-pipeline-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void SnapshotPersistsAndCopiesExactPricingInputs()
    {
        string path = Path.Combine(_dir, "loans.db");
        var (orig, perf) = LoanFiles.FreddieSample();
        string a = Path.Combine(_dir, "sample_orig_2020.txt"), b = Path.Combine(_dir, "sample_perf_2020.txt");
        File.WriteAllText(a, orig);
        File.WriteAllText(b, perf);
        var filter = new CohortFilter { Agency = "FRE" };
        string id;
        using (var db = LoanDatabase.Open(path))
        {
            Assert.All(new LoanDataCollector(db).Import([b, a]), r => Assert.Equal("imported", r.Status));
            db.UpsertSeries("MORTGAGE30US", Enumerable.Range(0, 8).Select(i => (new DateOnly(2020, 3, 1).AddMonths(i), 3.0)), "test");
            var v = CollateralPipeline.Run(db, filter, 202010, 202003, new RefinanceModel { RefiMaxCpr = 0 },
                new CalibrationOptions { FitSCurve = false, HoldoutMonths = 1 }, new CellOptions(), TextWriter.Null);
            id = v.Id;
            Assert.Equal(1L, v.Collateral.Loans);
            Assert.InRange(v.WalYears, 0, v.Collateral.Pool.Wam / 12.0);
            Assert.Equal(PrepaymentMath.SmmToCpr(v.ObservedSmm), v.ObservedCpr, 12);
            Assert.NotNull(v.Calibration.Holdout);
            Assert.All(v.Cells, c => Assert.True(c.Period <= 202010));
        }
        using (var db = LoanDatabase.Open(path))
        {
            var saved = Assert.Single(CollateralPipeline.List(db));
            Assert.Equal(id, saved.Id);
            var dto = new RequestDto { ValuationDate = new DateOnly(2020, 10, 30) };
            Assert.Throws<InvalidOperationException>(() => CollateralPipeline.Apply(dto, saved));
            dto.ValuationDate = new DateOnly(2020, 10, 31);
            var original = dto.Collateral;
            dto.MarketPrices = new() { [original.Id] = 101 };
            CollateralPipeline.Apply(dto, saved, modelOnly: true);
            Assert.Same(original, dto.Collateral);
            Assert.Equal(101, dto.MarketPrices[original.Id]);
            Assert.Equal(saved.Calibration.Model.RefiSlope, dto.Prepayment.RefiSlope);
            CollateralPipeline.Apply(dto, saved);
            Assert.Equal(id, dto.SourceCollateralVersion);
            Assert.Equal(saved.Collateral.Pool.Wac, dto.Collateral.Wac);
            Assert.Equal(saved.Calibration.Model.TurnoverCpr, dto.Prepayment.TurnoverCpr!.Value);
            Assert.Equal(saved.Collateral.Pool.Wam, dto.Collateral.Wam);
            Assert.Null(dto.Collateral.FromDatabase);
            Assert.Null(dto.MarketPrices);
        }
    }

    [Fact]
    public void InterruptedOrRejectedImportCannotBeUsedForNewVersion()
    {
        using var db = LoanDatabase.Open(Path.Combine(_dir, "loans.db"));
        db.MarkImportPending("sample_perf_2020.txt", "test");
        Assert.Throws<InvalidOperationException>(() => CollateralPipeline.Run(db, new CohortFilter(), 202010, null,
            new RefinanceModel(), new CalibrationOptions(), new CellOptions(), TextWriter.Null));
        db.ClearImportPending("sample_perf_2020.txt", "test");
        Assert.False(db.HasPendingImports);
    }

    [Fact]
    public async Task ConfiguredDownloadChecksArchiveAndDoesNotPublishFailedPayload()
    {
        using var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("sample_orig_2020.txt").Open()))
            writer.Write(LoanFiles.FreddieSample().Orig);
        var item = new AgencyDownload("FRE", "sample_2020.zip", new Uri("https://example.invalid/file"), null);
        using var http = new HttpClient(new Stub(zipBytes.ToArray()));
        string path = await ConfiguredAgencyDownloader.DownloadAsync(http, item, _dir, TextWriter.Null);
        Assert.True(File.Exists(path));
        byte[] original = File.ReadAllBytes(path);
        using var bad = new HttpClient(new Stub("<html>sign in</html>"u8.ToArray()));
        await Assert.ThrowsAsync<InvalidDataException>(() => ConfiguredAgencyDownloader.DownloadAsync(bad, item, _dir, TextWriter.Null));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    private sealed class Stub(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Prepayment;
using Qmbs.Requests;

namespace Qmbs.Tests;

/// <summary>Debugger-friendly integration test: the real downloader, parser, SQLite, calibrator, saved version and pricer;
/// only the HTTP responses are synthetic, so no credentials or network access are needed.</summary>
public sealed class EndToEndWorkflowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-e2e-").FullName;
    private const int Months = 36;
    private static readonly DateOnly First = new(2020, 3, 1);
    private static readonly DateOnly AsOf = First.AddMonths(Months).AddDays(-1);
    private static readonly RefinanceModel Truth = new() { TurnoverCpr = .065, RefiMaxCpr = .40, RefiMidpoint = .0065, RefiSlope = 220 };
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Download_import_calibrate_reload_selected_model_and_price()
    {
        string database = Path.Combine(_dir, "loans.db");
        using var http = new HttpClient(new FixtureHttp(CreateArchive()));
        // 1. Download an agency archive through the production downloader.
        var download = new AgencyDownload("FRE", "sample_2020.zip", new Uri("https://example.invalid/archive"), null);
        string archive = await ConfiguredAgencyDownloader.DownloadAsync(http, download, _dir, TextWriter.Null);
        string id;
        var filter = new CohortFilter { Agency = "FRE", VintageFrom = 2020, VintageTo = 2020, Term = 360 };
        using (var db = LoanDatabase.Open(database))
        {
            // 2. Actual import and FRED CSV collector into the same database.
            var imported = new LoanDataCollector(db).Import([archive]);
            Assert.Equal(2, imported.Count);
            Assert.All(imported, r => { Assert.Equal("imported", r.Status); Assert.Equal(0, r.Rejected); });
            var market = await new FredCollector(http).CollectAsync(db,
                FredCollector.TreasuryCurve.Select(s => s.Id).Append("MORTGAGE30US"), First);
            Assert.Equal(Months, market["MORTGAGE30US"]);
            Assert.Equal(9 * 160, db.Summary().Loans);
            // 3. Inspect cells and fit all four S-curve parameters on a chronological train/holdout split.
            var cells = PrepaymentCells.Compute(db, filter, 202004, YearMonth.Of(AsOf));
            Assert.True(cells.Count > 200);
            Assert.Contains(cells, c => c.Incentive < 0);
            Assert.Contains(cells, c => c.Incentive > .02);
            var version = CollateralPipeline.Run(db, filter, YearMonth.Of(AsOf), 202004,
                new RefinanceModel(), new CalibrationOptions { HoldoutMonths = 6 }, new CellOptions(), TextWriter.Null);
            id = version.Id;
            Assert.True(version.Calibration.Converged);
            Assert.Equal(4, version.Calibration.FittedNames.Count);
            Assert.NotNull(version.Calibration.Holdout);
            Assert.InRange(version.Calibration.InSample.RmseCpr, 0, .12);
            Assert.Equal(cells.Count, version.Cells.Count);
        }

        // 4. Reopen SQLite, explicitly select the saved ID, and freeze the exact fit into a pricing request.
        var dto = new RequestDto
        {
            Database = database, ValuationDate = AsOf, Oas = .004,
            Market = new MarketDto { Curve = new CurveDto { FromDatabase = "treasury" },
                MortgageRate = new MortgageRateDto { SpreadFromDatabase = "MORTGAGE30US" } },
            Simulation = new SimulationDto { Paths = 128, Seed = 42 },
            Risk = new RiskDto { Compute = false },
        };
        using (var db = LoanDatabase.Open(database))
        {
            var selected = CollateralPipeline.List(db).Single(v => v.Id == id);
            CollateralPipeline.Apply(dto, selected);
            Assert.Equal(id, dto.SourceCollateralVersion);
            Assert.Equal(selected.Calibration.Model.RefiSlope, dto.Prepayment.RefiSlope!.Value);
            Assert.Equal(selected.Calibration.Model.RefiMidpoint, dto.Prepayment.RefiMidpoint!.Value);
        }
        string ticket = Path.Combine(_dir, "selected.json");
        File.WriteAllText(ticket, JsonSerializer.Serialize(dto, RequestDto.JsonOptions));
        dto = RequestDto.Load(ticket);

        // 5. Price through the same RequestMapper and ValuationService as the CLI and web.
        var desk = new DeskEngine();
        var priced = desk.Price(dto);
        var security = Assert.Single(priced.Report.Securities);
        Assert.InRange(security.Price, 0, 200);
        Assert.Equal(MortgageRate(Months - 1) / 100, priced.Market.MortgageRate, 10);
        Assert.InRange(security.MeanPrincipal.Sum() / security.Face, .999999, 1.000001);

        // 6. Keep the selected S-curve and market, change only the collateral representation to live cohorts.
        dto.SourceCollateralVersion = null; // this is no longer the frozen snapshot collateral
        dto.Collateral.DynamicWac = true;
        dto.Collateral.FromDatabase = new CohortDto { Agency = "FRE", Vintage = 2020, Term = 360,
            AsOf = AsOf.ToString("yyyy-MM", CultureInfo.InvariantCulture) };
        var dynamicDeal = desk.Price(dto);
        var wac = dynamicDeal.Report.MeanWac!;
        Assert.NotNull(wac);
        Assert.Equal(priced.Market.Pool.Wac, wac[0]!.Value, 10);
        Assert.True(wac.Any(w => w is double v && Math.Abs(v - wac[0]!.Value) > 1e-5));
        var dynSecurity = Assert.Single(dynamicDeal.Report.Securities);
        Assert.InRange(dynSecurity.MeanPrincipal.Sum() / dynSecurity.Face, .999999, 1.000001);
    }

    private static double MortgageRate(int month) => 5 + 1.2 * Math.Sin(month / 5.0);

    private static byte[] CreateArchive()
    {
        var orig = new StringBuilder();
        var perf = new StringBuilder();
        var rng = new Random(42);
        for (int bucket = 0; bucket < 9; bucket++)
        {
            double pct = 3.5 + .5 * bucket, note = pct / 100;
            for (int loan = 0; loan < 160; loan++)
            {
                string id = $"F20Q1{bucket * 160 + loan:D7}";
                const double amount = 200_000;
                orig.AppendLine(LoanFiles.FreddieOrigination(id, amount, pct, 740, "CA"));
                for (int k = 1; k <= Months; k++)
                {
                    int period = YearMonth.Of(First.AddMonths(k - 1));
                    var cell = new PrepaymentCell(period, note, k, 0, MortgageRate(k - 1) / 100, 1, 0, 1, 1, 0);
                    bool payoff = k > 6 && rng.NextDouble() < PrepaymentCalibrator.ModelSmm(Truth, cell);
                    perf.AppendLine(LoanFiles.FreddieMonth(id, period, payoff ? 0 : k <= 6 ? null :
                        Amortization.ScheduledBalance(amount, note, 360, k), k, pct, payoff ? "01" : ""));
                    if (payoff) break;
                }
            }
        }
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("sample_orig_2020.txt").Open())) w.Write(orig.ToString());
            using (var w = new StreamWriter(zip.CreateEntry("sample_svcg_2020.txt").Open())) w.Write(perf.ToString());
        }
        return bytes.ToArray();
    }

    private sealed class FixtureHttp(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "example.invalid")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
            string id = uri.Query.Split('&')[0].Split('=')[1];
            var rows = new StringBuilder($"observation_date,{id}\n");
            for (int k = 0; k < Months; k++)
            {
                var d = First.AddMonths(k + 1).AddDays(-1);
                double value = id == "MORTGAGE30US" ? MortgageRate(k) : 3 + .03 * FredCollector.TreasuryCurve.Single(s => s.Id == id).TenorYears!.Value;
                rows.AppendLine(FormattableString.Invariant($"{d:yyyy-MM-dd},{value:R}"));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rows.ToString()) });
        }
    }
}

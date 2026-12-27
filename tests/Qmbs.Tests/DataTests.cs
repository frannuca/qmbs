using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Qmbs.Core;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests;

/// <summary>Synthetic agency files that follow the published layouts, used by the data tests.</summary>
internal static class LoanFiles
{
    public const string LoanA = "F20Q10000001", LoanB = "F20Q10000002";

    public static string FreddieOrigination(string id, double upb, double ratePct, int fico, string state, string purpose = "P")
    {
        var f = Enumerable.Repeat("", 32).ToArray();
        f[0] = fico.ToString(CultureInfo.InvariantCulture); f[1] = "202003"; f[2] = "N"; f[3] = "205002"; f[4] = "41860";
        f[5] = "000"; f[6] = "1"; f[7] = "P"; f[8] = "80"; f[9] = "35"; f[10] = upb.ToString(CultureInfo.InvariantCulture);
        f[11] = "80"; f[12] = ratePct.ToString(CultureInfo.InvariantCulture); f[13] = "R"; f[14] = "N"; f[15] = "FRM";
        f[16] = state; f[17] = "SF"; f[18] = "94100"; f[19] = id; f[20] = purpose; f[21] = "360"; f[22] = "02";
        f[23] = "BIG BANK"; f[24] = "BIG SERVICER"; f[30] = "N";
        return string.Join('|', f);
    }

    /// <param name="k">Payments made (remaining months = 360 − k).</param>
    public static string FreddieMonth(string id, int period, double? upb, int k, double ratePct, string zbc = "", string dlq = "0")
    {
        var f = Enumerable.Repeat("", 32).ToArray();
        f[0] = id; f[1] = period.ToString(CultureInfo.InvariantCulture);
        f[2] = upb?.ToString("F2", CultureInfo.InvariantCulture) ?? "0.00"; f[3] = dlq; f[4] = k.ToString(CultureInfo.InvariantCulture);
        f[5] = (360 - k).ToString(CultureInfo.InvariantCulture); f[8] = zbc; f[9] = zbc.Length > 0 ? period.ToString(CultureInfo.InvariantCulture) : "";
        f[10] = ratePct.ToString(CultureInfo.InvariantCulture);
        return string.Join('|', f);
    }

    public static string FannieRow(string id, string periodMmYyyy, double? upb, int age, string zbc = "")
    {
        var f = Enumerable.Repeat("", 108).ToArray();
        f[1] = id; f[2] = periodMmYyyy; f[3] = "R"; f[4] = "LENDER"; f[5] = "SERVICER"; f[7] = "6.250"; f[8] = "6.250";
        f[9] = "400000.00"; f[11] = upb?.ToString("F2", CultureInfo.InvariantCulture) ?? ""; f[12] = "360"; f[13] = "122022"; f[14] = "022023";
        f[15] = age.ToString(CultureInfo.InvariantCulture); f[16] = (360 - age).ToString(CultureInfo.InvariantCulture);
        f[18] = "012053"; f[19] = "75"; f[20] = "75"; f[21] = "1"; f[22] = "40"; f[23] = "720"; f[25] = "Y"; f[26] = "P";
        f[27] = "SF"; f[28] = "1"; f[29] = "P"; f[30] = "TX"; f[31] = "19100"; f[32] = "750"; f[34] = "FRM"; f[36] = "N";
        f[39] = "00"; f[41] = "N"; f[43] = zbc;
        return string.Join('|', f);
    }

    /// <summary>Two Freddie loans, Mar–Oct 2020: balances masked for six months, A pays off in Oct, B curtails 5,000.</summary>
    public static (string Orig, string Svcg) FreddieSample()
    {
        var orig = new StringBuilder()
            .AppendLine(FreddieOrigination(LoanA, 300_000, 3.875, 750, "CA"))
            .AppendLine(FreddieOrigination(LoanB, 200_000, 3.5, 9999, "TX", "N"));
        var svcg = new StringBuilder();
        for (int k = 1; k <= 8; k++)
        {
            int period = YearMonth.AddMonths(202003, k - 1);
            bool masked = k <= 6;
            double a = Amortization.ScheduledBalance(300_000, 0.03875, 360, k);
            double b = Amortization.ScheduledBalance(200_000, 0.035, 360, k) - (k == 8 ? 5_000 : 0);
            svcg.AppendLine(k == 8
                ? FreddieMonth(LoanA, period, 0, k, 3.875, zbc: "01")
                : FreddieMonth(LoanA, period, masked ? null : Math.Round(a, 2), k, 3.875));
            svcg.AppendLine(FreddieMonth(LoanB, period, masked ? null : Math.Round(b, 2), k, 3.5));
        }
        return (orig.ToString(), svcg.ToString());
    }

    public const string FredCsv = """
        observation_date,DGS1MO,DGS3MO,DGS6MO,DGS1,DGS2,DGS5,DGS10,DGS30,MORTGAGE30US
        2020-10-01,0.09,0.10,0.11,0.12,0.14,0.28,0.68,1.46,2.88
        2020-10-02,0.09,0.10,0.11,0.13,0.13,0.28,0.70,1.49,.
        """;
}

public sealed class DataTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-data-").FullName;

    /// <summary>Downloads folder, kept apart from the database so directory imports see only agency files.</summary>
    private string Inputs => Directory.CreateDirectory(Path.Combine(_dir, "in")).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string DbPath => Path.Combine(_dir, "db", "loans.db");

    private LoanDatabase SeededDatabase()
    {
        var (orig, svcg) = LoanFiles.FreddieSample();
        string zip = Path.Combine(Inputs, "sample_2020.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            // Servicing first in the archive: the collector must still import origination first.
            using (var w = new StreamWriter(archive.CreateEntry("sample_svcg_2020.txt").Open())) w.Write(svcg);
            using (var w = new StreamWriter(archive.CreateEntry("sample_orig_2020.txt").Open())) w.Write(orig);
        }
        File.WriteAllText(Path.Combine(Inputs, "fred.csv"), LoanFiles.FredCsv);
        var db = LoanDatabase.Open(DbPath);
        var results = new LoanDataCollector(db).Import([zip, Path.Combine(Inputs, "fred.csv")]);
        Assert.All(results, r => Assert.Equal("imported", r.Status));
        return db;
    }

    [Fact]
    public void YearMonthArithmeticAndParsing()
    {
        Assert.Equal(202101, YearMonth.AddMonths(202012, 1));
        Assert.Equal(201912, YearMonth.AddMonths(202001, -1));
        Assert.Equal(13, YearMonth.MonthsBetween(202001, 202102));
        Assert.Equal(202406, YearMonth.Parse("2024-06"));
        Assert.Equal(202406, YearMonth.Parse("202406"));
        Assert.Equal(202406, YearMonth.ParseMmYyyy("062024"));
    }

    [Fact]
    public void ScheduledBalanceAmortizesToZeroAndMatchesScheduledPrincipal()
    {
        double b0 = 100_000, r = 0.06;
        Assert.Equal(0, Amortization.ScheduledBalance(b0, r, 360, 360));
        double b1 = Amortization.ScheduledBalance(b0, r, 360, 1);
        Assert.Equal(b0 - b1, Amortization.ScheduledPrincipal(b0, r, 360), 8);
        double b10 = Amortization.ScheduledBalance(b0, r, 360, 10), b11 = Amortization.ScheduledBalance(b0, r, 360, 11);
        Assert.Equal(b10 - b11, Amortization.ScheduledPrincipal(b10, r, 350), 8);
    }

    [Fact]
    public void FreddieOriginationMapsFieldsAndSentinels()
    {
        var loan = FreddieMacLoanLevel.ParseOrigination(LoanFiles.FreddieOrigination(LoanFiles.LoanB, 200_000, 3.5, 9999, "TX", "N"));
        Assert.Equal("FRE:" + LoanFiles.LoanB, loan.LoanId);
        Assert.Equal(202003, loan.FirstPayment);
        Assert.Equal(0.035, loan.OriginalRate, 12);
        Assert.Equal(360, loan.OriginalTerm);
        Assert.Null(loan.CreditScore); // 9999 = not available
        Assert.Equal("941", loan.Zip3);
        Assert.Equal("N", loan.Purpose);
        Assert.Equal("BIG SERVICER", loan.Servicer);
        Assert.Equal("N", loan.InterestOnly);
    }

    [Theory]
    [InlineData("N|||N|2|N|9999", null, "N")]
    [InlineData("Y|||N|1|Y|762", null, "Y")]
    [InlineData("OTHER SERVICERS|Y||||2|N", "OTHER SERVICERS", "N")]
    [InlineData("BANK|N||||1|Y", "BANK", "Y")]
    public void FreddieOriginationDistinguishesSameLengthLayouts(string tail, string? servicer, string interestOnly)
    {
        const string common = "624|202606|N|205605|16860|0|1|P|35|49|150000|35|6|R|N|FRM|TN|SF|374|F26Q20000001|C|360|2|OTHER|";
        var loan = FreddieMacLoanLevel.ParseOrigination(common + tail);
        Assert.Equal(624, loan.CreditScore);
        Assert.Equal("OTHER", loan.Seller);
        Assert.Equal(servicer, loan.Servicer);
        Assert.Equal(interestOnly, loan.InterestOnly);
    }

    [Fact]
    public void ImportsZipInDependencyOrderEstimatesMaskedBalancesAndIsIdempotent()
    {
        using var db = SeededDatabase();
        var s = db.Summary();
        Assert.Equal(2, s.Loans);
        Assert.Equal(16, s.LoanMonths);
        Assert.Equal((202003, 202010), (s.FirstPeriod!.Value, s.LastPeriod!.Value));
        Assert.Contains(s.MarketSeries, m => m.Series == "DGS10" && m.Observations == 2);
        Assert.Contains(s.MarketSeries, m => m.Series == "MORTGAGE30US" && m.Observations == 1); // "." skipped

        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT upb, upb_reported FROM loan_month WHERE loan_id = 'FRE:F20Q10000001' AND period = 202005;";
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read());
            Assert.Equal(Amortization.ScheduledBalance(300_000, 0.03875, 360, 3), r.GetDouble(0), 6);
            Assert.Equal(0, r.GetInt64(1));
        }

        var again = new LoanDataCollector(db).Import([Inputs]);
        Assert.All(again.Where(r => r.Kind is not null), r => Assert.StartsWith("skipped", r.Status));
        var forced = new LoanDataCollector(db).Import([Inputs], force: true);
        Assert.Contains(forced, r => r.Status == "imported");
        Assert.Equal(16, db.Summary().LoanMonths);
    }

    [Fact]
    public void ServicingWithoutOriginationIsRejectedNotGuessed()
    {
        File.WriteAllText(Path.Combine(Inputs, "sample_svcg_2021.txt"),
            LoanFiles.FreddieMonth("F21Q10000009", 202101, null, 1, 3.0) + "\n" + "garbage\n");
        using var db = LoanDatabase.Open(DbPath);
        var result = Assert.Single(new LoanDataCollector(db).Import([Inputs]));
        Assert.Equal((0L, 2L), (result.Rows, result.Rejected));
    }

    [Fact]
    public void FannieRowsCarryOriginationAndMaskedBalances()
    {
        var (loan, month) = FannieMaeLoanPerformance.Parse(LoanFiles.FannieRow("100000000001", "052023", null, 3));
        Assert.Equal("FNM:100000000001", loan.LoanId);
        Assert.Equal((202302, 202212), (loan.FirstPayment, loan.OriginationDate!.Value));
        Assert.Equal(0.0625, loan.OriginalRate, 12);
        Assert.Equal(720, loan.CreditScore);
        Assert.Equal(202305, month.Period);
        Assert.False(month.UpbReported);
        Assert.Equal(Amortization.ScheduledBalance(400_000, 0.0625, 360, 3), month.Upb, 6);

        File.WriteAllText(Path.Combine(Inputs, "2023Q1.csv"), string.Join('\n',
            LoanFiles.FannieRow("100000000001", "052023", null, 3),
            LoanFiles.FannieRow("100000000001", "062023", 397_000, 4),
            LoanFiles.FannieRow("100000000001", "072023", 0, 5, zbc: "01")));
        using var db = LoanDatabase.Open(DbPath);
        var result = Assert.Single(new LoanDataCollector(db).Import([Inputs]));
        Assert.Equal((LoanFileKind.FannieMaePerformance, 3L), (result.Kind!.Value, result.Rows));
        Assert.Equal((1L, 3L), (db.Summary().Loans, db.Summary().LoanMonths));
    }

    [Fact]
    public void Burnout_uses_only_available_history_and_active_loans()
    {
        using var db = SeededDatabase();
        var filter = new CohortFilter { States = ["CA"] };
        var options = new PoolOptions(AsOf: 202009) { BurnoutThrough = new DateOnly(2020, 9, 15) };
        Assert.Throws<InvalidDataException>(() => CohortPoolBuilder.Build(db, filter, options));
        db.UpsertSeries("MORTGAGE30US", Enumerable.Range(3, 7).Select(m => (new DateOnly(2020, m, 1), 3.0))
            .Append((new DateOnly(2020, 9, 20), 8.0)), "test");
        var pool = CohortPoolBuilder.Build(db, filter, options).Pool;
        Assert.Equal(7 * (.03875 - .03) / 12, pool.InitialBurnout!.Value, 12);
    }

    [Fact]
    public void CohortPoolIsBalanceWeightedRepresentativeLoan()
    {
        using var db = SeededDatabase();
        var c = CohortPoolBuilder.Build(db, new CohortFilter { Agency = "FRE", VintageFrom = 2020, VintageTo = 2020 },
            new PoolOptions(AsOf: 202009, FeeStrip: 0.005));
        double a = Math.Round(Amortization.ScheduledBalance(300_000, 0.03875, 360, 7), 2);
        double b = Math.Round(Amortization.ScheduledBalance(200_000, 0.035, 360, 7), 2);
        Assert.Equal(2, c.Loans);
        Assert.Equal(a + b, c.Pool.Balance, 6);
        Assert.Equal((a * 0.03875 + b * 0.035) / (a + b), c.Pool.Wac, 12);
        Assert.Equal(c.Pool.Wac - 0.005, c.Pool.NetCoupon, 12);
        Assert.Equal((353, 7), (c.Pool.Wam, c.Pool.Wala));
        Assert.Equal(750, c.WaCreditScore!.Value, 9); // loan B's FICO is missing
        Assert.Equal(PaymentDelays.Umbs, c.Pool.PaymentDelayDays);

        // Default as-of = latest month: loan A has paid off, only B remains.
        var latest = CohortPoolBuilder.Build(db, new CohortFilter { Agency = "FRE" });
        Assert.Equal((202010, 1L), (latest.AsOf, latest.Loans));
        Assert.Throws<InvalidDataException>(() => CohortPoolBuilder.Build(db, new CohortFilter { States = ["NY"] }));
        Assert.Equal(1, CohortPoolBuilder.Build(db, new CohortFilter { States = ["ca"] }, new PoolOptions(AsOf: 202009)).Loans);
    }

    [Fact]
    public void DynamicWac_database_cohorts_preserve_balance_coupon_and_history()
    {
        using var db = SeededDatabase();
        db.UpsertSeries("MORTGAGE30US", Enumerable.Range(3, 7).Select(m => (new DateOnly(2020, m, 1), 3.0)), "test");
        var filter = new CohortFilter { Agency = "FRE" };
        var options = new PoolOptions(AsOf: 202009) { BurnoutThrough = new DateOnly(2020, 9, 15) };
        var aggregate = CohortPoolBuilder.Build(db, filter, options).Pool;
        var dynamicPool = CohortPoolBuilder.Build(db, filter, options with { DynamicWac = true }).Pool;
        var cohorts = dynamicPool.Cohorts!;
        Assert.Equal(2, cohorts.Count);
        Assert.Equal(aggregate.Balance, dynamicPool.Balance, 6);
        Assert.Equal(aggregate.Wac, dynamicPool.Wac, 12);
        Assert.Equal(aggregate.InitialBurnout!.Value, dynamicPool.InitialBurnout!.Value, 12);
        Assert.Equal(7 * (.03875 - .03) / 12, cohorts.Max(c => c.InitialBurnout)!.Value, 12);
        Assert.Equal(7 * (.035 - .03) / 12, cohorts.Min(c => c.InitialBurnout)!.Value, 12);
    }

    [Fact]
    public void SpeedsCountPayoffsAndCurtailmentsAgainstSchedule()
    {
        using var db = SeededDatabase();
        var rows = PrepaymentSpeeds.Compute(db, new CohortFilter());
        Assert.Equal(7, rows.Count); // Apr..Oct (March has no prior month)
        Assert.All(rows.Where(r => r.Period < 202010), r => Assert.Equal(0, r.Smm, 9));

        var oct = rows.Single(r => r.Period == 202010);
        double a7 = Math.Round(Amortization.ScheduledBalance(300_000, 0.03875, 360, 7), 2);
        double b7 = Math.Round(Amortization.ScheduledBalance(200_000, 0.035, 360, 7), 2);
        double expA = a7 - Amortization.ScheduledPrincipal(a7, 0.03875, 353);
        double expB = b7 - Amortization.ScheduledPrincipal(b7, 0.035, 353);
        double b8 = Math.Round(Amortization.ScheduledBalance(200_000, 0.035, 360, 8) - 5_000, 2);
        Assert.Equal((expA + (expB - b8)) / (expA + expB), oct.Smm, 9);
        Assert.Equal(1, oct.Payoffs);
        Assert.Equal(1 - Math.Pow(1 - oct.Smm, 12), oct.Cpr, 12);

        // PMMS for October 2020 averages the one valid weekly print (2.88%).
        Assert.Equal(0.0288, oct.MarketRate!.Value, 12);
        Assert.Equal(oct.Wac - 0.0288, oct.Incentive!.Value, 12);
    }

    [Fact]
    public void TreasuryCurveRepricesCmtParYieldsAndSetsMortgageSpread()
    {
        using var db = SeededDatabase();
        var market = new DatabaseMarket(db);
        var date = new DateOnly(2020, 10, 3); // Saturday: uses Friday's prints
        var curve = market.TreasuryCurve(date);
        Assert.Equal(date, curve.ReferenceDate);
        Assert.Equal(0.0070, curve.ParSwapRate(0, 10, 2), 10);
        Assert.Equal(0.0149, curve.ParSwapRate(0, 30, 2), 10);
        Assert.Equal(1 / (1 + 0.0013), curve.DiscountFactor(1), 10);

        // PMMS 2.88% from Oct 1 (Oct 2 is missing) minus the 10Y zero yield.
        Assert.Equal(0.0288 - curve.ZeroRate(10), market.MortgageSpread(curve, date), 12);
        Assert.Throws<InvalidDataException>(() => market.TreasuryCurve(new DateOnly(2021, 6, 1)));
    }

    [Fact]
    public void FredCollectorParsesCsvAndApiPayloads()
    {
        var csv = FredCollector.ParseCsv(new StringReader("DATE,DGS10\n2024-06-03,4.40\n2024-06-04,.\n2024-06-05,4.29\n"));
        Assert.Equal([(new DateOnly(2024, 6, 3), 4.40), (new DateOnly(2024, 6, 5), 4.29)], csv["DGS10"]);
        Assert.Throws<InvalidDataException>(() => FredCollector.ParseCsv(new StringReader("foo,bar\n")));

        const string json = """{"observations":[{"date":"2024-06-06","value":"6.99"},{"date":"2024-06-13","value":"."}]}""";
        var api = FredCollector.ParseApiJson(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.Equal([(new DateOnly(2024, 6, 6), 6.99)], api);
    }

    [Fact]
    public async Task FredCollectorStoresFetchedSeries()
    {
        var handler = new StubHandler(req => req.RequestUri!.Host == "api.stlouisfed.org"
            ? """{"observations":[{"date":"2024-06-06","value":"6.99"}]}"""
            : "observation_date,DGS10\n2024-06-03,4.40\n");
        using var http = new HttpClient(handler);
        using var db = LoanDatabase.Open(DbPath);

        var csv = await new FredCollector(http).CollectAsync(db, ["DGS10"], new DateOnly(2024, 1, 1));
        Assert.Equal(1, csv["DGS10"]);
        Assert.Contains("fredgraph.csv?id=DGS10&cosd=2024-01-01", handler.LastUri);

        var api = await new FredCollector(http, apiKey: "k").CollectAsync(db, ["MORTGAGE30US"]);
        Assert.Equal(1, api["MORTGAGE30US"]);
        Assert.Contains("series_id=MORTGAGE30US", handler.LastUri);
        Assert.Equal(6.99, db.Observation("MORTGAGE30US", new DateOnly(2024, 6, 10))!.Value.Value);

        handler.Status = HttpStatusCode.Forbidden;
        await Assert.ThrowsAsync<HttpRequestException>(() => new FredCollector(http).FetchAsync("DGS10"));
    }

    [Fact]
    public void PricesACohortFromTheDatabase()
    {
        using var db = SeededDatabase();
        var date = new DateOnly(2020, 10, 2);
        var curve = new DatabaseMarket(db).TreasuryCurve(date);
        var spread = new DatabaseMarket(db).MortgageSpread(curve, date);
        var pool = CohortPoolBuilder.Build(db, new CohortFilter(), new PoolOptions(NotAfter: YearMonth.Of(date))).Pool;
        var market = new MarketEnvironment(date, new HullWhiteModel(curve, 0.03, 0.009), new MortgageRateModel(MortgageRateKind.TenorYield, 10, spread));
        var settings = new PricingSettings(new SimulationSpec(2000, 11, true), DiscountConvention.Continuous, ComputeRisk: false);
        var report = Fixtures.Service().Value(
            new ValuationRequest(new PassThrough(pool), new RefinanceModel(), market, settings));
        var price = Assert.Single(report.Securities).Price;
        Assert.InRange(price, 95, 115);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string> body) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string LastUri { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body(request)) });
        }
    }
}

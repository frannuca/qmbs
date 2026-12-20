using System.IO.Compression;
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

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 17 — from public loan-level data to a price (Sec. 3.2 and Prop. 4.3 applied to data).
/// Agency files (Freddie Mac SFLLD, Fannie Mae SF Loan Performance) and FRED rates are imported into SQLite; a cohort of
/// loans becomes one representative pool; its history gives observed speeds; FRED gives the curve and mortgage spread.
/// The synthetic files here follow the published layouts (see LoanFiles in DataTests.cs): two Freddie loans,
/// Mar–Oct 2020, balances masked for six months, loan A pays off in October, loan B curtails 5,000.
/// Code: src/Qmbs.Data (LoanDataCollector, Sources/*, Analytics/*).
/// </summary>
public sealed class LoanDataToPricing : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-tutorial-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private LoanDatabase Import()
    {
        var (orig, svcg) = LoanFiles.FreddieSample();
        string inputs = Directory.CreateDirectory(Path.Combine(_dir, "downloads")).FullName;
        string zip = Path.Combine(inputs, "sample_2020.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("sample_orig_2020.txt").Open())) w.Write(orig);
            using (var w = new StreamWriter(archive.CreateEntry("sample_svcg_2020.txt").Open())) w.Write(svcg);
        }
        File.WriteAllText(Path.Combine(inputs, "fred.csv"), LoanFiles.FredCsv);
        var db = LoanDatabase.Open(Path.Combine(_dir, "qmbs.db"));
        new LoanDataCollector(db).Import([inputs]); // what `qmbs data import downloads/` does
        return db;
    }

    [Fact]
    public void Step1_One_origination_line_becomes_one_loan_record()
    {
        // Pipe-delimited, fixed field positions; rates arrive in percent and are stored as decimals.
        var loan = FreddieMacLoanLevel.ParseOrigination(LoanFiles.FreddieOrigination(LoanFiles.LoanA, 300_000, 3.875, 750, "CA"));
        Assert.Equal("FRE:" + LoanFiles.LoanA, loan.LoanId);
        Assert.Equal(0.03875, loan.OriginalRate, 12);
        Assert.Equal(300_000, loan.OriginalUpb);
        Assert.Equal(360, loan.OriginalTerm);
    }

    [Fact]
    public void Step2_Importing_stores_loans_and_months_and_fills_masked_balances_from_the_schedule()
    {
        using var db = Import();
        Assert.Equal((2L, 16L), (db.Summary().Loans, db.Summary().LoanMonths)); // 8 months each, A's last is its payoff

        // The first six months are masked by the agency; the importer stores the scheduled balance (Tutorial 02,
        // Cor. 2.3) and flags it, so analytics can tell estimates from reported numbers.
        var pool = CohortPoolBuilder.Build(db, new CohortFilter(), new PoolOptions(AsOf: 202006));
        Assert.Equal(0, pool.ReportedBalanceShare);
        Assert.Equal(1, CohortPoolBuilder.Build(db, new CohortFilter(), new PoolOptions(AsOf: 202009)).ReportedBalanceShare);
    }

    [Fact]
    public void Step3_A_cohort_becomes_one_representative_loan()
    {
        // Sec. 3.2: balance-weighted WAC, WAM, WALA of the active loans in one month; net coupon = WAC − fee strip.
        using var db = Import();
        var c = CohortPoolBuilder.Build(db, new CohortFilter { Agency = "FRE", VintageFrom = 2020, VintageTo = 2020 },
            new PoolOptions(AsOf: 202009));
        double a = c.Pool.Balance; // sanity: both loans are still active in September
        Assert.Equal(2, c.Loans);
        Assert.InRange(c.Pool.Wac, 0.035, 0.03875);
        Assert.Equal(c.Pool.Wac - 0.0075, c.Pool.NetCoupon, 12);
        Assert.Equal((353, 7), (c.Pool.Wam, c.Pool.Wala));
        Assert.True(a > 490_000);
    }

    [Fact]
    public void Step4_History_gives_observed_speeds_to_check_the_prepayment_model()
    {
        // Prop. 4.3 on data: SMM = unscheduled principal / (start balance − scheduled principal); October has a
        // payoff and a curtailment, the other months prepay nothing.
        using var db = Import();
        var speeds = PrepaymentSpeeds.Compute(db, new CohortFilter());
        Assert.All(speeds.Where(s => s.Period < 202010), s => Assert.Equal(0, s.Smm, 9));
        var october = speeds.Single(s => s.Period == 202010);
        Assert.InRange(october.Smm, 0.6, 0.62); // loan A (60% of the balance) left, plus B's curtailment
        Assert.Equal(1 - Math.Pow(1 - october.Smm, 12), october.Cpr, 12);
        // With PMMS collected, each month also has the refinancing incentive: plot Cpr against it for the S-curve.
        Assert.Equal(october.Wac - 0.0288, october.Incentive!.Value, 12);
    }

    [Fact]
    public void Step5_FRED_Treasury_yields_give_the_curve_and_PMMS_gives_the_mortgage_spread()
    {
        using var db = Import();
        var market = new DatabaseMarket(db);
        var date = new DateOnly(2020, 10, 2);
        var curve = market.TreasuryCurve(date);                 // CMT par yields bootstrapped (Tutorial 08)
        double spread = market.MortgageSpread(curve, date);     // PMMS − model 10y zero yield (Tutorial 09, Step 5)
        Assert.Equal(0.0070, curve.ParSwapRate(0, 10, 2), 10);
        Assert.Equal(0.0288 - curve.ZeroRate(10), spread, 12);
    }

    [Fact]
    public void Step6_Price_the_cohort_like_any_other_pool()
    {
        using var db = Import();
        var date = new DateOnly(2020, 10, 2);
        var dbMarket = new DatabaseMarket(db);
        var curve = dbMarket.TreasuryCurve(date);
        var pool = CohortPoolBuilder.Build(db, new CohortFilter(), new PoolOptions(NotAfter: YearMonth.Of(date))).Pool;
        var market = new MarketEnvironment(date, new HullWhiteModel(curve, 0.03, 0.009),
            new MortgageRateModel(MortgageRateKind.TenorYield, 10, dbMarket.MortgageSpread(curve, date)));
        var settings = new PricingSettings(new SimulationSpec(2000, 11), ComputeRisk: false);
        var v = Fixtures.Service(KernelPreference.Managed).Value(new ValuationRequest(new PassThrough(pool), new RefinanceModel(), market, settings));
        Assert.InRange(v.Securities[0].Price, 95, 115);
    }
}

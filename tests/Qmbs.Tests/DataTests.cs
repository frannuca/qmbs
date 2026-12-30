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
using Qmbs.Desk;
using Qmbs.Requests;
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
    public void Pool_ids_follow_the_terms_unless_custom_and_survive_reopening()
    {
        var d = new PoolDefinition { Id = "  ", FromLoans = true, Vintage = 2020, Month = "2020-09",
            MinRate = 0.03, MaxRate = 0.04 };
        const string name = "UMBS30-FRE-2020-NOTE-3.0-4.0";
        Assert.Equal(name, d.ResolveId());
        Assert.Equal(name + "-3", d.ResolveId([name.ToLowerInvariant(), name + "-2"]));
        Assert.Equal("UMBS30-5.5", new PoolDefinition { Coupon = 0.055 }.ResolveId());
        Assert.Equal("CUSTOM", (d with { Id = "CUSTOM" }).ResolveId());
        using (var db = SeededDatabase())
        {
            d.Preview(db).Save(db, 0);
            (d with { Month = "2020-10" }).Preview(db).Save(db, 1);
        }
        using var reopened = LoanDatabase.Open(DbPath, readOnly: true);
        var history = PoolSnapshot.List(reopened);
        Assert.Equal(2, history.Count);
        Assert.All(history, s => Assert.Equal(name, s.Pool.Id));
        var dto = new RequestDto();
        history[1].Apply(dto, history[1].AsOf);
        Assert.Equal(name, dto.Collateral.Id);
        Assert.Equal(history[1].Pool.Balance, dto.Collateral.Balance);
    }

    [Fact]
    public void Catalogue_keeps_monthly_snapshots_and_rejects_stale_edits()
    {
        var d = new PoolDefinition { Id = "FRE-20", FromLoans = true, Vintage = 2020, Month = "2020-09" };
        using (var db = SeededDatabase())
        {
            var september = d.Preview(db).Save(db, 0);
            Assert.Equal(2, september.Loans);
            var october = (d with { Month = "2020-10" }).Preview(db);
            october.Save(db, september.Revision);
            Assert.Throws<InvalidOperationException>(() => october.Save(db, september.Revision));
            Assert.Throws<InvalidOperationException>(() => (d with { Id = "fre-20" }).Preview(db).Save(db, 0));
        }
        using var reopened = LoanDatabase.Open(DbPath, readOnly: true);
        var rows = PoolSnapshot.List(reopened);
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows[0].Loans);
        Assert.Equal(2, rows[1].Loans);
        Assert.Equal(0.035, rows[0].Pool.Wac, 8);
        Assert.Equal(0.0275, rows[0].Pool.NetCoupon, 8);
        Assert.Equal(2020, rows[0].Definition.Filter.VintageFrom);
        Assert.True(rows[0].Pool.Balance < rows[1].Pool.Balance);
    }

    [Fact]
    public void Catalogue_suggests_latest_active_month_for_exact_filters_without_changing_explicit_dates()
    {
        using var db = SeededDatabase();
        var d = new PoolDefinition { Id = "FRE20", FromLoans = true, Vintage = 2020 };
        Assert.Equal("2020-10", d.Preview(db).Definition.Month);
        // Only loan A qualifies. Its October row is a payoff.
        d.MinRate = 0.038;
        Assert.Equal("2020-09", d.Preview(db).Definition.Month);
        Assert.Equal("2020-08", (d with { Month = "2020-08" }).Preview(db).Definition.Month);
        var missing = Assert.Throws<InvalidDataException>(() => (d with { Month = "2020-12" }).Preview(db));
        Assert.Contains("2020-09", missing.Message);
        var empty = Assert.Throws<InvalidDataException>(() => (d with { MinRate = 0.09 }).Preview(db));
        Assert.Contains("No active loans", empty.Message);
        var coupon = Assert.Throws<ArgumentException>(() => (d with { Coupon = 0.055 }).Preview(db));
        Assert.Contains("exceeds cohort WAC", coupon.Message);
    }

    [Fact]
    public void Manual_dynamic_pool_round_trips_groups_across_revisions_and_pricing()
    {
        var definition = new PoolDefinition
        {
            DynamicWac = true, Month = "2026-11", Coupon = .055,
            Cohorts = [new(500_000, .06, 360, 0, 0), new(500_000, .07, 300, 60, .01)]
        };
        using (var db = SeededDatabase())
        {
            var original = definition.Preview(null).Save(db, 0);
            Assert.Equal("UMBS30-5.5-DYNAMIC", original.Pool.Id);
            Assert.Equal(330, original.Pool.Wam);
            Assert.Equal(30, original.Pool.Wala);
            Assert.Equal(.065, original.Pool.Wac, 9);
            Assert.Equal(360, original.Pool.ProjectionMonths);
            var revised = definition with { Cohorts = [definition.Cohorts[0], definition.Cohorts[1] with { Balance = 250_000 }] };
            revised.Preview(null).Save(db, 1);
        }
        using var reopened = LoanDatabase.Open(DbPath, readOnly: true);
        var history = PoolSnapshot.List(reopened);
        Assert.Equal(2, history.Count);
        Assert.Equal(.19 / 3, history[0].Pool.Wac, 9);
        var dto = new RequestDto();
        history[1].Apply(dto, new(2026, 12, 18));
        Assert.True(dto.Collateral.DynamicWac);
        Assert.Null(dto.Collateral.FromDatabase);
        Assert.Equal(definition.Cohorts, RequestMapper.BuildPool(dto).Cohorts);
        dto.Collateral.Cohorts![1].NoteRate = .08;
        Assert.Equal(.07, history[1].Definition.Cohorts![1].NoteRate);
        Assert.Throws<ArgumentException>(() => (definition with { Cohorts = [] }).Preview(null));
        Assert.Throws<ArgumentException>(() => (definition with { FromLoans = true }).Preview(reopened));
        Assert.Throws<ArgumentException>(() => (definition with { Term = 300 }).Preview(null));
        Assert.Throws<ArgumentException>(() => (definition with { Coupon = .09 }).Preview(null));
    }

    [Fact]
    public void Archived_run_replays_frozen_FRED_and_loan_groups_after_a_market_refresh()
    {
        using var db = SeededDatabase();
        var date = new DateOnly(2020, 9, 30);
        foreach (string series in new[] { "DGS1MO", "DGS1", "DGS5", "DGS10", "DGS30", "MORTGAGE30US" })
            db.UpsertSeries(series, [(date, series == "MORTGAGE30US" ? 3.5 : 2.0)], "test");
        var dto = new RequestDto
        {
            Database = DbPath, ValuationDate = date,
            Market = new() { Curve = new() { FromDatabase = "treasury" },
                MortgageRate = new() { SpreadFromDatabase = "MORTGAGE30US" } },
            Collateral = new() { DynamicWac = true, InitialBurnout = .012,
                FromDatabase = new() { Agency = "FRE", Vintage = 2020, AsOf = "2020-09" } },
            Simulation = new() { Paths = 32, Seed = 9 }, Risk = new() { Compute = false }
        };
        dto.Market.RateModel.Calibrate = CalibrationPanels.Synthetic(RequestMapper.BuildCurve(dto), false);
        var desk = new DeskEngine();
        var expected = desk.Price(dto);
        var inputs = RunInputs.Capture(dto, new(TradeQuestion.Rates, 50000, 35));
        var (deal, result) = inputs.Execute(desk);
        Assert.Equal(expected.Quoted.Single().Price, deal.Quoted.Single().Price, 10);
        Assert.NotNull(dto.Collateral.FromDatabase);
        long id = new PricingRun("Repro", inputs, RunOutput.From(deal, result)).Save(DbPath);
        var config = inputs with { Analysis = null, ScenarioDefaults = inputs.Analysis };
        long configId = new PricingRun("Reusable", config).Save(DbPath);
        Assert.Equal(configId, Assert.Single(PricingRun.Search(DbPath, "", 0, -1, configurationsOnly: true)).Id);
        var restored = PricingRun.Load(DbPath, configId).Inputs;
        Assert.Null(restored.Analysis);
        Assert.Equal(inputs.Analysis, restored.ScenarioDefaults);
        db.UpsertSeries("DGS10", [(date, 3.0)], "test");
        db.UpsertSeries("MORTGAGE30US", [(date, 4.5)], "test");
        var run = PricingRun.Load(DbPath, id);
        Assert.Null(run.Inputs.Request.Database);
        Assert.Null(run.Inputs.Request.Collateral.FromDatabase);
        Assert.Equal(2, run.Inputs.Request.Collateral.Cohorts!.Count);
        Assert.Equal(.035, run.Inputs.Sources.Mortgage!.Rate);
        Assert.Equal(.02, run.Inputs.Sources.Treasury!.Single(x => x.Series == "DGS10").Yield);
        Assert.Equal(3, run.Output!.Scenarios!.Count);
        Assert.Equal(deal.Calibration!.Sigma, run.Output.Calibration!.Sigma);
        var (replay, guided) = run.Inputs.Execute(desk);
        Assert.Equal(50000, guided!.Face);
        Assert.Equal(deal.Quoted.Single().Price, replay.Quoted.Single().Price);
        Assert.Equal(deal.Report.MeanWac, replay.Report.MeanWac);
    }

    [Fact]
    public void Named_inputs_load_independently_and_bulk_deletion_preserves_saved_configurations()
    {
        using var db = SeededDatabase();
        var date = new DateOnly(2026, 6, 30);
        var dto = new RequestDto { ValuationDate = date };
        dto.Market.Curve.FlatRate = .04;
        dto.Prepayment.RefiMidpoint = .012;
        var panel = CalibrationPanels.Synthetic(RequestMapper.BuildCurve(dto), false);
        dto.Market.RateModel.Calibrate = panel;
        // Older databases may contain a duplicate collateral library alongside pool revisions.
        using var legacy = db.Connection.CreateCommand();
        legacy.CommandText = "INSERT INTO named_calibration(kind,name,as_of,detail,payload) VALUES ('Collateral','Old pool','2026-06-30','','{}')";
        legacy.ExecuteNonQuery();
        long quotes = CalibrationInput.Save(DbPath, "June", CalibrationKind.Swaptions, dto);
        long speeds = CalibrationInput.Save(DbPath, "June", CalibrationKind.Speeds, dto);
        var fit = RequestMapper.BuildRateModel(dto, RequestMapper.BuildCurve(dto)).Calibration!;
        var rates = CalibrationInput.Save(DbPath, "Fitted", CalibrationKind.Rates, dto, fit);
        var rows = CalibrationInput.List(DbPath);
        Assert.Equal(3, rows.Count);
        var target = new RequestDto { ValuationDate = date };
        target.Market.Curve.FlatRate = .03;
        var collateral = target.Collateral;
        var speed = rows.Single(r => r.Id == speeds);
        Assert.Throws<ArgumentException>(() => CalibrationInput.Load(DbPath, speed, date.AddDays(-1)));
        CalibrationInput.Load(DbPath, speed, date).Apply(target);
        var savedRate = CalibrationInput.Load(DbPath, rows.Single(r => r.Id == rates), date);
        Assert.Equal(panel.Swaptions.Count, savedRate.FitPanel!.Swaptions.Count);
        Assert.Equal(fit.ModelVols.ToArray(), savedRate.SavedFit!.ModelVols.ToArray());
        savedRate.Apply(target);
        Assert.Equal(fit.Sigma, target.Market.RateModel.Sigma);
        Assert.Null(target.Market.RateModel.Calibrate);
        Assert.Equal(.03, target.Market.Curve.FlatRate);
        Assert.Same(collateral, target.Collateral);
        var config = new PricingRun("Test", RunInputs.Capture(target, null)).Save(DbPath);
        CalibrationInput.Load(DbPath, rows.Single(r => r.Id == quotes), date).Apply(target);
        Assert.Equal(panel.Swaptions.Count, target.Market.RateModel.Calibrate!.Swaptions.Count);
        Assert.Throws<InvalidOperationException>(() => CalibrationInput.Delete(DbPath, [rates, -1]));
        Assert.Equal(3, CalibrationInput.List(DbPath).Count);
        CalibrationInput.Delete(DbPath, [rates, speeds]);
        Assert.Equal(quotes, Assert.Single(CalibrationInput.List(DbPath)).Id);
        var restored = PricingRun.Load(DbPath, config).Inputs.Request;
        Assert.Equal(.012, restored.Prepayment.RefiMidpoint);
        Assert.Equal(fit.Sigma, restored.Market.RateModel.Sigma);
    }

    [Fact]
    public void Bulk_snapshot_removal_rolls_back_after_concurrent_market_refresh()
    {
        using var db = SeededDatabase();
        var original = new SwaptionSurface(new(2026, 6, 30), "Test", "USD", "ATM_NORMAL_BP", [new("1Y", "5Y", 80)]);
        original.Save(db);
        (original with { Source = "Another" }).Save(db);
        var rows = CalibrationArchive.List(DbPath, true);
        (original with { Quotes = [new("1Y", "5Y", 81)] }).Save(db);
        Assert.Throws<InvalidOperationException>(() => CalibrationArchive.Delete(DbPath, rows));
        Assert.Equal(2, CalibrationArchive.List(DbPath, true).Count);
        CalibrationArchive.Delete(DbPath, CalibrationArchive.List(DbPath, true));
        Assert.Empty(CalibrationArchive.List(DbPath, true));
    }

    [Theory]
    [InlineData(180)]
    [InlineData(360)]
    public void Term_selected_pools_exclude_extended_maturities_before_aggregation(int term)
    {
        using var db = SeededDatabase();
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE loan SET orig_term=$term;
            UPDATE loan_month SET remaining_months=CASE WHEN loan_id LIKE '%000001' THEN $term ELSE 480 END
                WHERE period=202009;
            UPDATE loan_month SET remaining_months=480 WHERE period=202010;
            """;
        cmd.Parameters.AddWithValue("$term", term);
        cmd.ExecuteNonQuery();
        var filter = new CohortFilter { Agency = "FRE", Term = term };
        Assert.Equal(202009, CohortPoolBuilder.LatestActivePeriod(db, filter));
        Assert.Equal(1, CohortPoolBuilder.Availability(db, filter, 202009).ActiveLoans);
        var options = new PoolOptions(AsOf: 202009);
        var fixedPool = CohortPoolBuilder.Build(db, filter, options);
        var dynamicPool = CohortPoolBuilder.Build(db, filter, options with { DynamicWac = true, Grouping = new(null, null, null) });
        Assert.Equal(1, fixedPool.Loans);
        Assert.Equal(term, fixedPool.Pool.Wam);
        Assert.Equal(fixedPool.Pool.Balance, dynamicPool.Pool.Balance);
        Assert.Equal(term, Assert.Single(dynamicPool.Pool.Cohorts!).RemainingTerm);
        Assert.Equal(2, CohortPoolBuilder.Build(db, new CohortFilter(), options).Loans);
    }

    [Fact]
    public void Removing_pools_checks_latest_revisions_and_preserves_saved_inputs()
    {
        using var db = SeededDatabase();
        var definition = new PoolDefinition { Id = "A", FromLoans = true, Vintage = 2020, Month = "2020-09" };
        var a = definition.Preview(db).Save(db, 0);
        var b = (definition with { Id = "B" }).Preview(db).Save(db, 0);
        var dto = new RequestDto();
        a.Apply(dto, a.AsOf);
        var id = new PricingRun("Keep", RunInputs.Capture(dto, null, a)).Save(DbPath);
        b.Save(db, 1);
        Assert.Throws<InvalidOperationException>(() => db.RemovePools([("A", 1), ("B", 1)]));
        Assert.Equal(3, PoolSnapshot.List(db).Count);
        db.RemovePools([("A", 1), ("B", 2)]);
        Assert.Empty(PoolSnapshot.List(db));
        Assert.Equal("A", PricingRun.Load(DbPath, id).Inputs.Sources.Pool!.Pool.Id);
        Assert.Equal(3, b.Save(db, 0).Revision);
        Assert.Throws<InvalidOperationException>(() => db.RemovePools([("B", 2)]));
        Assert.Equal(3, Assert.Single(PoolSnapshot.List(db)).Revision);
    }

    [Fact]
    public void Run_batch_delete_is_atomic_and_keeps_unselected_copies()
    {
        using var db = SeededDatabase();
        var inputs = RunInputs.Capture(new RequestDto(), null);
        var a = new PricingRun("A", inputs).Save(DbPath);
        var b = new PricingRun("B", inputs).Save(DbPath);
        var keep = new PricingRun("Keep", inputs, ParentId: a).Save(DbPath);
        Assert.Throws<InvalidDataException>(() => PricingRun.DeleteMany(DbPath, [a, -1]));
        Assert.Equal("A", PricingRun.Load(DbPath, a).Name);
        PricingRun.DeleteMany(DbPath, [a, b]);
        Assert.Equal(keep, Assert.Single(PricingRun.Search(DbPath, "", 0, 10)).Id);
        Assert.Equal("Keep", PricingRun.Load(DbPath, keep).Name);
    }

    [Fact]
    public void Pricing_history_preserves_program_revision_and_independent_copies()
    {
        using var db = SeededDatabase();
        var pool = new PoolDefinition { DynamicWac = true, Month = "2026-11", Coupon = .055,
            Cohorts = [new(500_000, .06, 360, 0, 0), new(500_000, .07, 300, 60, .01)] }.Preview(null).Save(db, 0);
        var dto = new RequestDto();
        pool.Apply(dto, new(2026, 12, 18));
        var inputs = RunInputs.Capture(dto, null, pool);
        long original = new PricingRun("Desk's run", inputs).Save(DbPath);
        long copy = new PricingRun("Copy", inputs, ParentId: original).Save(DbPath);
        Assert.Equal(copy, Assert.Single(PricingRun.Search(DbPath, "", 0, 1)).Id);
        Assert.Equal(original, Assert.Single(PricingRun.Search(DbPath, "DESK'S", 0, 10)).Id);
        PricingRun.Delete(DbPath, original);
        Assert.Throws<InvalidDataException>(() => PricingRun.Load(DbPath, original));
        var saved = PricingRun.Load(DbPath, copy);
        Assert.Equal(original, saved.ParentId);
        Assert.Equal("UMBS", saved.Inputs.Sources.Pool!.Definition.Program);
        Assert.Equal(pool.Revision, saved.Inputs.Sources.Pool.Revision);
        Assert.Single(PoolSnapshot.List(db));
        Assert.False(Assert.Single(PricingRun.Search(DbPath, "2026-12", 0, 10)).Completed);
    }

    [Fact]
    public void Grouping_distinguishes_omitted_intervals_from_explicit_nulls()
    {
        var dto = DealTemplates.FromJson("""{"collateral":{"fromDatabase":{"grouping":{"ageMonths":null}}}}""");
        Assert.Equal(new BorrowerGrouping(25, null, 1), DealTemplates.Clone(dto).Collateral.FromDatabase!.Grouping);
        using var db = SeededDatabase();
        var definition = new PoolDefinition { FromLoans = true, DynamicWac = true, Month = "2020-09",
            Vintage = 2020, Burnout = .01, Grouping = new(null, null, null) };
        definition.Preview(db).Save(db, 0);
        var saved = PoolSnapshot.List(db).Single();
        Assert.Equal(definition.Grouping, saved.Definition.Grouping);
        Assert.Single(saved.Definition.Preview(db).Pool.Cohorts!);
    }

    [Fact]
    public void Automatic_groups_respect_each_interval_and_retain_weighted_loan_terms()
    {
        using var db = SeededDatabase();
        using var update = db.Connection.CreateCommand();
        update.CommandText = """
            UPDATE loan_month SET remaining_months=352, loan_age=8 WHERE loan_id LIKE '%000002' AND period=202009
            """;
        Assert.Equal(1, update.ExecuteNonQuery());
        var definition = new PoolDefinition { FromLoans = true, DynamicWac = true, Month = "2020-09",
            Vintage = 2020, Burnout = .01 };
        var baseline = definition.Preview(db);
        Assert.Equal(new BorrowerGrouping(25, 12, 1), baseline.Definition.Grouping);
        Assert.Equal(2, baseline.Pool.Cohorts!.Count);
        var off = new BorrowerGrouping(null, null, null);
        foreach (var single in new[] { off with { RateBp = 25 }, off with { AgeMonths = 1 }, off with { TermMonths = 1 } })
            Assert.Equal(2, (definition with { Grouping = single }).Preview(db).Pool.Cohorts!.Count);
        var combined = (definition with { Grouping = off }).Preview(db);
        Assert.Single(combined.Pool.Cohorts!);
        Assert.Equal(baseline.Pool.Balance, combined.Pool.Balance, 6);
        Assert.Equal(baseline.Pool.Wac, combined.Pool.Wac, 10);
        Assert.Equal(baseline.Pool.Wam, combined.Pool.Wam);
        Assert.Equal(baseline.Pool.Wala, combined.Pool.Wala);
        var wide = new BorrowerGrouping(50, 12, 12);
        foreach (var split in new[] { wide with { RateBp = 25 }, wide with { AgeMonths = 1 }, wide with { TermMonths = 1 } })
            Assert.Equal(2, (definition with { Grouping = split }).Preview(db).Pool.Cohorts!.Count);
        var saved = (definition with { Grouping = wide }).Preview(db).Save(db, 0);
        var group = Assert.Single(saved.Pool.Cohorts!);
        Assert.Equal(baseline.Pool.Balance, group.Balance, 6);
        Assert.Equal(baseline.Pool.Wac, group.NoteRate, 10);
        Assert.Equal(baseline.Pool.Wala, group.Age);
        Assert.Equal(baseline.Pool.Wam, group.RemainingTerm);
        Assert.Equal(.01, group.InitialBurnout!.Value, 10);
        var restored = PoolSnapshot.List(db).Single();
        Assert.Equal(wide, restored.Definition.Grouping);
        Assert.Equal(group, Assert.Single(restored.Definition.Preview(db).Pool.Cohorts!));
        var request = new RequestDto { Database = DbPath, ValuationDate = saved.AsOf,
            Collateral = new() { DynamicWac = true, InitialBurnout = .01, FromDatabase = new()
                { Agency = "FRE", Vintage = 2020, AsOf = "2020-09", Grouping = wide } } };
        var snapshot = RunInputs.Capture(request, null);
        Assert.Equal(wide, snapshot.Sources.LoanFilter!.Grouping);
        Assert.Equal(group, Assert.Single(RequestMapper.BuildPool(snapshot.Request).Cohorts!));
    }

    [Theory]
    [InlineData(0, 12, 1)]
    [InlineData(25, -1, 1)]
    [InlineData(25, 12, 0)]
    [InlineData(25, 12, 601)]
    public void Invalid_grouping_intervals_are_rejected(int bp, int age, int term)
    {
        using var db = SeededDatabase();
        var options = new PoolOptions(AsOf: 202009) { DynamicWac = true, Grouping = new(bp, age, term) };
        Assert.Throws<ArgumentException>(() => CohortPoolBuilder.Build(db, new CohortFilter(), options));
    }

    [Fact]
    public void Catalogue_freezes_dynamic_loan_proxy_and_preserves_burnout()
    {
        using var db = SeededDatabase();
        var d = new PoolDefinition { FromLoans = true, DynamicWac = true, Month = "2020-09", Vintage = 2020, Burnout = .012 };
        var saved = d.Preview(db).Save(db, 0);
        Assert.Equal(2, saved.Pool.Cohorts!.Count);
        var dto = new RequestDto();
        PoolSnapshot.List(db).Single().Apply(dto, saved.AsOf);
        Assert.Null(dto.Collateral.FromDatabase);
        var pool = RequestMapper.BuildPool(dto);
        Assert.All(pool.Cohorts!, c => Assert.Equal(.012, c.InitialBurnout!.Value, 9));
        Assert.Equal(saved.Pool.Balance, pool.Balance);
        Assert.Equal(saved.Pool.Wac, pool.Wac);
        dto.Collateral.DynamicWac = false;
        Assert.Null(RequestMapper.BuildPool(dto).Cohorts);
    }

    [Fact]
    public void Manual_pool_load_clears_old_security_terms_and_retains_market()
    {
        var d = new PoolDefinition { Id = "TEST", Month = "2025-05", Wac = 0.0625, Coupon = 0.055,
            OriginalFace = 1_000_000, Factor = 0.85, Structure = "strips", Program = "Ginnie II", Agency = "GNM" };
        var snap = d.Preview(null);
        var dto = new RequestDto { MarketPrices = new() { ["other"] = 99 }, SourceCollateralVersion = "old", Oas = 0.005 };
        Assert.Throws<ArgumentException>(() => snap.Apply(dto, new(2025, 5, 30)));
        snap.Apply(dto, new(2025, 5, 31));
        Assert.Null(dto.MarketPrices);
        Assert.Null(dto.SourceCollateralVersion);
        Assert.Equal("strips", dto.Structure.Type);
        Assert.Equal(850000, dto.Collateral.Balance);
        Assert.Equal(19, dto.Collateral.PaymentDelayDays);
        Assert.Equal(0.005, dto.Oas);
        Assert.Throws<ArgumentException>(() => (d with { Factor = 1.1 }).Preview(null));
        Assert.Throws<ArgumentException>(() => (d with { Agency = "FRE" }).Preview(null));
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

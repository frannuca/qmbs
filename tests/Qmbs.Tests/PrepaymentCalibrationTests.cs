using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests;

public sealed class PrepaymentCalibrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-calib-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>
    /// Synthetic history from a known model: every cell's payoffs are drawn loan by loan as Bernoulli trials with the
    /// model's SMM, so the calibration should recover the parameters within a few standard errors.
    /// </summary>
    private static List<PrepaymentCell> Simulate(RefinanceModel truth, int seed, int loansPerCell, bool young = false,
        Func<int, double>? market = null, double maxBurnout = 0)
    {
        var rng = new Random(seed);
        market ??= k => 0.05 + 0.02 * Math.Sin(k / 9.0); // 3%–7% over a five-year history
        var cells = new List<PrepaymentCell>();
        for (int k = 0; k < 60; k++)
        {
            int period = YearMonth.AddMonths(201901, k);
            double mkt = market(k);
            for (double note = 0.025; note <= 0.0701; note += 0.0025)
            {
                foreach (double age in young ? new[] { 3.0, 9.0, 18.0, 36.0, 60.0 } : new[] { 48.0 })
                {
                    double burnout = maxBurnout * rng.NextDouble();
                    var probe = new PrepaymentCell(period, note, age, burnout, mkt, 1, 0, 1, 1, 0);
                    double smm = PrepaymentCalibrator.ModelSmm(truth, probe);
                    int payoffs = 0;
                    for (int i = 0; i < loansPerCell; i++) if (rng.NextDouble() < smm) payoffs++;
                    const double balance = 250_000;
                    cells.Add(probe with
                    {
                        Exposure = loansPerCell * balance, Unscheduled = payoffs * balance, StartBalance = loansPerCell * balance,
                        Loans = loansPerCell, Payoffs = payoffs,
                    });
                }
            }
        }
        return cells;
    }

    private static void Near(double truth, CalibratedParameter p, double sigmas = 4)
    {
        Assert.True(p.StdError is > 0, $"{p.Name}: no standard error");
        Assert.True(Math.Abs(p.Estimate - truth) <= sigmas * p.StdError!.Value,
            $"{p.Name}: estimate {p.Estimate} vs truth {truth}, s.e. {p.StdError}");
    }

    [Fact]
    public void ModelCprIsTheKernelFormula()
    {
        var m = new RefinanceModel { BurnoutBeta = 12, Seasonality = RefinanceModel.TypicalSeasonality };
        var spec = m.ToSpec(0);
        foreach (var (age, month, incentive, burnout) in new[] { (5, 1, 0.01, 0.0), (30, 7, -0.004, 0.002), (90, 12, 0.025, 0.03) })
            Assert.Equal(ManagedKernel.Cpr(spec, age, month - 1, incentive, burnout), PrepaymentCalibrator.ModelCpr(m, age, month, incentive, burnout), 14);
    }

    [Fact]
    public void RecoversTheSCurveAndTurnoverFromSimulatedHistory()
    {
        var truth = new RefinanceModel { TurnoverCpr = 0.07, RefiMaxCpr = 0.45, RefiMidpoint = 0.006, RefiSlope = 250 };
        var cells = Simulate(truth, seed: 7, loansPerCell: 2000);
        var start = new RefinanceModel(); // 6%, 35%, 75bp, 200
        var cal = PrepaymentCalibrator.Calibrate(cells, start, new CalibrationOptions { PriorWeight = 0 });

        Assert.True(cal.Converged);
        var p = cal.Parameters.ToDictionary(x => x.Name);
        Near(0.07, p["turnover CPR"]);
        Near(0.45, p["refi max CPR"]);
        Near(0.006, p["refi midpoint"]);
        Near(250, p["refi slope"]);
        Assert.False(p["ramp months"].Fitted);
        Assert.InRange(cal.InSample.Dispersion, 0.8, 1.25); // independent Bernoulli loans: no overdispersion
        Assert.True(cal.InSample.DevianceExplained > 0.9);
        Assert.InRange(cal.InSample.BiasCpr, -0.002, 0.002);
        Assert.Equal(4, cal.FittedNames.Count);
        Assert.Equal(1.0, cal.Correlation[0][0], 12);
    }

    [Fact]
    public void RecoversRampBurnoutAndSeasonality()
    {
        var truth = new RefinanceModel
        {
            TurnoverCpr = 0.065, RefiMaxCpr = 0.40, RefiMidpoint = 0.0065, RefiSlope = 220, RampMonths = 24, BurnoutBeta = 25,
            Seasonality = RefinanceModel.TypicalSeasonality,
        };
        var cells = Simulate(truth, seed: 11, loansPerCell: 3000, young: true, maxBurnout: 0.04);
        var cal = PrepaymentCalibrator.Calibrate(cells, new RefinanceModel(), new CalibrationOptions
        {
            FitSeasonality = true, FitRamp = true, FitBurnout = true, PriorWeight = 0,
        });

        var p = cal.Parameters.ToDictionary(x => x.Name);
        Near(24, p["ramp months"]);
        Near(25, p["burnout beta"]);
        Near(0.40, p["refi max CPR"]);
        Near(0.0065, p["refi midpoint"]);
        Assert.Equal(1.0, cal.Model.Seasonality.Average(), 10); // mean-one convention restored
        Assert.InRange(cal.Model.TurnoverCpr, 0.06, 0.07);
        for (int c = 0; c < 12; c++) Near(truth.TurnoverCpr * truth.Seasonality[c], p[$"turnover {PrepaymentCalibratorTestsMonths[c]}"]);
        Assert.Equal(12, cal.ByCalendarMonth.Count);
    }

    private static readonly string[] PrepaymentCalibratorTestsMonths =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    [Fact]
    public void ThePriorHoldsWhatTheDataCannotSee()
    {
        // Every loan is out of the money: the history says nothing about the refinancing plateau.
        var truth = new RefinanceModel { TurnoverCpr = 0.07, RefiMaxCpr = 0.45 };
        var cells = Simulate(truth, seed: 3, loansPerCell: 2000, market: _ => 0.09);
        var start = new RefinanceModel();
        var withPrior = PrepaymentCalibrator.Calibrate(cells, start, new CalibrationOptions { PriorWeight = 1 });
        var p = withPrior.Parameters.ToDictionary(x => x.Name);
        Assert.InRange(p["refi max CPR"].Estimate, start.RefiMaxCpr - 0.15, start.RefiMaxCpr + 0.15);
        // Turnover is identified: the prior barely moves it.
        Near(0.07, p["turnover CPR"]);
    }

    [Fact]
    public void HoldoutMonthsAreKeptOutOfTheFit()
    {
        var truth = new RefinanceModel { TurnoverCpr = 0.07, RefiMaxCpr = 0.45, RefiMidpoint = 0.006, RefiSlope = 250 };
        var cells = Simulate(truth, seed: 5, loansPerCell: 1000);
        var cal = PrepaymentCalibrator.Calibrate(cells, new RefinanceModel(), new CalibrationOptions { HoldoutMonths = 12 });
        Assert.Equal(YearMonth.AddMonths(201901, 48), cal.HoldoutFrom);
        Assert.NotNull(cal.Holdout);
        Assert.Equal(cells.Count(c => c.Period >= cal.HoldoutFrom), cal.Holdout!.Cells);
        Assert.Equal(cells.Count - cal.Holdout.Cells, cal.InSample.Cells);
        Assert.Equal(12, cal.ByPeriod.Count(b => b.Holdout));
        Assert.InRange(cal.Holdout.BiasCpr, -0.005, 0.005);
    }

    [Fact]
    public void RejectsAnUnidentifiedProblem()
    {
        var cells = Simulate(new RefinanceModel(), seed: 1, loansPerCell: 100).Take(3).ToList();
        Assert.Throws<InvalidOperationException>(() => PrepaymentCalibrator.Calibrate(cells, new RefinanceModel()));
        Assert.Throws<ArgumentException>(() => PrepaymentCalibrator.Calibrate(Simulate(new RefinanceModel(), 1, 100), new RefinanceModel(),
            new CalibrationOptions { FitTurnover = false, FitSCurve = false }));
    }

    [Fact]
    public void CellsFromTheDatabaseMatchCohortSpeedsAndCarryBurnout()
    {
        string inputs = Directory.CreateDirectory(Path.Combine(_dir, "in")).FullName;
        GinnieFiles.Zip(inputs, 202607, GinnieFiles.File(202607,
            GinnieFiles.Loan("1", 202607, 297_000, 5), GinnieFiles.Loan("2", 202607, 196_000, 5)));
        GinnieFiles.Zip(inputs, 202608, GinnieFiles.File(202608,
            GinnieFiles.Loan("1", 202608, 297_000, 6, liquidated: true), GinnieFiles.Loan("2", 202608, 190_000, 6)));
        using var db = LoanDatabase.Open(Path.Combine(_dir, "loans.db"));
        new LoanDataCollector(db).Import([inputs]);
        // PMMS 6% every week from February: the 6.5% loans carry 50bp of incentive each month since their first payment.
        var weeks = Enumerable.Range(0, 32).Select(i => (new DateOnly(2026, 2, 5).AddDays(7 * i), 6.0));
        db.UpsertSeries("MORTGAGE30US", weeks, "test");

        var filter = new CohortFilter { Agency = "GNM" };
        var cell = Assert.Single(PrepaymentCells.Compute(db, filter));
        var speed = Assert.Single(PrepaymentSpeeds.Compute(db, filter));
        Assert.Equal((202608, 2L, 1L), (cell.Period, cell.Loans, cell.Payoffs));
        Assert.Equal(speed.StartBalance, cell.StartBalance, 6);
        Assert.Equal(speed.Smm, cell.Smm, 12);
        Assert.Equal(0.065, cell.NoteRate, 12);
        Assert.Equal(0.005, cell.Incentive, 12);
        Assert.Equal(6.0, cell.Age, 12);
        Assert.Equal(6 * 0.005 / 12, cell.Burnout, 12); // February..July

        // A one-month lag reads July's rate for August.
        var lagged = Assert.Single(PrepaymentCells.Compute(db, filter, options: new CellOptions { IncentiveLagMonths = 1 }));
        Assert.Equal(0.06, lagged.MarketRate, 12);

        // Splitting by age bucket keeps the totals.
        var fine = PrepaymentCells.Compute(db, filter, options: new CellOptions { AgeBucketMonths = 1, RateBucket = 0.0001 });
        Assert.Equal(cell.Exposure, fine.Sum(c => c.Exposure), 6);
    }
}

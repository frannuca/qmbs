using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Desk;
using Qmbs.Prepayment;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class DeskTests
{
    [Fact]
    public void HorizonRiskUsesCashAndConditionalMarkAndScalesWithFace()
    {
        var dto = Toy(512);
        dto.Risk.Compute = false;
        var run = new TradeAnalysis(TradeQuestion.MarkToMarket, 10000, HorizonMonths: 6, Confidence: .99);
        var risk = run.Run(Desk, dto).Horizon!;
        Assert.Equal(6, risk.Months);
        Assert.Equal(512, risk.Distribution.Counts.Sum());
        Assert.Equal(risk.MeanCash + risk.MeanMark - 10400, risk.MeanPnl, 7);
        Assert.True(risk.MeanMark > 0 && risk.MeanCash > 0);
        Assert.True(risk.ExpectedShortfall >= risk.VaR);
        var twice = (run with { Position = 20000 }).Run(Desk, dto).Horizon!;
        Assert.Equal(2 * risk.VaR, twice.VaR, 7);
        Assert.Throws<ArgumentException>(() => (run with { HorizonMonths = 361 }).Run(Desk, dto));
        dto.Collateral.Wam = 6;
        dto.MarketPrices = null;
        dto.Prepayment = new() { Type = "cpr", Cpr = 0 };
        var final = run.Run(Desk, dto).Horizon!;
        Assert.Equal(0, final.MeanMark);
        Assert.Equal(final.MeanCash - 100 * final.Entry, final.MeanPnl, 7);
        Assert.Equal(-final.MeanPnl, final.VaR, 7);
        dto.Collateral.PaymentDelayDays = 20;
        var delayed = run.Run(Desk, dto).Horizon!;
        Assert.True(delayed.MeanMark > 0 && delayed.MeanCash < final.MeanCash);
    }

    [Fact]
    public void PathPnlScalesByFaceAndWeightsFractionalTail()
    {
        var prices = Enumerable.Range(0, 30).Select(i => 90d + i).ToArray();
        var pnl = PathStatistics.ProfitLoss(prices, 100, 1000);
        Assert.Equal(45, pnl.Mean);
        Assert.Equal(1d / 3, pnl.LossFraction);
        Assert.Equal(-85.5, pnl.P05, 8);
        Assert.Equal((-100 - 45) / 1.5, pnl.WorstFivePercentMean, 8);
        Assert.Equal(30, pnl.Distribution.Counts.Sum());
        Assert.Equal(0, PathStatistics.ProfitLoss([100], 100, 100).LossFraction);
        Assert.Throws<ArgumentOutOfRangeException>(() => PathStatistics.ProfitLoss(prices, 100, -1));
    }

    private static readonly DeskEngine Desk = new();

    /// <summary>The Sec. 12 pool on a flat 4% curve, quoted at 104.</summary>
    private static RequestDto Toy(int paths = 2000) => new()
    {
        ValuationDate = Fixtures.Today,
        Market = new MarketDto
        {
            Curve = new CurveDto { FlatRate = 0.04 },
            RateModel = new RateModelDto { Type = "vasicekToy", Kappa = 0.15, Sigma = 0.012 },
            MortgageRate = new MortgageRateDto { Kind = "shortRateProxy", Spread = 0.017 },
        },
        Collateral = new CollateralDto { Id = "TOY", Balance = 100, Wac = 0.065, NetCoupon = 0.06, Wam = 360 },
        Simulation = new SimulationDto { Paths = paths, Seed = 7, Discounting = "simple" },
        Risk = new RiskDto { Compute = true, ShiftBp = 25 },
        MarketPrices = new() { ["TOY"] = 104 },
    };

    private static readonly Lazy<PricedDeal> ToyDeal = new(() => Desk.Price(Toy()));

    [Fact]
    public void Guided_fair_and_relative_values_share_the_curve_and_preserve_the_original_quote()
    {
        var dto = Toy(128);
        dto.Oas = 0.012;
        var fair = new TradeAnalysis(TradeQuestion.FairValue).Run(Desk, dto);
        var relative = new TradeAnalysis(TradeQuestion.RelativeValue).Run(Desk, dto);
        Assert.Null(fair.Deal.Dto.MarketPrices);
        Assert.Equal(104, dto.MarketPrices!["TOY"]);
        Assert.Equal(104, relative.Deal.Security("TOY").Price, 6);
        Assert.Equal(fair.Deal.Security("TOY").Price, relative.FairPrice!.Value, 9);
        Assert.Equal(dto.Oas, fair.Deal.Security("TOY").Oas);
        dto.MarketPrices = null;
        Assert.Throws<ArgumentException>(() => new TradeAnalysis(TradeQuestion.RelativeValue).Run(Desk, dto));
    }

    [Theory]
    [InlineData(TradeQuestion.Rates)]
    [InlineData(TradeQuestion.Prepayments)]
    public void Guided_shocks_reproduce_the_base_and_use_the_requested_stress(TradeQuestion question)
    {
        var result = new TradeAnalysis(question, ShiftBp: 37, Speed: 1.5).Run(Desk, Toy(128));
        var rows = result.Scenarios!;
        Assert.Equal(3, rows.Count);
        Assert.Equal(question == TradeQuestion.Rates ? -37 : 1 / 1.5, rows[0].Parameter);
        Assert.Equal(104, rows[1].Prices["TOY"], 6);
        Assert.Equal(question == TradeQuestion.Rates ? 37 : 1.5, rows[2].Parameter);
    }

    [Fact]
    public void Guided_hedge_requires_key_rates_and_uses_the_position_face()
    {
        var dto = Toy(128);
        var trade = new TradeAnalysis(TradeQuestion.Hedge, 500_000);
        Assert.Throws<ArgumentException>(() => trade.Run(Desk, dto));
        dto.Risk.KeyRateTenors = [2, 10];
        var result = trade.Run(Desk, dto);
        Assert.Equal(2, result.Hedge!.KeyRates.Count);
        Assert.Equal(520_000, result.Hedge.MarketValue, 3);
    }

    [Fact]
    public void Price_matches_the_valuation_service_and_summarizes_the_market()
    {
        var deal = ToyDeal.Value;
        var (request, _) = RequestMapper.Build(Toy());
        var direct = Desk.Service.Value(request).Securities[0];
        Assert.Equal(direct.Price, deal.Report.Securities[0].Price);
        Assert.Equal(104, deal.Report.Securities[0].Price, 6);
        Assert.Equal(0.04 + 0.017, deal.Market.MortgageRate, 12); // short-rate proxy at t = 0
        Assert.Equal(0.065 - 0.057, deal.Market.Incentive, 12);
        Assert.Equal(deal.Report.Securities[0].Oas, deal.Spreads["TOY"]);
    }

    [Fact]
    public void Zero_shock_reprices_the_base_and_prices_fall_as_rates_rise()
    {
        var deal = ToyDeal.Value;
        var rows = Desk.RateShocks(deal, [-100, 0, 100]);
        Assert.Equal(104, rows[1].Prices["TOY"], 6);
        Assert.True(rows[0].Prices["TOY"] > rows[1].Prices["TOY"]);
        Assert.True(rows[2].Prices["TOY"] < rows[1].Prices["TOY"]);
        Assert.True(rows[0].Cpr1y > rows[1].Cpr1y && rows[1].Cpr1y > rows[2].Cpr1y); // lower rates, faster speeds
        // The call caps the upside: the rally gains less than the sell-off loses (negative convexity).
        Assert.True(rows[0].Prices["TOY"] - rows[1].Prices["TOY"] < rows[1].Prices["TOY"] - rows[2].Prices["TOY"]);
    }

    [Fact]
    public void More_volatility_lowers_price_at_constant_oas_and_oas_at_the_market_price()
    {
        var rows = Desk.VolScan(ToyDeal.Value, [0.5, 1, 1.5]);
        Assert.Equal(104, rows[1].Prices["TOY"], 6);
        Assert.True(rows[0].Prices["TOY"] > rows[1].Prices["TOY"] && rows[1].Prices["TOY"] > rows[2].Prices["TOY"]);
        Assert.True(rows[0].OasAtMarket["TOY"] > rows[1].OasAtMarket["TOY"] && rows[1].OasAtMarket["TOY"] > rows[2].OasAtMarket["TOY"]);
        Assert.Equal(ToyDeal.Value.Spreads["TOY"], rows[1].OasAtMarket["TOY"], 8);
    }

    [Fact]
    public void Faster_speeds_hurt_a_premium_pass_through()
    {
        var rows = Desk.PrepaymentScan(ToyDeal.Value, [0.5, 1, 2]);
        Assert.Equal(104, rows[1].Prices["TOY"], 6);
        Assert.True(rows[0].Prices["TOY"] > rows[1].Prices["TOY"] && rows[1].Prices["TOY"] > rows[2].Prices["TOY"]);
        Assert.IsType<RefinanceModel>(DeskEngine.ScalePrepayment(new RefinanceModel(), 2));
        Assert.Equal(300, ((PsaModel)DeskEngine.ScalePrepayment(new PsaModel(150), 2)).Speed);
    }

    [Fact]
    public void Coupon_stack_prices_rise_with_coupon_while_duration_shortens()
    {
        var deal = ToyDeal.Value;
        var rows = Desk.CouponStack(deal, [0.04, 0.05, 0.06, 0.07], deal.Spreads["TOY"], paths: 1000);
        for (int i = 1; i < rows.Count; i++)
        {
            Assert.True(rows[i].Price > rows[i - 1].Price);
            Assert.True(rows[i].EffectiveDuration < rows[i - 1].EffectiveDuration);
            Assert.True(rows[i].Incentive > rows[i - 1].Incentive);
        }
        // The option is worth most near the money. Deep in the money (7%) more vol can even help: some paths
        // rise out of the refinancing window and slow down, which a premium holder likes.
        Assert.True(rows[2].OptionCost > rows[0].OptionCost && rows[2].OptionCost > 0);
        Assert.Equal(0.065, rows[2].Wac, 12); // the deal's 50bp gross spread
    }

    [Fact]
    public void Path_bands_are_ordered_and_the_balance_starts_whole()
    {
        var a = Desk.Paths(ToyDeal.Value);
        Assert.Equal(2000, a.Paths);
        Assert.Equal(360, a.Months);
        for (int i = 0; i < a.Months; i += 30)
        {
            Assert.True(a.ShortRate.P5[i] <= a.ShortRate.P50[i] && a.ShortRate.P50[i] <= a.ShortRate.P95[i]);
            Assert.True(a.Cpr.P5[i] <= a.Cpr.P95[i]);
        }
        Assert.Equal(1, a.BalanceFactor.P50[0], 12);
        Assert.Equal(2000, a.PriceHistogram.Counts.Sum());
        Assert.Equal(104, a.PathPrices.Average(), 6); // same paths as the valuation: the mean of path prices is the price
    }

    [Fact]
    public void Price_yield_table_yields_fall_as_price_rises()
    {
        var t = PriceYieldTables.Build(ToyDeal.Value, [103, 104, 105], [100, 300]);
        Assert.Equal(3, t.Speeds.Count);
        for (int j = 0; j < t.Speeds.Count; j++) Assert.True(t.Yields[0, j] > t.Yields[1, j] && t.Yields[1, j] > t.Yields[2, j]);
        // A premium bond yields less when it is repaid faster.
        Assert.True(t.Yields[1, 2] < t.Yields[1, 1]);
        Assert.True(t.Speeds[2].Wal < t.Speeds[1].Wal);
        Assert.InRange(t.Speeds[1].FirstYearCpr, 0.0, 0.07);
    }

    [Fact]
    public void Empirical_s_curve_pools_by_balance_and_the_fit_recovers_a_known_model()
    {
        var truth = new RefinanceModel { TurnoverCpr = 0.07, RefiMaxCpr = 0.45, RefiMidpoint = 0.005, RefiSlope = 250 };
        var obs = new List<SpeedObservation>();
        for (int k = 0; k < 48; k++)
        {
            double incentive = -0.02 + 0.04 * k / 47;
            int period = YearMonth.AddMonths(202001, k);
            var o = new SpeedObservation(period, 100, 1e6, 0, 0, 0.06, 60, 0, 0, 0.06 - incentive, incentive);
            double cpr = PrepaymentHistory.ModelCpr(truth, o);
            obs.Add(o with { Cpr = cpr, Smm = 1 - Math.Pow(1 - cpr, 1.0 / 12) });
        }
        var buckets = PrepaymentHistory.EmpiricalSCurve(obs, 100);
        Assert.Equal(48, buckets.Sum(b => b.Months));
        Assert.True(buckets[^1].Cpr > buckets[0].Cpr);

        var fit = PrepaymentHistory.Fit(obs, new RefinanceModel(), priorWeight: 0);
        Assert.True(fit.RmseCpr < 1e-4, $"rmse {fit.RmseCpr}");
        Assert.Equal(truth.TurnoverCpr, fit.Model.TurnoverCpr, 3);
        Assert.Equal(truth.RefiMaxCpr, fit.Model.RefiMaxCpr, 2);
        Assert.Equal(truth.RefiMidpoint, fit.Model.RefiMidpoint, 3);
        Assert.Equal(48, fit.Series.Count);

        var fixedCurve = PrepaymentHistory.Fit(obs, truth with { TurnoverCpr = 0.03 }, 0, fitSCurve: false);
        Assert.Equal(truth.TurnoverCpr, fixedCurve.Model.TurnoverCpr, 4);
        Assert.Equal(truth, fixedCurve.Model with { TurnoverCpr = truth.TurnoverCpr });
        var noTurnover = PrepaymentHistory.Fit(obs, truth with { TurnoverCpr = 0 }, fitTurnover: false);
        Assert.Equal(0, noTurnover.Model.TurnoverCpr);
        Assert.Throws<ArgumentException>(() => PrepaymentHistory.Fit(obs, truth, fitTurnover: false, fitSCurve: false));

        // History that never goes deep in the money cannot pin down the plateau: the prior keeps it near the start.
        var shallow = obs.Where(o => o.Incentive < 0.005).ToList();
        var start = new RefinanceModel();
        var anchored = PrepaymentHistory.Fit(shallow, start);
        Assert.InRange(anchored.Model.RefiMaxCpr, start.RefiMaxCpr - 0.15, start.RefiMaxCpr + 0.15);
        Assert.True(anchored.RmseCpr < 0.01, $"rmse {anchored.RmseCpr}");
    }

    [Fact]
    public void Templates_clone_deeply_and_round_trip_through_json()
    {
        var dto = Toy();
        var copy = DealTemplates.Clone(dto);
        copy.Collateral.Wac = 0.07;
        Assert.Equal(0.065, dto.Collateral.Wac);
        var back = DealTemplates.FromJson(DealTemplates.ToJson(dto));
        Assert.Equal(dto.Market.RateModel.Type, back.Market.RateModel.Type);
        Assert.Equal(104, back.MarketPrices!["TOY"]);
    }

    [Fact]
    public void DefaultLadderCoversRemainingMonths()
    {
        foreach (int months in new[] { 1, 7, 10, 36, 178, 360 })
        {
            var ladder = Hedging.DefaultTenors(months);
            Assert.Equal(Math.Min(10, months), ladder.Distinct().Count());
            Assert.Equal(1d / 12, ladder.First());
            Assert.Equal(months / 12d, ladder.Last());
            Assert.Equal(ladder.Order().ToArray(), ladder.ToArray());
        }
        var dto = Toy(128);
        dto.Risk.KeyRateTenors = Hedging.DefaultTenors(360);
        var deal = Desk.Price(dto);
        var hedge = Hedging.Build(deal, deal.Quoted.First(), 1000000);
        Assert.Equal(10, hedge.KeyRates.Count);
        Assert.Equal("1M", Hedging.TenorLabel(hedge.KeyRates[0].Tenor));
        Assert.Equal(deal.Request.Market.Curve.DiscountFactor(1d / 12) / 12 * 1e-4, hedge.KeyRates[0].SwapDv01, 12);
    }

    [Fact]
    public void Hedge_notionals_offset_each_key_rate()
    {
        var dto = Toy();
        dto.Risk.KeyRateTenors = [2, 5, 10];
        var deal = Desk.Price(dto);
        var sec = deal.Report.Securities[0];
        var h = Hedging.Build(deal, sec, 1_000_000);
        Assert.Equal(sec.Price / 100 * 1_000_000, h.MarketValue, 6);
        Assert.Equal(sec.EffectiveDuration!.Value * h.MarketValue * 1e-4, h.Dv01, 6);
        Assert.Equal(3, h.KeyRates.Count);
        Assert.All(h.KeyRates, k => Assert.Equal(k.Kr01, k.PayFixedNotional * k.SwapDv01, 6));
        Assert.True(h.KeyRates[2].SwapDv01 > h.KeyRates[0].SwapDv01); // longer swaps carry more rate risk per unit
    }

    [Fact]
    public void Insights_read_the_numbers()
    {
        var notes = DealInsights.Build(ToyDeal.Value);
        Assert.Contains(notes, n => n.Title == "In the money"); // WAC 6.5% vs 5.7% mortgage rate
        Assert.Contains(notes, n => n.Title == "Premium");      // priced at 104
        Assert.DoesNotContain(notes, n => n.Title == "Out of the money");
    }

    [Fact]
    public void Cohort_study_builds_the_pool_speeds_and_s_curve()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qmbs-desk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var (orig, svcg) = LoanFiles.FreddieSample();
            File.WriteAllText(Path.Combine(dir, "sample_orig_2020.txt"), orig);
            File.WriteAllText(Path.Combine(dir, "sample_svcg_2020.txt"), svcg);
            File.WriteAllText(Path.Combine(dir, "market.csv"), LoanFiles.FredCsv);
            using var db = Qmbs.Data.Storage.LoanDatabase.Open(Path.Combine(dir, "t.db"));
            new LoanDataCollector(db).Import([dir]);
            var study = LoanDataViews.Study(db, new CohortFilter { Agency = "FRE" });
            Assert.NotNull(study.Pool);
            Assert.Equal(1, study.Pool!.Loans); // loan A paid off in Oct 2020
            Assert.Equal(7, study.Speeds.Count); // 8 months of servicing data: each speed needs the month before
            var none = LoanDataViews.Study(db, new CohortFilter { Agency = "FNM" });
            Assert.Null(none.Pool);
            Assert.NotNull(none.PoolError);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }
}

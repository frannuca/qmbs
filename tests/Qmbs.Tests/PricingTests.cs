using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests;

public class PricingTests
{
    private static ValuationRequest ToyRequest(double r0, IPrepaymentModel? model = null, int paths = 8000) =>
        new(new PassThrough(Fixtures.ToyPool), model ?? new RefinanceModel(), Fixtures.ToyMarket(r0), Fixtures.ToySettings(paths));

    [Theory] // Section 12 table (MC tolerance; the notes use an Euler scheme, we use the exact OU transition)
    [InlineData(0.020, 112.41, 140.82)]
    [InlineData(0.040, 107.01, 118.11)]
    [InlineData(0.065, 96.02, 97.18)]
    [InlineData(0.080, 87.38, 87.44)]
    public void Reproduces_worked_example(double r0, double mbs, double turnoverOnly)
    {
        var svc = Fixtures.Service();
        Assert.Equal(mbs, svc.Value(ToyRequest(r0)).Securities[0].Price, 0.2);
        Assert.Equal(turnoverOnly, svc.Value(ToyRequest(r0, new PsaModel(100))).Securities[0].Price, 0.2);
    }

    [Fact] // Sec. 5: MBS = bond − call, so the refinancing option has positive value and shrinks as rates rise
    public void Option_value_is_positive_and_decreasing_in_rates()
    {
        var svc = Fixtures.Service();
        double Opt(double r0) => svc.Value(ToyRequest(r0, new PsaModel(100))).Securities[0].Price - svc.Value(ToyRequest(r0)).Securities[0].Price;
        double low = Opt(0.03), high = Opt(0.07);
        Assert.True(low > high && high > 0);
    }

    [Fact] // Sec. 5.3: negative effective convexity near the refinancing region
    public void Mbs_is_negatively_convex_near_refinancing_threshold()
    {
        var req = ToyRequest(0.045) with { Settings = Fixtures.ToySettings() with { ComputeRisk = true } };
        var v = Fixtures.Service().Value(req).Securities[0];
        Assert.True(v.EffectiveConvexity < 0, $"convexity {v.EffectiveConvexity}");
        Assert.True(v.EffectiveDuration > 0);
    }

    [Fact] // Theorem 9.6: OAS is unique and recovers the spread used to generate the price
    public void Oas_round_trip()
    {
        var engine = new MonteCarloEngine(ManagedKernel.Instance);
        var req = ToyRequest(0.04);
        var sc = engine.Simulate(req.Structure, req.Prepayment, req.Market, req.Settings);
        var sec = sc.Securities[0];
        double price = engine.Price(sc, sec, 0.0057, true).Price;
        Assert.Equal(0.0057, engine.SolveSpread(sc, sec, price), 9);
        Assert.True(engine.Price(sc, sec, 0.01, true).Price < price);
    }

    [Fact] // Def. 9.4: option cost = Z − OAS > 0 for an MBS with a refinancing option
    public void Option_cost_is_positive()
    {
        var req = new ValuationRequest(new PassThrough(new MortgagePool("P", 100, 0.0625, 0.055, 352, 8, PaymentDelays.Umbs)),
            new RefinanceModel(), Fixtures.HullWhiteMarket(), new PricingSettings(new SimulationSpec(4096, 1), ComputeRisk: false),
            new Dictionary<string, double> { ["P"] = 100.5 });
        var v = Fixtures.Service().Value(req).Securities[0];
        Assert.Equal(100.5, v.Price, 8);
        Assert.True(v.OptionCost > 0, $"option cost {v.OptionCost}");
    }

    [Fact] // Prop. 8.2: antithetic pairs are negatively correlated for an MBS, so they reduce variance
    public void Antithetic_sampling_reduces_standard_error()
    {
        var svc = Fixtures.Service();
        double anti = svc.Value(ToyRequest(0.05)).Securities[0].StdError!.Value;
        double plain = svc.Value(ToyRequest(0.05) with { Settings = Fixtures.ToySettings(8000, antithetic: false) }).Securities[0].StdError!.Value;
        Assert.True(anti < plain, $"antithetic {anti} vs plain {plain}");
    }

    [Fact] // IO + PO = pass-through on every path
    public void Strips_sum_to_pass_through()
    {
        var engine = new MonteCarloEngine(ManagedKernel.Instance);
        var market = Fixtures.HullWhiteMarket();
        var settings = new PricingSettings(new SimulationSpec(512, 2), ComputeRisk: false);
        var pool = new MortgagePool("P", 1000, 0.0675, 0.06, 356, 4, PaymentDelays.Umbs);
        var pt = engine.Simulate(new PassThrough(pool), new RefinanceModel(), market, settings);
        var st = engine.Simulate(new StrippedMbs(pool), new RefinanceModel(), market, settings);
        double ptPv = engine.Price(pt, pt.Securities[0], 0, true).PresentValue;
        double strips = st.Securities.Sum(s => engine.Price(st, s, 0, true).PresentValue);
        Assert.Equal(ptPv, strips, 8);
    }

    [Fact] // Remark 11.1: tranches + residual = collateral on every path
    public void Cmo_conserves_cash_flows()
    {
        var pool = new MortgagePool("C", 1000, 0.0675, 0.06, 356, 4);
        var deal = new CmoDeal("SEQ", pool,
        [
            new TrancheDefinition("A", 400, 0.05),
            new TrancheDefinition("B", 300, 0.055),
            new TrancheDefinition("Z", 250, 0.06),
        ]);
        var engine = new MonteCarloEngine(ManagedKernel.Instance);
        var settings = new PricingSettings(new SimulationSpec(256, 4), ComputeRisk: false);
        var sc = engine.Simulate(deal, new RefinanceModel(), Fixtures.HullWhiteMarket(), settings);
        var collateral = sc.Paths.TotalCashflow();
        for (int k = 0; k < collateral.Length; k++)
        {
            double sum = sc.Securities.Sum(s => s.Interest[k] + s.Principal[k]);
            Assert.Equal(collateral[k], sum, 9);
        }
        // Sequential: B receives no principal until A is retired.
        int steps = sc.Paths.Steps;
        for (int p = 0; p < sc.Paths.Paths; p++)
        {
            double aPaid = 0;
            for (int i = 0; i < steps; i++)
            {
                if (sc.Security("B").Principal[p * steps + i] > 0) Assert.Equal(400, aPaid + sc.Security("A").Principal[p * steps + i], 6);
                aPaid += sc.Security("A").Principal[p * steps + i];
            }
        }
    }

    [Fact] // PAC schedule is met for any constant speed inside the band
    public void Pac_schedule_holds_inside_band()
    {
        var pool = new MortgagePool("C", 1000, 0.0675, 0.06, 360);
        var deal = CmoDeal.StructurePacSupport("PAC", pool, new PacBand(100, 300), 0.055, 0.06);
        var engine = new MonteCarloEngine(ManagedKernel.Instance);
        var market = Fixtures.HullWhiteMarket(0.0);
        var settings = new PricingSettings(new SimulationSpec(1, 1, false), ComputeRisk: false);
        foreach (double psa in new[] { 100.0, 180.0, 300.0 })
        {
            var sc = engine.Simulate(deal, new PsaModel(psa), market, settings);
            var pac = sc.Security("PAC").Principal;
            double bal = deal.Tranches[0].Balance;
            for (int i = 0; i < 360; i++)
            {
                bal -= pac[i];
                Assert.Equal(deal.PacTargetBalance[i], bal, 6);
            }
        }
        // Outside the band (very fast), the support is exhausted and the PAC breaks.
        var fast = engine.Simulate(deal, new PsaModel(800), market, settings);
        double b = deal.Tranches[0].Balance;
        bool broke = false;
        for (int i = 0; i < 360; i++)
        {
            b -= fast.Security("PAC").Principal[i];
            broke |= b < deal.PacTargetBalance[i] - 1e-6;
        }
        Assert.True(broke);
    }

    [Fact]
    public void Static_yield_round_trip()
    {
        var pool = new MortgagePool("P", 100, 0.065, 0.06, 360, 0, PaymentDelays.Umbs);
        var rows = StaticCashflowProjector.Project(pool, new PsaModel(150).ToSpec(0));
        double y = StaticAnalytics.YieldFromPrice(rows, 100, 101.25, pool.PaymentDelayDays);
        Assert.Equal(101.25, StaticAnalytics.PriceFromYield(rows, 100, y, pool.PaymentDelayDays), 9);
        // A premium price implies a yield below the 6% coupon.
        Assert.True(y < 0.06);
    }

    [Fact]
    public void Profile_is_monotone_decreasing_in_rates()
    {
        var points = Fixtures.Service().Profile(ToyRequest(0.04, paths: 2000), [-100, 0, 100, 200]);
        for (int i = 1; i < points.Count; i++) Assert.True(points[i].Prices["TOY"] < points[i - 1].Prices["TOY"]);
    }

    [Fact]
    public void Key_rate_durations_sum_to_effective_duration()
    {
        var settings = new PricingSettings(new SimulationSpec(2048, 3), RiskShiftBp: 10, ComputeRisk: true, KeyRateTenors: [2, 5, 10, 30]);
        var req = new ValuationRequest(new PassThrough(new MortgagePool("P", 100, 0.0625, 0.055, 352, 8)), new RefinanceModel(),
            Fixtures.HullWhiteMarket(), settings);
        var v = Fixtures.Service().Value(req).Securities[0];
        Assert.Equal(v.EffectiveDuration!.Value, v.KeyRateDurations!.Values.Sum(), 0.05 * Math.Abs(v.EffectiveDuration.Value));
    }

    [Fact]
    public void Invalid_inputs_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MortgagePool("P", 100, 0.06, 0.07, 360).Validate());
        Assert.Throws<ArgumentException>(() => new SimulationSpec(3, 1, true).Validate());
        var pool = new MortgagePool("C", 100, 0.06, 0.055, 360);
        Assert.Throws<ArgumentException>(() => new CmoDeal("X", pool, [new TrancheDefinition("A", 120, 0.05)]));
        Assert.Throws<ArgumentException>(() => new CmoDeal("X", pool, [new TrancheDefinition("A", 50, 0.05, TrancheType.Pac)]));
    }
}

using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class ProductionRiskTests
{
    private static ValuationRequest Strips(Dictionary<string, double>? quotes) =>
        new(new StrippedMbs(Fixtures.ToyPool), new PsaModel(100), Fixtures.HullWhiteMarket(),
            new PricingSettings(new SimulationSpec(64), KeyRateTenors: [1.001, 1.002]), quotes, 0.003);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Profile_reconciles_to_each_security_and_effective_risk(int count)
    {
        var request = Strips(count switch { 0 => null, 1 => new() { ["IO"] = 40 }, _ => new() { ["IO"] = 40, ["PO"] = 59 } });
        var svc = Fixtures.Service();
        var rows = svc.Profile(request, [-25, 0, 25]);
        foreach (var s in svc.Value(request).Securities)
        {
            double down = rows[0].Prices[s.Name], up = rows[2].Prices[s.Name];
            Assert.Equal(s.MarketPrice ?? s.Price, rows[1].Prices[s.Name], 6);
            Assert.Equal((down - up) / (0.005 * s.Price), s.EffectiveDuration!.Value, 9);
            Assert.Equal((down + up - 2 * s.Price) / (0.0025 * 0.0025 * s.Price), s.EffectiveConvexity!.Value, 7);
            Assert.Equal(2, s.KeyRateDurations!.Count);
            if (s.MarketPrice is null) Assert.Equal(request.Oas, s.Oas);
        }
    }

    [Theory]
    [InlineData("Io", 40)]
    [InlineData("PO", -1)]
    [InlineData("IO", double.NaN)]
    public void Invalid_quotes_fail_on_both_routes(string id, double price)
    {
        var request = Strips(new() { [id] = price });
        var svc = Fixtures.Service();
        Assert.Throws<InvalidDataException>(() => svc.Value(request));
        Assert.Throws<InvalidDataException>(() => svc.Profile(request, [0]));
    }

    [Fact]
    public void Reject_ambiguous_market_conventions()
    {
        var dto = new RequestDto();
        dto.Simulation.Discounting = "simpl";
        Assert.Throws<InvalidDataException>(() => RequestMapper.BuildSettings(dto));
        dto.Market.Curve.Quotes = [new() { Type = "depositt", Tenor = "1Y", Rate = 0.03 }];
        Assert.Throws<InvalidDataException>(() => RequestMapper.BuildCurve(dto));
        dto.Prepayment.Type = "refinance";
        dto.Prepayment.IncentiveLagMonths = 1;
        Assert.Throws<InvalidDataException>(() => RequestMapper.BuildPrepayment(dto));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<RequestDto>(
            """{"marketPrices":{"IO":12,"IO":14}}""", RequestDto.JsonOptions));
    }

    [Fact]
    public void Resume_after_two_years_matches_continuous_projection()
    {
        var model = new RefinanceModel { BurnoutBeta = 15, Seasonality = RefinanceModel.TypicalSeasonality }.ToSpec(0);
        var rates = Enumerable.Repeat(0.055, 360).ToArray();
        var full = StaticCashflowProjector.Project(Fixtures.ToyPool, model, rates);
        var pool = Fixtures.ToyPool with { Balance = full[23].EndBalance, Wam = 336, Wala = 24 };
        Assert.Throws<InvalidDataException>(() => StaticCashflowProjector.Project(pool, model, rates));
        pool = pool with { InitialBurnout = 0.02 };
        var resumed = StaticCashflowProjector.Project(pool, model, rates);
        var spec = new RatePathSpec(336, 1.0 / 12, 0.1, 0, new double[336], rates[..336], 1, DiscountConvention.Continuous);
        var paths = ManagedKernel.Instance.Simulate(pool.ToSpec(), spec, model, new SimulationSpec(2));
        for (int i = 0; i < 336; i++)
        {
            Assert.Equal(full[i + 24].Total, resumed[i].Total, 10);
            Assert.Equal(full[i + 24].Prepayment, paths.Prepayment[i], 10);
        }
    }

    [Fact]
    public void Insufficient_independent_samples_have_no_standard_error()
    {
        Assert.Null(MonteCarloEngine.Estimate([1], 100, false).StdError);
        Assert.Null(MonteCarloEngine.Estimate([1, 3], 100, true).StdError);
        Assert.Equal(1, MonteCarloEngine.Estimate([1, 3, 3, 5], 100, true).StdError!.Value, 12);
        Assert.Throws<ArgumentException>(() => MonteCarloEngine.Estimate([1, 2, 3], 100, true));
    }

    [Fact]
    public void Reject_failed_and_underidentified_fits()
    {
        var curve = Fixtures.UpwardCurve;
        SwaptionQuote[] panel = [new(1, 10, .01), new(5, 10, .009)];
        Assert.Throws<ArgumentException>(() => HullWhiteCalibrator.CalibrateKappaSigma(curve, panel[..1]));
        Assert.Throws<ArgumentException>(() => HullWhiteCalibrator.CalibrateKappaSigma(curve, [panel[0], panel[0]]));
        Assert.Throws<InvalidOperationException>(() => HullWhiteCalibrator.CalibrateKappaSigma(curve, panel, maxIterations: 1));
        Assert.Throws<InvalidOperationException>(() => HullWhiteCalibrator.CalibrateSigma(curve, .03, panel, maxIterations: 1));
        Assert.Throws<InvalidOperationException>(() => HullWhiteCalibrator.CalibrateSigma(curve, 7, panel));
    }
}

using Qmbs.MarketData;

namespace Qmbs.Tests;

public class MarketDataTests
{
    [Fact]
    public void Flat_curve_discounts_exponentially()
    {
        var c = ZeroCurve.Flat(Fixtures.Today, 0.04);
        Assert.Equal(Math.Exp(-0.4), c.DiscountFactor(10), 14);
        Assert.Equal(0.04, c.ZeroRate(7.3), 12);
        Assert.Equal(0.04, c.InstantaneousForward(3), 8);
    }

    [Fact]
    public void Curve_hits_pillars_and_extrapolates_flat_forward()
    {
        var c = Fixtures.UpwardCurve;
        Assert.Equal(0.0375, c.ZeroRate(10), 13);
        double fLast = c.ForwardRate(10, 30);
        Assert.Equal(fLast, c.ForwardRate(30, 40), 10);
    }

    [Fact]
    public void Bootstrap_reprices_every_quote()
    {
        var quotes = new List<RateQuote>
        {
            new(RateInstrumentKind.Deposit, 0.25, 0.0385),
            new(RateInstrumentKind.Deposit, 0.5, 0.0378),
            new(RateInstrumentKind.Swap, 1, 0.0368),
            new(RateInstrumentKind.Swap, 2, 0.0352),
            new(RateInstrumentKind.Swap, 5, 0.0353),
            new(RateInstrumentKind.Swap, 10, 0.0375, 2),
            new(RateInstrumentKind.Swap, 30, 0.0385),
        };
        var curve = CurveBootstrapper.Bootstrap(Fixtures.Today, quotes);
        foreach (var q in quotes)
        {
            double model = q.Kind == RateInstrumentKind.Deposit
                ? (1 / curve.DiscountFactor(q.MaturityYears) - 1) / q.MaturityYears
                : curve.ParSwapRate(0, q.MaturityYears, q.FixedFrequency);
            Assert.Equal(q.Rate, model, 12);
        }
    }

    [Fact]
    public void Parallel_shift_moves_zero_rates()
    {
        var s = ShiftedCurve.Parallel(Fixtures.UpwardCurve, 0.001);
        Assert.Equal(Fixtures.UpwardCurve.ZeroRate(5) + 0.001, s.ZeroRate(5), 13);
    }

    [Fact]
    public void Key_rate_bumps_sum_to_parallel_shift()
    {
        double[] keys = [2, 5, 10, 30];
        foreach (double t in new[] { 0.5, 3.0, 7.0, 12.0, 25.0, 40.0 })
        {
            double total = 0;
            for (int k = 0; k < keys.Length; k++)
                total += ShiftedCurve.KeyRate(Fixtures.UpwardCurve, keys, k, 0.001).ZeroRate(t) - Fixtures.UpwardCurve.ZeroRate(t);
            Assert.Equal(0.001, total, 12);
        }
    }
}

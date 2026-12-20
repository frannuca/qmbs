using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 16 — Theory Sec. 12, the worked example, end to end.
/// Everything from Tutorials 01–13 assembled by hand, exactly as examples/toy_vasicek.json and the CLI do it:
/// a 6.5% WAC / 6% net 30-year pool, toy Vasicek (κ = 0.15, σ = 1.2%), mortgage rate = r + 1.7%, the default S-curve.
/// The table of Sec. 12 is reproduced within Monte Carlo error (the notes use an Euler scheme; the code uses the exact
/// OU transition).
/// </summary>
public class WorkedExampleSection12
{
    /// <summary>Step-by-step assembly of a valuation request; Fixtures.ToyMarket does the same in one line.</summary>
    private static ValuationRequest Build(double r0, IPrepaymentModel prepayment)
    {
        var pool = new MortgagePool("TOY", Balance: 100, Wac: 0.065, NetCoupon: 0.06, Wam: 360);      // Tutorial 03
        var curve = ZeroCurve.Flat(Fixtures.Today, r0);                                              // Tutorial 01
        var rates = new VasicekToyModel(curve, kappa: 0.15, sigma: 0.012);                            // Tutorial 09
        var mortgage = new MortgageRateModel(MortgageRateKind.ShortRateProxy, Spread: 0.017);
        var market = new MarketEnvironment(Fixtures.Today, rates, mortgage);
        var settings = new PricingSettings(new SimulationSpec(8000, 7), DiscountConvention.Simple, ComputeRisk: false); // Tutorial 11
        return new ValuationRequest(new PassThrough(pool), prepayment, market, settings);
    }

    private static double Price(double r0, IPrepaymentModel prepayment)
        => new ValuationService(new MonteCarloEngine(ManagedKernel.Instance)).Value(Build(r0, prepayment)).Securities[0].Price;

    [Theory] // Sec. 12 table: r₀, MBS price, turnover-only price
    [InlineData(0.020, 112.41, 140.82)]
    [InlineData(0.040, 107.01, 118.11)]
    [InlineData(0.065, 96.02, 97.18)]
    [InlineData(0.080, 87.38, 87.44)]
    public void Step1_The_model_reproduces_the_table_of_the_theory_notes(double r0, double mbs, double turnoverOnly)
    {
        Assert.Equal(mbs, Price(r0, new RefinanceModel()), 0.2);
        Assert.Equal(turnoverOnly, Price(r0, new PsaModel(100)), 0.2);
    }

    [Fact]
    public void Step2_Reading_the_table_price_compression_and_the_value_of_the_call()
    {
        // From 4% to 2% the turnover-only bond gains ~23 points; the MBS gains ~5. The difference is the call the
        // investor sold to the borrowers (Tutorial 13), and it is nearly worthless at 8%.
        double bondGain = Price(0.02, new PsaModel(100)) - Price(0.04, new PsaModel(100));
        double mbsGain = Price(0.02, new RefinanceModel()) - Price(0.04, new RefinanceModel());
        Assert.True(bondGain > 4 * mbsGain);
        Assert.InRange(Price(0.08, new PsaModel(100)) - Price(0.08, new RefinanceModel()), 0, 0.3);
    }
}

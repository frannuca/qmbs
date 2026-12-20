using Qmbs.MarketData;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 08 — the discount curve every model starts from (inputs to Sec. 7).
/// Market quotes (deposits, par swaps or Treasury par yields) are bootstrapped into discount factors one pillar at a
/// time; risk is then measured by shifting that curve. Code: src/Qmbs.MarketData/CurveBootstrapper.cs, ZeroCurve.cs,
/// IDiscountCurve.cs, ShiftedCurve.cs.
/// </summary>
public class YieldCurveConstruction
{
    private static readonly RateQuote[] Quotes =
    [
        new(RateInstrumentKind.Deposit, 0.25, 0.0430),
        new(RateInstrumentKind.Deposit, 1, 0.0410),
        new(RateInstrumentKind.Swap, 2, 0.0395, FixedFrequency: 2),
        new(RateInstrumentKind.Swap, 5, 0.0385, FixedFrequency: 2),
        new(RateInstrumentKind.Swap, 10, 0.0400, FixedFrequency: 2),
        new(RateInstrumentKind.Swap, 30, 0.0420, FixedFrequency: 2),
    ];

    private static readonly ZeroCurve Curve = CurveBootstrapper.Bootstrap(Fixtures.Today, Quotes);

    [Fact]
    public void Step1_A_deposit_fixes_one_discount_factor_directly()
    {
        // P(T) = 1 / (1 + r·T): a deposit quote pins its pillar on its own, no other pillar involved.
        Assert.Equal(1 / (1 + 0.0430 * 0.25), Curve.DiscountFactor(0.25), 12);
        Assert.Equal(1 / (1 + 0.0410), Curve.DiscountFactor(1), 12);
    }

    [Fact]
    public void Step2_Each_par_swap_is_solved_for_its_own_pillar_given_the_earlier_ones()
    {
        // A par swap rate is (1 − P(T)) / annuity. The bootstrapper solves the new pillar so this holds exactly.
        foreach (var q in Quotes.Where(q => q.Kind == RateInstrumentKind.Swap))
        {
            Assert.Equal(q.Rate, Curve.ParSwapRate(0, q.MaturityYears, q.FixedFrequency), 12);
            Assert.Equal((1 - Curve.DiscountFactor(q.MaturityYears)) / Curve.Annuity(0, q.MaturityYears, 2), q.Rate, 12);
        }
    }

    [Fact]
    public void Step3_Zero_rates_and_forwards_are_views_of_the_same_discount_factors()
    {
        var c = Curve;
        Assert.Equal(-Math.Log(c.DiscountFactor(7)) / 7, c.ZeroRate(7), 14);
        // Forward 5y→10y: what the curve implies today for borrowing in five years.
        Assert.Equal(Math.Log(c.DiscountFactor(5) / c.DiscountFactor(10)) / 5, c.ForwardRate(5, 10), 14);
    }

    [Fact]
    public void Step4_Parallel_shifts_drive_effective_duration()
    {
        // Every zero rate moves by the same amount; Tutorial 13 re-prices the MBS on ±25 bp of this.
        var up = ShiftedCurve.Parallel(Curve, 0.0025);
        foreach (double t in new[] { 0.5, 5, 25 }) Assert.Equal(Curve.ZeroRate(t) + 0.0025, up.ZeroRate(t), 13);
    }

    [Fact]
    public void Step5_Key_rate_shifts_split_the_parallel_shift_into_tenors()
    {
        // Triangular bumps around each key tenor that add up to the parallel shift everywhere.
        double[] keys = [2, 5, 10, 30];
        foreach (double t in new[] { 1.0, 3.0, 7.5, 20.0, 40.0 })
        {
            double sum = Enumerable.Range(0, keys.Length)
                .Sum(k => ShiftedCurve.KeyRate(Curve, keys, k, 0.0001).ZeroRate(t) - Curve.ZeroRate(t));
            Assert.Equal(0.0001, sum, 14);
        }
    }
}

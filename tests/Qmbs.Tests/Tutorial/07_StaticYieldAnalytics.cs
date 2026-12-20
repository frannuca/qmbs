using Qmbs.Instruments;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 07 — the street's static analytics (Sec. 4.8 WAL, Sec. 9.1 yield at a quoted speed).
/// Before any model, MBS trade on "yield at x% PSA": project cash flows at one assumed speed, then discount them at
/// one monthly-compounded yield. It ignores that the speed depends on rates (Tutorials 11–13 fix that).
/// Code: src/Qmbs.Pricing/StaticAnalytics.cs.
/// </summary>
public class StaticYieldAnalytics
{
    private static readonly MortgagePool Pool = new("UMBS 6.0", 100, 0.065, 0.06, 357, 3);

    private static IReadOnlyList<CashflowRow> AtPsa(double speed) => StaticCashflowProjector.Project(Pool, new PsaModel(speed).ToSpec(0));

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(500)]
    public void Step1_Discounting_at_the_note_rate_gives_par_whatever_the_speed(double speed)
    {
        // Every dollar of principal comes back with interest at exactly r, so the speed does not matter at that yield.
        var loan = Pool with { NetCoupon = Pool.Wac };
        var rows = StaticCashflowProjector.Project(loan, new PsaModel(speed).ToSpec(0));
        Assert.Equal(100, StaticAnalytics.PriceFromYield(rows, 100, Pool.Wac), 9);
    }

    [Fact]
    public void Step2_The_payment_delay_costs_the_investor_price()
    {
        var rows = AtPsa(150);
        double immediate = StaticAnalytics.PriceFromYield(rows, 100, 0.06);
        double delayed = StaticAnalytics.PriceFromYield(rows, 100, 0.06, PaymentDelays.Umbs);
        Assert.Equal(100, immediate, 9); // net coupon cash flows at the net coupon yield: par again
        Assert.InRange(immediate - delayed, 0.3, 0.45); // 24 days of 6% on ~100
    }

    [Fact]
    public void Step3_Yield_and_price_are_two_quotes_of_the_same_thing()
    {
        var rows = AtPsa(150);
        double y = StaticAnalytics.YieldFromPrice(rows, 100, 102.5, PaymentDelays.Umbs);
        Assert.Equal(102.5, StaticAnalytics.PriceFromYield(rows, 100, y, PaymentDelays.Umbs), 9);
        // Mortgage yields compound monthly; bond yields semiannually, so the bond-equivalent yield is a bit higher.
        Assert.True(StaticAnalytics.BondEquivalentYield(y) > y);
    }

    [Fact]
    public void Step4_Prepayment_hurts_premium_buyers_and_helps_discount_buyers()
    {
        // At 105 you paid 5 points of premium; principal returned at par sooner means less time to earn it back.
        Assert.True(StaticAnalytics.YieldFromPrice(AtPsa(400), 100, 105) < StaticAnalytics.YieldFromPrice(AtPsa(100), 100, 105));
        // At 95 the discount is earned sooner.
        Assert.True(StaticAnalytics.YieldFromPrice(AtPsa(400), 100, 95) > StaticAnalytics.YieldFromPrice(AtPsa(100), 100, 95));
    }

    [Fact]
    public void Step5_Faster_assumed_speeds_mean_shorter_duration()
    {
        // Static modified duration holds the cash flows fixed; it is the bond-style measure Tutorial 13 improves on.
        double slow = StaticAnalytics.ModifiedDuration(AtPsa(100), 100, 0.06);
        double fast = StaticAnalytics.ModifiedDuration(AtPsa(400), 100, 0.06);
        Assert.True(fast < slow);
        Assert.True(StaticCashflowProjector.WeightedAverageLife(AtPsa(400)) < StaticCashflowProjector.WeightedAverageLife(AtPsa(100)));
    }
}

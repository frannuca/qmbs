using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.MarketData;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 01 — Theory Sec. 1 (Def. 1.2, Sec. 1.3, Prop. 1.6).
/// A security is worth the discounted sum of its cash flows. The pricer discounts in two places: with a
/// <see cref="ZeroCurve"/> (today's term structure) and path by path along simulated short rates
/// (<see cref="ManagedKernel.PathPresentValue"/>). Read src/Qmbs.MarketData/ZeroCurve.cs and the bottom of
/// src/Qmbs.Kernels/ManagedKernel.cs alongside this file.
/// </summary>
public class DiscountingAndPresentValue
{
    private const double Dt = 1.0 / 12.0;

    [Fact]
    public void Step1_A_discount_factor_is_todays_price_of_one_unit_paid_later()
    {
        // A flat 4% continuously compounded curve: P(0,t) = e^{−0.04 t}.
        var curve = ZeroCurve.Flat(Fixtures.Today, 0.04);
        Assert.Equal(1.0, curve.DiscountFactor(0));
        Assert.Equal(Math.Exp(-0.04 * 5), curve.DiscountFactor(5), 14);

        // The zero rate is the constant rate that reproduces the discount factor: z(t) = −ln P(0,t) / t.
        Assert.Equal(0.04, curve.ZeroRate(5), 14);
    }

    [Fact]
    public void Step2_Along_a_path_the_discount_factor_is_a_product_of_one_period_factors()
    {
        // A unit cash flow paid at the end of month 12 under a constant 5% short rate.
        var rates = Enumerable.Repeat(0.05, 12).ToArray();
        var cashflows = new double[12];
        cashflows[11] = 1.0;

        // Simple compounding per period: Π 1/(1 + r·Δt) — the convention of the theory notes' worked example.
        double simple = ManagedKernel.PathPresentValue(rates, cashflows, Dt, DiscountConvention.Simple, 0, 0);
        Assert.Equal(Math.Pow(1 + 0.05 / 12, -12), simple, 15);

        // Continuous compounding: Π e^{−r·Δt} = e^{−Σ r·Δt}.
        double continuous = ManagedKernel.PathPresentValue(rates, cashflows, Dt, DiscountConvention.Continuous, 0, 0);
        Assert.Equal(Math.Exp(-0.05), continuous, 15);

        // Monthly simple compounding is slightly less punitive than continuous compounding at the same rate.
        Assert.True(simple > continuous);
    }

    [Fact]
    public void Step3_A_spread_is_added_to_every_short_rate_on_the_path()
    {
        // This is how the OAS enters later (Tutorial 12): r_i + s in every one-period factor.
        var rates = Enumerable.Repeat(0.05, 12).ToArray();
        var cashflows = new double[12];
        cashflows[11] = 1.0;
        double pv = ManagedKernel.PathPresentValue(rates, cashflows, Dt, DiscountConvention.Continuous, spread: 0.01, delayYears: 0);
        Assert.Equal(Math.Exp(-0.06), pv, 15);
    }

    [Fact]
    public void Step4_A_payment_delay_discounts_each_cash_flow_a_little_longer()
    {
        // Agency investors are paid 24 days after month end (UMBS). Each cash flow is discounted for that extra
        // time at the rate of its period.
        var rates = Enumerable.Repeat(0.05, 12).ToArray();
        var cashflows = new double[12];
        cashflows[11] = 1.0;
        double delay = 24 / 365.0;
        double pv = ManagedKernel.PathPresentValue(rates, cashflows, Dt, DiscountConvention.Continuous, 0, delay);
        Assert.Equal(Math.Exp(-0.05) * Math.Exp(-0.05 * delay), pv, 15);
    }

    [Fact]
    public void Step5_Every_cash_flow_on_the_path_is_discounted_to_its_own_date()
    {
        // Three payments at months 1, 2, 3 with rates that change each month.
        double[] rates = [0.03, 0.04, 0.05];
        double[] cashflows = [10, 10, 110];
        double d1 = 1 / (1 + 0.03 * Dt), d2 = d1 / (1 + 0.04 * Dt), d3 = d2 / (1 + 0.05 * Dt);
        double pv = ManagedKernel.PathPresentValue(rates, cashflows, Dt, DiscountConvention.Simple, 0, 0);
        Assert.Equal(10 * d1 + 10 * d2 + 110 * d3, pv, 12);
    }

    [Fact]
    public void Step6_Option_free_bonds_have_positive_convexity()
    {
        // Prop. 1.6: with fixed cash flows, P(y) is convex in the yield. A 10-year 5% annual-coupon bond:
        double Price(double y)
        {
            var curve = ZeroCurve.Flat(Fixtures.Today, y);
            return Enumerable.Range(1, 10).Sum(t => (t == 10 ? 105 : 5) * curve.DiscountFactor(t));
        }
        const double h = 0.01;
        double p0 = Price(0.05), up = Price(0.05 + h), down = Price(0.05 - h);
        Assert.True(down - p0 > p0 - up); // the gain when rates fall exceeds the loss when they rise
        Assert.True((up + down - 2 * p0) / (p0 * h * h) > 0);
        // Tutorial 13 shows that an MBS breaks this: its cash flows are not fixed.
    }
}

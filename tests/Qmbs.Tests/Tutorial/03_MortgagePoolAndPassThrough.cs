using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 03 — Theory Sec. 3 (Sec. 3.2 representative loan, Sec. 3.3 pass-through).
/// A pool of thousands of loans is summarized by one representative loan: balance, WAC, WAM, WALA. Investors in a
/// pass-through receive all principal, but interest only at the net coupon; the difference (servicing + guarantee fee)
/// never reaches them. Code: src/Qmbs.Instruments/MortgagePool.cs and PassThrough.cs.
/// </summary>
public class MortgagePoolAndPassThrough
{
    private static MortgagePool Umbs => new("UMBS 6.0", 1_000_000, Wac: 0.065, NetCoupon: 0.06, Wam: 357, Wala: 3, PaymentDelays.Umbs);

    [Fact]
    public void Step1_A_pool_is_described_by_one_representative_loan()
    {
        var pool = Umbs;
        Assert.Equal(0.005, pool.Fees, 15);                   // 50 bp servicing + guarantee fee
        Assert.Equal(24 / 365.0, pool.PaymentDelayYears, 15); // 55-day stated delay = 24 days past month end

        // The kernels receive the same numbers as a plain struct (no strings, no dates).
        var spec = pool.ToSpec();
        Assert.Equal(new PoolSpec(1_000_000, 0.065, 0.06, 357, 3), spec);
    }

    [Fact]
    public void Step2_Inconsistent_pools_are_rejected_before_any_computation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => (Umbs with { NetCoupon = 0.07 }).Validate()); // net > WAC
        Assert.Throws<ArgumentOutOfRangeException>(() => (Umbs with { Wam = 0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (Umbs with { Balance = -1 }).ToSpec());
    }

    [Fact]
    public void Step3_Borrowers_amortize_at_the_WAC_but_investors_earn_the_net_coupon()
    {
        var spec = new ConstantCprModel(0.08).ToSpec(0);
        var investor = StaticCashflowProjector.Project(Umbs, spec);
        var borrower = StaticCashflowProjector.Project(Umbs with { NetCoupon = Umbs.Wac }, spec);
        for (int t = 0; t < investor.Count; t++)
        {
            // Principal is identical: the fee does not change how the loans amortize.
            Assert.Equal(borrower[t].Principal, investor[t].Principal, 9);
            // Interest is scaled by net/gross.
            Assert.Equal(borrower[t].Interest * 0.06 / 0.065, investor[t].Interest, 9);
        }
    }

    [Fact]
    public void Step4_A_pass_through_hands_every_collateral_dollar_to_its_investors()
    {
        // Simulate a few paths (Tutorial 11 explains the simulation) and allocate them.
        var pool = Umbs;
        var rates = Fixtures.ToyMarket().RateModel.BuildPathSpec(pool.Wam, 1.0 / 12, Fixtures.ToyMarket().MortgageRate, DiscountConvention.Simple);
        var paths = ManagedKernel.Instance.Simulate(pool.ToSpec(), rates, new RefinanceModel().ToSpec(0), new SimulationSpec(4, 1));

        var security = Assert.Single(new PassThrough(pool).Allocate(paths));
        Assert.Equal(pool.Balance, security.Face);
        Assert.Equal(paths.Interest, security.Interest);
        Assert.Equal(paths.TotalPrincipal(), security.Principal);
    }
}

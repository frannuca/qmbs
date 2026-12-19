using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests;

public class KernelTests
{
    private static (PoolSpec Pool, RatePathSpec Rates, PrepaymentSpec Prepay) ToyInputs(DiscountConvention conv = DiscountConvention.Simple)
    {
        var market = Fixtures.ToyMarket();
        var rates = market.RateModel.BuildPathSpec(360, 1.0 / 12, market.MortgageRate, conv);
        return (Fixtures.ToyPool.ToSpec(), rates, new RefinanceModel { BurnoutBeta = 5, Seasonality = RefinanceModel.TypicalSeasonality }.ToSpec(3));
    }

    [Fact]
    public void Managed_kernel_conserves_principal_on_every_path()
    {
        var (pool, rates, pp) = ToyInputs();
        var set = ManagedKernel.Instance.Simulate(pool, rates, pp, new SimulationSpec(200, 1));
        for (int p = 0; p < set.Paths; p++)
        {
            double total = 0;
            for (int i = 0; i < set.Steps; i++) total += set.ScheduledPrincipal[p * set.Steps + i] + set.Prepayment[p * set.Steps + i];
            Assert.Equal(100, total, 9);
        }
    }

    [Fact]
    public void Results_do_not_depend_on_thread_count()
    {
        var (pool, rates, pp) = ToyInputs();
        var a = ManagedKernel.Instance.Simulate(pool, rates, pp, new SimulationSpec(64, 9, true, 1));
        var b = ManagedKernel.Instance.Simulate(pool, rates, pp, new SimulationSpec(64, 9, true, 8));
        Assert.Equal(a.ShortRate, b.ShortRate);
        Assert.Equal(a.Prepayment, b.Prepayment);
    }

    [Fact]
    public void Antithetic_paths_mirror_each_other()
    {
        var (pool, rates, pp) = ToyInputs();
        var set = ManagedKernel.Instance.Simulate(pool, rates, pp, new SimulationSpec(2, 1));
        for (int i = 0; i < 360; i++) Assert.Equal(set.ShortRate[i] - rates.Alpha[i], -(set.ShortRate[360 + i] - rates.Alpha[i]), 1e-15);
    }

    [Theory]
    [InlineData(DiscountConvention.Simple)]
    [InlineData(DiscountConvention.Continuous)]
    public void Native_and_managed_kernels_agree_bit_for_bit(DiscountConvention conv)
    {
        if (!Fixtures.NativeOrSkip()) return;
        var (pool, rates, pp) = ToyInputs(conv);
        var sim = new SimulationSpec(256, 123);
        var native = KernelFactory.Create(KernelPreference.Native);
        var a = ManagedKernel.Instance.Simulate(pool, rates, pp, sim);
        var b = native.Simulate(pool, rates, pp, sim);
        Assert.Equal(a.ShortRate, b.ShortRate);
        Assert.Equal(a.Interest, b.Interest);
        Assert.Equal(a.ScheduledPrincipal, b.ScheduledPrincipal);
        Assert.Equal(a.Prepayment, b.Prepayment);

        var cf = a.TotalCashflow();
        var pa = new double[sim.Paths];
        var pb = new double[sim.Paths];
        ManagedKernel.Instance.PresentValues(a, cf, 0.0042, 24 / 365.0, pa);
        native.PresentValues(b, cf, 0.0042, 24 / 365.0, pb);
        Assert.Equal(pa, pb);
    }

    [Fact]
    public void Native_kernel_rejects_invalid_input()
    {
        if (!Fixtures.NativeOrSkip()) return;
        var (pool, rates, pp) = ToyInputs();
        Assert.Throws<ArgumentException>(() => KernelFactory.Create(KernelPreference.Native).Simulate(pool, rates, pp, new SimulationSpec(3, 1, Antithetic: true)));
    }

    [Fact]
    public void Present_value_of_unit_cashflow_matches_closed_form()
    {
        var set = new PathSet(1, 12, 1.0 / 12, DiscountConvention.Simple);
        Array.Fill(set.ShortRate, 0.05);
        var cf = new double[12];
        cf[11] = 1;
        var pv = new double[1];
        ManagedKernel.Instance.PresentValues(set, cf, 0.01, 0, pv);
        Assert.Equal(Math.Pow(1 + 0.06 / 12, -12), pv[0], 15);
    }
}

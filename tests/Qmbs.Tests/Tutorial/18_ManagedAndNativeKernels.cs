using Qmbs.Core;
using Qmbs.Core.Numerics;
using Qmbs.Core.Random;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Pricing;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 18 — one algorithm, two implementations (Sec. 4.5 and 8, engineering).
/// <see cref="IMbsKernel"/> has two implementations of the same hot loops: <see cref="ManagedKernel"/> (C#, the
/// reference) and <see cref="NativeKernel"/> (P/Invoke into native/src/kernel.cpp, which mirrors it line by line).
/// Same random numbers, same arithmetic order, no fused multiply-add: the two agree to the last bit, so the native
/// library is purely a speed option. Native steps return early when the library is not built (CI requires it).
/// The C++ side has its own tutorial in native/tests/tutorial/.
/// </summary>
public class ManagedAndNativeKernels
{
    private static (PoolSpec, RatePathSpec, PrepaymentSpec) Inputs()
    {
        var market = Fixtures.HullWhiteMarket();
        var pool = new MortgagePool("P", 100, 0.065, 0.06, 357, 3);
        var rates = market.RateModel.BuildPathSpec(pool.Wam, 1.0 / 12, market.MortgageRate, DiscountConvention.Continuous);
        return (pool.ToSpec(), rates, new RefinanceModel { BurnoutBeta = 5, Seasonality = RefinanceModel.TypicalSeasonality }.ToSpec(4));
    }

    [Fact]
    public void Step1_Both_kernels_draw_the_same_random_numbers()
    {
        // xoshiro256** seeded per (seed, stream) with splitmix64, then Wichura's AS 241 inverse normal. The C++
        // copies live in native/src/numerics.hpp; Step 3 proves they match by comparing whole simulations.
        var a = new Xoshiro256StarStar(42, stream: 3);
        var b = new Xoshiro256StarStar(42, stream: 3);
        for (int i = 0; i < 5; i++) Assert.Equal(a.NextULong(), b.NextULong());
        double u = new Xoshiro256StarStar(42, 0).NextOpenUniform();
        Assert.InRange(u, double.Epsilon, 1 - 1e-17); // never exactly 0 or 1, so InverseCdf is always finite
        Assert.Equal(1.959963984540054, NormalDistribution.InverseCdf(0.975), 14);
    }

    [Fact]
    public void Step2_Auto_falls_back_to_managed_when_the_native_library_is_missing()
    {
        var kernel = KernelFactory.Create(KernelPreference.Auto);
        Assert.Equal(KernelFactory.NativeAvailable ? "native" : "managed", kernel.Name);
        if (!KernelFactory.NativeAvailable) Assert.NotNull(KernelFactory.NativeUnavailableReason);
    }

    [Fact]
    public void Step3_Native_and_managed_simulations_agree_bit_for_bit()
    {
        if (!Fixtures.NativeOrSkip()) return;
        var (pool, rates, prepay) = Inputs();
        var sim = new SimulationSpec(512, 99);
        var managed = ManagedKernel.Instance.Simulate(pool, rates, prepay, sim);
        var native = KernelFactory.Create(KernelPreference.Native).Simulate(pool, rates, prepay, sim);
        Assert.Equal(managed.ShortRate, native.ShortRate);
        Assert.Equal(managed.Interest, native.Interest);
        Assert.Equal(managed.ScheduledPrincipal, native.ScheduledPrincipal);
        Assert.Equal(managed.Prepayment, native.Prepayment);
    }

    [Fact]
    public void Step4_Native_and_managed_discounting_agree_bit_for_bit()
    {
        if (!Fixtures.NativeOrSkip()) return;
        var (pool, rates, prepay) = Inputs();
        var paths = ManagedKernel.Instance.Simulate(pool, rates, prepay, new SimulationSpec(256, 5));
        var cf = paths.TotalCashflow();
        var managed = new double[paths.Paths];
        var native = new double[paths.Paths];
        ManagedKernel.Instance.PresentValues(paths, cf, 0.005, 24 / 365.0, managed);
        KernelFactory.Create(KernelPreference.Native).PresentValues(paths, cf, 0.005, 24 / 365.0, native);
        Assert.Equal(managed, native);
    }

    [Fact]
    public void Step5_So_a_full_valuation_gives_the_same_price_with_either_kernel()
    {
        if (!Fixtures.NativeOrSkip()) return;
        var request = new ValuationRequest(new PassThrough(Fixtures.ToyPool), new RefinanceModel(), Fixtures.ToyMarket(), Fixtures.ToySettings(2000));
        double managed = Fixtures.Service(KernelPreference.Managed).Value(request).Securities[0].Price;
        double native = Fixtures.Service(KernelPreference.Native).Value(request).Securities[0].Price;
        Assert.Equal(managed, native);
    }

    [Fact]
    public void Step6_Both_kernels_reject_the_same_invalid_input()
    {
        var (pool, rates, prepay) = Inputs();
        var odd = new SimulationSpec(3, 1, Antithetic: true); // antithetic pairs need an even path count
        Assert.Throws<ArgumentException>(() => ManagedKernel.Instance.Simulate(pool, rates, prepay, odd));
        if (Fixtures.NativeOrSkip())
            Assert.Throws<ArgumentException>(() => KernelFactory.Create(KernelPreference.Native).Simulate(pool, rates, prepay, odd));
    }
}

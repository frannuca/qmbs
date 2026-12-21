using Qmbs.Core;
using Qmbs.Core.Numerics;
using Qmbs.Core.Random;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Pricing;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 18 — a deterministic parallel kernel (Sec. 4.5 and 8, engineering).
/// <see cref="ManagedKernel"/> runs the two hot loops (simulation fused with the pool recursion, and path-wise
/// discounting) in parallel over paths. Every path owns a random stream derived from (seed, path) and writes only its
/// own output slots, so a price never depends on how many threads computed it. The notebooks call the same class from
/// Python through pythonnet (notebooks/qmbs_nb.py), so a notebook experiment and the CLI see identical numbers.
/// </summary>
public class DeterministicParallelKernel
{
    private static (PoolSpec, RatePathSpec, PrepaymentSpec) Inputs()
    {
        var market = Fixtures.HullWhiteMarket();
        var pool = new MortgagePool("P", 100, 0.065, 0.06, 357, 3) { InitialBurnout = 0 };
        var rates = market.RateModel.BuildPathSpec(pool.Wam, 1.0 / 12, market.MortgageRate, DiscountConvention.Continuous);
        return (pool.ToSpec(), rates, new RefinanceModel { BurnoutBeta = 5, Seasonality = RefinanceModel.TypicalSeasonality }.ToSpec(4));
    }

    [Fact]
    public void Step1_Each_path_has_its_own_random_stream()
    {
        // xoshiro256** seeded per (seed, stream) with splitmix64: a stream is reproducible on its own, and
        // neighbouring streams are unrelated, so paths can be handed to threads in any order.
        var a = new Xoshiro256StarStar(42, stream: 3);
        var b = new Xoshiro256StarStar(42, stream: 3);
        for (int i = 0; i < 5; i++) Assert.Equal(a.NextULong(), b.NextULong());
        Assert.NotEqual(new Xoshiro256StarStar(42, 3).NextULong(), new Xoshiro256StarStar(42, 4).NextULong());
        double u = new Xoshiro256StarStar(42, 0).NextOpenUniform();
        Assert.InRange(u, double.Epsilon, 1 - 1e-17); // never exactly 0 or 1, so InverseCdf is always finite
        Assert.Equal(1.959963984540054, NormalDistribution.InverseCdf(0.975), 14);
    }

    [Fact]
    public void Step2_Simulation_does_not_depend_on_the_thread_count()
    {
        var (pool, rates, prepay) = Inputs();
        var one = ManagedKernel.Instance.Simulate(pool, rates, prepay, new SimulationSpec(512, 99, MaxDegreeOfParallelism: 1));
        var all = ManagedKernel.Instance.Simulate(pool, rates, prepay, new SimulationSpec(512, 99));
        Assert.Equal(one.ShortRate, all.ShortRate);
        Assert.Equal(one.Interest, all.Interest);
        Assert.Equal(one.ScheduledPrincipal, all.ScheduledPrincipal);
        Assert.Equal(one.Prepayment, all.Prepayment);
    }

    [Fact]
    public void Step3_Parallel_discounting_equals_one_path_at_a_time()
    {
        var (pool, rates, prepay) = Inputs();
        var paths = ManagedKernel.Instance.Simulate(pool, rates, prepay, new SimulationSpec(256, 5));
        var cf = paths.TotalCashflow();
        var pv = new double[paths.Paths];
        ManagedKernel.Instance.PresentValues(paths, cf, 0.005, 24 / 365.0, pv);
        for (int p = 0; p < paths.Paths; p++)
        {
            double single = ManagedKernel.PathPresentValue(paths.Row(paths.ShortRate, p), cf.AsSpan(p * paths.Steps, paths.Steps),
                paths.Dt, paths.Discounting, 0.005, 24 / 365.0);
            Assert.Equal(single, pv[p]);
        }
    }

    [Fact]
    public void Step4_So_the_same_seed_always_gives_the_same_price()
    {
        var request = new ValuationRequest(new PassThrough(Fixtures.ToyPool), new RefinanceModel(), Fixtures.ToyMarket(), Fixtures.ToySettings(2000));
        double first = Fixtures.Service().Value(request).Securities[0].Price;
        double again = Fixtures.Service().Value(request).Securities[0].Price;
        Assert.Equal(first, again);
        var other = request with { Settings = request.Settings with { Simulation = request.Settings.Simulation with { Seed = 8 } } };
        Assert.NotEqual(first, Fixtures.Service().Value(other).Securities[0].Price); // a new seed is a new sample
    }

    [Fact]
    public void Step5_Invalid_input_is_rejected_before_any_work_starts()
    {
        var (pool, rates, prepay) = Inputs();
        var odd = new SimulationSpec(3, 1, Antithetic: true); // antithetic pairs need an even path count
        Assert.Throws<ArgumentException>(() => ManagedKernel.Instance.Simulate(pool, rates, prepay, odd));
        var shortGrid = rates with { Steps = 12 };
        Assert.Throws<ArgumentException>(() => ManagedKernel.Instance.Simulate(pool, shortGrid, prepay, new SimulationSpec(2, 1)));
    }
}

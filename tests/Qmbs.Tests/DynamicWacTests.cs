using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class DynamicWacTests
{
    private static MortgagePool Pool() => MortgagePool.FromCohorts("DYNAMIC", .05, 24,
        [new LoanCohort(40, .055, 120, 60, 0), new LoanCohort(60, .075, 240, 36, .01)]);

    private static readonly RefinanceModel Model = new()
    {
        RampMonths = 0, RefiSlope = 300, RefiMidpoint = .0075, BurnoutBeta = 15,
    };

    [Fact]
    public void Cohorts_use_shared_rates_and_sum_independent_cashflows()
    {
        var pool = Pool();
        var market = Fixtures.HullWhiteMarket();
        var rates = market.RateModel.BuildPathSpec(pool.ProjectionMonths, 1.0 / 12, market.MortgageRate, DiscountConvention.Continuous);
        var sim = new SimulationSpec(32, 123, true, 1);
        var pp = Model.ToSpec(0);
        var kernel = ManagedKernel.Instance;
        var actual = kernel.Simulate(pool.ToSpec(), rates, pp, sim);
        var individual = pool.Cohorts!.Select(c => kernel.Simulate(
            new PoolSpec(c.Balance, c.NoteRate, pool.NetCoupon, c.RemainingTerm, c.Age) { InitialBurnout = c.InitialBurnout },
            rates, pp, sim)).ToArray();

        Assert.Equal(192, pool.Wam);
        Assert.Equal(240, actual.Steps);
        for (int p = 0; p < actual.Paths; p++)
        {
            double principal = 0;
            var balances = pool.Cohorts!.Select(c => c.Balance).ToArray();
            for (int i = 0; i < actual.Steps; i++)
            {
                int k = p * actual.Steps + i;
                double sp = 0, up = 0, interest = 0, weighted = 0, opening = balances.Sum();
                for (int j = 0; j < individual.Length; j++)
                {
                    var one = individual[j];
                    if (i >= one.Steps) continue;
                    int c = p * one.Steps + i;
                    Assert.Equal(one.ShortRate[c], actual.ShortRate[k]);
                    sp += one.ScheduledPrincipal[c];
                    up += one.Prepayment[c];
                    interest += one.Interest[c];
                    weighted += balances[j] * pool.Cohorts![j].NoteRate;
                    balances[j] = Math.Max(0, balances[j] - one.ScheduledPrincipal[c] - one.Prepayment[c]);
                }
                Assert.Equal(sp, actual.ScheduledPrincipal[k], 9);
                Assert.Equal(up, actual.Prepayment[k], 9);
                Assert.Equal(interest, actual.Interest[k], 9);
                if (opening > 1e-8) Assert.Equal(weighted / opening, actual.Wac![k], 9);
                principal += actual.ScheduledPrincipal[k] + actual.Prepayment[k];
            }
            Assert.Equal(pool.Balance, principal, 9);
        }
        var parallel = kernel.Simulate(pool.ToSpec(), rates, pp, sim with { MaxDegreeOfParallelism = 4 });
        Assert.Equal(actual.Wac!, parallel.Wac!);
        Assert.Equal(actual.Prepayment, parallel.Prepayment);
    }

    [Fact]
    public void One_cohort_agrees_with_representative_pool_and_oas()
    {
        var aggregate = new MortgagePool("ONE", 100, .065, .055, 360, 12, 24) { InitialBurnout = .01 };
        var cohort = MortgagePool.FromCohorts("ONE", .055, 24, [new LoanCohort(100, .065, 360, 12, .01)]);
        var engine = Fixtures.Service().Engine;
        var market = Fixtures.HullWhiteMarket();
        var settings = Fixtures.ToySettings(32);
        var a = engine.Simulate(new PassThrough(aggregate), Model, market, settings);
        var b = engine.Simulate(new PassThrough(cohort), Model, market, settings);
        var pa = engine.Price(a, a.Security("ONE"), .004, true);
        var pb = engine.Price(b, b.Security("ONE"), .004, true);
        Assert.Equal(pa.Price, pb.Price, 9);
        Assert.Equal(.004, engine.SolveSpread(b, b.Security("ONE"), pb.Price), 8);
        Assert.Null(a.Paths.Wac);
        Assert.All(b.Paths.MeanWac()!, v => Assert.Equal(.065, v!.Value, 12));
    }

    [Fact]
    public void Higher_coupon_refinances_faster_and_wac_declines_on_flat_path()
    {
        var pool = MortgagePool.FromCohorts("SELECT", .05, 0,
            [new LoanCohort(50, .06, 360, 36, 0), new LoanCohort(50, .08, 360, 36, 0)]);
        var market = Fixtures.ToyMarket(.035, 0);
        var engine = Fixtures.Service().Engine;
        var scenario = engine.Simulate(new PassThrough(pool), Model, market, Fixtures.ToySettings(2));
        Assert.Equal(.07, scenario.Paths.Wac![0], 12);
        Assert.True(scenario.Paths.Wac![12] < .07);
        Assert.Equal(100, scenario.Paths.TotalPrincipal().Take(360).Sum(), 9);
        var rows = StaticCashflowProjector.Project(pool, Model.ToSpec(Fixtures.Today.Month % 12), scenario.RateSpec.MortgageIntercept);
        Assert.Equal(360, rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            Assert.Equal(scenario.Paths.ScheduledPrincipal[i], rows[i].ScheduledPrincipal, 10);
            Assert.Equal(scenario.Paths.Prepayment[i], rows[i].Prepayment, 10);
        }
    }

    [Fact]
    public void Two_factor_and_cmo_preserve_cohort_projection_horizon()
    {
        var pool = Pool();
        var model = new G2Model(Fixtures.UpwardCurve, .03, .01, .30, .005, -.4);
        var market = Fixtures.HullWhiteMarket() with { RateModel = model };
        var deal = new CmoDeal("CMO", pool, [new TrancheDefinition("A", 40, .04), new TrancheDefinition("B", 60, .05)]);
        var settings = Fixtures.ToySettings(16);
        var engine = Fixtures.Service().Engine;
        var scenario = engine.Simulate(deal, Model, market, settings);
        Assert.NotNull(scenario.Paths.MortgageRate);
        Assert.Equal(240, scenario.Paths.Steps);
        for (int k = 0; k < scenario.Paths.ShortRate.Length; k++)
        {
            Assert.Equal(scenario.Paths.Interest[k], scenario.Securities.Sum(t => t.Interest[k]), 9);
            Assert.Equal(scenario.Paths.ScheduledPrincipal[k] + scenario.Paths.Prepayment[k],
                scenario.Securities.Sum(t => t.Principal[k]), 9);
        }
        var report = Fixtures.Service().Value(new ValuationRequest(deal, Model, market, settings with { ComputeRisk = true }));
        Assert.NotNull(report.MeanWac);
        Assert.All(report.Securities.Where(s => s.Face > 0), s => Assert.NotNull(s.EffectiveDuration));
    }

    [Fact]
    public void Missing_cohorts_or_seasoned_burnout_is_rejected()
    {
        var dto = new RequestDto { Collateral = new CollateralDto { DynamicWac = true } };
        Assert.Throws<InvalidDataException>(() => RequestMapper.BuildPool(dto));
        dto.Collateral.NetCoupon = .05;
        dto.Collateral.Cohorts = [new LoanCohortDto { Balance = 100, NoteRate = .06, RemainingTerm = 300, Age = 60 }];
        var pool = RequestMapper.BuildPool(dto);
        Assert.Equal(.06, pool.Wac, 12);
        Assert.Throws<InvalidDataException>(() => pool.ToSpec().ValidateBurnout(Model.ToSpec(0)));
        dto.Collateral.Cohorts![0].InitialBurnout = 0;
        RequestMapper.BuildPool(dto).ToSpec().ValidateBurnout(Model.ToSpec(0));
    }
}

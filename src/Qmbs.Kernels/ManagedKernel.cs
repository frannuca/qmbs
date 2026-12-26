using System.Runtime.CompilerServices;
using Qmbs.Core;
using Qmbs.Core.Numerics;
using Qmbs.Core.Random;

namespace Qmbs.Kernels;

/// <summary>
/// C# implementation of <see cref="IMbsKernel"/>. Both loops run in parallel over paths; every path owns its random
/// stream and its output slots, so results do not depend on the thread count. Python reaches it through pythonnet
/// (notebooks/qmbs_nb.py).
/// </summary>
public sealed class ManagedKernel : IMbsKernel
{
    public static ManagedKernel Instance { get; } = new();

    public string Name => "managed";

    public PathSet Simulate(PoolSpec pool, RatePathSpec rates, PrepaymentSpec prepayment, SimulationSpec simulation)
    {
        pool.Validate();
        pool.ValidateBurnout(prepayment);
        rates.Validate();
        prepayment.Validate();
        simulation.Validate();
        if (rates.Steps < pool.RemainingTerm) throw new ArgumentException("Rate grid is shorter than the pool's remaining term.");

        int steps = pool.RemainingTerm;
        var set = new PathSet(simulation.Paths, steps, rates.Dt, rates.Discounting);
        if (pool.Cohorts is not null) set.Wac = new double[set.ShortRate.Length];
        // Annuity factors depend only on contractual terms, not on the path.
        var cohorts = pool.Cohorts?.Select(c => new CohortPlan(c,
            Enumerable.Range(0, c.RemainingTerm).Select(i => AnnuityFactor(c.NoteRate / 12, c.RemainingTerm - i)).ToArray())).ToArray();
        if (rates.Second != null) set.MortgageRate = new double[set.ShortRate.Length];
        var options = new ParallelOptions { MaxDegreeOfParallelism = simulation.EffectiveThreads };
        Parallel.For(0, simulation.Paths, options, p => SimulatePath(p, steps, pool, rates, prepayment, simulation, set, cohorts));
        return set;
    }

    private sealed record CohortPlan(LoanCohort Spec, double[] Annuity);

    private static void SimulatePath(int path, int steps, in PoolSpec pool, RatePathSpec rates, PrepaymentSpec pp, SimulationSpec sim, PathSet set, CohortPlan[]? cohorts)
    {
        ulong stream = sim.Antithetic ? (ulong)(path / 2) : (ulong)path;
        double sign = sim.Antithetic && (path & 1) == 1 ? -1.0 : 1.0;
        var rng = new Xoshiro256StarStar(sim.Seed, stream);

        double phi = Math.Exp(-rates.Kappa * rates.Dt);
        double stdev = OuStdDev(rates.Kappa, rates.Sigma, rates.Dt);
        double grossMonthly = pool.GrossRate / 12.0, netMonthly = pool.NetCoupon / 12.0;

        int offset = path * steps;
        var second = rates.Second;
        double phiY = second == null ? 0 : Math.Exp(-second.B * rates.Dt);
        double sy = second == null ? 0 : OuStdDev(second.B, second.Eta, rates.Dt);
        double corr = second?.InnovationCorrelation ?? 0;
        double independent = Math.Sqrt(Math.Max(0, 1 - corr * corr));
        double x = 0, y = 0, balance = pool.Balance, burn = pool.InitialBurnout ?? 0;
        var balances = cohorts?.Select(c => c.Spec.Balance).ToArray();
        var burns = cohorts?.Select(c => c.Spec.InitialBurnout ?? 0).ToArray();
        for (int i = 0; i < steps; i++)
        {
            double r = rates.Alpha[i] + x;
            double mortgageRate = rates.MortgageIntercept[i] + rates.MortgageSlope * x;
            if (second != null)
            {
                r += y;
                mortgageRate += second.MortgageSlope * y;
                set.MortgageRate![offset + i] = mortgageRate;
            }
            set.ShortRate[offset + i] = r;

            double interest = 0, scheduled = 0, prepaid = 0;
            if (cohorts is not null)
            {
                double opening = 0, weighted = 0;
                for (int j = 0; j < cohorts.Length; j++)
                {
                    var c = cohorts[j].Spec;
                    double b = balances![j];
                    if (b <= 0) continue;
                    opening += b;
                    weighted += b * c.NoteRate;
                    double sp = i + 1 == c.RemainingTerm ? b : Math.Clamp(b * cohorts[j].Annuity[i] - b * (c.NoteRate / 12), 0, b);
                    double incentive = c.NoteRate - mortgageRate;
                    double cpr = Cpr(pp, c.Age + i + 1, (pp.StartCalendarMonth + i) % 12, incentive, burns![j]);
                    double smm = 1.0 - Math.Pow(1.0 - cpr, 1.0 / 12.0);
                    double up = smm * (b - sp);
                    scheduled += sp;
                    prepaid += up;
                    balances![j] = Math.Max(0, b - sp - up);
                    burns![j] += Math.Max(incentive, 0) * rates.Dt;
                }
                interest = opening * netMonthly;
                set.Wac![offset + i] = opening > 0 ? weighted / opening : double.NaN;
            }
            else if (balance > 0)
            {
                int remaining = pool.RemainingTerm - i;
                double payment = balance * AnnuityFactor(grossMonthly, remaining);
                scheduled = Math.Min(payment - balance * grossMonthly, balance);

                double incentive = pool.GrossRate - mortgageRate;
                double cpr = Cpr(pp, pool.Age + i + 1, (pp.StartCalendarMonth + i) % 12, incentive, burn);
                double smm = 1.0 - Math.Pow(1.0 - cpr, 1.0 / 12.0);
                prepaid = smm * (balance - scheduled);
                interest = balance * netMonthly;
                balance -= scheduled + prepaid;
                if (balance < 1e-12 * pool.Balance) balance = 0;
                burn += Math.Max(incentive, 0.0) * rates.Dt;
            }
            set.Interest[offset + i] = interest;
            set.ScheduledPrincipal[offset + i] = scheduled;
            set.Prepayment[offset + i] = prepaid;

            double z = sign * NormalDistribution.InverseCdf(rng.NextOpenUniform());
            x = phi * x + stdev * z;
            if (second != null)
            {
                double z2 = sign * NormalDistribution.InverseCdf(rng.NextOpenUniform());
                y = phiY * y + sy * (corr * z + independent * z2);
            }
        }
    }

    /// <summary>Exact one-step standard deviation of the OU state (σ√Δt as κ → 0).</summary>
    public static double OuStdDev(double kappa, double sigma, double dt)
        => kappa > 1e-10 ? sigma * Math.Sqrt((1.0 - Math.Exp(-2.0 * kappa * dt)) / (2.0 * kappa)) : sigma * Math.Sqrt(dt);

    /// <summary>a_m = r / (1 − (1+r)^−m), the level payment per unit balance (Lemma 2.5).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AnnuityFactor(double monthlyRate, int remainingMonths)
        => monthlyRate > 0 ? monthlyRate / (1.0 - Math.Pow(1.0 + monthlyRate, -remainingMonths)) : 1.0 / remainingMonths;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Cpr(PrepaymentSpec pp, int ageMonths, int calendarMonth, double incentive, double burn)
    {
        double ramp = pp.RampMonths > 0 ? Math.Min(ageMonths / pp.RampMonths, 1.0) : 1.0;
        double refi = 0;
        if (pp.RefiMaxCpr > 0)
            refi = pp.RefiMaxCpr / (1.0 + Math.Exp(-pp.RefiSlope * (incentive - pp.RefiMidpoint))) * Math.Exp(-pp.BurnoutBeta * burn);
        double cpr = ramp * (pp.TurnoverCpr * pp.Seasonality[calendarMonth] + refi);
        return Math.Clamp(cpr, 0.0, 0.9999);
    }

    public unsafe void PresentValues(PathSet paths, ReadOnlySpan<double> cashflows, double spread, double paymentDelayYears, Span<double> pvOut)
    {
        ArgumentNullException.ThrowIfNull(paths);
        int n = paths.Paths, steps = paths.Steps;
        if (cashflows.Length != n * steps) throw new ArgumentException("Cash-flow matrix does not match the path set.");
        if (pvOut.Length != n) throw new ArgumentException("Output length must equal the number of paths.");
        fixed (double* cfPtr = cashflows, pvPtr = pvOut)
        {
            // Spans cannot cross into the lambda; the buffers stay pinned until Parallel.For returns.
            nint cf = (nint)cfPtr, pv = (nint)pvPtr;
            Parallel.For(0, n, p => ((double*)pv)[p] = PathPresentValue(paths.ShortRate.AsSpan(p * steps, steps),
                new ReadOnlySpan<double>((double*)cf + (long)p * steps, steps), paths.Dt, paths.Discounting, spread, paymentDelayYears));
        }
    }

    /// <summary>Array form of <see cref="PresentValues(PathSet, ReadOnlySpan{double}, double, double, Span{double})"/>
    /// for callers that cannot pass spans (Python through pythonnet).</summary>
    public double[] PresentValues(PathSet paths, double[] cashflows, double spread, double paymentDelayYears)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var pv = new double[paths.Paths];
        PresentValues(paths, cashflows, spread, paymentDelayYears, pv);
        return pv;
    }

    public static double PathPresentValue(ReadOnlySpan<double> shortRate, ReadOnlySpan<double> cashflows, double dt, DiscountConvention discounting, double spread, double delayYears)
    {
        double df = 1.0, pv = 0.0;
        for (int i = 0; i < shortRate.Length; i++)
        {
            double r = shortRate[i] + spread;
            df *= discounting == DiscountConvention.Continuous ? Math.Exp(-r * dt) : 1.0 / (1.0 + r * dt);
            if (cashflows[i] == 0) continue;
            double delay = delayYears > 0
                ? (discounting == DiscountConvention.Continuous ? Math.Exp(-r * delayYears) : 1.0 / (1.0 + r * delayYears))
                : 1.0;
            pv += cashflows[i] * df * delay;
        }
        return pv;
    }
}

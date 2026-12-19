using System.Runtime.InteropServices;
using Qmbs.Core;

namespace Qmbs.Kernels;

/// <summary>
/// <see cref="IMbsKernel"/> backed by the C++ library built from native/ (CMake). Produces the same paths as
/// <see cref="ManagedKernel"/> (same RNG streams and inverse-normal algorithm) at a fraction of the cost.
/// </summary>
public sealed unsafe class NativeKernel : IMbsKernel
{
    private NativeKernel(string version) => Version = version;

    public string Name => "native";

    /// <summary>Version string reported by the library.</summary>
    public string Version { get; }

    /// <summary>Loads the native library. Returns null and an explanation if it is not available.</summary>
    public static NativeKernel? TryCreate(out string? error)
    {
        if (!NativeMethods.TryLoad(out error)) return null;
        string version = Marshal.PtrToStringUTF8(NativeMethods.Version()) ?? "unknown";
        return new NativeKernel(version);
    }

    public PathSet Simulate(PoolSpec pool, RatePathSpec rates, PrepaymentSpec prepayment, SimulationSpec simulation)
    {
        pool.Validate();
        rates.Validate();
        prepayment.Validate();
        simulation.Validate();
        if (rates.Steps < pool.RemainingTerm) throw new ArgumentException("Rate grid is shorter than the pool's remaining term.");

        var set = new PathSet(simulation.Paths, pool.RemainingTerm, rates.Dt, rates.Discounting);
        var nPool = new NativePool
        {
            Balance = pool.Balance,
            GrossRate = pool.GrossRate,
            NetCoupon = pool.NetCoupon,
            RemainingTerm = pool.RemainingTerm,
            Age = pool.Age,
        };
        var nPrepay = new NativePrepaySpec
        {
            TurnoverCpr = prepayment.TurnoverCpr,
            RefiMaxCpr = prepayment.RefiMaxCpr,
            RefiMidpoint = prepayment.RefiMidpoint,
            RefiSlope = prepayment.RefiSlope,
            RampMonths = prepayment.RampMonths,
            BurnoutBeta = prepayment.BurnoutBeta,
            StartCalendarMonth = prepayment.StartCalendarMonth,
        };
        for (int m = 0; m < 12; m++) nPrepay.Seasonality[m] = prepayment.Seasonality[m];
        var nSim = new NativeSimSpec
        {
            Paths = simulation.Paths,
            Seed = simulation.Seed,
            Antithetic = simulation.Antithetic ? 1 : 0,
            Threads = simulation.EffectiveThreads,
        };

        fixed (double* alpha = rates.Alpha)
        fixed (double* intercept = rates.MortgageIntercept)
        fixed (double* sr = set.ShortRate)
        fixed (double* interest = set.Interest)
        fixed (double* sched = set.ScheduledPrincipal)
        fixed (double* prepaid = set.Prepayment)
        {
            var nRates = new NativeRateSpec
            {
                Steps = rates.Steps,
                Dt = rates.Dt,
                Kappa = rates.Kappa,
                Sigma = rates.Sigma,
                Alpha = alpha,
                MortgageIntercept = intercept,
                MortgageSlope = rates.MortgageSlope,
                Discounting = (int)rates.Discounting,
            };
            Check(NativeMethods.Simulate(&nPool, &nRates, &nPrepay, &nSim, sr, interest, sched, prepaid), "qmbs_simulate");
        }
        return set;
    }

    public void PresentValues(PathSet paths, ReadOnlySpan<double> cashflows, double spread, double paymentDelayYears, Span<double> pvOut)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (cashflows.Length != paths.Paths * paths.Steps) throw new ArgumentException("Cash-flow matrix does not match the path set.");
        if (pvOut.Length != paths.Paths) throw new ArgumentException("Output length must equal the number of paths.");
        fixed (double* sr = paths.ShortRate)
        fixed (double* cf = cashflows)
        fixed (double* pv = pvOut)
        {
            Check(NativeMethods.PresentValues(sr, paths.Paths, paths.Steps, paths.Dt, (int)paths.Discounting, spread,
                paymentDelayYears, cf, Environment.ProcessorCount, pv), "qmbs_present_values");
        }
    }

    private static void Check(int status, string function)
    {
        if (status == 0) return;
        string reason = status switch
        {
            1 => "null pointer argument",
            2 => "invalid argument",
            3 => "internal error",
            _ => $"status {status}",
        };
        throw new QmbsException($"Native kernel call {function} failed: {reason}.");
    }
}

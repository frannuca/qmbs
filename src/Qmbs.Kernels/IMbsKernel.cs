namespace Qmbs.Kernels;

/// <summary>
/// Compute kernel for the hot loops: rate-path simulation fused with the pool cash-flow recursion, and
/// path-wise discounting. Implementations must be deterministic for a given seed and agree with each other.
/// </summary>
public interface IMbsKernel
{
    string Name { get; }

    /// <summary>Simulates short-rate paths and the pool cash flows along each path.</summary>
    PathSet Simulate(PoolSpec pool, RatePathSpec rates, PrepaymentSpec prepayment, SimulationSpec simulation);

    /// <summary>
    /// Present value of each path's cash flows, discounting at short rate + <paramref name="spread"/>.
    /// A payment delay of d years discounts each payment for an extra d at that period's rate.
    /// </summary>
    /// <param name="cashflows">Row-major [path, step] matrix aligned with <paramref name="paths"/>.</param>
    /// <param name="pvOut">Receives one present value per path.</param>
    void PresentValues(PathSet paths, ReadOnlySpan<double> cashflows, double spread, double paymentDelayYears, Span<double> pvOut);
}

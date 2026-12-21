using Qmbs.Core;
using Qmbs.Kernels;

namespace Qmbs.Pricing;

/// <param name="Simulation">Monte Carlo controls.</param>
/// <param name="Discounting">Per-period discount convention.</param>
/// <param name="RiskShiftBp">Curve shift used for effective duration/convexity and key-rate durations.</param>
/// <param name="ComputeRisk">Compute effective duration and convexity (2 extra simulations).</param>
/// <param name="KeyRateTenors">Key-rate tenors in years; empty disables key-rate durations (2 simulations per key).</param>
public sealed record PricingSettings(
    SimulationSpec Simulation,
    DiscountConvention Discounting = DiscountConvention.Continuous,
    double RiskShiftBp = 25,
    bool ComputeRisk = true,
    IReadOnlyList<double>? KeyRateTenors = null)
{
    public static PricingSettings Default { get; } = new(new SimulationSpec());

    public void Validate()
    {
        Simulation.Validate();
        Guard.Positive(RiskShiftBp);
        if (KeyRateTenors is not null)
        {
            double prev = 0;
            foreach (double k in KeyRateTenors)
            {
                if (!double.IsFinite(k) || !(k > prev)) throw new ArgumentException("Key-rate tenors must be positive and increasing.");
                prev = k;
            }
        }
    }
}

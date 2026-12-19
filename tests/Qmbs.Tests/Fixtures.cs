using Qmbs.Core;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests;

internal static class Fixtures
{
    public static readonly DateOnly Today = new(2026, 12, 18);

    /// <summary>The pool of the worked example (Sec. 12).</summary>
    public static MortgagePool ToyPool => new("TOY", 100, 0.065, 0.06, 360);

    public static MarketEnvironment ToyMarket(double r0 = 0.04, double sigma = 0.012) =>
        new(Today, new VasicekToyModel(ZeroCurve.Flat(Today, r0), 0.15, sigma),
            new MortgageRateModel(MortgageRateKind.ShortRateProxy, Spread: 0.017));

    public static PricingSettings ToySettings(int paths = 8000, bool antithetic = true) =>
        new(new SimulationSpec(paths, 7, antithetic), DiscountConvention.Simple, ComputeRisk: false);

    public static ZeroCurve UpwardCurve => ZeroCurve.FromZeroRates(Today, [1.0 / 12, 2, 5, 10, 30], [0.038, 0.035, 0.0355, 0.0375, 0.039]);

    public static MarketEnvironment HullWhiteMarket(double sigma = 0.0095) =>
        new(Today, new HullWhiteModel(UpwardCurve, 0.03, sigma), new MortgageRateModel(MortgageRateKind.TenorYield, 10, 0.018));

    public static ValuationService Service(KernelPreference k = KernelPreference.Auto) => new(new MonteCarloEngine(KernelFactory.Create(k)));

    /// <summary>
    /// Native-dependent tests return early when the library is not built, unless QMBS_REQUIRE_NATIVE=1 (CI).
    /// </summary>
    public static bool NativeOrSkip()
    {
        if (KernelFactory.NativeAvailable) return true;
        if (Environment.GetEnvironmentVariable("QMBS_REQUIRE_NATIVE") == "1")
            Assert.Fail($"Native kernel required but unavailable: {KernelFactory.NativeUnavailableReason}");
        return false;
    }
}

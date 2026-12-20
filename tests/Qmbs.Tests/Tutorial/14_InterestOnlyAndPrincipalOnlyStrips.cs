using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;
using Qmbs.Pricing;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 14 — Theory Sec. 10 (Prop. 10.1).
/// Split a pass-through into its interest (IO) and its principal (PO). Prepayment moves them in opposite directions:
/// the PO receives its fixed total sooner, the IO loses the interest that the prepaid balance would have earned.
/// Code: <see cref="StrippedMbs"/> in src/Qmbs.Instruments/PassThrough.cs.
/// </summary>
public class InterestOnlyAndPrincipalOnlyStrips
{
    private static readonly MortgagePool Pool = new("P", 100, 0.0675, 0.06, 356, 4, PaymentDelays.Umbs);
    private static readonly MonteCarloEngine Engine = new(ManagedKernel.Instance);
    private static readonly PricingSettings Settings = new(new SimulationSpec(2000, 2), ComputeRisk: false);

    private static Dictionary<string, double> Prices(double r0)
    {
        var scenario = Engine.Simulate(new StrippedMbs(Pool), new RefinanceModel(), Fixtures.ToyMarket(r0), Settings);
        return scenario.Securities.ToDictionary(s => s.Name, s => Engine.Price(scenario, s, 0, true).Price);
    }

    [Fact]
    public void Step1_IO_plus_PO_is_the_pass_through_on_every_path()
    {
        var market = Fixtures.ToyMarket();
        var pt = Engine.Simulate(new PassThrough(Pool), new RefinanceModel(), market, Settings);
        var st = Engine.Simulate(new StrippedMbs(Pool), new RefinanceModel(), market, Settings);
        var io = st.Security("IO").Total();
        var po = st.Security("PO").Total();
        var whole = pt.Securities[0].Total();
        for (int k = 0; k < whole.Length; k++) Assert.Equal(whole[k], io[k] + po[k], 12);
    }

    [Fact]
    public void Step2_With_fixed_cash_flows_faster_prepayment_helps_the_PO_and_hurts_the_IO()
    {
        // Prop. 10.1 on static projections discounted at 4%.
        (double Io, double Po) Value(double cpr)
        {
            var rows = StaticCashflowProjector.Project(Pool, new ConstantCprModel(cpr).ToSpec(0));
            double io = 0, po = 0;
            foreach (var r in rows)
            {
                double d = Math.Pow(1 + 0.04 / 12, -r.Period);
                io += r.Interest * d;
                po += r.Principal * d;
            }
            return (io, po);
        }
        var slow = Value(0.05);
        var fast = Value(0.30);
        Assert.True(fast.Po > slow.Po && fast.Io < slow.Io);
    }

    [Fact]
    public void Step3_In_the_rate_model_the_PO_rallies_hard_and_the_IO_loses_value_as_rates_fall()
    {
        var low = Prices(0.03);
        var high = Prices(0.06);
        Assert.True(low["PO"] > high["PO"]);
        // The IO is the classic negative-duration asset: rates down → faster prepayment → less interest.
        Assert.True(low["IO"] < high["IO"]);
        // The PO moves more than the pass-through would: it is a leveraged bet on speeds.
        Assert.True(low["PO"] - high["PO"] > (low["PO"] + low["IO"]) - (high["PO"] + high["IO"]));
    }
}

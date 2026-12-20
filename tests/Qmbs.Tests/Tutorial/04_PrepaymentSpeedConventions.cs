using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 04 — Theory Sec. 4.2–4.3 (Prop. 4.3, the PSA benchmark).
/// Prepayment speed is quoted as an annual rate (CPR) but applied monthly (SMM). PSA is a quoting convention: a ramp
/// to 6% CPR at month 30, scaled by the speed. Code: src/Qmbs.Prepayment/PrepaymentMath.cs and Models.cs.
/// </summary>
public class PrepaymentSpeedConventions
{
    [Fact]
    public void Step1_SMM_is_the_monthly_fraction_that_compounds_to_the_annual_CPR()
    {
        // Prop. 4.3: (1 − SMM)^12 = 1 − CPR, i.e. a loan survives the year if it survives all twelve months.
        double smm = PrepaymentMath.CprToSmm(0.06);
        Assert.Equal(0.005143, smm, 6);
        Assert.Equal(1 - 0.06, Math.Pow(1 - smm, 12), 14);
        Assert.Equal(0.06, PrepaymentMath.SmmToCpr(smm), 14);
    }

    [Fact]
    public void Step2_SMM_is_not_CPR_divided_by_twelve()
    {
        // Each month applies to a smaller surviving balance, so reaching 6% over a year needs a monthly rate a bit above
        // 6%/12. Dividing by 12 understates the speed: 0.5% a month is only 5.84% a year.
        Assert.True(PrepaymentMath.CprToSmm(0.06) > 0.06 / 12);
        Assert.Equal(0.0584, PrepaymentMath.SmmToCpr(0.06 / 12), 4);
        // The gap grows with speed: at 60% CPR the true SMM is ~7.4%, not 5%.
        Assert.Equal(0.0735, PrepaymentMath.CprToSmm(0.6), 4);
    }

    [Theory]
    [InlineData(1, 100, 0.002)]   // 0.2% CPR in month 1
    [InlineData(15, 100, 0.03)]   // halfway up the ramp
    [InlineData(30, 100, 0.06)]   // fully seasoned
    [InlineData(200, 100, 0.06)]  // flat afterwards
    [InlineData(6, 200, 0.024)]   // 200% PSA doubles every point of the curve
    [InlineData(30, 50, 0.03)]
    public void Step3_PSA_ramps_linearly_to_6pct_CPR_at_month_30(int age, double psa, double cpr)
        => Assert.Equal(cpr, PrepaymentMath.PsaCpr(age, psa), 14);

    [Fact]
    public void Step4_The_kernel_evaluates_PSA_as_a_ramped_turnover_with_no_refinancing()
    {
        // Every prepayment model is reduced to one parameter record that both kernels understand.
        var spec = new PsaModel(150).ToSpec(startCalendarMonth: 0);
        Assert.Equal(0.09, spec.TurnoverCpr, 15);
        Assert.Equal(30, spec.RampMonths);
        Assert.Equal(0, spec.RefiMaxCpr);

        // ManagedKernel.Cpr is the per-month formula the simulation uses. Incentive and burnout do not matter here.
        foreach (int age in new[] { 1, 10, 30, 100 })
            Assert.Equal(PrepaymentMath.PsaCpr(age, 150), ManagedKernel.Cpr(spec, age, calendarMonth: 5, incentive: 0.02, burn: 1), 14);
    }

    [Fact]
    public void Step5_Constant_CPR_ignores_age_and_rates()
    {
        var spec = new ConstantCprModel(0.08).ToSpec(0);
        Assert.Equal(0.08, ManagedKernel.Cpr(spec, 1, 0, 0, 0), 15);
        Assert.Equal(0.08, ManagedKernel.Cpr(spec, 300, 11, 0.03, 0), 15);
        Assert.False(new ConstantCprModel(0.08).IsRateDependent); // so it embeds no refinancing option
    }
}

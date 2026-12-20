using Qmbs.Data;
using Qmbs.Instruments;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Tests.Tutorial;

/// <summary>
/// Tutorial 02 — Theory Sec. 2 (Thm. 2.2, Cor. 2.3, Prop. 2.4, Lemma 2.5).
/// A fixed-rate mortgage pays a level monthly amount M that covers interest on the outstanding balance and repays the
/// loan exactly over its term. Without prepayment this is the whole cash-flow model. Code:
/// <see cref="ManagedKernel.AnnuityFactor"/>, <see cref="StaticCashflowProjector"/>, and the same formula in the data
/// layer, <see cref="Amortization"/>.
/// </summary>
public class LevelPaymentMortgage
{
    private const double Wac = 0.065, R = Wac / 12;
    private const int N = 360;

    /// <summary>One loan of 100 with the investor coupon equal to the note rate, never prepaying.</summary>
    private static IReadOnlyList<CashflowRow> Schedule()
        => StaticCashflowProjector.Project(new MortgagePool("LOAN", 100, Wac, Wac, N), new ConstantCprModel(0).ToSpec(0));

    [Fact]
    public void Step1_The_annuity_factor_gives_the_level_payment()
    {
        // Thm. 2.2: M = B·r / (1 − (1+r)^−N). For $100,000 at 6.5% over 30 years that is the familiar $632.07.
        double a = ManagedKernel.AnnuityFactor(R, N);
        Assert.Equal(R / (1 - Math.Pow(1 + R, -N)), a, 15);
        Assert.Equal(632.07, 100_000 * a, 2);

        // A zero-rate loan simply repays B/N each month.
        Assert.Equal(1.0 / N, ManagedKernel.AnnuityFactor(0, N), 15);
    }

    [Fact]
    public void Step2_Each_payment_splits_into_interest_then_scheduled_principal()
    {
        var first = Schedule()[0];
        double payment = 100 * ManagedKernel.AnnuityFactor(R, N);
        Assert.Equal(100 * R, first.Interest, 12);                    // interest on the starting balance
        Assert.Equal(payment - 100 * R, first.ScheduledPrincipal, 12); // the rest repays principal
        Assert.Equal(payment, first.Total, 12);
    }

    [Fact]
    public void Step3_The_payment_is_level_and_the_loan_amortizes_to_zero()
    {
        var rows = Schedule();
        double payment = 100 * ManagedKernel.AnnuityFactor(R, N);
        Assert.All(rows, r => Assert.Equal(payment, r.Total, 10));
        Assert.Equal(0, rows[^1].EndBalance, 9);

        // Thm. 2.2 the other way round: the loan amount is the present value of the payments at the note rate.
        double pv = rows.Sum(r => r.Total * Math.Pow(1 + R, -r.Period));
        Assert.Equal(100, pv, 10);
    }

    [Fact]
    public void Step4_The_remaining_balance_has_a_closed_form()
    {
        // Cor. 2.3: B_t = B·((1+r)^N − (1+r)^t) / ((1+r)^N − 1).
        var rows = Schedule();
        foreach (int t in new[] { 1, 60, 180, 359 })
        {
            double closed = 100 * (Math.Pow(1 + R, N) - Math.Pow(1 + R, t)) / (Math.Pow(1 + R, N) - 1);
            Assert.Equal(closed, rows[t - 1].EndBalance, 9);
            // The data layer fills balances the agencies mask with exactly this formula (Tutorial 17).
            Assert.Equal(closed, Amortization.ScheduledBalance(100, Wac, N, t), 9);
        }
    }

    [Fact]
    public void Step5_Scheduled_principal_grows_geometrically_so_early_payments_are_mostly_interest()
    {
        // Prop. 2.4: P_{t+1} = (1+r)·P_t.
        var rows = Schedule();
        for (int t = 0; t < N - 1; t++) Assert.Equal(rows[t].ScheduledPrincipal * (1 + R), rows[t + 1].ScheduledPrincipal, 10);
        Assert.True(rows[0].Interest > 5 * rows[0].ScheduledPrincipal);
        Assert.True(rows[^1].ScheduledPrincipal > 100 * rows[^1].Interest);
    }

    [Fact]
    public void Step6_Recomputing_the_payment_on_the_current_balance_gives_the_same_payment()
    {
        // Lemma 2.5: B_t·a(r, N−t) = M. This is why the kernel recomputes the payment every month from the current
        // balance and remaining term: after a prepayment the same formula gives the smaller payment of the
        // surviving loans, with no extra state.
        var rows = Schedule();
        double payment = 100 * ManagedKernel.AnnuityFactor(R, N);
        foreach (int t in new[] { 12, 120, 300 })
            Assert.Equal(payment, rows[t - 1].EndBalance * ManagedKernel.AnnuityFactor(R, N - t), 10);
    }
}

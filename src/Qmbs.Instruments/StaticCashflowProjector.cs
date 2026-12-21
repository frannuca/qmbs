using Qmbs.Kernels;

namespace Qmbs.Instruments;

/// <summary>One row of a deterministic cash-flow table.</summary>
public sealed record CashflowRow(int Period, double BeginBalance, double Interest, double ScheduledPrincipal, double Prepayment, double Cpr)
{
    public double Principal => ScheduledPrincipal + Prepayment;
    public double Total => Interest + ScheduledPrincipal + Prepayment;
    public double EndBalance => BeginBalance - ScheduledPrincipal - Prepayment;
}

/// <summary>
/// Deterministic projection of the recursion of Sec. 4.5 for one scenario. Used for PSA tables, yield/WAL
/// at a quoted speed and PAC schedule construction. Uses the same formulas as the kernels.
/// </summary>
public static class StaticCashflowProjector
{
    /// <param name="mortgageRates">Market mortgage rate per period (needed only for rate-dependent models).</param>
    public static IReadOnlyList<CashflowRow> Project(MortgagePool pool, PrepaymentSpec prepayment, IReadOnlyList<double>? mortgageRates = null)
    {
        var spec = pool.ToSpec();
        prepayment.Validate();
        spec.ValidateBurnout(prepayment);
        if (prepayment.RefiMaxCpr > 0 && (mortgageRates is null || mortgageRates.Count < spec.RemainingTerm))
            throw new ArgumentException("A rate-dependent prepayment model needs a mortgage rate for every period.");

        var rows = new List<CashflowRow>(spec.RemainingTerm);
        double gm = spec.GrossRate / 12.0, nm = spec.NetCoupon / 12.0, balance = spec.Balance, burn = spec.InitialBurnout ?? 0;
        for (int i = 0; i < spec.RemainingTerm; i++)
        {
            if (balance <= 0)
            {
                rows.Add(new CashflowRow(i + 1, 0, 0, 0, 0, 0));
                continue;
            }
            double scheduled = Math.Min(balance * ManagedKernel.AnnuityFactor(gm, spec.RemainingTerm - i) - balance * gm, balance);
            double incentive = mortgageRates is null ? 0 : spec.GrossRate - mortgageRates[i];
            double cpr = ManagedKernel.Cpr(prepayment, spec.Age + i + 1, (prepayment.StartCalendarMonth + i) % 12, incentive, burn);
            double smm = 1.0 - Math.Pow(1.0 - cpr, 1.0 / 12.0);
            double prepaid = smm * (balance - scheduled);
            rows.Add(new CashflowRow(i + 1, balance, balance * nm, scheduled, prepaid, cpr));
            balance -= scheduled + prepaid;
            if (balance < 1e-12 * spec.Balance) balance = 0;
            burn += Math.Max(incentive, 0) / 12.0;
        }
        return rows;
    }

    /// <summary>Weighted average life in years (Def. 4.7).</summary>
    public static double WeightedAverageLife(IReadOnlyList<CashflowRow> rows)
    {
        double num = 0, den = 0;
        foreach (var r in rows)
        {
            num += r.Period * r.Principal;
            den += r.Principal;
        }
        return den > 0 ? num / den / 12.0 : 0;
    }
}

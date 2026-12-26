using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.Prepayment;

namespace Qmbs.Instruments;

public enum TrancheType
{
    /// <summary>Receives principal in priority order after PAC schedules are met.</summary>
    Sequential,

    /// <summary>Planned amortization class: paid to a schedule protected within the PSA band.</summary>
    Pac,

    /// <summary>Companion tranche absorbing prepayment variability (paid like a sequential tranche).</summary>
    Support,
}

/// <param name="Name">Tranche name.</param>
/// <param name="Balance">Original face.</param>
/// <param name="Coupon">Annual coupon on the tranche balance, decimal.</param>
public sealed record TrancheDefinition(string Name, double Balance, double Coupon, TrancheType Type = TrancheType.Sequential);

/// <summary>PSA band that defines a PAC schedule.</summary>
public sealed record PacBand(double LowPsa, double HighPsa);

/// <summary>
/// Collateralized mortgage obligation (Sec. 11). Waterfall each month:
/// interest — each tranche gets coupon/12 × its balance (pro-rata haircut if collateral interest is short),
/// any excess goes to the residual;
/// principal — (1) PAC tranches up to the scheduled PAC balance, (2) sequential/support tranches in order,
/// (3) PAC tranches beyond schedule once supports are retired, (4) anything left to the residual.
/// Tranche + residual cash flows equal the collateral cash flows on every path (Remark 11.1).
/// </summary>
public sealed class CmoDeal : ICashflowStructure
{
    public const string ResidualName = "R";

    private readonly double[] _pacTargetBalance;

    public CmoDeal(string name, MortgagePool collateral, IReadOnlyList<TrancheDefinition> tranches, PacBand? pacBand = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Collateral = Guard.NotNull(collateral);
        collateral.Validate();
        Tranches = Guard.NotNull(tranches);
        PacBand = pacBand;
        if (tranches.Count == 0) throw new ArgumentException("A CMO needs at least one tranche.");
        if (tranches.Select(t => t.Name).Distinct().Count() != tranches.Count || tranches.Any(t => t.Name == ResidualName))
            throw new ArgumentException($"Tranche names must be unique and not '{ResidualName}'.");
        foreach (var t in tranches)
        {
            Guard.Positive(t.Balance);
            Guard.InRange(t.Coupon, 0, 1);
        }
        double total = tranches.Sum(t => t.Balance);
        if (total > collateral.Balance * (1 + 1e-12))
            throw new ArgumentException($"Tranche balances ({total}) exceed collateral balance ({collateral.Balance}).");

        double pacBalance = tranches.Where(t => t.Type == TrancheType.Pac).Sum(t => t.Balance);
        _pacTargetBalance = new double[collateral.ProjectionMonths];
        if (pacBalance > 0)
        {
            if (pacBand is null) throw new ArgumentException("PAC tranches require a PSA band.");
            var schedule = PacSchedule(collateral, pacBand);
            double capacity = schedule.Sum();
            if (pacBalance > capacity * (1 + 1e-9))
                throw new ArgumentException($"PAC balance {pacBalance:F2} exceeds the band's schedule capacity {capacity:F2}.");
            double scale = pacBalance / capacity, remaining = pacBalance;
            for (int i = 0; i < schedule.Length; i++)
            {
                remaining -= schedule[i] * scale;
                _pacTargetBalance[i] = Math.Max(remaining, 0);
            }
        }
    }

    public string Name { get; }
    public MortgagePool Collateral { get; }
    public IReadOnlyList<TrancheDefinition> Tranches { get; }
    public PacBand? PacBand { get; }

    /// <summary>Scheduled PAC balance after each period (all PAC tranches together).</summary>
    public IReadOnlyList<double> PacTargetBalance => _pacTargetBalance;

    /// <summary>PAC principal schedule: per-period minimum of collateral principal at the two band speeds.</summary>
    public static double[] PacSchedule(MortgagePool collateral, PacBand band)
    {
        if (!(band.LowPsa > 0 && band.HighPsa > band.LowPsa)) throw new ArgumentException("Invalid PAC band.");
        var low = StaticCashflowProjector.Project(collateral, new PsaModel(band.LowPsa).ToSpec(0));
        var high = StaticCashflowProjector.Project(collateral, new PsaModel(band.HighPsa).ToSpec(0));
        return low.Zip(high, (l, h) => Math.Min(l.Principal, h.Principal)).ToArray();
    }

    /// <summary>Builds a PAC/support deal with the largest PAC the band supports and the rest in support.</summary>
    public static CmoDeal StructurePacSupport(string name, MortgagePool collateral, PacBand band, double pacCoupon, double supportCoupon)
    {
        double pac = PacSchedule(collateral, band).Sum();
        return new CmoDeal(name, collateral,
        [
            new TrancheDefinition("PAC", pac, pacCoupon, TrancheType.Pac),
            new TrancheDefinition("SUP", collateral.Balance - pac, supportCoupon, TrancheType.Support),
        ], band);
    }

    public IReadOnlyList<TrancheCashflows> Allocate(PathSet paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Steps != Collateral.ProjectionMonths) throw new ArgumentException("Path set does not match the collateral term.");
        int nT = Tranches.Count, steps = paths.Steps;
        long size = (long)paths.Paths * steps;
        var interest = new double[nT + 1][];
        var principal = new double[nT + 1][];
        for (int j = 0; j <= nT; j++)
        {
            interest[j] = new double[size];
            principal[j] = new double[size];
        }
        var coupons = Tranches.Select(t => t.Coupon / 12.0).ToArray();
        var isPac = Tranches.Select(t => t.Type == TrancheType.Pac).ToArray();
        var original = Tranches.Select(t => t.Balance).ToArray();

        Parallel.For(0, paths.Paths, p =>
        {
            var bal = (double[])original.Clone();
            int off = p * steps;
            for (int i = 0; i < steps; i++)
            {
                int k = off + i;
                // Interest.
                double available = paths.Interest[k], due = 0;
                for (int j = 0; j < nT; j++) due += coupons[j] * bal[j];
                double ratio = due > available && due > 0 ? available / due : 1.0;
                double paid = 0;
                for (int j = 0; j < nT; j++)
                {
                    double v = coupons[j] * bal[j] * ratio;
                    interest[j][k] = v;
                    paid += v;
                }
                interest[nT][k] = available - paid;

                // Principal.
                double cash = paths.ScheduledPrincipal[k] + paths.Prepayment[k];
                double pacOutstanding = 0;
                for (int j = 0; j < nT; j++) if (isPac[j]) pacOutstanding += bal[j];
                double pacDue = Math.Max(pacOutstanding - _pacTargetBalance[i], 0);
                cash = PayInOrder(bal, principal, k, cash, Math.Min(pacDue, cash), j => isPac[j]);
                cash = PayInOrder(bal, principal, k, cash, cash, j => !isPac[j]);
                cash = PayInOrder(bal, principal, k, cash, cash, j => isPac[j]);
                principal[nT][k] = cash;
            }
        });

        var result = new List<TrancheCashflows>(nT + 1);
        for (int j = 0; j < nT; j++) result.Add(new TrancheCashflows(Tranches[j].Name, Tranches[j].Balance, interest[j], principal[j]));
        result.Add(new TrancheCashflows(ResidualName, 0, interest[nT], principal[nT]));
        return result;
    }

    /// <summary>Pays up to <paramref name="limit"/> of <paramref name="cash"/> to eligible tranches in order; returns cash left.</summary>
    private static double PayInOrder(double[] bal, double[][] principal, int k, double cash, double limit, Func<int, bool> eligible)
    {
        double budget = limit;
        for (int j = 0; j < bal.Length && budget > 0; j++)
        {
            if (!eligible(j) || bal[j] <= 0) continue;
            double pay = Math.Min(bal[j], budget);
            bal[j] -= pay;
            principal[j][k] += pay;
            budget -= pay;
            cash -= pay;
        }
        return cash;
    }
}

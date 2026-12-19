namespace Qmbs.MarketData;

/// <summary>
/// A risk-free discount curve. Time is in years from the valuation date; rates are continuously compounded.
/// </summary>
public interface IDiscountCurve
{
    DateOnly ReferenceDate { get; }

    /// <summary>P(0, t), the price today of 1 paid at t.</summary>
    double DiscountFactor(double t);
}

public static class DiscountCurveExtensions
{
    private const double ShortEnd = 1e-6;

    /// <summary>Continuously compounded zero rate -ln P(0,t) / t (instantaneous forward at t → 0).</summary>
    public static double ZeroRate(this IDiscountCurve curve, double t)
    {
        if (t < ShortEnd) return curve.InstantaneousForward(0);
        return -Math.Log(curve.DiscountFactor(t)) / t;
    }

    /// <summary>Continuously compounded forward rate between t1 and t2.</summary>
    public static double ForwardRate(this IDiscountCurve curve, double t1, double t2)
    {
        if (!(t2 > t1)) throw new ArgumentException("t2 must exceed t1.");
        return Math.Log(curve.DiscountFactor(t1) / curve.DiscountFactor(t2)) / (t2 - t1);
    }

    /// <summary>f(0,t) approximated with a small central (or forward, at 0) difference.</summary>
    public static double InstantaneousForward(this IDiscountCurve curve, double t)
    {
        const double h = 1e-4;
        return t < h ? curve.ForwardRate(t, t + h) : curve.ForwardRate(t - h, t + h);
    }

    /// <summary>Par rate of a swap with fixed leg paying every 1/frequency years, single-curve.</summary>
    public static double ParSwapRate(this IDiscountCurve curve, double start, double maturity, int fixedFrequency = 1)
    {
        double annuity = curve.Annuity(start, maturity, fixedFrequency);
        return (curve.DiscountFactor(start) - curve.DiscountFactor(maturity)) / annuity;
    }

    /// <summary>Fixed-leg annuity Σ τ_i P(0, t_i).</summary>
    public static double Annuity(this IDiscountCurve curve, double start, double maturity, int fixedFrequency = 1)
    {
        if (fixedFrequency <= 0) throw new ArgumentOutOfRangeException(nameof(fixedFrequency));
        int n = (int)Math.Round((maturity - start) * fixedFrequency);
        if (n < 1) throw new ArgumentException("Swap must have at least one fixed period.");
        double tau = (maturity - start) / n, annuity = 0;
        for (int i = 1; i <= n; i++) annuity += tau * curve.DiscountFactor(start + i * tau);
        return annuity;
    }
}

using Qmbs.Core;
using Qmbs.Core.Numerics;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Solvers;

namespace Qmbs.Models;

/// <summary>
/// Hull–White one-factor model dr = (θ(t) − κr)dt + σdW with θ fitted to today's curve (Remark 7.3).
/// Written as r(t) = x(t) + α(t), with x an Ornstein–Uhlenbeck process started at 0.
/// </summary>
public sealed class HullWhiteModel : IShortRateModel
{
    public HullWhiteModel(IDiscountCurve curve, double kappa, double sigma)
    {
        Curve = Guard.NotNull(curve);
        Kappa = Guard.Positive(kappa);
        Sigma = Guard.NonNegative(sigma);
    }

    public string Name => "HullWhite1F";
    public IDiscountCurve Curve { get; }
    public double Kappa { get; }
    public double Sigma { get; }

    public IShortRateModel WithCurve(IDiscountCurve curve) => new HullWhiteModel(curve, Kappa, Sigma);
    public IShortRateModel WithSigma(double sigma) => new HullWhiteModel(Curve, Kappa, sigma);

    /// <summary>B(t,T) = (1 − e^{−κ(T−t)})/κ.</summary>
    public double B(double t, double maturity) => (1.0 - Math.Exp(-Kappa * (maturity - t))) / Kappa;

    /// <summary>Variance of x(t): σ²(1 − e^{−2κt})/(2κ).</summary>
    public double StateVariance(double t) => Sigma * Sigma * (1.0 - Math.Exp(-2.0 * Kappa * t)) / (2.0 * Kappa);

    /// <summary>
    /// ln P(t,T) = ln(P(0,T)/P(0,t)) − B·x − B·σ²(1−e^{−κt})²/(2κ²) − σ²(1−e^{−2κt})B²/(4κ)  (Brigo–Mercurio 3.39 in x).
    /// Returns (intercept, slope) such that ln P(t,T) = intercept − slope·x.
    /// </summary>
    public (double Intercept, double Slope) LogZeroBondAffine(double t, double maturity)
    {
        double b = B(t, maturity);
        double e1 = 1.0 - Math.Exp(-Kappa * t);
        double intercept = Math.Log(Curve.DiscountFactor(maturity) / Curve.DiscountFactor(t))
                           - b * Sigma * Sigma * e1 * e1 / (2.0 * Kappa * Kappa)
                           - Sigma * Sigma * (1.0 - Math.Exp(-2.0 * Kappa * t)) * b * b / (4.0 * Kappa);
        return (intercept, b);
    }

    /// <summary>P(t,T) given the state x(t).</summary>
    public double ZeroBond(double t, double maturity, double x)
    {
        var (a, b) = LogZeroBondAffine(t, maturity);
        return Math.Exp(a - b * x);
    }

    /// <summary>Price today of a European put on P(T,S) with strike K (Brigo–Mercurio 3.41).</summary>
    public double ZeroBondPut(double expiry, double maturity, double strike)
    {
        double pT = Curve.DiscountFactor(expiry), pS = Curve.DiscountFactor(maturity);
        double sp = Math.Sqrt(StateVariance(expiry)) * B(expiry, maturity);
        if (sp < 1e-14) return Math.Max(strike * pT - pS, 0);
        double h = Math.Log(pS / (pT * strike)) / sp + 0.5 * sp;
        return strike * pT * NormalDistribution.Cdf(-h + sp) - pS * NormalDistribution.Cdf(-h);
    }

    /// <summary>
    /// European swaption by Jamshidian's decomposition. A payer swaption is a put on the fixed-rate coupon bond.
    /// </summary>
    public double SwaptionPrice(double expiry, double tenor, double strike, bool payer = true, int fixedFrequency = 1)
    {
        Guard.Positive(expiry);
        Guard.Positive(tenor);
        int n = (int)Math.Round(tenor * fixedFrequency);
        if (n < 1) throw new ArgumentException("Swap must have at least one fixed period.");
        double tau = tenor / n;
        var times = new double[n];
        var coupons = new double[n];
        for (int i = 0; i < n; i++)
        {
            times[i] = expiry + (i + 1) * tau;
            coupons[i] = strike * tau + (i == n - 1 ? 1.0 : 0.0);
        }
        double BondValue(double x)
        {
            double v = 0;
            for (int i = 0; i < n; i++) v += coupons[i] * ZeroBond(expiry, times[i], x);
            return v - 1.0;
        }
        var (lo, hi) = Bracketing.Expand(BondValue, -0.05, 0.05);
        var root = BrentRootFinder.Instance.Solve(BondValue, lo, hi, new SolverOptions(1e-14, 1e-15));
        if (!root.Converged || !double.IsFinite(root.Root) || !double.IsFinite(root.FunctionValue))
            throw new InvalidOperationException("Jamshidian root solve failed.");
        double xStar = root.Root;

        double price = 0;
        for (int i = 0; i < n; i++)
        {
            double k = ZeroBond(expiry, times[i], xStar);
            double put = ZeroBondPut(expiry, times[i], k);
            // Put–call parity on zero-coupon bonds: call = put + P(0,S) − K·P(0,T).
            double option = payer ? put : put + Curve.DiscountFactor(times[i]) - k * Curve.DiscountFactor(expiry);
            price += coupons[i] * option;
        }
        return price;
    }

    /// <summary>
    /// Discretization on t_i = i·dt with exact curve fit in discrete time:
    /// α_i·dt = −ln(P(t_{i+1})/P(t_i)) + ½(V_{i+1} − V_i), where V_i = Var(Σ_{j&lt;i} x_j·dt),
    /// so that E[exp(−Σ_{j&lt;i} r_j dt)] = P(0, t_i) exactly for continuous discounting.
    /// </summary>
    public RatePathSpec BuildPathSpec(int steps, double dt, MortgageRateModel mortgageRate, DiscountConvention discounting)
    {
        Guard.Positive(steps);
        Guard.Positive(dt);
        Guard.NotNull(mortgageRate).Validate();
        double phi = Math.Exp(-Kappa * dt);
        double s = ManagedKernel.OuStdDev(Kappa, Sigma, dt);

        var alpha = new double[steps];
        var intercept = new double[steps];
        double slope = mortgageRate.Kind == MortgageRateKind.TenorYield ? B(0, mortgageRate.TenorYears) / mortgageRate.TenorYears : 1.0;
        double c = dt * dt * s * s;
        double g = 0, v = 0; // g_i = Σ_{l<i} φ^l,  V_i
        for (int i = 0; i < steps; i++)
        {
            double vNext = v + c * g * g;
            double t0 = i * dt, t1 = (i + 1) * dt;
            double fwd = Math.Log(Curve.DiscountFactor(t0) / Curve.DiscountFactor(t1)) / dt;
            double a = fwd + 0.5 * (vNext - v) / dt;
            // Simple compounding: choose α so that 1/(1+α dt) = e^{−a dt} at x = 0 (approximate fit).
            alpha[i] = discounting == DiscountConvention.Continuous ? a : (Math.Exp(a * dt) - 1.0) / dt;
            intercept[i] = mortgageRate.Kind == MortgageRateKind.TenorYield
                ? -LogZeroBondAffine(t0, t0 + mortgageRate.TenorYears).Intercept / mortgageRate.TenorYears + mortgageRate.Spread
                : alpha[i] + mortgageRate.Spread;
            v = vNext;
            g = g * phi + 1.0;
        }
        return new RatePathSpec(steps, dt, Kappa, Sigma, alpha, intercept, slope, discounting);
    }
}

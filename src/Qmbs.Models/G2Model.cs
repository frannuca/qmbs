using Qmbs.Core;
using Qmbs.Kernels;
using Qmbs.MarketData;

namespace Qmbs.Models;

/// <summary>Two correlated Gaussian factors under the money-market measure, shifted to fit the initial curve.</summary>
public sealed class G2Model(IDiscountCurve curve, double a, double sigma, double b, double eta, double rho) : IShortRateModel
{
    public string Name => "G2++";
    public IDiscountCurve Curve { get; } = Guard.NotNull(curve);
    public double Kappa { get; } = Guard.Positive(a);
    public double Sigma { get; } = Guard.NonNegative(sigma);
    public double B { get; } = Guard.Positive(b);
    public double Eta { get; } = Guard.NonNegative(eta);
    public double Rho { get; } = Guard.InRange(rho, -1, 1);

    public IShortRateModel WithCurve(IDiscountCurve value) => new G2Model(value, Kappa, Sigma, B, Eta, Rho);
    public IShortRateModel ScaleVolatility(double m) => new G2Model(Curve, Kappa, Sigma * m, B, Eta * m, Rho);
    public IShortRateModel WithSigma(double value) => value == 0 ? ScaleVolatility(0)
        : new G2Model(Curve, Kappa, value, B, Eta, Rho);

    internal static double Loading(double k, double t) => -double.ExpM1(-k * t) / k;

    public (double X, double Y, double XY) Covariance(double t) =>
        (Sigma * Sigma * Loading(2 * Kappa, t), Eta * Eta * Loading(2 * B, t),
         Rho * Sigma * Eta * Loading(Kappa + B, t));

    // Under the t-forward measure the mean is minus Cov(state, integrated short rate).
    public double LogBondIntercept(double t, double tenor)
    {
        var (vx, vy, xy) = Covariance(t);
        double u = Loading(Kappa, tenor), v = Loading(B, tenor);
        double ax = Loading(Kappa, t), by = Loading(B, t), ab = Loading(Kappa + B, t);
        double cx = 0.5 * Sigma * Sigma * ax * ax + Rho * Sigma * Eta * (ax - ab) / B;
        double cy = 0.5 * Eta * Eta * by * by + Rho * Sigma * Eta * (by - ab) / Kappa;
        return Math.Log(Curve.DiscountFactor(t + tenor) / Curve.DiscountFactor(t))
            - u * cx - v * cy - 0.5 * (u * u * vx + v * v * vy + 2 * u * v * xy);
    }

    public RatePathSpec BuildPathSpec(int steps, double dt, MortgageRateModel mortgageRate, DiscountConvention discounting)
    {
        Guard.Positive(steps);
        Guard.Positive(dt);
        mortgageRate.Validate();
        if (Eta == 0) return new HullWhiteModel(Curve, Kappa, Sigma).BuildPathSpec(steps, dt, mortgageRate, discounting);
        var (vx, vy, xy) = Covariance(dt);
        double corr = vx == 0 ? 0 : Math.Clamp(xy / Math.Sqrt(vx * vy), -1, 1);
        double px = Math.Exp(-Kappa * dt), py = Math.Exp(-B * dt), gx = 0, gy = 0;
        var alpha = new double[steps];
        var intercept = new double[steps];
        bool proxy = mortgageRate.Kind == MortgageRateKind.ShortRateProxy;
        double l = mortgageRate.TenorYears;
        for (int i = 0; i < steps; i++)
        {
            double t = i * dt;
            // Increment of Var(dt * sum of prior states) divided by 2 dt.
            double shift = Curve.ForwardRate(t, (i + 1) * dt)
                + 0.5 * dt * (vx * gx * gx + 2 * xy * gx * gy + vy * gy * gy);
            alpha[i] = discounting == DiscountConvention.Continuous ? shift : double.ExpM1(shift * dt) / dt;
            intercept[i] = (proxy ? alpha[i] : -LogBondIntercept(t, l) / l) + mortgageRate.Spread;
            gx = 1 + px * gx;
            gy = 1 + py * gy;
        }
        return new RatePathSpec(steps, dt, Kappa, Sigma, alpha, intercept, proxy ? 1 : Loading(Kappa, l) / l, discounting)
        {
            Second = new SecondFactor(B, Eta, corr, proxy ? 1 : Loading(B, l) / l)
        };
    }
}

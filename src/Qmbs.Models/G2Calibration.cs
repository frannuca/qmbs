using Qmbs.Core;
using Qmbs.Core.Numerics;
using Qmbs.MarketData;
using Qmbs.Solvers;

namespace Qmbs.Models;

[Flags]
public enum RateParameter { None = 0, Sigma = 1, Kappa = 2, B = 4, Eta = 8, Rho = 16, All = 31 }

public static class G2Calibration
{
    // Positive half of 16-point Gauss-Hermite for a standard normal (weights sum to 1/2).
    private static readonly double[] Nodes = [0.3867606045005574, 1.163829100554965, 1.951980345716334,
        2.760245047630701, 3.600873624171548, 4.492955302520011, 5.472225705949343, 6.630878198393129];
    private static readonly double[] Weights = [0.286568521238012, 0.1583383727509497, 0.04728475235401405,
        0.007266937601184749, 0.00052598492657391, 1.530003216248732e-5, 1.309473216286825e-7, 1.497814723161841e-10];

    /// <summary>ATM payer under the expiry-forward measure. Integrate one independent normal analytically.</summary>
    public static double ModelAtmVol(G2Model m, SwaptionQuote q)
    {
        double t = Guard.Positive(q.ExpiryYears), l = Guard.Positive(q.TenorYears);
        if (m.Eta == 0 || m.Sigma == 0)
            return HullWhiteCalibrator.ModelAtmVol(new HullWhiteModel(m.Curve,
                m.Eta == 0 ? m.Kappa : m.B, m.Eta == 0 ? m.Sigma : m.Eta), q);
        double annuity = m.Curve.Annuity(t, t + l), p = m.Curve.DiscountFactor(t);
        double strike = (p - m.Curve.DiscountFactor(t + l)) / annuity;
        if (strike < 0) throw new ArgumentException("G2++ calibration requires nonnegative forward strikes.");
        int n = (int)Math.Round(l);
        double tau = l / n;
        var (vx, vy, xy) = m.Covariance(t);
        double sx = Math.Sqrt(vx), sy = Math.Sqrt(vy);
        double r = Math.Clamp(xy / (sx * sy), -1, 1);
        // Symmetric square root. Every coupon bond decreases along the common direction.
        double common = Math.Sqrt((1 + r) / 2), opposite = Math.Sqrt((1 - r) / 2);
        if (common < 1e-7) throw new ArgumentException("Degenerate G2++ covariance.");
        // Align the analytic axis with the bisector of the first and last bond.
        // Loading ratios vary monotonically with maturity, so every U stays positive.
        double Angle(double h)
        {
            double x = sx * G2Model.Loading(m.Kappa, h), y = sy * G2Model.Loading(m.B, h);
            return Math.Atan2(opposite * (x - y), common * (x + y));
        }
        var (sin, cos) = Math.SinCos((Angle(tau) + Angle(l)) / 2);
        var bonds = new (double Weight, double U, double V)[n];
        for (int j = 0; j < n; j++)
        {
            double h = (j + 1) * tau;
            double x = sx * G2Model.Loading(m.Kappa, h), y = sy * G2Model.Loading(m.B, h);
            double first = common * (x + y), second = opposite * (x - y);
            double u = cos * first + sin * second, v = cos * second - sin * first;
            double w = (strike * tau + (j == n - 1 ? 1 : 0)) * m.Curve.DiscountFactor(t + h) / p;
            bonds[j] = (w * Math.Exp(-0.5 * (u * u + v * v)), u, v);
        }
        var conditional = new double[n];
        double Payoff(double z)
        {
            for (int j = 0; j < n; j++) conditional[j] = bonds[j].Weight * Math.Exp(-bonds[j].V * z);
            double root = 0;
            for (int k = 0; k < 64; k++)
            {
                double sum = 0, slope = 0;
                for (int j = 0; j < n; j++)
                {
                    double value = conditional[j] * Math.Exp(-bonds[j].U * root);
                    sum += value;
                    slope += bonds[j].U * value;
                }
                if (Math.Abs(sum - 1) < 1e-13) break;
                if (k == 63 || !double.IsFinite(sum)) throw new InvalidOperationException("G2++ exercise boundary failed.");
                root += Math.Log(sum) * sum / slope;
            }
            double result = NormalDistribution.Cdf(-root);
            for (int j = 0; j < n; j++)
            {
                double u = bonds[j].U;
                result -= conditional[j] * Math.Exp(0.5 * u * u) * NormalDistribution.Cdf(-root - u);
            }
            return result;
        }
        double price = 0;
        for (int i = 0; i < Nodes.Length; i++) price += Weights[i] * (Payoff(Nodes[i]) + Payoff(-Nodes[i]));
        return Bachelier.AtmImpliedVol(p * price, annuity, t);
    }

    public static HullWhiteCalibration Fit(G2Model start, IReadOnlyList<SwaptionQuote> quotes, string mode)
    {
        return Fit(start, quotes, mode.ToLowerInvariant() switch
        {
            "sigma" => RateParameter.Sigma, "kappasigma" => RateParameter.Kappa | RateParameter.Sigma,
            "all" => RateParameter.All,
            _ => throw new ArgumentException("G2++ mode must be sigma, kappaSigma or all.")
        });
    }

    public static HullWhiteCalibration Fit(G2Model start, IReadOnlyList<SwaptionQuote> quotes, RateParameter free)
    {
        HullWhiteCalibrator.Validate(quotes);
        if (free == RateParameter.None || (free & ~RateParameter.All) != 0)
            throw new ArgumentException("Choose at least one free parameter.");
        int[] indices = Enumerable.Range(0, 5).Where(i => ((int)free & (1 << i)) != 0).ToArray();
        int n = indices.Length;
        var coverage = SwaptionCoverage.Measure(quotes);
        if (n == 5 && !coverage.SupportsFull)
            throw new ArgumentException($"{coverage.Summary}. {coverage.FullFitHelp}");
        if (coverage.Nodes < n)
            throw new ArgumentException($"Fit requires {n} distinct expiry/tenor pairs. Lock more parameters or add quotes.");
        foreach (var q in quotes) Guard.Positive(q.NormalVol);
        bool moveB = free.HasFlag(RateParameter.B);
        if (moveB && start.B <= start.Kappa) throw new ArgumentException("Fitting b requires b > κ.");
        if (free.HasFlag(RateParameter.Rho) && Math.Abs(start.Rho) >= .99)
            throw new ArgumentException("Free correlation must start inside ±0.99.");
        double[] initial = [Math.Log(start.Sigma), Math.Log(start.Kappa),
            moveB ? Math.Log(start.B - start.Kappa) : 0, Math.Log(start.Eta),
            free.HasFlag(RateParameter.Rho) ? Math.Atanh(start.Rho / .99) : 0];
        double[] steps = [0.15, 0.35, 0.3, 0.2, 0.25];
        G2Model Model(double[] x)
        {
            double[] v = [start.Sigma, start.Kappa, start.B, start.Eta, start.Rho];
            for (int i = 0; i < n; i++)
                v[indices[i]] = indices[i] == 4 ? .99 * Math.Tanh(x[i]) : Math.Exp(x[i]);
            // When b is locked it stays absolute, even if κ moves.
            return new G2Model(start.Curve, v[1], v[0], moveB ? v[1] + v[2] : v[2], v[3], v[4]);
        }
        double scale = quotes.Count / quotes.Sum(q => q.Weight);
        double Loss(double[] x)
        {
            if (x.Any(v => Math.Abs(v) > 16)) return 1e15;
            var m = Model(x);
            if (m.Kappa < 1e-5 || m.B > 5 || m.Kappa > 5 || m.Sigma > 0.2 || m.Eta > 0.2) return 1e15;
            double loss = scale * quotes.Sum(q => q.Weight * Math.Pow(1e4 * (ModelAtmVol(m, q) - q.NormalVol), 2));
            return loss < 1e-16 ? 0 : loss;
        }
        var seed = indices.Select(i => initial[i]).ToArray();
        if (Loss(seed) >= 1e15) throw new ArgumentException("G2++ initial parameters outside calibration range.");
        var fit = NelderMead.Minimize(Loss, seed, indices.Select(i => steps[i]).ToArray(), 1e-9, 2500);
        if (!fit.Converged || !double.IsFinite(fit.Value) || fit.Value >= 1e15) throw new InvalidOperationException("G2++ fit did not converge. Try different initial parameters.");
        var model = Model(fit.Arguments);
        var vols = quotes.Select(q => ModelAtmVol(model, q)).ToArray();
        double rmse = SwaptionQuote.WeightedRmseBp(quotes, vols);
        Guard.NonNegative(rmse);
        return new HullWhiteCalibration(model.Kappa, model.Sigma, rmse, vols) { B = model.B, Eta = model.Eta, Rho = model.Rho };
    }
}

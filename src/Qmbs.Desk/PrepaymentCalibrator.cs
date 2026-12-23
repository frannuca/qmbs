using System.Globalization;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Prepayment;

namespace Qmbs.Desk;

/// <summary>What the calibration may move, and how hard it is pulled toward the starting model.</summary>
public sealed record CalibrationOptions
{
    /// <summary>Base turnover CPR (or, with <see cref="FitSeasonality"/>, one turnover level per calendar month).</summary>
    public bool FitTurnover { get; init; } = true;

    /// <summary>Refinancing S-curve: maximum, midpoint and slope.</summary>
    public bool FitSCurve { get; init; } = true;

    /// <summary>Seasoning ramp length. Needs loans younger than the ramp in the data.</summary>
    public bool FitRamp { get; init; }

    /// <summary>Burnout decay. Needs the same incentive met at different accumulated exposure.</summary>
    public bool FitBurnout { get; init; }

    /// <summary>Twelve monthly turnover multipliers (mean 1). Needs every calendar month, ideally over several years.</summary>
    public bool FitSeasonality { get; init; }

    /// <summary>
    /// Strength λ of the Gaussian prior centred on the starting model: −2 log prior = λ Σ ((θ − θ₀)/d)², with d the
    /// typical scales in <see cref="PrepaymentCalibrator.Scales"/>. λ = 1 is a weak prior (one standard deviation =
    /// one typical scale); 0 is maximum likelihood.
    /// </summary>
    public double PriorWeight { get; init; } = 1.0;

    /// <summary>Months at the end of the history kept out of the fit and used to test it.</summary>
    public int HoldoutMonths { get; init; }

    public int MaxIterations { get; init; } = 200;
}

/// <summary>One fitted parameter with its starting value and asymptotic standard error.</summary>
/// <param name="StdError">Null when the parameter was fixed or sits on a bound (no standard error applies there).</param>
public sealed record CalibratedParameter(string Name, double Start, double Estimate, double? StdError, bool Fitted, bool AtBound);

/// <summary>Goodness of fit over a set of cells.</summary>
/// <param name="Deviance">Binomial deviance in loan units (2 × log-likelihood gap to a perfect fit).</param>
/// <param name="NullDeviance">Deviance of a constant SMM.</param>
/// <param name="DevianceExplained">1 − Deviance / NullDeviance.</param>
/// <param name="Dispersion">Pearson χ² / (cells − parameters): ≈ 1 if loans prepay independently, above 1 when they do not.</param>
/// <param name="RmseCpr">Exposure-weighted RMS error of the cells' CPR (decimal).</param>
/// <param name="BiasCpr">Model CPR − observed CPR of all cells pooled (decimal).</param>
public sealed record FitStatistics(int Cells, double LoanMonths, double Exposure, double Deviance, double NullDeviance,
    double DevianceExplained, double Dispersion, double RmseCpr, double ObservedCpr, double ModelCpr, double BiasCpr);

/// <summary>Observed and model CPR of the cells in one bucket (actual-versus-model tables).</summary>
public sealed record FitBucket(double X, string Label, double Exposure, double ObservedCpr, double ModelCpr, bool Holdout);

/// <summary>The result of <see cref="PrepaymentCalibrator.Calibrate"/>.</summary>
/// <param name="FittedNames">Names of the fitted parameters, in the order of the rows and columns of <paramref name="Correlation"/>.</param>
public sealed record PrepaymentCalibration(
    RefinanceModel Model, RefinanceModel Start, IReadOnlyList<CalibratedParameter> Parameters,
    IReadOnlyList<string> FittedNames, IReadOnlyList<IReadOnlyList<double>> Correlation, FitStatistics InSample, FitStatistics? Holdout, int? HoldoutFrom,
    int Iterations, bool Converged,
    IReadOnlyList<FitBucket> ByIncentive, IReadOnlyList<FitBucket> ByAge, IReadOnlyList<FitBucket> ByCalendarMonth,
    IReadOnlyList<FitBucket> ByPeriod)
{
    public int IncentiveLagMonths { get; init; }
}

/// <summary>
/// Calibrates the structural <see cref="RefinanceModel"/> — turnover, S-curve, seasoning ramp, burnout and seasonality,
/// exactly as the pricing kernel evaluates them — to historical loan-level prepayments grouped into
/// <see cref="PrepaymentCell"/>s. Each loan-month is a Bernoulli trial "prepay this month" with probability SMM, so a cell
/// is binomial and the fit maximizes the (quasi-)binomial likelihood: exposure weighted by the number of loans it
/// represents, Fisher scoring with Levenberg–Marquardt damping inside box bounds, and an optional Gaussian prior toward
/// the starting model for parameters the history does not identify. Standard errors are the inverse Fisher information
/// scaled by the Pearson dispersion. See the "Calibrating prepayment to history" section of MBS_Theory.pdf.
/// </summary>
public static class PrepaymentCalibrator
{
    /// <summary>Typical scale of each parameter kind: prior width at λ = 1 and finite-difference step unit.</summary>
    public static class Scales
    {
        public const double Turnover = 0.02, RefiMax = 0.10, Midpoint = 0.0025, Slope = 100, Ramp = 10, Burnout = 10;
    }

    private static readonly string[] MonthNames = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames[..12];

    /// <summary>
    /// The CPR the pricing kernel produces for a month at age <paramref name="age"/>, calendar month
    /// <paramref name="calendarMonth"/> (1–12), incentive and burnout state (<c>ManagedKernel.Cpr</c>, with a fractional age).
    /// </summary>
    public static double ModelCpr(RefinanceModel m, double age, int calendarMonth, double incentive, double burnout)
    {
        double ramp = m.RampMonths > 0 ? Math.Min(age / m.RampMonths, 1.0) : 1.0;
        double refi = m.RefiMaxCpr > 0
            ? m.RefiMaxCpr / (1.0 + Math.Exp(-m.RefiSlope * (incentive - m.RefiMidpoint))) * Math.Exp(-m.BurnoutBeta * burnout)
            : 0;
        return Math.Clamp(ramp * (m.TurnoverCpr * m.Seasonality[calendarMonth - 1] + refi), 0.0, 0.9999);
    }

    public static double ModelSmm(RefinanceModel m, PrepaymentCell c) =>
        1.0 - Math.Pow(1.0 - ModelCpr(m, c.Age, c.CalendarMonth, c.Incentive, c.Burnout), 1.0 / 12.0);

    public static PrepaymentCalibration Calibrate(IReadOnlyList<PrepaymentCell> cells, RefinanceModel start, CalibrationOptions? options = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var o = options ?? new CalibrationOptions();
        var usable = cells.Where(c => c.Exposure > 0 && c.Loans > 0).ToList();
        if (usable.Count == 0) throw new InvalidOperationException("No calibration cells: the cohort has no consecutive loan-months with a market rate.");
        int? holdoutFrom = null;
        if (o.HoldoutMonths > 0)
        {
            int last = usable.Max(c => c.Period);
            holdoutFrom = YearMonth.AddMonths(last, 1 - o.HoldoutMonths);
        }
        var fit = usable.Where(c => holdoutFrom is not int h || c.Period < h).ToList();
        var test = holdoutFrom is int hf ? usable.Where(c => c.Period >= hf).ToList() : [];

        // With seasonality and turnover both free, the model is written as twelve monthly turnover levels T·s_c.
        var basis = o.FitTurnover && o.FitSeasonality
            ? start with { TurnoverCpr = 1, Seasonality = start.Seasonality.Select(s => s * start.TurnoverCpr).ToArray() }
            : start;
        var defs = Parameters(o);
        int n = defs.Count;
        if (fit.Count <= n)
            throw new InvalidOperationException($"{fit.Count} calibration cells for {n} parameters: widen the cohort or the period, or fit fewer parameters.");

        // Weights in loan units: a cell of exposure E counts as E / (average exposure per loan-month) Bernoulli trials,
        // which makes the deviance comparable to a χ² and the dispersion ≈ 1 for independent loans.
        double perLoan = fit.Sum(c => c.Exposure) / fit.Sum(c => (double)c.Loans);
        var y = fit.Select(c => Math.Clamp(c.Smm, 0, 1)).ToArray();
        var w = fit.Select(c => c.Exposure / perLoan).ToArray();

        var theta = defs.Select(d => Math.Clamp(d.Get(basis), d.Lower, d.Upper)).ToArray();
        var origin = defs.Select(d => d.Get(basis)).ToArray();
        var lambda = defs.Select(d => o.PriorWeight / (d.Scale * d.Scale)).ToArray();
        RefinanceModel ModelAt(double[] x)
        {
            var m = basis;
            for (int j = 0; j < n; j++) m = defs[j].Set(m, x[j]);
            return Normalize(m, o);
        }
        double[] Probabilities(double[] x)
        {
            ct.ThrowIfCancellationRequested();
            var m = ModelAt(x);
            return fit.Select(c => Math.Clamp(ModelSmm(m, c), 1e-12, 1 - 1e-12)).ToArray();
        }
        double Objective(double[] x, double[] p)
        {
            double value = Deviance(y, w, p);
            for (int j = 0; j < n; j++) value += lambda[j] * Math.Pow(x[j] - origin[j], 2);
            return value;
        }

        var prob = Probabilities(theta);
        double current = Objective(theta, prob);
        double mu = 1e-3;
        bool converged = false;
        int iterations = 0;
        double[,] info = new double[n, n];
        for (; iterations < o.MaxIterations && !converged; iterations++)
        {
            var jac = Jacobian(Probabilities, theta, defs);
            // Fisher information of the binomial likelihood, J'WJ with W = w / (p(1−p)), and the score J'W(y − p).
            info = new double[n, n];
            var score = new double[n];
            for (int i = 0; i < fit.Count; i++)
            {
                double wi = w[i] / (prob[i] * (1 - prob[i]));
                double ri = y[i] - prob[i];
                for (int a = 0; a < n; a++)
                {
                    score[a] += wi * jac[i, a] * ri;
                    for (int b = 0; b <= a; b++) info[a, b] += wi * jac[i, a] * jac[i, b];
                }
            }
            for (int a = 0; a < n; a++)
            {
                for (int b = 0; b < a; b++) info[b, a] = info[a, b];
                info[a, a] += lambda[a];
                score[a] -= lambda[a] * (theta[a] - origin[a]);
            }

            bool improved = false;
            for (int attempt = 0; attempt < 30 && !improved; attempt++)
            {
                var damped = (double[,])info.Clone();
                for (int a = 0; a < n; a++) damped[a, a] += mu * Math.Max(info[a, a], 1e-12);
                var step = Solve(damped, score);
                var next = new double[n];
                for (int a = 0; a < n; a++) next[a] = Math.Clamp(theta[a] + step[a], defs[a].Lower, defs[a].Upper);
                var nextProb = Probabilities(next);
                double value = Objective(next, nextProb);
                if (value <= current)
                {
                    double gain = current - value;
                    double move = 0;
                    for (int a = 0; a < n; a++) move = Math.Max(move, Math.Abs(next[a] - theta[a]) / defs[a].Scale);
                    theta = next;
                    prob = nextProb;
                    current = value;
                    mu = Math.Max(mu / 10, 1e-10);
                    improved = true;
                    if (gain <= 1e-10 * (Math.Abs(value) + 1) || move < 1e-9) converged = true;
                }
                else mu *= 10;
            }
            if (!improved) converged = true; // no descent direction left: a (possibly constrained) minimum
        }

        var model = ModelAt(theta);
        var inSample = Statistics(fit, model, n);
        var holdout = test.Count > 0 ? Statistics(test, model, 0) : null;

        // Asymptotic covariance: φ (J'WJ + Λ)⁻¹ over the parameters that are free (not on a bound).
        var free = Enumerable.Range(0, n).Where(j => !OnBound(theta[j], defs[j])).ToArray();
        var cov = new double[n, n];
        if (free.Length > 0)
        {
            var sub = new double[free.Length, free.Length];
            for (int a = 0; a < free.Length; a++)
                for (int b = 0; b < free.Length; b++) sub[a, b] = info[free[a], free[b]];
            var inv = Invert(sub);
            double phi = Math.Max(inSample.Dispersion, 1e-12);
            for (int a = 0; a < free.Length; a++)
                for (int b = 0; b < free.Length; b++) cov[free[a], free[b]] = phi * inv[a, b];
        }
        var parameters = AllParameters(start, model, o).Select(p =>
        {
            int j = defs.FindIndex(d => d.Name == p.Name);
            if (j < 0) return p;
            bool atBound = OnBound(theta[j], defs[j]);
            return p with { StdError = atBound || cov[j, j] <= 0 ? null : Math.Sqrt(cov[j, j]), AtBound = atBound };
        }).ToList();
        var correlation = Enumerable.Range(0, n).Select(a => (IReadOnlyList<double>)Enumerable.Range(0, n)
            .Select(b => cov[a, a] > 0 && cov[b, b] > 0 ? cov[a, b] / Math.Sqrt(cov[a, a] * cov[b, b]) : a == b ? 1 : 0).ToList()).ToList();

        bool IsHoldout(PrepaymentCell c) => holdoutFrom is int h && c.Period >= h;
        return new PrepaymentCalibration(model, start, parameters, defs.Select(d => d.Name).ToList(), correlation, inSample, holdout, holdoutFrom, iterations, converged,
            Buckets(fit, model, c => Math.Floor(c.Incentive * 1e4 / 25) * 25 + 12.5, x => $"{x - 12.5:0} to {x + 12.5:0}bp"),
            Buckets(fit, model, c => Math.Min(Math.Floor((c.Age - 1) / 6) * 6 + 3, 123), x => x >= 123 ? "121m+" : $"{x - 2:0}–{x + 3:0}m"),
            Buckets(fit, model, c => c.CalendarMonth, x => MonthNames[(int)x - 1]),
            Buckets(usable, model, c => c.Period, x => YearMonth.Format((int)x), IsHoldout));
    }

    /// <summary>Binomial deviance 2 Σ wᵢ [yᵢ ln(yᵢ/pᵢ) + (1−yᵢ) ln((1−yᵢ)/(1−pᵢ))].</summary>
    public static double Deviance(IReadOnlyList<double> y, IReadOnlyList<double> w, IReadOnlyList<double> p)
    {
        double d = 0;
        for (int i = 0; i < y.Count; i++)
        {
            double yi = y[i], pi = p[i];
            if (yi > 0) d += w[i] * yi * Math.Log(yi / pi);
            if (yi < 1) d += w[i] * (1 - yi) * Math.Log((1 - yi) / (1 - pi));
        }
        return 2 * d;
    }

    public static FitStatistics Statistics(IReadOnlyList<PrepaymentCell> cells, RefinanceModel model, int parameters)
    {
        double perLoan = cells.Sum(c => c.Exposure) / Math.Max(cells.Sum(c => (double)c.Loans), 1);
        var y = cells.Select(c => Math.Clamp(c.Smm, 0, 1)).ToArray();
        var w = cells.Select(c => c.Exposure / perLoan).ToArray();
        var p = cells.Select(c => Math.Clamp(ModelSmm(model, c), 1e-12, 1 - 1e-12)).ToArray();
        double exposure = cells.Sum(c => c.Exposure);
        double pooled = Math.Clamp(cells.Sum(c => c.Unscheduled) / exposure, 1e-12, 1 - 1e-12);
        double pearson = 0, mse = 0, expected = 0;
        for (int i = 0; i < y.Length; i++)
        {
            pearson += w[i] * Math.Pow(y[i] - p[i], 2) / (p[i] * (1 - p[i]));
            mse += cells[i].Exposure / exposure * Math.Pow(Cpr(p[i]) - Cpr(y[i]), 2);
            expected += cells[i].Exposure * p[i];
        }
        double deviance = Deviance(y, w, p);
        double nullDeviance = Deviance(y, w, Enumerable.Repeat(pooled, y.Length).ToArray());
        double observedCpr = Cpr(pooled), modelCpr = Cpr(expected / exposure);
        return new FitStatistics(cells.Count, w.Sum(), exposure, deviance, nullDeviance,
            nullDeviance > 0 ? 1 - deviance / nullDeviance : 0, pearson / Math.Max(cells.Count - parameters, 1),
            Math.Sqrt(mse), observedCpr, modelCpr, modelCpr - observedCpr);
    }

    private static double Cpr(double smm) => 1 - Math.Pow(1 - smm, 12);

    private static List<FitBucket> Buckets(IReadOnlyList<PrepaymentCell> cells, RefinanceModel model, Func<PrepaymentCell, double> key,
        Func<double, string> label, Func<PrepaymentCell, bool>? holdout = null) =>
        cells.GroupBy(key).OrderBy(g => g.Key).Select(g =>
        {
            double e = g.Sum(c => c.Exposure);
            return new FitBucket(g.Key, label(g.Key), e, Cpr(g.Sum(c => c.Unscheduled) / e), Cpr(g.Sum(c => c.Exposure * ModelSmm(model, c)) / e),
                holdout is not null && holdout(g.First()));
        }).ToList();

    // ---------- parameters ----------

    private sealed record ParameterDef(string Name, Func<RefinanceModel, double> Get, Func<RefinanceModel, double, RefinanceModel> Set,
        double Lower, double Upper, double Scale);

    private static List<ParameterDef> Parameters(CalibrationOptions o)
    {
        var list = new List<ParameterDef>();
        if (o.FitTurnover && o.FitSeasonality)
        {
            // Monthly turnover levels T·s_c (TurnoverCpr is 1 in this form); Normalize restores T and mean-one s.
            for (int c = 0; c < 12; c++)
            {
                int month = c;
                list.Add(new($"turnover {MonthNames[month]}", m => m.Seasonality[month],
                    (m, v) => m with { Seasonality = With(m.Seasonality, month, v) }, 0, 0.5, Scales.Turnover));
            }
        }
        else if (o.FitSeasonality)
        {
            // Turnover fixed: eleven free multipliers, the twelfth keeps the mean at one.
            for (int c = 0; c < 11; c++)
            {
                int month = c;
                list.Add(new($"seasonality {MonthNames[month]}", m => m.Seasonality[month],
                    (m, v) => m with { Seasonality = With(m.Seasonality, month, v) }, 0, 3, 0.2));
            }
        }
        else if (o.FitTurnover)
            list.Add(new("turnover CPR", m => m.TurnoverCpr, (m, v) => m with { TurnoverCpr = v }, 0, 0.5, Scales.Turnover));
        if (o.FitSCurve)
        {
            list.Add(new("refi max CPR", m => m.RefiMaxCpr, (m, v) => m with { RefiMaxCpr = v }, 0, 0.9, Scales.RefiMax));
            list.Add(new("refi midpoint", m => m.RefiMidpoint, (m, v) => m with { RefiMidpoint = v }, -0.03, 0.04, Scales.Midpoint));
            list.Add(new("refi slope", m => m.RefiSlope, (m, v) => m with { RefiSlope = v }, 5, 2000, Scales.Slope));
        }
        if (o.FitRamp)
            list.Add(new("ramp months", m => m.RampMonths, (m, v) => m with { RampMonths = v }, 1, 120, Scales.Ramp));
        if (o.FitBurnout)
            list.Add(new("burnout beta", m => m.BurnoutBeta, (m, v) => m with { BurnoutBeta = v }, 0, 200, Scales.Burnout));
        if (list.Count == 0) throw new ArgumentException("Nothing to calibrate: enable at least one parameter group.");
        return list;
    }

    /// <summary>
    /// Restores the mean-one convention of the seasonal multipliers: (T, s) and (T·c, s/c) give the same CPR, so only
    /// T·s_c is identified and T is defined as the mean monthly level.
    /// </summary>
    private static RefinanceModel Normalize(RefinanceModel m, CalibrationOptions o)
    {
        if (!o.FitSeasonality) return m;
        double mean = m.Seasonality.Average();
        if (mean <= 0) return m;
        if (o.FitTurnover) return m with { TurnoverCpr = mean, Seasonality = m.Seasonality.Select(s => s / mean).ToArray() };
        // Turnover fixed: the twelfth multiplier is whatever keeps the mean at one.
        var s = (double[])m.Seasonality.Clone();
        s[11] = Math.Max(12 - s.Take(11).Sum(), 0);
        return m with { Seasonality = s };
    }

    private static double[] With(double[] values, int index, double value)
    {
        var copy = (double[])values.Clone();
        copy[index] = value;
        return copy;
    }

    /// <summary>Every model parameter, marking which were fitted.</summary>
    private static List<CalibratedParameter> AllParameters(RefinanceModel start, RefinanceModel fitted, CalibrationOptions o)
    {
        var list = new List<CalibratedParameter>();
        void Add(string name, double s, double f, bool isFitted) => list.Add(new(name, s, f, null, isFitted, false));
        if (o.FitTurnover && o.FitSeasonality)
            for (int c = 0; c < 12; c++)
                Add($"turnover {MonthNames[c]}", start.TurnoverCpr * start.Seasonality[c], fitted.TurnoverCpr * fitted.Seasonality[c], true);
        Add("turnover CPR", start.TurnoverCpr, fitted.TurnoverCpr, o.FitTurnover && !o.FitSeasonality);
        Add("refi max CPR", start.RefiMaxCpr, fitted.RefiMaxCpr, o.FitSCurve);
        Add("refi midpoint", start.RefiMidpoint, fitted.RefiMidpoint, o.FitSCurve);
        Add("refi slope", start.RefiSlope, fitted.RefiSlope, o.FitSCurve);
        Add("ramp months", start.RampMonths, fitted.RampMonths, o.FitRamp);
        Add("burnout beta", start.BurnoutBeta, fitted.BurnoutBeta, o.FitBurnout);
        for (int c = 0; c < 12; c++)
            Add($"seasonality {MonthNames[c]}", start.Seasonality[c], fitted.Seasonality[c], o.FitSeasonality && !o.FitTurnover && c < 11);
        return list;
    }

    private static bool OnBound(double v, ParameterDef d) => v <= d.Lower + 1e-9 * d.Scale || v >= d.Upper - 1e-9 * d.Scale;

    // ---------- numerics ----------

    /// <summary>∂pᵢ/∂θⱼ by central differences (one-sided at a bound); step 10⁻⁴ of the parameter's scale.</summary>
    private static double[,] Jacobian(Func<double[], double[]> f, double[] x, List<ParameterDef> defs)
    {
        int n = x.Length;
        double[,]? jac = null;
        for (int j = 0; j < n; j++)
        {
            double h = 1e-4 * defs[j].Scale;
            var up = (double[])x.Clone();
            var down = (double[])x.Clone();
            up[j] = Math.Min(x[j] + h, defs[j].Upper);
            down[j] = Math.Max(x[j] - h, defs[j].Lower);
            var pu = f(up);
            var pd = f(down);
            jac ??= new double[pu.Length, n];
            double width = up[j] - down[j];
            for (int i = 0; i < pu.Length; i++) jac[i, j] = width > 0 ? (pu[i] - pd[i]) / width : 0;
        }
        return jac!;
    }

    /// <summary>Solves A x = b for symmetric positive definite A (Cholesky), adding jitter if needed.</summary>
    private static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        var l = Cholesky(a);
        var z = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = b[i];
            for (int k = 0; k < i; k++) s -= l[i, k] * z[k];
            z[i] = s / l[i, i];
        }
        var x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double s = z[i];
            for (int k = i + 1; k < n; k++) s -= l[k, i] * x[k];
            x[i] = s / l[i, i];
        }
        return x;
    }

    private static double[,] Invert(double[,] a)
    {
        int n = a.GetLength(0);
        var inv = new double[n, n];
        for (int c = 0; c < n; c++)
        {
            var e = new double[n];
            e[c] = 1;
            var col = Solve(a, e);
            for (int r = 0; r < n; r++) inv[r, c] = col[r];
        }
        return inv;
    }

    private static double[,] Cholesky(double[,] a)
    {
        int n = a.GetLength(0);
        double jitter = 0;
        double trace = 0;
        for (int i = 0; i < n; i++) trace += Math.Abs(a[i, i]);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var l = new double[n, n];
            bool ok = true;
            for (int i = 0; i < n && ok; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    double s = a[i, j] + (i == j ? jitter : 0);
                    for (int k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                    if (i == j)
                    {
                        if (s <= 0 || double.IsNaN(s)) { ok = false; break; }
                        l[i, i] = Math.Sqrt(s);
                    }
                    else l[i, j] = s / l[j, j];
                }
            }
            if (ok) return l;
            jitter = jitter == 0 ? 1e-12 * Math.Max(trace / n, 1e-300) : jitter * 100;
        }
        throw new InvalidOperationException("The Fisher information is singular: the data cannot identify the parameters being fitted.");
    }
}


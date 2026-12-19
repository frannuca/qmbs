namespace Qmbs.Solvers;

/// <summary>Derivative-free Nelder–Mead simplex minimizer for small multi-parameter calibrations.</summary>
public static class NelderMead
{
    public static MinimizationResult Minimize(Func<double[], double> f, double[] start, double[] initialStep,
        double tolerance = 1e-10, int maxIterations = 2000)
    {
        ArgumentNullException.ThrowIfNull(f);
        int n = start.Length;
        if (initialStep.Length != n) throw new ArgumentException("initialStep must match start length.");
        var simplex = new double[n + 1][];
        var values = new double[n + 1];
        for (int i = 0; i <= n; i++)
        {
            simplex[i] = (double[])start.Clone();
            if (i > 0) simplex[i][i - 1] += initialStep[i - 1];
            values[i] = f(simplex[i]);
        }

        for (int iter = 1; iter <= maxIterations; iter++)
        {
            Array.Sort(values, simplex);
            if (Math.Abs(values[n] - values[0]) <= tolerance * (Math.Abs(values[0]) + 1e-20))
                return new MinimizationResult(simplex[0], values[0], iter, true);

            var centroid = new double[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) centroid[j] += simplex[i][j] / n;

            double[] Point(double t)
            {
                var p = new double[n];
                for (int j = 0; j < n; j++) p[j] = centroid[j] + t * (simplex[n][j] - centroid[j]);
                return p;
            }

            var reflected = Point(-1.0);
            double fr = f(reflected);
            if (fr < values[0])
            {
                var expanded = Point(-2.0);
                double fe = f(expanded);
                if (fe < fr) { simplex[n] = expanded; values[n] = fe; }
                else { simplex[n] = reflected; values[n] = fr; }
            }
            else if (fr < values[n - 1])
            {
                simplex[n] = reflected; values[n] = fr;
            }
            else
            {
                bool outside = fr < values[n];
                var contracted = Point(outside ? -0.5 : 0.5);
                double fc = f(contracted);
                if (fc < (outside ? fr : values[n]))
                {
                    simplex[n] = contracted; values[n] = fc;
                }
                else
                {
                    for (int i = 1; i <= n; i++)
                    {
                        for (int j = 0; j < n; j++) simplex[i][j] = simplex[0][j] + 0.5 * (simplex[i][j] - simplex[0][j]);
                        values[i] = f(simplex[i]);
                    }
                }
            }
        }
        Array.Sort(values, simplex);
        return new MinimizationResult(simplex[0], values[0], maxIterations, false);
    }
}

namespace Qmbs.Desk;

internal static class PositiveDefinite
{
    /// <summary>Solves A x = b for symmetric positive definite A (Cholesky), adding jitter if needed.</summary>
    internal static double[] Solve(double[,] a, double[] b)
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
        throw new InvalidOperationException("Unable to factor the positive definite system.");
    }
}


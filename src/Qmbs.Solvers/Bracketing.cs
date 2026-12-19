using Qmbs.Core;

namespace Qmbs.Solvers;

public static class Bracketing
{
    /// <summary>
    /// Expands [lower, upper] geometrically until f changes sign. Throws if no sign change is found.
    /// </summary>
    public static (double Lower, double Upper) Expand(Func<double, double> f, double lower, double upper, double factor = 1.6, int maxExpansions = 60)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (!(upper > lower)) throw new ArgumentException("upper must exceed lower.");
        double fl = f(lower), fu = f(upper);
        for (int i = 0; i < maxExpansions; i++)
        {
            if (Math.Sign(fl) != Math.Sign(fu) || fl == 0 || fu == 0) return (lower, upper);
            if (Math.Abs(fl) < Math.Abs(fu))
            {
                lower += factor * (lower - upper);
                fl = f(lower);
            }
            else
            {
                upper += factor * (upper - lower);
                fu = f(upper);
            }
        }
        throw new QmbsException("Failed to bracket a root.");
    }
}

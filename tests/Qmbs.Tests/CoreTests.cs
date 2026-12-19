using Qmbs.Core.Numerics;
using Qmbs.Core.Random;
using Qmbs.Core.Time;

namespace Qmbs.Tests;

public class CoreTests
{
    [Theory]
    [InlineData(0.0, 0.5)]
    [InlineData(1.0, 0.8413447460685429)]
    [InlineData(-1.959963984540054, 0.025)]
    [InlineData(3.0, 0.9986501019683699)]
    [InlineData(-6.0, 9.865876450376946e-10)]
    [InlineData(0.3, 0.6179114221889527)]
    public void NormalCdf_matches_reference_values(double x, double expected)
        => Assert.Equal(expected, NormalDistribution.Cdf(x), 1e-14 + 1e-12 * expected);

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(0.4, 0.5716076449533316)]
    [InlineData(-0.7, 1.6778011938374184)]
    [InlineData(0.5, 0.4795001221869535)]
    [InlineData(1.3, 0.06599205505934755)]
    [InlineData(2.5, 0.000406952017444959)]
    [InlineData(3.9, 3.479224859723177e-08)]
    [InlineData(4.2, 2.8554941795921843e-09)]
    [InlineData(5.5, 7.357847917974398e-15)]
    [InlineData(-3.0, 1.9999779095030015)]
    public void Erfc_matches_reference_values(double x, double expected)
        => Assert.Equal(expected, NormalDistribution.Erfc(x), 1e-15 + 1e-13 * expected);

    [Theory]
    [InlineData(1e-12)]
    [InlineData(0.001)]
    [InlineData(0.2)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    [InlineData(0.999999)]
    public void InverseCdf_round_trips(double p)
        => Assert.Equal(p, NormalDistribution.Cdf(NormalDistribution.InverseCdf(p)), 1e-12 * Math.Max(p, 1e-3));

    [Fact]
    public void Rng_is_deterministic_and_streams_differ()
    {
        var a = new Xoshiro256StarStar(42, 3);
        var b = new Xoshiro256StarStar(42, 3);
        var c = new Xoshiro256StarStar(42, 4);
        for (int i = 0; i < 100; i++)
        {
            ulong x = a.NextULong();
            Assert.Equal(x, b.NextULong());
            Assert.NotEqual(x, c.NextULong());
        }
    }

    [Fact]
    public void Gaussian_draws_have_unit_moments()
    {
        var rng = new Xoshiro256StarStar(1, 0);
        const int n = 200_000;
        double s = 0, s2 = 0;
        for (int i = 0; i < n; i++)
        {
            double z = NormalDistribution.InverseCdf(rng.NextOpenUniform());
            s += z;
            s2 += z * z;
        }
        Assert.InRange(s / n, -0.01, 0.01);
        Assert.InRange(s2 / n, 0.99, 1.01);
    }

    [Theory]
    [InlineData("3M", 0.25)]
    [InlineData("10Y", 10.0)]
    [InlineData("18m", 1.5)]
    public void Tenor_parses(string tenor, double years) => Assert.Equal(years, Tenor.ToYears(tenor), 12);

    [Fact]
    public void DayCount_30_360() => Assert.Equal(0.5, DayCount.YearFraction(new(2026, 1, 31), new(2026, 7, 31), DayCountConvention.Thirty360), 12);
}

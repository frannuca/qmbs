namespace Qmbs.MarketData;

/// <summary>An at-the-money European swaption volatility quote.</summary>
/// <param name="ExpiryYears">Option expiry in years.</param>
/// <param name="TenorYears">Underlying swap tenor in years.</param>
/// <param name="NormalVol">Bachelier (normal) volatility as a decimal (0.01 = 100bp).</param>
public sealed record SwaptionQuote(double ExpiryYears, double TenorYears, double NormalVol)
{
    public double Weight { get; init; } = 1;

    public static double WeightedRmseBp(IReadOnlyList<SwaptionQuote> quotes, double[] modelVols) =>
        1e4 * Math.Sqrt(quotes.Select((q, i) => q.Weight * Math.Pow(modelVols[i] - q.NormalVol, 2)).Sum()
            / quotes.Sum(q => q.Weight));
}

public readonly record struct SwaptionCoverage(int Nodes, int Expiries, int Tenors)
{
    public static SwaptionCoverage Measure(IEnumerable<SwaptionQuote> quotes)
    {
        var nodes = quotes.Select(q => (q.ExpiryYears, q.TenorYears)).Distinct().ToArray();
        return new(nodes.Length, nodes.Select(q => q.ExpiryYears).Distinct().Count(),
            nodes.Select(q => q.TenorYears).Distinct().Count());
    }

    public bool SupportsFull => Nodes >= 5 && Expiries >= 2 && Tenors >= 2;
    public string Summary => $"Distinct nodes: {Nodes} · expiries: {Expiries} · swap tenors: {Tenors}";
    public string FullFitHelp => "All five G2++ parameters need at least 5 distinct expiry/tenor pairs spanning 2 or more expiries and 2 or more swap tenors. " +
        (Nodes >= 2 ? "Choose κ and σ or load a broader grid." : Nodes == 1 ? "Choose σ only or load more quotes." : "Load quotes first.");
}

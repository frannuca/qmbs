namespace Qmbs.MarketData;

/// <summary>An at-the-money European swaption volatility quote.</summary>
/// <param name="ExpiryYears">Option expiry in years.</param>
/// <param name="TenorYears">Underlying swap tenor in years.</param>
/// <param name="NormalVol">Bachelier (normal) volatility as a decimal (0.01 = 100bp).</param>
public sealed record SwaptionQuote(double ExpiryYears, double TenorYears, double NormalVol);

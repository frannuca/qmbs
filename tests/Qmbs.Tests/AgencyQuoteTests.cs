using Qmbs.Desk;

namespace Qmbs.Tests;

public class AgencyQuoteTests
{
    [Theory]
    [InlineData("100.50", 100.5)]
    [InlineData("100-16", 100.5)]
    [InlineData("100-16+", 100.515625)]
    [InlineData("99-317", 99.99609375)]
    [InlineData("100-161", 100.50390625)]
    public void Parses_positive_prices_per_hundred(string text, double value)
    {
        Assert.True(AgencyQuote.TryParse(text, out var price));
        Assert.Equal(value, price);
    }

    [Theory]
    [InlineData("100-32")]
    [InlineData("100-168")]
    [InlineData("-100")]
    [InlineData("0-00")]
    [InlineData("100-1")]
    [InlineData("NaN")]
    [InlineData("")]
    public void Rejects_malformed_quotes(string text) => Assert.False(AgencyQuote.TryParse(text, out _));
}

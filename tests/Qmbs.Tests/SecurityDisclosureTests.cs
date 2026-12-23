using System.Net;
using System.Text.Json;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Requests;

namespace Qmbs.Tests;

public sealed class SecurityDisclosureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-security-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    // Invented values, not agency disclosures.
    private static SecurityDisclosure Sample() => new("123456782", "TEST", "FNM", "UMBS",
        new DateOnly(2020, 1, 1), 205001, 202612, new DateOnly(2026, 12, 10),
        "https://example.invalid/disclosure", 100000m, 80000m, .8m, .05, .0575, 280, 80, 10, 8, 55,
        [new(202611, .81m), new(202612, .8m)], []);

    [Fact]
    public void IdempotentAndAsOfSafe()
    {
        using var db = LoanDatabase.Open(Path.Combine(_dir, "data.db"));
        var s = Sample();
        var a = SecurityDisclosures.Save(db, s);
        Assert.Equal(a.Id, SecurityDisclosures.Save(db, s).Id);
        Assert.Empty(SecurityDisclosures.List(db, knownThrough: new DateOnly(2026, 12, 9)));
        var saved = Assert.Single(SecurityDisclosures.List(db));
        Assert.Throws<InvalidDataException>(() => SecurityDisclosures.Save(db, s with { Factor = .7m }));
        var dto = new RequestDto { ValuationDate = new DateOnly(2026, 12, 9), Prepayment = new() { Type = "cpr", Cpr = .08 } };
        Assert.Throws<InvalidOperationException>(() => SecurityPricing.Apply(dto, saved));
        dto.ValuationDate = new DateOnly(2026, 12, 10);
        SecurityPricing.Apply(dto, saved, 10000);
        Assert.Equal(8000.0, dto.Collateral.Balance);
        Assert.Equal(s.Wac, dto.Collateral.Wac);
        Assert.Equal(24, dto.Collateral.PaymentDelayDays);
        Assert.Equal(saved.Id, dto.SourceSecurityVersion);
        Assert.Null(dto.MarketPrices);
    }

    [Fact]
    public async Task FeedRejectsWrongCusipAndAcceptsValidJson()
    {
        using var http = new HttpClient(new Stub(JsonSerializer.Serialize(Sample(), SecurityDisclosures.JsonOptions)));
        var s = await SecurityFeed.DownloadAsync(http, "https://example.invalid/{cusip}", "123456782", null, "none", TextWriter.Null);
        Assert.Equal(Sample().Cusip, s.Cusip);
        await Assert.ThrowsAsync<InvalidDataException>(() => SecurityFeed.DownloadAsync(http,
            "https://example.invalid/{cusip}", "000000000", null, "none", TextWriter.Null));
    }

    private sealed class Stub(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
    }
}

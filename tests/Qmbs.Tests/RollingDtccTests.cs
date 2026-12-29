using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class RollingDtccTests
{
    private static readonly DateOnly Monday = new(2025, 3, 10);

    private static SwaptionSurface Daily(DateOnly date, params NormalNode[] quotes) =>
        new(date, DtccSwaptions.Source, "USD", "ATM_NORMAL_BP", quotes.ToList());

    [Fact]
    public async Task Window_respects_cutoff_cache_missing_days_deduplication_and_weight_roundtrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            using var db = LoanDatabase.Open(path);
            Daily(Monday, new NormalNode("1Y", "5Y", 90)).Save(db);
            Daily(Monday.AddDays(1), new NormalNode("2Y", "7Y", 180)).Save(db);
            Daily(Monday.AddDays(-5), new NormalNode("8Y", "1Y", 70)).Save(db);
            var calls = new List<DateOnly>();
            Task<SwaptionSurface> Fetch(DateOnly date, CancellationToken token)
            {
                calls.Add(date);
                if (date.DayOfWeek == DayOfWeek.Friday) throw new InvalidDataException("No pairs");
                return Task.FromResult(Daily(date, new("12M", "5Y", 95), new("2Y", "10Y", 85)));
            }
            var settings = new RollingDtcc(3, 2, 2);
            var result = await settings.BuildAsync(path, Monday, true, default, fetch: Fetch);
            Assert.Equal(new[] { Monday.AddDays(-3), Monday.AddDays(-4) }, calls);
            Assert.Equal("No pairs", result.Days[1].Status);
            Assert.Equal(1, result.Days[2].Retained);
            var surface = result.Surface!;
            Assert.Equal(2, surface.Quotes.Count);
            Assert.Equal(90, surface.Quotes[0].NormalVolBp);
            Assert.Equal(.5, surface.Quotes[1].Weight);
            Assert.Equal(Monday.AddDays(-4), surface.Quotes[1].Observed);
            surface.Save(db);
            var restored = SwaptionSurface.History(db, Monday).Single(x => x.Rolling != null);
            Assert.Equal(settings, restored.Rolling);
            var panel = CalibrationPanels.FromSurface(restored, true);
            Assert.Equal(.5, CalibrationPanels.Quotes(panel)[1].Weight);
            Assert.Equal("kappaSigma", panel.Mode);
            var dto = new RequestDto { ValuationDate = Monday.AddDays(1) };
            dto.Market.RateModel.Calibrate = panel;
            Assert.Throws<InvalidDataException>(() => RequestMapper.BuildRateModel(dto, Fixtures.UpwardCurve));
            var offline = await settings.BuildAsync(path, Monday, false, default);
            Assert.Equal(surface.Quotes, offline.Surface!.Quotes);
            Assert.Throws<InvalidDataException>(() => (surface with { Rolling = settings with { MinimumNodes = 3 } }).Save(db));
            Assert.Throws<ArgumentException>(() => new RollingDtcc(0).Validate());
            Assert.Throws<ArgumentException>(() => new RollingDtcc(HalfLife: 0).Validate());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Weighted_fit_prioritizes_recent_quote_and_reports_weighted_rmse(bool two)
    {
        var curve = Fixtures.UpwardCurve;
        var model = new G2Model(curve, .05, .01, .4, .003, -.3);
        HullWhiteCalibration Fit(SwaptionQuote[] quotes) => two
            ? G2Calibration.Fit(model, quotes, "sigma")
            : HullWhiteCalibrator.CalibrateSigma(curve, .05, quotes);
        SwaptionQuote[] nodes = [new(1, 5, .008), new(2, 10, .016)];
        var plain = Fit(nodes);
        nodes[1] = nodes[1] with { Weight = .1 };
        var weighted = Fit(nodes);
        Assert.True(weighted.Sigma < plain.Sigma);
        double expected = 1e4 * Math.Sqrt((Math.Pow(weighted.ModelVols[0] - .008, 2)
            + .1 * Math.Pow(weighted.ModelVols[1] - .016, 2)) / 1.1);
        Assert.Equal(expected, weighted.RmseBp, 8);
        nodes[1] = nodes[1] with { Weight = 0 };
        Assert.ThrowsAny<ArgumentException>(() => Fit(nodes));
    }
}

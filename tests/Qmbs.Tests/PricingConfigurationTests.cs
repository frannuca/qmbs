using System.Runtime.CompilerServices;
using Qmbs.Data.Sources;
using Qmbs.Desk;
using Qmbs.Models;
using Qmbs.Requests;
using Xunit.Abstractions;

namespace Qmbs.Tests;

public class PricingConfigurationTests(ITestOutputHelper output)
{
    private static string Folder([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "TestData", "Pricing");

    public static IEnumerable<object[]> Configurations() =>
        Directory.EnumerateFiles(Folder(), "*.json").Order(StringComparer.Ordinal)
            .Select(path => new object[] { Path.GetFileName(path) });

    [Theory]
    [Trait("Category", "Database")]
    [MemberData(nameof(Configurations))]
    public void Price_dynamic_WAC_with_HullWhite_2F(string file)
    {
        var request = RequestDto.Load(Path.Combine(Folder(), file));
        if (Environment.GetEnvironmentVariable("QMBS_DB") is { Length: > 0 } database)
            request.Database = Path.GetFullPath(database);
        Assert.NotNull(request.Collateral.FromDatabase);
        Assert.True(request.Collateral.DynamicWac);
        var model = request.Market.RateModel;
        if (model.Calibrate is { Swaptions.Count: 0, QuoteDate: { } date, Source: { } source } selection)
        {
            using var db = RequestMapper.OpenDatabase(request);
            var snapshot = Assert.Single(SwaptionSurface.History(db, date), s => s.Date == date && s.Source == source);
            model.Calibrate = CalibrationPanels.FromSurface(snapshot, twoFactor: true);
            model.Calibrate.Mode = selection.Mode;
        }
        var deal = new DeskEngine().Price(request);
        var mbs = Assert.Single(deal.Quoted);

        Assert.IsType<G2Model>(deal.Request.Market.RateModel);
        Assert.True(deal.Market.Pool.Cohorts is { Count: >= 2 });
        var wac = Assert.IsType<double?[]>(deal.Report.MeanWac);
        Assert.Equal(deal.Market.Pool.Wac, wac[0]!.Value, 10);
        Assert.Equal(request.Simulation.Paths, deal.Report.Paths);
        Assert.True(double.IsFinite(mbs.Price) && mbs.Price > 0);
        Assert.Equal(mbs.Face * mbs.Price / 100, mbs.PresentValue, 5);
        if (request.Market.RateModel.Calibrate is { } panel)
        {
            Assert.NotNull(deal.Calibration);
            Assert.Equal(panel.Swaptions.Count, deal.Calibration.ModelVols.Count);
            Assert.True(double.IsFinite(deal.Calibration.RmseBp));
        }
        output.WriteLine($"Groups {deal.Market.Pool.Cohorts.Count} · WAC {deal.Market.Pool.Wac:P3} · face {mbs.Face:F2} · swaption nodes {deal.Calibration?.ModelVols.Count}");
        output.WriteLine($"{mbs.Name} · price {mbs.Price:F6} per 100 · PV {mbs.PresentValue:F2} · OAS {mbs.Oas * 10000:F2} bp · WAL {mbs.WeightedAverageLife:F3} years");
    }
}

using Qmbs.Core;
using Qmbs.Data.Sources;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Kernels;
using Qmbs.MarketData;
using Qmbs.Models;
using Qmbs.Prepayment;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class G2Tests
{
    private static readonly G2Model Model = new(Fixtures.UpwardCurve, 0.045, 0.012, 0.4, 0.008, -0.55);

    [Fact]
    public void RefitMovesOnlyFreeParameters()
    {
        var curve = Fixtures.UpwardCurve;
        var panel = CalibrationPanels.Synthetic(curve, true);
        var start = new HullWhiteCalibration(.06, .012, 0, []) { B = .4, Eta = .008, Rho = -.55 };
        var refit = CalibrationPanels.Refit(curve, panel, start, RateParameter.Kappa);
        Assert.Equal(.045, refit.Kappa, 5);
        Assert.Equal(start.Sigma, refit.Sigma);
        Assert.Equal(start.B, refit.B);
        Assert.Equal(start.Eta, refit.Eta);
        Assert.Equal(start.Rho, refit.Rho);
        var hw = CalibrationPanels.Synthetic(curve, false);
        var fixedSigma = CalibrationPanels.Refit(curve, hw, new(.08, .012, 0, []), RateParameter.Kappa);
        Assert.Equal(.045, fixedSigma.Kappa, 5);
        Assert.Equal(.012, fixedSigma.Sigma);
        Assert.Throws<ArgumentException>(() => CalibrationPanels.Refit(curve, panel, start, RateParameter.None));
    }

    [Fact]
    public void Full_fit_checks_distinct_expiries_and_tenors_before_optimizing()
    {
        var panel = new CalibrationDto();
        foreach (int t in new[] { 1, 2, 3, 5, 7, 10 })
            panel.Swaptions.Add(new() { Expiry = $"{t}Y", Tenor = "10Y", NormalVolBp = 80 });
        Assert.Equal(new SwaptionCoverage(6, 6, 1), CalibrationPanels.Coverage(panel));
        var error = Assert.Throws<ArgumentException>(() => G2Calibration.Fit(Model, CalibrationPanels.Quotes(panel), "all"));
        Assert.Contains("swap tenors: 1", error.Message);
        Assert.Contains("κ and σ", error.Message);
        panel.Swaptions.Add(new() { Expiry = "12M", Tenor = "120M", NormalVolBp = 80 });
        Assert.Equal(new SwaptionCoverage(6, 6, 1), CalibrationPanels.Coverage(panel));
        Assert.False(new SwaptionCoverage(4, 3, 3).SupportsFull);
        Assert.False(new SwaptionCoverage(5, 1, 5).SupportsFull);
        Assert.True(new SwaptionCoverage(5, 2, 3).SupportsFull);
    }

    [Fact]
    public void Equal_reversions_reduce_to_one_factor_for_bonds_and_swaptions()
    {
        var q = new SwaptionQuote(5, 10, 0);
        foreach (double rho in new[] { -0.93, -0.4, 0.6 })
        {
            var g = new G2Model(Model.Curve, 0.05, 0.013, 0.05, 0.006, rho);
            double vol = Math.Sqrt(g.Sigma * g.Sigma + g.Eta * g.Eta + 2 * rho * g.Sigma * g.Eta);
            var hw = new HullWhiteModel(g.Curve, g.Kappa, vol);
            Assert.Equal(hw.LogZeroBondAffine(5, 15).Intercept, g.LogBondIntercept(5, 10), 11);
            Assert.Equal(HullWhiteCalibrator.ModelAtmVol(hw, q), G2Calibration.ModelAtmVol(g, q), 9);
        }
    }

    [Fact]
    public void Monthly_simulation_fits_curve_covariance_and_mortgage_proxy()
    {
        const int steps = 61, paths = 20000;
        var spec = Model.BuildPathSpec(steps, 1.0 / 12, new MortgageRateModel(), DiscountConvention.Continuous);
        var ps = ManagedKernel.Instance.Simulate(new PoolSpec(100, 0.06, 0.05, steps, 0), spec,
            new ConstantCprModel(0).ToSpec(0), new SimulationSpec(paths, 42));
        var (vx, vy, xy) = Model.Covariance(5);
        double discount = 0, xx = 0, yy = 0, cross = 0;
        for (int p = 0; p < paths; p++)
        {
            int i = p * steps + 60;
            double r = ps.ShortRate[i] - spec.Alpha[60];
            double m = ps.MortgageRate![i] - spec.MortgageIntercept[60];
            double u = spec.MortgageSlope, v = spec.Second!.MortgageSlope;
            double x = (m - v * r) / (u - v), y = r - x;
            xx += x * x;
            yy += y * y;
            cross += x * y;
            double integral = 0;
            for (int j = i - 60; j < i; j++) integral += ps.ShortRate[j] / 12;
            discount += Math.Exp(-integral);
        }
        Assert.Equal(Model.Curve.DiscountFactor(5), discount / paths, 0.00025);
        Assert.Equal(vx, xx / paths, vx * 0.05);
        Assert.Equal(vy, yy / paths, vy * 0.05);
        Assert.Equal(xy, cross / paths, Math.Abs(xy) * 0.09);
    }

    [Fact]
    public void Synthetic_panel_recovers_parameters_and_reprices_risk()
    {
        var dto = new RequestDto
        {
            ValuationDate = Fixtures.Today, Market = new MarketDto { Curve = new() { FlatRate = 0.04 },
                RateModel = new() { Type = "g2pp" } },
            Collateral = new() { Balance = 100, Wac = 0.06, NetCoupon = 0.055, Wam = 60 },
            Simulation = new() { Paths = 256 }, MarketPrices = new() { ["POOL"] = 101 }
        };
        dto.Market.RateModel.Calibrate = CalibrationPanels.Synthetic(RequestMapper.BuildCurve(dto), true);
        var desk = new DeskEngine();
        var deal = desk.Price(dto);
        var m = Assert.IsType<G2Model>(deal.Request.Market.RateModel);
        Assert.Equal(Model.Kappa, m.Kappa, 6);
        Assert.Equal(Model.Sigma, m.Sigma, 7);
        Assert.Equal(Model.B, m.B, 6);
        Assert.Equal(Model.Eta, m.Eta, 7);
        Assert.Equal(Model.Rho, m.Rho, 6);
        Assert.Equal(101, desk.RateShocks(deal, [0])[0].Prices["POOL"], 6);
        Assert.Equal(deal.Quoted.First().ZSpread!.Value, desk.VolScan(deal, [0])[0].OasAtMarket["POOL"], 8);
        Assert.Equal(101, desk.Paths(deal).PathPrices.Average(), 6);
        Assert.Throws<ArgumentException>(() => G2Calibration.Fit(m, [new SwaptionQuote(1, 5, .01)], "all"));
    }

    [Fact]
    public void Removing_a_snapshot_preserves_other_dates_sources_and_newer_versions()
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            using var db = LoanDatabase.Open(file);
            var s = new SwaptionSurface(new(2026, 1, 5), "test", "USD", "ATM_NORMAL_BP", [new("1Y", "5Y", 91)]);
            s.Save(db);
            (s with { Source = "other" }).Save(db);
            (s with { Date = s.Date.AddDays(-1) }).Save(db);
            (s with { Quotes = [new("1Y", "5Y", 92)] }).Save(db);
            Assert.False(s.Remove(db));
            var updated = SwaptionSurface.History(db).Single(x => x.Date == s.Date && x.Source == s.Source);
            Assert.True(updated.Remove(db));
            Assert.False(updated.Remove(db));
            var remaining = SwaptionSurface.History(db);
            Assert.Equal(2, remaining.Count);
            Assert.DoesNotContain(remaining, x => x.Date == s.Date && x.Source == s.Source);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Dated_surfaces_replace_whole_snapshots_and_reject_duplicate_nodes()
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
        try
        {
            using var db = LoanDatabase.Open(file);
            var s = SwaptionSurface.Parse("""
                {"date":"2020-01-01","source":"test","currency":"USD","convention":"ATM_NORMAL_BP",
                 "quotes":[{"expiry":"1Y","tenor":"5Y","normalVolBp":91}]}
                """u8.ToArray());
            s.Save(db);
            (s with { Date = s.Date.AddDays(1) }).Save(db);
            s.Quotes[0] = new("1Y", "5Y", 92);
            s.Save(db);
            (s with { Source = "CME via Deriscope" }).Save(db);
            Assert.Empty(SwaptionSurface.History(db, s.Date.AddDays(-1)));
            Assert.Equal("test", Assert.Single(SwaptionSurface.History(db, s.Date)).Source);
            var history = SwaptionSurface.History(db);
            Assert.Equal(2, history.Count);
            Assert.Equal(92, history[1].Quotes.Single().NormalVolBp);
            s.Quotes.Add(new("12M", "5Y", 100));
            Assert.Throws<InvalidDataException>(() => s.Save(db));
            Assert.Single(SwaptionSurface.History(db)[1].Quotes);
            var dto = new RequestDto { ValuationDate = new(2019, 1, 1) };
            dto.Market.RateModel.Calibrate = CalibrationPanels.FromSurface(history[0], false);
            Assert.Throws<InvalidDataException>(() => RequestMapper.BuildRateModel(dto, Model.Curve));
        }
        finally { File.Delete(file); }
    }
}

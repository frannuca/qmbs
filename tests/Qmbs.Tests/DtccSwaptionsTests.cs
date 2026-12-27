using System.IO.Compression;
using Qmbs.Data.Sources;
using Qmbs.Requests;

namespace Qmbs.Tests;

public class DtccSwaptionsTests
{
    private static readonly DateOnly Day = new(2026, 12, 24);
    private const string Header = "Dissemination Identifier,Original Dissemination Identifier,Action type,Event type,Execution Timestamp,UPI FISN,Package indicator,Non-standardized term indicator,Option Premium Currency,Notional currency-Leg 1,Strike price notation,First exercise date,Expiration Date,Maturity date of the underlier,Strike Price,Notional amount-Leg 1,Option Premium Amount,Platform identifier,Fixed rate payment frequency period-Leg 1,Fixed rate payment frequency period multiplier-leg 1,Fixed rate payment frequency period-Leg 2,Fixed rate payment frequency period multiplier-leg 2";
    private const string Call = """1,,NEWT,TRAD,2026-12-24T14:00:00Z,NA/O Call Epn OIS USD,FALSE,FALSE,USD,USD,3,2027-01-25,2027-01-25,2037-01-27,0.05,"10,000,000","75,000",BILT,YEAR,1,,""";
    private static string Put => Call.Replace("1,,NEWT", "2,,NEWT").Replace("Call Epn", "P Epn").Replace("YEAR,1,,", ",,YEAR,1");

    private static byte[] Report(params string[] rows)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("CFTC_CUMULATIVE_RATES_2026_12_24.csv").Open()))
        {
            writer.WriteLine(Header);
            foreach (string row in rows) writer.WriteLine(row);
        }
        return buffer.ToArray();
    }

    [Fact]
    public void Paired_premiums_estimate_a_single_node_and_select_sigma_only()
    {
        var preview = DtccSwaptions.Read(Report(Call, Put), Day);
        var q = Assert.Single(preview.Surface.Quotes);
        Assert.Equal("32D", q.Expiry);
        Assert.Equal("10Y", q.Tenor);
        double annuity = Math.Pow(1.05, -32.0 / 365) * (1 - Math.Pow(1.05, -10)) / .05;
        Assert.Equal(75 / (annuity * Math.Sqrt(32.0 / 365 / (2 * Math.PI))), q.NormalVolBp, 8);
        Assert.Equal("sigma", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
        Assert.Equal("sigma", CalibrationPanels.FromSurface(preview.Surface, false).Mode);
        preview.Surface.Quotes.Add(new("1Y", "10Y", 80));
        Assert.Equal("kappaSigma", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
        preview.Surface.Quotes.AddRange([new("1Y", "5Y", 70), new("2Y", "5Y", 75), new("2Y", "10Y", 76)]);
        Assert.Equal("all", CalibrationPanels.FromSurface(preview.Surface, true).Mode);
    }

    [Fact]
    public void Unpaired_ambiguous_amended_and_wrong_day_trades_are_not_quotes()
    {
        foreach (var report in new[] { Report(Call), Report(Call, Put, Put),
            Report(Call, Put, Call.Replace("1,,NEWT", "3,2,CORR")),
            Report(Call, Put.Replace("75,000", "76,000")), Report(Call, Put.Replace("FALSE", "TRUE")),
            Report(Call, Put.Replace("10,000,000", "10,000,000+")), Report(Call, Put.Replace("24T", "23T")) })
            Assert.Throws<InvalidDataException>(() => DtccSwaptions.Read(report, Day));
        Assert.Throws<InvalidDataException>(() => DtccSwaptions.Read(Report(Call, Put), Day.AddDays(-1)));
    }
}

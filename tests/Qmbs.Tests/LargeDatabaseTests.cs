using System.IO.Compression;
using Qmbs.Data;
using Qmbs.Data.Analytics;
using Qmbs.Data.Storage;
using Qmbs.Desk;

namespace Qmbs.Tests;

/// <summary>The streaming and counting paths that keep the web page responsive on a database of hundreds of millions of rows.</summary>
public sealed class LargeDatabaseTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qmbs-large-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string DbPath => Path.Combine(_dir, "loans.db");

    /// <summary>Two Freddie loans (Mar–Oct 2020) plus two Ginnie Mae loans (Jul–Aug 2026) and the FRED sample.</summary>
    private LoanDatabase Seed()
    {
        string inputs = Directory.CreateDirectory(Path.Combine(_dir, "in")).FullName;
        var (orig, svcg) = LoanFiles.FreddieSample();
        using (var archive = ZipFile.Open(Path.Combine(inputs, "sample_2020.zip"), ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("sample_orig_2020.txt").Open())) w.Write(orig);
            using (var w = new StreamWriter(archive.CreateEntry("sample_svcg_2020.txt").Open())) w.Write(svcg);
        }
        GinnieFiles.Zip(inputs, 202607, GinnieFiles.File(202607, GinnieFiles.Loan("1", 202607, 297_000, 5), GinnieFiles.Loan("2", 202607, 196_000, 5)));
        GinnieFiles.Zip(inputs, 202608, GinnieFiles.File(202608, GinnieFiles.Loan("1", 202608, 297_000, 6, liquidated: true), GinnieFiles.Loan("2", 202608, 190_000, 6)));
        File.WriteAllText(Path.Combine(inputs, "fred.csv"), LoanFiles.FredCsv);
        var db = LoanDatabase.Open(DbPath);
        new LoanDataCollector(db).Import([inputs]);
        return db;
    }

    private static long MonthRows(LoanDatabase db)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM loan_month;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void StreamDeliversEveryLoanTogetherAndInPeriodOrder()
    {
        using var db = Seed();
        var seen = new List<LoanMonthPair>();
        var reports = new List<StreamProgress>();
        LoanMonthStream.Read(db, new CohortFilter(), seen.Add, reports.Add, progressInterval: TimeSpan.Zero);

        Assert.Equal(MonthRows(db), seen.Count);
        foreach (var loan in seen.GroupBy(r => r.LoanId))
        {
            var months = loan.ToList();
            // Contiguous in the stream, in period order, each row carrying the previous one.
            int first = seen.IndexOf(months[0]);
            Assert.Equal(months, seen.Skip(first).Take(months.Count));
            Assert.Null(months[0].Previous);
            for (int i = 1; i < months.Count; i++)
            {
                Assert.True(months[i].Period > months[i - 1].Period);
                Assert.Equal(months[i - 1].Period, months[i].Previous!.Value.Period);
            }
        }
        var last = reports[^1];
        Assert.True(last.Finished);
        Assert.Equal((seen.Count, 4L), (last.Rows, last.Loans));
        Assert.Equal(Agencies.All.Count(a => a != Agencies.Fannie), seen.Select(r => r.LoanId[..3]).Distinct().Count());
    }

    [Fact]
    public void ChunksFollowTheCohortsAgencyAndVintage()
    {
        using var db = Seed();
        var all = LoanMonthStream.Chunks(db, new CohortFilter());
        Assert.Contains((Agencies.Freddie, 202003), all);
        Assert.Contains((Agencies.Ginnie, 202602), all);
        Assert.Equal([(Agencies.Freddie, 202003)], LoanMonthStream.Chunks(db, new CohortFilter { Agency = "FRE", VintageFrom = 2020, VintageTo = 2020 }));
        Assert.Empty(LoanMonthStream.Chunks(db, new CohortFilter { Agency = "FNM" }));
    }

    [Fact]
    public void ProgressiveSpeedsEndWithTheSameAnswerAndCanBeStopped()
    {
        using var db = Seed();
        var partials = new List<IReadOnlyList<SpeedObservation>>();
        var full = PrepaymentSpeeds.Compute(db, new CohortFilter(), null, null, "MORTGAGE30US", (p, _) => partials.Add(p), CancellationToken.None, TimeSpan.Zero);
        Assert.Equal(PrepaymentSpeeds.Compute(db, new CohortFilter()), full);
        Assert.NotEmpty(partials);
        Assert.Equal(full, partials[^1]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            PrepaymentSpeeds.Compute(db, new CohortFilter(), null, null, "MORTGAGE30US", null, cts.Token));

        var stages = new List<string>();
        var study = LoanDataViews.Study(db, new CohortFilter { Agency = "FRE" }, null, null, null, null, stages.Add, CancellationToken.None);
        Assert.Equal(PrepaymentSpeeds.Compute(db, new CohortFilter { Agency = "FRE" }), study.Speeds);
        Assert.Single(stages);
    }

    [Fact]
    public void QuickSummaryEstimatesThenExactCountsAreCached()
    {
        using (var db = Seed())
        {
            var quick = DatabaseCounts.Quick(db, out bool exact);
            Assert.False(exact);
            Assert.Equal(2, quick.Loans); // Freddie origination rows; Ginnie loans are not in the import log
            Assert.Equal(16 + 4, quick.LoanMonths);
            Assert.Equal((202003, 202608), (quick.FirstPeriod!.Value, quick.LastPeriod!.Value));

            var steps = new List<string>();
            var counts = DatabaseCounts.CountExact(db, (_, step) => steps.Add(step));
            Assert.True(counts.Exact);
            Assert.Equal((4L, MonthRows(db)), (counts.Loans, counts.LoanMonths));
            Assert.Contains(steps, s => s.Contains("2020", StringComparison.Ordinal));
            Assert.Equal(500_000 + 300_000 * 2, counts.ByAgency.Sum(a => a.OriginalUpb), 6);
        }
        using (var db = LoanDatabase.Open(DbPath, readOnly: true))
        {
            var cached = DatabaseCounts.Quick(db, out bool exact);
            Assert.True(exact);
            Assert.Equal(4, cached.Loans);
            Assert.Equal(db.Summary().LoanMonths, cached.LoanMonths);
        }
        // A new import changes the signature: the cache no longer applies.
        using (var db = LoanDatabase.Open(DbPath))
        {
            db.LogImport("extra.txt", "FreddiePerformance", "abc", 0, 0);
            DatabaseCounts.Quick(db, out bool exact);
            Assert.False(exact);
        }
    }

    [Fact]
    public void CountingCanBeCancelled()
    {
        using var db = Seed();
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => DatabaseCounts.CountExact(db, (_, _) => cts.Cancel(), cts.Token));
        DatabaseCounts.Quick(db, out bool exact);
        Assert.False(exact);
    }
}

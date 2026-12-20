namespace Qmbs.Data.Sources;

/// <summary>Where an agency publishes its loan-level data and how it reaches the database.</summary>
/// <param name="Agency">Agency code (<see cref="Agencies"/>).</param>
/// <param name="Dataset">Published dataset name.</param>
/// <param name="DownloadPage">Page where a signed-in user downloads the files.</param>
/// <param name="Files">The files to download, as named by the agency.</param>
/// <param name="Access">How access works.</param>
/// <param name="AutomaticDownload">True when qmbs can download the files itself (with the user's credentials).</param>
public sealed record AgencySource(string Agency, string Dataset, string DownloadPage, string Files, string Access, bool AutomaticDownload);

/// <summary>
/// The three agency loan-level datasets. All are free but require registration, and their terms forbid redistribution,
/// so the files are downloaded by the user (or, for Ginnie Mae, with the user's own profile) and kept out of git.
/// Freddie Mac (Clarity) and Fannie Mae (Data Dynamics) offer no download API: their files are downloaded in the
/// browser and then imported from the downloads folder.
/// </summary>
public static class AgencySources
{
    public static AgencySource Freddie { get; } = new(Agencies.Freddie,
        "Single-Family Loan-Level Dataset (standard, non-standard or 50k-loan sample)",
        "https://claritydownload.fmapps.freddiemac.com/CRT/#/sflld",
        "sample_YYYY.zip (sample_orig_YYYY.txt + sample_perf_YYYY.txt) or historical_data_YYYYQn.zip (orig_YYYYQn.txt + perf_YYYYQn.txt)",
        "Free registration with Freddie Mac Clarity; download in the browser, then import.",
        AutomaticDownload: false);

    public static AgencySource Fannie { get; } = new(Agencies.Fannie,
        "Single-Family Loan Performance Data (primary dataset, one file per acquisition quarter)",
        "https://datadynamics.fanniemae.com/data-dynamics/",
        "YYYYQn.zip (YYYYQn.csv)",
        "Free registration with Fannie Mae Data Dynamics; download in the browser, then import.",
        AutomaticDownload: false);

    public static AgencySource Ginnie { get; } = new(Agencies.Ginnie,
        "MBS single-family loan-level monthly portfolio disclosure, layout 2.0 (from July 2026)",
        "https://bulk.ginniemae.gov/",
        "llmon_YYYYMM.zip, one per month",
        "Free Disclosure Data Download account (ginniemae.gov/Pages/profile.aspx); qmbs downloads with your profile cookie (GMProfileInfo: e-mail and profile id).",
        AutomaticDownload: true);

    public static IReadOnlyList<AgencySource> All { get; } = [Freddie, Fannie, Ginnie];
}

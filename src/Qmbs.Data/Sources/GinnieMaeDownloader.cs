using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Qmbs.Data.Sources;

/// <summary>
/// The Ginnie Mae Disclosure Data Download profile that authorizes file downloads. Ginnie Mae's "Procedure for
/// Automating Downloads" identifies a signed-in user by the <c>GMProfileInfo</c> cookie, <c>e=EMAIL&amp;i=ID</c>; the
/// e-mail is the account's, the id is shown in that cookie after signing in at ginniemae.gov.
/// </summary>
public sealed partial record GinnieProfile(string Email, string ProfileId)
{
    public const string CookieName = "GMProfileInfo";

    /// <summary>Environment variable holding the profile as "email:id" or as the raw cookie value "e=email&amp;i=id".</summary>
    public const string EnvironmentVariable = "GINNIE_PROFILE";

    public string CookieValue => $"e={Email.Trim()}&i={ProfileId.Trim()}";

    /// <summary>Parses "email:id", "email id" or the cookie value "e=email&amp;i=id".</summary>
    public static GinnieProfile Parse(string text)
    {
        text = text.Trim();
        if (CookieForm().Match(text) is { Success: true } m) return Validate(new(m.Groups[1].Value, m.Groups[2].Value));
        var parts = text.Split([':', ' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2 ? Validate(new(parts[0], parts[1]))
            : throw new ArgumentException("Ginnie Mae profile must be 'email:id' or the GMProfileInfo cookie value 'e=email&i=id'.");
    }

    public static GinnieProfile? FromEnvironment() =>
        Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } v ? Parse(v) : null;

    private static GinnieProfile Validate(GinnieProfile p) =>
        p.Email.Contains('@', StringComparison.Ordinal) && !p.Email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ';' or '&') && p.ProfileId.Length > 0 && p.ProfileId.All(char.IsAsciiLetterOrDigit)
            ? p
            : throw new ArgumentException("Ginnie Mae profile needs the account e-mail and the profile id (letters and digits).");

    [GeneratedRegex(@"^(?:GMProfileInfo=)?e=([^&\s]+)&i=([A-Za-z0-9]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CookieForm();
}

/// <summary>One file fetched (or found already on disk) by <see cref="GinnieMaeDownloader"/>.</summary>
public sealed record DownloadedFile(string FileName, string Path, long Bytes, string Status);

/// <summary>
/// Downloads Ginnie Mae monthly loan-level files from bulk.ginniemae.gov into a folder, using the user's
/// <see cref="GinnieProfile"/>. Files already present are kept (Ginnie Mae does not revise a published month), and
/// partial downloads never replace a complete file.
/// </summary>
public sealed class GinnieMaeDownloader(HttpClient http, GinnieProfile profile)
{
    public const string BulkUrl = "https://bulk.ginniemae.gov/protectedfiledownload.aspx?dlfile=data_bulk/";

    /// <summary>First reporting period published in the pipe-delimited layout 2.0 that <see cref="GinnieMaeLoanLevel"/> reads.</summary>
    public const int FirstSupportedPeriod = 202607;

    public static string MonthlyFileName(int period) => $"llmon_{period.ToString(CultureInfo.InvariantCulture)}.zip";

    public static Uri FileUri(string fileName) => new(BulkUrl + Uri.EscapeDataString(fileName));

    public static HttpClient CreateHttpClient()
    {
        // Large monthly files: no overall timeout, the caller's cancellation token bounds the download.
        var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("qmbs-data-collector/1.0");
        return client;
    }

    /// <summary>Months <paramref name="from"/>..<paramref name="to"/> (yyyymm, inclusive) in order.</summary>
    public static IReadOnlyList<int> Months(int from, int to)
    {
        if (from < FirstSupportedPeriod)
            throw new ArgumentException($"Ginnie Mae loan-level files before {YearMonth.Format(FirstSupportedPeriod)} use the retired fixed-width layout, which qmbs does not read.");
        if (to < from) throw new ArgumentException($"End month {YearMonth.Format(to)} is before start month {YearMonth.Format(from)}.");
        var months = new List<int>();
        for (int p = from; p <= to; p = YearMonth.AddMonths(p, 1)) months.Add(p);
        return months;
    }

    /// <summary>Downloads the monthly portfolio files for <paramref name="months"/> into <paramref name="directory"/>.</summary>
    public async Task<IReadOnlyList<DownloadedFile>> DownloadMonthsAsync(IEnumerable<int> months, string directory, TextWriter? log = null,
        CancellationToken ct = default)
    {
        var results = new List<DownloadedFile>();
        foreach (int month in months)
            results.Add(await DownloadAsync(MonthlyFileName(month), directory, log, ct).ConfigureAwait(false));
        return results;
    }

    public async Task<DownloadedFile> DownloadAsync(string fileName, string directory, TextWriter? log = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        string target = System.IO.Path.Combine(directory, fileName);
        if (File.Exists(target) && new FileInfo(target).Length > 0)
        {
            log?.WriteLine($"  {fileName}: already downloaded");
            return new DownloadedFile(fileName, target, new FileInfo(target).Length, "already downloaded");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, FileUri(fileName));
        request.Headers.TryAddWithoutValidation("Cookie", $"{GinnieProfile.CookieName}={profile.CookieValue}");
        log?.WriteLine($"  {fileName}: downloading…");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            log?.WriteLine($"  {fileName}: not published");
            return new DownloadedFile(fileName, target, 0, "not published");
        }
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Ginnie Mae returned {(int)response.StatusCode} {response.ReasonPhrase} for {fileName}.", null, response.StatusCode);

        string partial = target + ".part";
        long bytes = 0;
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = File.Create(partial))
            {
                var buffer = new byte[1 << 20];
                int read;
                bool first = true;
                long nextReport = 256L << 20;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (first)
                    {
                        // A file the profile may not see comes back as the site's sign-in page, not as an error status.
                        if (read < 2 || buffer[0] != 'P' || buffer[1] != 'K')
                            throw new UnauthorizedAccessException(
                                $"Ginnie Mae answered {fileName} with a web page instead of the file: the profile (GMProfileInfo e-mail and id) was not accepted, " +
                                "or the file does not exist. Sign in at ginniemae.gov → Disclosure Data Download and check the cookie.");
                        first = false;
                    }
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    bytes += read;
                    if (bytes >= nextReport)
                    {
                        log?.WriteLine($"    {bytes >> 20:N0} MB");
                        nextReport += 256L << 20;
                    }
                }
                if (first) throw new InvalidDataException($"Ginnie Mae returned an empty response for {fileName}.");
            }
            File.Move(partial, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial)) TryDelete(partial);
        }
        log?.WriteLine($"  {fileName}: {bytes / 1048576.0:N1} MB");
        return new DownloadedFile(fileName, target, bytes, "downloaded");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}


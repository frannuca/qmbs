using System.IO.Compression;
using System.Net.Http.Headers;

namespace Qmbs.Data.Sources;

/// <summary>Operator-configured, exact HTTPS file URL. No invented agency APIs or browser-login automation.</summary>
public sealed record AgencyDownload(string Agency, string FileName, Uri Url, string? SecretEnvironment, string Auth = "none");

public static class ConfiguredAgencyDownloader
{
    public static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<string> DownloadAsync(HttpClient http, AgencyDownload item, string directory,
        TextWriter log, CancellationToken ct = default)
    {
        if (item.Agency is not ("FRE" or "FNM") || item.Url.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(item.Url.UserInfo) || item.FileName != Path.GetFileName(item.FileName) ||
            item.FileName.Contains('\\') || !item.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Configure an exact HTTPS agency ZIP URL and a safe ZIP filename.");
        using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
        var secret = item.SecretEnvironment is { Length: > 0 } env ? Environment.GetEnvironmentVariable(env) : null;
        if (item.Auth != "none" && string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Agency download credential is not configured on the server.");
        switch (item.Auth)
        {
            case "none": break;
            case "bearer": req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret); break;
            case "cookie": req.Headers.Add("Cookie", secret!); break;
            default: throw new ArgumentException("Unsupported agency authentication mode.");
        }
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, item.FileName);
        string partial = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            log.WriteLine($"Downloading {item.Agency}: {item.FileName}");
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Agency download returned HTTP {(int)response.StatusCode}; check authorization or obtain the file manually.");
            long bytes = 0, next = 16L << 20;
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(partial))
            {
                byte[] buffer = new byte[128 * 1024];
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    bytes += n;
                    if (bytes >= next) { log.WriteLine($"  {bytes:N0} bytes"); next = bytes + (16L << 20); }
                }
            }
            if (response.Content.Headers.ContentLength is long expected && bytes != expected)
                throw new InvalidDataException("Incomplete agency response.");
            using (var zip = ZipFile.OpenRead(partial))
            {
                if (!zip.Entries.Any(e => e.Length > 0 && LoanDataCollector.Classify(e.Name) is var k &&
                    (item.Agency == "FRE" ? k is LoanFileKind.FreddieOrigination or LoanFileKind.FreddiePerformance :
                     k == LoanFileKind.FannieMaePerformance)))
                    throw new InvalidDataException("ZIP does not contain a recognized file for the selected agency.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(partial, path, overwrite: true);
            log.WriteLine($"  {bytes:N0} bytes downloaded");
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException)
        {
            // Do not expose URLs (which may be signed), headers or credentials in the job log.
            throw new InvalidOperationException("Agency download connection failed.");
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
}

using System.Net.Http.Headers;
using Qmbs.Data.Storage;

namespace Qmbs.Data.Sources;

/// <summary>Authorized operator-supplied normalized JSON feed; not an unofficial PoolTalk API.</summary>
public static class SecurityFeed
{
    public static async Task<SecurityDisclosure> DownloadAsync(HttpClient http, string template, string cusip,
        string? secretEnvironment, string auth, TextWriter log, CancellationToken ct = default)
    {
        if (!SecurityDisclosures.ValidCusip(cusip) || !template.Contains("{cusip}", StringComparison.Ordinal) ||
            !Uri.TryCreate(template.Replace("{cusip}", Uri.EscapeDataString(cusip), StringComparison.Ordinal),
                UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0)
            throw new ArgumentException("Configure an exact authorized HTTPS security feed template containing {cusip}.");
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        string? secret = string.IsNullOrWhiteSpace(secretEnvironment) ? null : Environment.GetEnvironmentVariable(secretEnvironment);
        if (auth != "none" && string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Security feed credential missing on server.");
        switch (auth)
        {
            case "none": break;
            case "bearer": req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret); break;
            case "cookie": req.Headers.Add("Cookie", secret!); break;
            default: throw new ArgumentException("Unsupported authentication mode.");
        }
        try
        {
            log.WriteLine($"Requesting disclosure for {cusip}");
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Security feed returned HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > SecurityDisclosures.MaxBytes)
                throw new InvalidDataException("Disclosure exceeds 4 MiB.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var s = await SecurityDisclosures.ReadAsync(stream, ct);
            if (s.Cusip != cusip) throw new InvalidDataException("Response CUSIP does not match requested CUSIP.");
            log.WriteLine("Disclosure validated");
            return s;
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Security feed connection failed."); }
        catch (System.Text.Json.JsonException) { throw new InvalidDataException("Invalid normalized disclosure JSON."); }
    }
}

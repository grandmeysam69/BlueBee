using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BlueDrop;

internal static class InstallReporter
{
    public const string AppVersion = "1.0.0";

    // Google Apps Script Web App URL for anonymous first-run install count
    public const string InstallPingUrl =
        "https://script.google.com/macros/s/AKfycbx9lhLt_yDl5G0r0nMg-t-v8NnOzLMI4rw1_a30VeL3wQMF_YXfEbVLrZBmsMCTTC1MCQ/exec";

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static string GetOsLabel()
    {
        Version v = Environment.OSVersion.Version;
        string winVer = v.Major == 10 && v.Build >= 22000 ? "11" : v.Major.ToString();
        string arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        return $"Windows {winVer} ({arch})";
    }

    public static async Task<bool> SendInstallPingAsync(string installId, string? url = null, CancellationToken ct = default)
    {
        string targetUrl = string.IsNullOrWhiteSpace(url) ? InstallPingUrl : url.Trim();
        if (string.IsNullOrWhiteSpace(targetUrl) || string.IsNullOrWhiteSpace(installId))
        {
            return false;
        }

        try
        {
            var payload = new
            {
                install_id = installId.Trim(),
                version = AppVersion,
                os = GetOsLabel()
            };

            string json = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, targetUrl);
            req.Headers.UserAgent.ParseAdd($"BlueBee/{AppVersion}");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            string body = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            return body.Equals("ok", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

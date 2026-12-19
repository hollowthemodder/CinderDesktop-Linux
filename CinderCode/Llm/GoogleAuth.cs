using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentCode.Llm;

/// <summary>Google OAuth 2.0 (PKCE loopback) + token refresh + gcloud ADC import for Google Gemini.</summary>
public static class GoogleAuth
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    const string Scopes =
        "openid email https://www.googleapis.com/auth/generative-language.retriever https://www.googleapis.com/auth/cloud-platform";

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task SignInAsync(ProviderProfile p, string clientId, string clientSecret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new Exception("Enter your Google OAuth Client ID first.");

        int port = FreePort();
        string redirectUri = $"http://127.0.0.1:{port}/";
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var authUrl = "https://accounts.google.com/o/oauth2/v2/auth"
            + "?client_id=" + Uri.EscapeDataString(clientId.Trim())
            + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
            + "&response_type=code"
            + "&scope=" + Uri.EscapeDataString(Scopes)
            + "&code_challenge=" + Uri.EscapeDataString(challenge)
            + "&code_challenge_method=S256"
            + "&access_type=offline"
            + "&prompt=consent"
            + "&state=" + Uri.EscapeDataString(state);

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        HttpListenerContext ctx;
        using (ct.Register(() => { try { listener.Stop(); } catch { } }))
        {
            ctx = await listener.GetContextAsync();
        }

        var qs = ctx.Request.QueryString;
        var err = qs["error"];
        var code = qs["code"];
        var gotState = qs["state"];

        byte[] html = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(err)
            ? "<html><body style='background:#191919;color:#e6e6e6;font-family:Segoe UI,sans-serif;padding:40px;text-align:center'><h2>Connected to Cinder Code</h2><p>You can close this browser tab and return to the app.</p></body></html>"
            : $"<html><body style='background:#191919;color:#e5706b;font-family:Segoe UI,sans-serif;padding:40px;text-align:center'><h2>Sign-in failed</h2><p>{WebUtility.HtmlEncode(err)}</p></body></html>");
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = html.Length;
        await ctx.Response.OutputStream.WriteAsync(html, ct);
        ctx.Response.Close();

        if (!string.IsNullOrEmpty(err)) throw new Exception("Google sign-in returned: " + err);
        if (gotState != state || string.IsNullOrEmpty(code)) throw new Exception("Invalid OAuth callback state.");

        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId.Trim(),
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrWhiteSpace(clientSecret))
            form["client_secret"] = clientSecret.Trim();

        using var tokResp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        var tokBody = await tokResp.Content.ReadAsStringAsync(ct);
        if (!tokResp.IsSuccessStatusCode)
            throw new Exception($"Token exchange failed ({(int)tokResp.StatusCode}): {tokBody}");

        var tok = JsonNode.Parse(tokBody);
        p.UseGoogleOAuth = true;
        p.GoogleClientId = clientId.Trim();
        p.GoogleClientSecret = clientSecret?.Trim() ?? "";
        p.GoogleAccessToken = tok?["access_token"]?.ToString() ?? "";
        if (tok?["refresh_token"]?.ToString() is { Length: > 0 } rt)
            p.GoogleRefreshToken = rt;
        int exp = (int?)tok?["expires_in"] ?? 3600;
        p.GoogleTokenExpiryUtc = DateTime.UtcNow.AddSeconds(exp);
        p.GoogleEmail = await FetchEmailAsync(p.GoogleAccessToken, ct);
    }

    public static async Task<string> ResolveBearerTokenAsync(ProviderProfile p, CancellationToken ct)
    {
        if (!p.UseGoogleOAuth) return p.ApiKey ?? "";
        if (!string.IsNullOrEmpty(p.GoogleAccessToken) && p.GoogleTokenExpiryUtc > DateTime.UtcNow.AddMinutes(2))
            return p.GoogleAccessToken;

        if (string.IsNullOrWhiteSpace(p.GoogleRefreshToken) || string.IsNullOrWhiteSpace(p.GoogleClientId))
            return p.GoogleAccessToken ?? "";

        var form = new Dictionary<string, string>
        {
            ["client_id"] = p.GoogleClientId,
            ["refresh_token"] = p.GoogleRefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(p.GoogleClientSecret))
            form["client_secret"] = p.GoogleClientSecret;

        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"Google OAuth refresh failed ({(int)resp.StatusCode}): {text}");

        var tok = JsonNode.Parse(text);
        p.GoogleAccessToken = tok?["access_token"]?.ToString() ?? "";
        int exp = (int?)tok?["expires_in"] ?? 3600;
        p.GoogleTokenExpiryUtc = DateTime.UtcNow.AddSeconds(exp);
        if (string.IsNullOrEmpty(p.GoogleEmail) && !string.IsNullOrEmpty(p.GoogleAccessToken))
            p.GoogleEmail = await FetchEmailAsync(p.GoogleAccessToken, ct);
        return p.GoogleAccessToken;
    }

    public static bool TryImportGcloudAdc(ProviderProfile p, out string message)
    {
        var adcPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "gcloud", "application_default_credentials.json");
        if (!File.Exists(adcPath))
        {
            message = "No gcloud ADC file found. Run: gcloud auth application-default login";
            return false;
        }
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(adcPath));
            var cid = node?["client_id"]?.ToString();
            var csec = node?["client_secret"]?.ToString();
            var rt = node?["refresh_token"]?.ToString();
            var qp = node?["quota_project_id"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(cid) || string.IsNullOrWhiteSpace(rt))
            {
                message = "ADC file did not contain user OAuth credentials.";
                return false;
            }
            p.UseGoogleOAuth = true;
            p.GoogleClientId = cid;
            p.GoogleClientSecret = csec ?? "";
            p.GoogleRefreshToken = rt;
            p.GoogleAccessToken = "";
            p.GoogleTokenExpiryUtc = DateTime.MinValue;
            if (!string.IsNullOrWhiteSpace(qp)) p.GoogleProjectId = qp;
            p.GoogleEmail = "gcloud ADC" + (!string.IsNullOrWhiteSpace(qp) ? $" ({qp})" : "");
            message = "Imported gcloud Application Default Credentials.";
            return true;
        }
        catch (Exception ex)
        {
            message = "Failed reading ADC: " + ex.Message;
            return false;
        }
    }

    public static void Disconnect(ProviderProfile p)
    {
        p.UseGoogleOAuth = false;
        p.GoogleAccessToken = "";
        p.GoogleRefreshToken = "";
        p.GoogleTokenExpiryUtc = DateTime.MinValue;
        p.GoogleEmail = "";
    }

    static async Task<string> FetchEmailAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return "Google Account";
            var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            return node?["email"]?.ToString() ?? "Google Account";
        }
        catch { return "Google Account"; }
    }
}

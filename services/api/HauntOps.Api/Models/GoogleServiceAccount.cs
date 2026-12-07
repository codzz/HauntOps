using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HauntOps.Api.Models;

/// <summary>
/// A Google service account key, for Vertex AI: a JWT signed with its RSA key (RS256) is exchanged for an access token
/// (RFC 7523). The worker's models/google.py does the same. Messages never contain the key.
/// </summary>
public sealed record GoogleServiceAccount(string ProjectId, string ClientEmail, string PrivateKey, string? PrivateKeyId, string TokenUri)
{
    public const string Scope = "https://www.googleapis.com/auth/cloud-platform";

    /// <summary>The account, or the reason it cannot be used.</summary>
    public static (GoogleServiceAccount? Account, string? Error) Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, "Paste the Google service account key (JSON).");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "The Vertex AI key must be a Google service account key (JSON).");
            string? Field(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var missing = new[] { "project_id", "client_email", "private_key" }.Where(f => string.IsNullOrEmpty(Field(f))).ToList();
            if (missing.Count > 0) return (null, $"The service account key has no {string.Join(", ", missing)}.");
            var tokenUri = Field("token_uri") ?? "https://oauth2.googleapis.com/token";
            if (!Uri.TryCreate(tokenUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host))
                return (null, "The service account key's token_uri must be an https address.");
            var account = new GoogleServiceAccount(Field("project_id")!, Field("client_email")!, Field("private_key")!, Field("private_key_id"), tokenUri);
            using var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(account.PrivateKey);
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                return (null, "The service account's private key cannot be read.");
            }
            return (account, null);
        }
        catch (JsonException)
        {
            return (null, "The Vertex AI key must be a Google service account key (JSON).");
        }
    }

    public string Assertion(DateTimeOffset now)
    {
        var header = new Dictionary<string, string> { ["alg"] = "RS256", ["typ"] = "JWT" };
        if (!string.IsNullOrEmpty(PrivateKeyId)) header["kid"] = PrivateKeyId;
        var iat = now.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object> { ["iss"] = ClientEmail, ["scope"] = Scope, ["aud"] = TokenUri, ["iat"] = iat, ["exp"] = iat + 3600 };
        var input = $"{B64(JsonSerializer.SerializeToUtf8Bytes(header))}.{B64(JsonSerializer.SerializeToUtf8Bytes(claims))}";
        using var rsa = RSA.Create();
        rsa.ImportFromPem(PrivateKey);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{input}.{B64(signature)}";
    }

    /// <summary>An access token, or the reason there is none.</summary>
    public async Task<(string? Token, string? Error)> AccessTokenAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.PostAsync(TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = Assertion(DateTimeOffset.UtcNow)
        }), ct);
        if (!response.IsSuccessStatusCode)
            return (null, $"Google refused an access token for the service account (HTTP {(int)response.StatusCode}). Check that the key is active.");
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("access_token", out var t) && t.GetString() is { Length: > 0 } token
                ? (token, null) : (null, "Google's token endpoint returned no access token.");
        }
        catch (JsonException)
        {
            return (null, "Google's token endpoint returned no access token.");
        }
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

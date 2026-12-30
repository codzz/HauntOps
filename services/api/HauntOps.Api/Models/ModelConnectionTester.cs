using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;

namespace HauntOps.Api.Models;

public record ModelTestResult(IntegrationStatus Status, string Message);

/// <summary>
/// Sends one small request to the configured model, shaped like the worker's own calls (same endpoint, headers and JSON
/// output request), so a passing test means investigations can use the model. The API key is never part of a result;
/// provider error messages are redacted and shortened before they are shown.
/// </summary>
public sealed class ModelConnectionTester(IHttpClientFactory httpFactory)
{
    public const string HttpClientName = "models";
    private const string System = "You are a connection test for HauntOps. Reply with a JSON object only.";
    private const string User = "Reply with exactly this JSON object: {\"ok\": true}";

    public async Task<ModelTestResult> TestAsync(IModelTarget s, string? apiKey, CancellationToken ct)
    {
        var client = httpFactory.CreateClient(HttpClientName);
        var watch = Stopwatch.StartNew();
        try
        {
            // Vertex AI: the key is a service account, exchanged for an access token first.
            string? bearer = null;
            string? project = null;
            if (s.Provider == ModelRequests.Vertex)
            {
                var (account, error) = GoogleServiceAccount.Parse(apiKey);
                if (account is null) return new(IntegrationStatus.Failed, error!);
                (bearer, error) = await account.AccessTokenAsync(client, ct);
                if (bearer is null) return new(IntegrationStatus.Failed, error!);
                project = account.ProjectId;
            }
            var target = new ModelRequests.Target(s, s.Provider == ModelRequests.Vertex ? bearer : apiKey, project);
            var (response, body) = await SendAsync(client, target, ModelRequests.Options.Default, ct);
            if (response.StatusCode == HttpStatusCode.BadRequest && ModelRequests.RetriesOptions(s.Provider) && ModelRequests.RetryOptions(body) is { } retry)
                (response, body) = await SendAsync(client, target, retry, ct);
            using (response)
            {
                if (!response.IsSuccessStatusCode) return Failure(response.StatusCode, body, apiKey);
                var content = ModelRequests.ContentOf(s.Provider, body);
                if (content is null) return new(IntegrationStatus.Failed, "The model answered, but the reply had no message text.");
                if (!ModelRequests.IsJsonObject(content))
                    return new(IntegrationStatus.Failed, "The model answered, but not with a JSON object. Investigations need JSON output; choose a model that supports it.");
                return new(IntegrationStatus.Connected, $"{s.Model} answered with valid JSON in {watch.ElapsedMilliseconds} ms.");
            }
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(IntegrationStatus.Failed, "The model did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            return new(IntegrationStatus.Failed, $"The model endpoint could not be reached ({ex.HttpRequestError}).");
        }
    }

    private static async Task<(HttpResponseMessage, string)> SendAsync(HttpClient client, ModelRequests.Target target,
        ModelRequests.Options options, CancellationToken ct)
    {
        using var request = ModelRequests.Build(target, System, User, 50, options);
        var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return (response, body.Length > 20_000 ? body[..20_000] : body);
    }

    private static ModelTestResult Failure(HttpStatusCode status, string body, string? apiKey)
    {
        var detail = ModelRequests.ErrorMessage(body, apiKey) is { } m ? $" The provider said: {m}" : "";
        var message = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"The provider rejected the API key (HTTP {(int)status}).",
            HttpStatusCode.NotFound => "The endpoint or the model was not found (HTTP 404). Check the endpoint URL and the model name.",
            HttpStatusCode.TooManyRequests => "The provider is rate limiting this key or its quota is used up (HTTP 429).",
            _ => $"The model endpoint answered HTTP {(int)status}."
        };
        return new(IntegrationStatus.Failed, message + detail);
    }
}

/// <summary>Request and response shapes per provider. The worker's adapters (models/provider.py) follow the same rules.</summary>
public static class ModelRequests
{
    public const string OpenAiCompatible = "openai-compatible";
    public const string Anthropic = "anthropic";
    public const string AzureOpenAi = "azure-openai";
    public const string Bedrock = "bedrock";
    public const string Vertex = "vertex";
    public const string DefaultVertexRegion = "us-central1";
    public static readonly string[] Providers = [OpenAiCompatible, Anthropic, AzureOpenAi, Bedrock, Vertex];

    /// <summary>What a request needs: the model, the credential to send (a key, or Vertex's access token) and Vertex's project.</summary>
    public sealed record Target(IModelTarget Model, string? Credential, string? VertexProject = null);

    /// <summary>Only OpenAI-style APIs get the second attempt for models that refuse max_tokens or a temperature.</summary>
    public static bool RetriesOptions(string provider) => provider is OpenAiCompatible or AzureOpenAi;

    /// <summary>Bedrock and Vertex endpoints are a region code (eu-west-1, europe-west4) or a full https address.</summary>
    public static bool IsRegion(string value) => value.Length <= MaxRegionLength && Region.IsMatch(value);

    // A region becomes part of a host name, where one label has at most 63 characters.
    private const int MaxRegionLength = 63;
    // An administrator types the value, so matching takes linear time whatever it is.
    private static readonly Regex Region = new(@"^[a-z]{2,}(-[a-z0-9]+)+\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    public const string DefaultOpenAiEndpoint = "https://api.openai.com/v1";
    public const string DefaultAnthropicEndpoint = "https://api.anthropic.com";

    /// <summary>Newer reasoning models refuse max_tokens and a fixed temperature; the second attempt adapts.</summary>
    public sealed record Options(bool MaxCompletionTokens, bool OmitTemperature)
    {
        public static readonly Options Default = new(false, false);
    }

    public static Options? RetryOptions(string body)
    {
        var text = body.ToLowerInvariant();
        var tokens = text.Contains("max_tokens") && (text.Contains("unsupported") || text.Contains("max_completion_tokens"));
        var temperature = text.Contains("temperature") && text.Contains("unsupported");
        return tokens || temperature ? new Options(tokens, temperature) : null;
    }

    public static string EndpointOf(IModelTarget s) => (s.Provider switch
    {
        Anthropic => string.IsNullOrWhiteSpace(s.Endpoint) ? DefaultAnthropicEndpoint : s.Endpoint,
        AzureOpenAi => s.Endpoint ?? "",
        Bedrock => s.Endpoint is { } e && IsRegion(e) ? $"https://bedrock-runtime.{e}.amazonaws.com" : s.Endpoint ?? "",
        Vertex => s.Endpoint is { } v && !IsRegion(v) ? v : $"https://{RegionOf(s)}-aiplatform.googleapis.com",
        _ => string.IsNullOrWhiteSpace(s.Endpoint) ? DefaultOpenAiEndpoint : s.Endpoint
    }).TrimEnd('/');

    /// <summary>
    /// Whether a stored key may be used after an edit: only for the server it was entered for. Several services share the
    /// OpenAI-compatible provider, so the provider alone does not tell. Bedrock and Vertex regions are one service.
    /// </summary>
    public static bool SameServer(IModelTarget stored, string provider, string? endpoint)
    {
        if (stored.Provider != provider) return false;
        if (provider is Bedrock or Vertex && IsRegionOrDefault(stored.Endpoint) && IsRegionOrDefault(endpoint)) return true;
        return Uri.TryCreate(EndpointOf(stored), UriKind.Absolute, out var before)
            && Uri.TryCreate(EndpointOf(new ModelProfile { Provider = provider, Endpoint = endpoint }), UriKind.Absolute, out var after)
            && before.GetLeftPart(UriPartial.Authority) == after.GetLeftPart(UriPartial.Authority);
    }

    private static bool IsRegionOrDefault(string? endpoint) => string.IsNullOrWhiteSpace(endpoint) || IsRegion(endpoint);

    private static string RegionOf(IModelTarget s) => s.Endpoint is { } e && IsRegion(e) ? e : DefaultVertexRegion;

    public static HttpRequestMessage Build(Target target, string system, string user, int maxTokens, Options options)
    {
        var s = target.Model;
        var key = target.Credential;
        var endpoint = EndpointOf(s);
        HttpRequestMessage request;
        object body;
        if (s.Provider == Bedrock)
        {
            request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/model/{Uri.EscapeDataString(s.Model)}/converse");
            request.Headers.Authorization = new("Bearer", key ?? "");
            body = new
            {
                system = new[] { new { text = system } },
                messages = new[] { new { role = "user", content = new[] { new { text = user } } } },
                inferenceConfig = new { maxTokens, temperature = 0 }
            };
        }
        else if (s.Provider == Vertex)
        {
            request = new HttpRequestMessage(HttpMethod.Post,
                $"{endpoint}/v1/projects/{Uri.EscapeDataString(target.VertexProject ?? "")}/locations/{Uri.EscapeDataString(RegionOf(s))}" +
                $"/publishers/google/models/{Uri.EscapeDataString(s.Model)}:generateContent");
            request.Headers.Authorization = new("Bearer", key ?? "");
            body = new
            {
                systemInstruction = new { parts = new[] { new { text = system } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
                generationConfig = new { temperature = 0, maxOutputTokens = maxTokens, responseMimeType = "application/json" }
            };
        }
        else if (s.Provider == Anthropic)
        {
            request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/v1/messages");
            request.Headers.Add("x-api-key", key ?? "");
            request.Headers.Add("anthropic-version", "2023-06-01");
            body = new { model = s.Model, max_tokens = maxTokens, system, messages = new[] { new { role = "user", content = user } } };
        }
        else
        {
            var url = s.Provider == AzureOpenAi
                ? $"{endpoint}/openai/deployments/{Uri.EscapeDataString(s.Model)}/chat/completions?api-version={Uri.EscapeDataString(s.ApiVersion ?? "")}"
                : $"{endpoint}/chat/completions";
            request = new HttpRequestMessage(HttpMethod.Post, url);
            if (s.Provider == AzureOpenAi) request.Headers.Add("api-key", key ?? "");
            else if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new("Bearer", key);
            var messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } };
            var b = new Dictionary<string, object> { ["messages"] = messages, ["response_format"] = new { type = "json_object" } };
            if (s.Provider != AzureOpenAi) b["model"] = s.Model;
            b[options.MaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = maxTokens;
            if (!options.OmitTemperature) b["temperature"] = 0;
            body = b;
        }
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return request;
    }

    public static string? ContentOf(string provider, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (provider == Bedrock)
            {
                var text = string.Concat(doc.RootElement.GetProperty("output").GetProperty("message").GetProperty("content").EnumerateArray()
                    .Where(b => b.TryGetProperty("text", out _)).Select(b => b.GetProperty("text").GetString()));
                return text.Length == 0 ? null : text;
            }
            if (provider == Vertex)
            {
                var text = string.Concat(doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts").EnumerateArray()
                    .Where(p => p.TryGetProperty("text", out _)).Select(p => p.GetProperty("text").GetString()));
                return text.Length == 0 ? null : text;
            }
            if (provider == Anthropic)
            {
                if (!doc.RootElement.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) return null;
                var text = string.Concat(blocks.EnumerateArray()
                    .Where(b => b.TryGetProperty("type", out var t) && t.GetString() == "text" && b.TryGetProperty("text", out _))
                    .Select(b => b.GetProperty("text").GetString()));
                return text.Length == 0 ? null : text;
            }
            return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Models without a JSON mode often wrap the object in a Markdown code fence; that still counts.</summary>
    public static string StripFence(string content)
    {
        var t = content.Trim();
        if (!t.StartsWith("```", StringComparison.Ordinal)) return t;
        var firstLine = t.IndexOf('\n');
        var end = t.LastIndexOf("```", StringComparison.Ordinal);
        return firstLine > 0 && end > firstLine ? t[(firstLine + 1)..end].Trim() : t;
    }

    public static bool IsJsonObject(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(StripFence(content));
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The provider's own error text, shortened. Providers sometimes echo the key back ("Incorrect API key provided: ..."),
    /// so the known key is removed first, then anything else that looks like a secret.
    /// </summary>
    public static string? ErrorMessage(string body, string? apiKey = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? message = null;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                message = error.ValueKind == JsonValueKind.String ? error.GetString()
                    : error.TryGetProperty("message", out var m) ? m.GetString() : null;
            if (string.IsNullOrWhiteSpace(message)) return null;
            if (!string.IsNullOrEmpty(apiKey)) message = message.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal);
            var safe = SecretRedactor.Redact(message.ReplaceLineEndings(" "));
            return safe.Length > 200 ? safe[..200] + "…" : safe;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

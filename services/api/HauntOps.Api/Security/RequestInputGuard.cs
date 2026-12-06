using Microsoft.AspNetCore.Http.Metadata;

namespace HauntOps.Api.Security;

/// <summary>
/// PostgreSQL text cannot hold NUL (U+0000), so a NUL in any value used to reach the database as a server error.
/// This refuses such requests up front with 400: a NUL in the query string, or a JSON body that contains the escape
/// "\u0000". An escaped backslash before it ("\\u0000") is ordinary text and passes. Raw NUL bytes are not valid
/// JSON and are refused by each endpoint's parser.
/// A body whose declared length is over the endpoint's limit gets 413 before anything reads it.
/// </summary>
public static class RequestInputGuard
{
    public const string Message = "Text must not contain NUL (U+0000) characters.";
    private static readonly byte[] Escape = "\\u0000"u8.ToArray();

    public static IApplicationBuilder UseRequestInputGuard(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var limit = http.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize ?? Program.MaxDefaultBodyBytes;
        if (http.Request.ContentLength > limit)
        {
            await Results.Problem($"The request body is larger than this endpoint accepts ({limit} bytes).",
                statusCode: StatusCodes.Status413PayloadTooLarge).ExecuteAsync(http);
            return;
        }
        if (QueryHasNul(http.Request) || (IsJson(http.Request) && await BodyHasNulAsync(http.Request, http.RequestAborted)))
        {
            await Results.Problem(Message, statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(http);
            return;
        }
        await next();
    });

    private static bool QueryHasNul(HttpRequest request) =>
        request.Query.Any(q => q.Key.Contains('\0') || q.Value.Any(v => v?.Contains('\0') == true));

    private static bool IsJson(HttpRequest request) =>
        request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true && request.ContentLength != 0;

    private static async Task<bool> BodyHasNulAsync(HttpRequest request, CancellationToken ct)
    {
        // Buffered so the endpoint, and webhook signature checks, still read the exact bytes that were sent.
        // The endpoint's body size limit applies to this read, because routing has already selected the endpoint.
        request.EnableBuffering();
        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy, ct);
        request.Body.Position = 0;
        return ContainsNulEscape(copy.GetBuffer().AsSpan(0, (int)copy.Length));
    }

    /// <summary>True when the bytes hold "\u0000" preceded by an even number of backslashes.</summary>
    public static bool ContainsNulEscape(ReadOnlySpan<byte> body)
    {
        var offset = 0;
        while (true)
        {
            var at = body[offset..].IndexOf(Escape);
            if (at < 0) return false;
            var index = offset + at;
            var backslashes = 0;
            for (var i = index - 1; i >= 0 && body[i] == (byte)'\\'; i--) backslashes++;
            if (backslashes % 2 == 0) return true;
            offset = index + 1;
        }
    }
}

namespace HauntOps.Api.Security;

/// <summary>Response headers for every API answer, and a cross-site request check for cookie sessions.</summary>
public static class HttpHardening
{
    public const string SessionCookie = "hauntops.auth";

    private static readonly HashSet<string> Unsafe = new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    public static IApplicationBuilder UseHttpHardening(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var headers = http.Response.Headers;
        // The API only returns JSON and Markdown downloads: nothing in a response may run, be framed or sniffed.
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        http.Response.OnStarting(() =>
        {
            // Project data must not be kept by shared caches or the browser's back/forward cache.
            if (!http.Response.Headers.ContainsKey("Cache-Control")) http.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });

        if (IsCrossSiteWithSession(http.Request))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await Results.Problem("Cross-site requests cannot use a HauntOps session.", statusCode: StatusCodes.Status403Forbidden)
                .ExecuteAsync(http);
            return;
        }
        await next();
    });

    /// <summary>
    /// Fetch Metadata check against cross-site request forgery. A state-changing request that carries the session cookie
    /// is refused when the browser says it came from another site (including another port on the same host, which
    /// SameSite=Lax treats as the same site). Clients that send no Sec-Fetch-Site header, such as exporters and scripts
    /// using project tokens, are not affected; older browsers still get SameSite=Lax.
    /// </summary>
    public static bool IsCrossSiteWithSession(HttpRequest request) =>
        Unsafe.Contains(request.Method) &&
        request.Cookies.ContainsKey(SessionCookie) &&
        request.Headers["Sec-Fetch-Site"].ToString().ToLowerInvariant() is "cross-site" or "same-site";
}

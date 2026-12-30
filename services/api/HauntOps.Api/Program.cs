using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using HauntOps.Api.Admin;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Detection;
using HauntOps.Api.Exports;
using HauntOps.Api.Incidents;
using HauntOps.Api.Ingestion;
using HauntOps.Api.Integrations;
using HauntOps.Api.Models;
using HauntOps.Api.Notifications;
using HauntOps.Api.Investigations;
using HauntOps.Api.Logs;
using HauntOps.Api.Projects;
using HauntOps.Api.Realtime;
using HauntOps.Api.Search;
using HauntOps.Api.Security;
using HauntOps.Api.Seed;
using HauntOps.Domain;
using HauntOps.Infrastructure;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Default is not configured. Set ConnectionStrings__Default (see .env.example).");
var profile = (builder.Configuration["HAUNTOPS_PROFILE"] ?? "standard").Trim().ToLowerInvariant();

builder.Services.AddInfrastructure(connectionString);
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<DummyPassword>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<HauntOps.Api.Realtime.ConnectionRegistry>();
builder.Services.AddHostedService<HauntOps.Api.Investigations.AutoInvestigator>();
builder.Services.AddSignalR()
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<IEventBroadcaster, SignalREventBroadcaster>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<OutboxPublisher>();
builder.Services.AddSingleton<HauntOps.Api.Notifications.NotificationDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HauntOps.Api.Notifications.NotificationDispatcher>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxPublisher>());

// Integration credentials: AES-GCM with HAUNTOPS_ENCRYPTION_KEY. A malformed key stops startup here.
var protector = SecretProtector.FromConfiguration(builder.Configuration[SecretProtector.KeyVariable]);
builder.Services.AddSingleton(protector);
builder.Services.AddRequestDecompression();
// OpenAPI description of the API, generated from the endpoints (signed-in users only; see MapOpenApi below).
builder.Services.AddOpenApi();
builder.Services.AddScoped<ConnectionTester>();
builder.Services.AddSingleton<HauntOps.Api.Security.OutboundGuard>();
builder.Services.AddScoped<HauntOps.Api.Models.ModelConnectionTester>();
// Model connection tests: local models can take a while to load, so a longer timeout; no redirects.
builder.Services.AddHttpClient(HauntOps.Api.Models.ModelConnectionTester.HttpClientName, c =>
    {
        c.Timeout = TimeSpan.FromSeconds(60);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("HauntOps/0.1 (+self-hosted)");
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers(); // see the integrations client below
builder.Services.AddScoped<ActionExecutor>();
// Account emails (reset, invitation, email change), only when SMTP is configured (see .env.example).
var emailSettings = HauntOps.Api.Email.EmailSettings.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(emailSettings);
builder.Services.AddSingleton<HauntOps.Api.Email.IEmailSender, HauntOps.Api.Email.SmtpEmailSender>();
builder.Services.AddSingleton<PasswordResetQueue>();
builder.Services.AddHostedService<PasswordResetSender>();
// Outbound calls to integrations: short timeout and no redirects, so a provider cannot bounce a request elsewhere.
builder.Services.AddHttpClient(ConnectionTester.HttpClientName, c =>
    {
        c.Timeout = TimeSpan.FromSeconds(10);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("HauntOps/0.1 (+self-hosted)");
    })
    // Connection tests reach hosts that owners type in; every connection is checked against private addresses.
    .ConfigurePrimaryHttpMessageHandler(sp => HauntOps.Api.Security.OutboundGuard.CreateGuardedHandler(
        sp.GetRequiredService<HauntOps.Api.Security.OutboundGuard>().AllowsPrivate))
    // The built-in request log writes every address, and a Slack webhook's address is its secret. Removed here and not
    // with a log level, so no setting can turn it back on. Callers log their own failures.
    .RemoveAllLoggers();

// Endpoints that accept larger bodies (log ingestion, OTLP) raise this with their own RequestSizeLimit metadata.
builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = MaxDefaultBodyBytes;
});

// Failed sign-ins per account, whatever address they come from.
builder.Services.AddSingleton(new LoginThrottle(
    builder.Configuration.GetValue("RateLimit:LoginFailuresPerAccount", 10), TimeSpan.FromMinutes(15), TimeProvider.System));

// The API sees plain HTTP from the web proxy, so it cannot tell whether the browser used HTTPS.
// Set HAUNTOPS_SECURE_COOKIES=true whenever HauntOps is served over HTTPS.
var secureCookies = builder.Configuration.GetValue("HAUNTOPS_SECURE_COOKIES", false);

// Single sign-on with OpenID Connect, when configured (see .env.example and docs/accounts.md).
var oidcSettings = OidcSettings.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(oidcSettings);

var authentication = builder.Services
    // The session cookie, or a personal API key when the request sends "Bearer hok_…".
    .AddAuthentication(ApiKeyAuthentication.SelectorScheme)
    .AddApiKeys()
    .AddCookie(o =>
    {
        o.Cookie.Name = HttpHardening.SessionCookie;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
        // Ends sessions of deleted users and every other session after a password change.
        o.Events.OnValidatePrincipal = AuthEndpoints.ValidateSessionAsync;
        // This is an API: answer 401/403 instead of redirecting to a login page.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    })
    // Between a correct password and the authenticator code: five minutes, sent only to the sign-in path, and never
    // accepted as a session (it is not the default scheme).
    .AddCookie(MfaEndpoints.PendingScheme, o =>
    {
        o.Cookie.Name = MfaEndpoints.PendingCookie;
        o.Cookie.Path = MfaEndpoints.PendingPath;
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        o.SlidingExpiration = false;
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    });
if (oidcSettings.IsEnabled)
    authentication.AddOpenIdConnect(OidcSignIn.Scheme, o => OidcSignIn.Configure(o, oidcSettings, secureCookies));
builder.Services.AddAuthorization();

var authLimit = builder.Configuration.GetValue("RateLimit:AuthPerMinute", 30);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Reset emails: their own budget per client, so asking for them never blocks sign-in.
    var recoveryLimit = builder.Configuration.GetValue("RateLimit:RecoveryPerMinute", 10);
    o.AddPolicy("recovery", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = recoveryLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Log ingestion: callers use project tokens, which are checked inside the handler, so limit per project and client address.
    var ingestLimit = builder.Configuration.GetValue("RateLimit:IngestPerMinute", 60);
    o.AddPolicy("ingest", http => RateLimitPartition.GetFixedWindowLimiter(
        $"{http.Request.RouteValues["id"]}|{http.Connection.RemoteIpAddress}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = ingestLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Signed-in actions with side effects (jobs, credentials, outbound calls, approvals, users): limit per user.
    // Runs after authentication, so the user id is known.
    var actionsLimit = builder.Configuration.GetValue("RateLimit:ActionsPerMinute", 60);
    o.AddPolicy("actions", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? $"ip:{http.Connection.RemoteIpAddress}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = actionsLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Log searches can read many stored records: limit per user, apart from the budget for actions.
    var logSearchLimit = builder.Configuration.GetValue("RateLimit:LogSearchPerMinute", 60);
    o.AddPolicy("log-search", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? $"ip:{http.Connection.RemoteIpAddress}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = logSearchLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Exports read up to Exports:MaxRows rows each: limit per user (sessions and API keys alike).
    var exportsLimit = builder.Configuration.GetValue("RateLimit:ExportsPerMinute", 10);
    o.AddPolicy("exports", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? $"ip:{http.Connection.RemoteIpAddress}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = exportsLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // Alert webhook: anonymous until the signature is checked, so limit per project and per client address.
    var webhookLimit = builder.Configuration.GetValue("RateLimit:WebhookPerMinute", 30);
    o.AddPolicy("webhook", http => RateLimitPartition.GetFixedWindowLimiter(
        $"{http.Request.RouteValues["projectId"]}|{http.Connection.RemoteIpAddress}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = webhookLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// Browser requests arrive through the web container (and often an HTTPS proxy in front of it), so the client address
// comes from X-Forwarded-For: one hop, the value the outer proxy set, accepted only from loopback and private networks
// where the web container runs. Rate limits are then counted per real client. HAUNTOPS_TRUST_FORWARDED_FOR=false
// turns this off for installations where untrusted machines share those networks.
if (builder.Configuration.GetValue("HAUNTOPS_TRUST_FORWARDED_FOR", true))
{
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor;
        o.ForwardLimit = 1;
        o.KnownProxies.Clear();
        o.KnownIPNetworks.Clear();
        foreach (var network in new[] { "127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7" })
            o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });
}

var app = builder.Build();

if (!protector.IsConfigured) app.Logger.LogWarning("{Problem}", protector.Problem);
if (emailSettings.Problem is not null) app.Logger.LogWarning("{Problem}", emailSettings.Problem);
if (oidcSettings.Problem is not null) app.Logger.LogWarning("{Problem}", oidcSettings.Problem);

// The API owns the schema. Apply migrations at startup, waiting for the database to accept connections.
await ApplyMigrationsAsync(app);
await HauntOps.Api.Security.KeyRotation.RunAtStartupAsync(app);

if (profile == "demo")
{
    using var scope = app.Services.CreateScope();
    await DemoSeeder.SeedAsync(
        scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>(),
        scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(),
        app.Configuration["HAUNTOPS_DEMO_DIR"],
        app.Logger,
        CancellationToken.None);
    app.Logger.LogInformation("Demo profile: demo data seeded (labelled DEMO DATA).");

    // Benchmark incidents (benchmark/scenarios), only when a benchmark run asks for them. See benchmark/README.md.
    var benchmarkDirectory = app.Configuration["HAUNTOPS_BENCHMARK_DIR"];
    if (!string.IsNullOrWhiteSpace(benchmarkDirectory))
        await BenchmarkSeeder.SeedAsync(
            scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(),
            benchmarkDirectory, app.Logger, CancellationToken.None);
}

if (app.Configuration.GetValue("HAUNTOPS_TRUST_FORWARDED_FOR", true)) app.UseForwardedHeaders();
app.UseHttpHardening();
// A body over an endpoint's limit is the client's error (413), wherever the body is read.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = ex => ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError
});
// Collectors and SDKs compress request bodies (the OpenTelemetry Collector sends gzip by default). The decompressed size
// is still held to each endpoint's request size limit, so a small compressed body cannot expand without bound.
app.UseRequestDecompression();
app.UseRequestInputGuard();
app.UseAuthentication();
app.UseApiKeyRules();
app.UseMustChangePassword();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health", async (HauntOpsDbContext db, CancellationToken ct) =>
{
    var databaseUp = await db.Database.CanConnectAsync(ct);
    var body = new { status = databaseUp ? "healthy" : "unhealthy", database = databaseUp ? "up" : "down" };
    return databaseUp ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapAuthEndpoints(profile);
app.MapAccountEndpoints();
app.MapRecoveryEndpoints();
app.MapInvitationEndpoints();
app.MapEmailChangeEndpoints();
app.MapMfaEndpoints();
app.MapApiKeyEndpoints();
app.MapOidcEndpoints(oidcSettings);
app.MapMemberEndpoints();
app.MapServiceEndpoints();
app.MapOperationsEndpoints();
app.MapProjectAdminEndpoints();
app.MapProjectEndpoints();
app.MapDiscoveryEndpoints();
app.MapIncidentEndpoints();
app.MapCommentEndpoints();
app.MapInvestigationEndpoints();
app.MapEvidenceEndpoints();
app.MapTestRunEndpoints();
app.MapHypothesisEndpoints();
app.MapSearchEndpoints();
app.MapReportEndpoints();
app.MapLogEndpoints();
app.MapLogSearchEndpoints();
app.MapIntegrationEndpoints();
app.MapIngestionCredentialEndpoints();
app.MapAlertWebhookEndpoints();
app.MapAlertReceiverEndpoints();
app.MapModelEndpoints();
app.MapModelProfileEndpoints();
app.MapModelUsageEndpoints();
app.MapStatusEndpoints(profile);
// For people writing scripts and integrations: /api/openapi/v1.json. It describes the endpoints, never data.
app.MapOpenApi("/api/openapi/{documentName}.json").RequireAuthorization();
app.MapDetectionEndpoints();
app.MapDetectionReadEndpoints();
app.MapApprovalEndpoints();
app.MapAuditEndpoints();
app.MapExportEndpoints();
app.MapMetricsEndpoint();
app.MapNotificationEndpoints();
app.MapHub<InvestigationHub>(InvestigationHub.Path);

app.Run();

static async Task ApplyMigrationsAsync(WebApplication app)
{
    const int maxAttempts = 30;
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
            await db.Database.MigrateAsync();
            app.Logger.LogInformation("Database migrations applied.");
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts)
        {
            app.Logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

// Exposed so integration tests can host the API.
public partial class Program
{
    /// <summary>Request body limit for endpoints without their own (1 MiB).</summary>
    public const long MaxDefaultBodyBytes = 1024 * 1024;
}

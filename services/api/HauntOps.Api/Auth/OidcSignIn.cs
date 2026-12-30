using HauntOps.Api.Approvals;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

/// <summary>Single sign-on settings from the environment. On when an authority, a client id and HAUNTOPS_PUBLIC_URL are set.</summary>
public sealed record OidcSettings
{
    public string? Authority { get; init; }
    public string? ClientId { get; init; }
    public string? ClientSecret { get; init; }
    public string DisplayName { get; init; } = "single sign-on";
    public bool AutoCreate { get; init; }
    /// <summary>Email domains that may get an account automatically; empty means any (only with AutoCreate).</summary>
    public IReadOnlyList<string> AllowedDomains { get; init; } = [];
    public IReadOnlyList<string> Scopes { get; init; } = ["openid", "profile", "email"];
    public string? PublicUrl { get; init; }
    public string? Problem { get; init; }

    public bool IsEnabled => Problem is null && !string.IsNullOrEmpty(Authority) && !string.IsNullOrEmpty(ClientId) && !string.IsNullOrEmpty(PublicUrl);

    public string CallbackUrl => $"{PublicUrl!.TrimEnd('/')}{OidcSignIn.CallbackPath}";

    public static OidcSettings FromConfiguration(IConfiguration config)
    {
        var authority = config["HAUNTOPS_OIDC_AUTHORITY"]?.Trim();
        var clientId = config["HAUNTOPS_OIDC_CLIENT_ID"]?.Trim();
        var publicUrl = config["HAUNTOPS_PUBLIC_URL"]?.Trim();
        string? problem = null;
        if (!string.IsNullOrEmpty(authority))
        {
            if (!(Uri.TryCreate(authority, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
                problem = "HAUNTOPS_OIDC_AUTHORITY must be an https address; single sign-on is off.";
            else if (string.IsNullOrEmpty(clientId))
                problem = "HAUNTOPS_OIDC_CLIENT_ID is not set; single sign-on is off.";
            else if (!(Uri.TryCreate(publicUrl, UriKind.Absolute, out var pub) && pub.Scheme is "http" or "https"))
                problem = "Single sign-on needs HAUNTOPS_PUBLIC_URL (the address people use) for the callback; it is off.";
        }
        var scopes = (config["HAUNTOPS_OIDC_SCOPES"] ?? "openid profile email")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new OidcSettings
        {
            Authority = string.IsNullOrEmpty(authority) ? null : authority, ClientId = clientId,
            ClientSecret = config["HAUNTOPS_OIDC_CLIENT_SECRET"],
            DisplayName = string.IsNullOrWhiteSpace(config["HAUNTOPS_OIDC_DISPLAY_NAME"]) ? "single sign-on" : config["HAUNTOPS_OIDC_DISPLAY_NAME"]!.Trim(),
            AutoCreate = config.GetValue("HAUNTOPS_OIDC_AUTO_CREATE", false),
            AllowedDomains = (config["HAUNTOPS_OIDC_ALLOWED_DOMAINS"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => d.TrimStart('@').ToLowerInvariant()).ToList(),
            Scopes = scopes.Contains("openid") ? scopes : ["openid", .. scopes],
            PublicUrl = publicUrl, Problem = problem
        };
    }
}

/// <summary>What the identity provider says about the person, after the ID token was validated.</summary>
public sealed record OidcIdentity(string Issuer, string Subject, string? Email, bool EmailVerified, string? Name);

/// <summary>Turns a validated identity into a HauntOps user, and wires ASP.NET Core's OpenID Connect handler to the session cookie.</summary>
public static class OidcSignIn
{
    public const string Scheme = "oidc";
    public const string CallbackPath = "/api/v1/auth/oidc/callback";

    /// <summary>
    /// Finds the user by the provider's subject; otherwise links an existing account by email, but only when the provider
    /// says the email is verified; otherwise creates one when auto-create allows the domain. Refusals are short codes.
    /// </summary>
    public static async Task<(User? User, string? Refusal)> ResolveAsync(HauntOpsDbContext db, OidcIdentity identity, OidcSettings settings,
        CancellationToken ct)
    {
        var linked = await db.ExternalLogins.Where(l => l.Issuer == identity.Issuer && l.Subject == identity.Subject)
            .Select(l => l.UserId).FirstOrDefaultAsync(ct);
        if (linked != Guid.Empty)
        {
            var known = await db.Users.FirstOrDefaultAsync(u => u.Id == linked, ct);
            if (known is null) return (null, "no_account");
            return known.IsDisabled ? (null, "disabled") : (known, null);
        }

        var email = AccountRules.NormalizeEmail(identity.Email);
        if (email is null) return (null, "no_email");
        // Before the lookup, so an address the person does not own gets the same answer with or without an account.
        if (!identity.EmailVerified) return (null, "email_not_verified");
        var existing = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (existing is not null)
        {
            if (existing.Origin == DataOrigin.Demo) return (null, "no_account");
            if (existing.IsDisabled) return (null, "disabled");
            Link(db, identity, existing.Id);
            Audit.Record(db, null, null, "user.sso_linked", "user", existing.Id, new { existing.Email, identity.Issuer });
            return (existing, null);
        }

        if (!settings.AutoCreate) return (null, "no_account");
        var domain = email[(email.IndexOf('@') + 1)..];
        if (settings.AllowedDomains.Count > 0 && !settings.AllowedDomains.Contains(domain)) return (null, "domain_not_allowed");

        var name = string.IsNullOrWhiteSpace(identity.Name) ? email[..email.IndexOf('@')] : identity.Name.Trim();
        var user = new User
        {
            Id = Guid.NewGuid(), Email = email, DisplayName = name.Length > 200 ? name[..200] : name, PasswordHash = "",
            Origin = DataOrigin.Live, CreatedAt = DateTimeOffset.UtcNow
        };
        db.Users.Add(user);
        Link(db, identity, user.Id);
        Audit.Record(db, null, null, "user.created", "user", user.Id, new { user.Email, user.IsAdmin, via = "sso" });
        return (user, null);
    }

    private static void Link(HauntOpsDbContext db, OidcIdentity identity, Guid userId) =>
        db.ExternalLogins.Add(new ExternalLogin
        {
            Id = Guid.NewGuid(), Issuer = identity.Issuer, Subject = identity.Subject, UserId = userId, CreatedAt = DateTimeOffset.UtcNow
        });

    /// <summary>
    /// A path on this site, or "/" for anything else (another host, "//host", backslashes). Control characters are
    /// refused outright: browsers drop tabs and newlines from URLs, so "/&lt;tab&gt;/host" would become "//host". The
    /// checks also run on the normalised path, because dot segments turn "/.//host" into "//host".
    /// </summary>
    public static string SafePath(string? next)
    {
        if (string.IsNullOrEmpty(next) || next.Any(char.IsControl) || !next.StartsWith('/') || next.StartsWith("//", StringComparison.Ordinal) ||
            next.StartsWith("/\\", StringComparison.Ordinal))
            return "/";
        var origin = new Uri("https://hauntops.invalid");
        if (!Uri.TryCreate(origin, next, out var url) || url.Host != origin.Host) return "/";
        var path = url.AbsolutePath;
        if (path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("/\\", StringComparison.Ordinal) ||
            path.StartsWith("/login", StringComparison.OrdinalIgnoreCase))
            return "/";
        return path + url.Query + url.Fragment;
    }

    public static void Configure(OpenIdConnectOptions o, OidcSettings settings, bool secureCookies)
    {
        o.Authority = settings.Authority;
        o.ClientId = settings.ClientId;
        o.ClientSecret = string.IsNullOrEmpty(settings.ClientSecret) ? null : settings.ClientSecret;
        o.ResponseType = "code";
        o.ResponseMode = "query"; // a top-level GET back, so the Lax correlation cookies are sent
        o.UsePkce = true;
        o.CallbackPath = CallbackPath;
        o.MapInboundClaims = false;
        o.SaveTokens = false;
        o.GetClaimsFromUserInfoEndpoint = false;
        o.RequireHttpsMetadata = true;
        o.Scope.Clear();
        foreach (var scope in settings.Scopes) o.Scope.Add(scope);
        o.CorrelationCookie.SameSite = SameSiteMode.Lax;
        o.NonceCookie.SameSite = SameSiteMode.Lax;
        o.CorrelationCookie.SecurePolicy = o.NonceCookie.SecurePolicy =
            secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        o.SignInScheme = Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme;

        // The API sits behind the web app's proxy, so the address the provider calls back is built from HAUNTOPS_PUBLIC_URL.
        o.Events.OnRedirectToIdentityProvider = ctx =>
        {
            ctx.ProtocolMessage.RedirectUri = settings.CallbackUrl;
            return Task.CompletedTask;
        };
        o.Events.OnAuthorizationCodeReceived = ctx =>
        {
            if (ctx.TokenEndpointRequest is not null) ctx.TokenEndpointRequest.RedirectUri = settings.CallbackUrl;
            return Task.CompletedTask;
        };
        o.Events.OnTokenValidated = ctx => FinishAsync(ctx, settings);
        o.Events.OnRemoteFailure = ctx =>
        {
            ctx.Response.Redirect($"{settings.PublicUrl!.TrimEnd('/')}/login?sso=failed");
            ctx.HandleResponse();
            return Task.CompletedTask;
        };
    }

    private static async Task FinishAsync(TokenValidatedContext ctx, OidcSettings settings)
    {
        var principal = ctx.Principal!;
        var identity = new OidcIdentity(
            principal.FindFirst("iss")?.Value ?? settings.Authority!,
            principal.FindFirst("sub")?.Value ?? "",
            principal.FindFirst("email")?.Value,
            string.Equals(principal.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase),
            principal.FindFirst("name")?.Value);
        var db = ctx.HttpContext.RequestServices.GetRequiredService<HauntOpsDbContext>();
        var baseUrl = settings.PublicUrl!.TrimEnd('/');
        var (user, refusal) = string.IsNullOrEmpty(identity.Subject)
            ? (null, "no_subject")
            : await ResolveAsync(db, identity, settings, ctx.HttpContext.RequestAborted);
        if (user is null)
        {
            Audit.Record(db, null, null, "auth.sso_refused", "user", null, new { email = identity.Email, reason = refusal });
            await db.SaveChangesAsync(ctx.HttpContext.RequestAborted);
            ctx.Response.Redirect($"{baseUrl}/login?sso={refusal}");
        }
        else
        {
            Audit.Record(db, null, null, "auth.signed_in", "user", user.Id, new { user.Email, via = "sso" });
            await db.SaveChangesAsync(ctx.HttpContext.RequestAborted);
            await AuthEndpoints.SignInAsync(ctx.HttpContext, user);
            ctx.Response.Redirect(baseUrl + SafePath(ctx.Properties?.RedirectUri));
        }
        ctx.HandleResponse();
    }

    public static void MapOidcEndpoints(this WebApplication app, OidcSettings settings)
    {
        app.MapGet("/api/v1/auth/oidc/start", (string? next) => settings.IsEnabled
            ? Results.Challenge(new AuthenticationProperties { RedirectUri = SafePath(next) }, [Scheme])
            : Results.NotFound()).RequireRateLimiting("auth");
    }
}

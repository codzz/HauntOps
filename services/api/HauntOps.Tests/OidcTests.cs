using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace HauntOps.Tests;

/// <summary>
/// Single sign-on with OpenID Connect against a fake identity provider: a static discovery document, an RSA key made for
/// the test, and a token endpoint answered in memory. Every identity, key and code is a test value.
/// </summary>
[Collection("postgres")]
public class OidcTests(PostgresFixture fixture)
{
    private const string Issuer = "https://idp.example.test";
    private const string ClientId = "hauntops-test-client";

    private static readonly OidcSettings Settings = new()
    {
        Authority = Issuer, ClientId = ClientId, DisplayName = "Test IdP", AutoCreate = false, AllowedDomains = []
    };

    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}@example.test";

    // ---- resolver --------------------------------------------------------------------------------------------

    private async Task<(User? User, string? Refusal)> ResolveAsync(OidcIdentity identity, OidcSettings? settings = null)
    {
        await using var db = fixture.CreateDbContext();
        var result = await OidcSignIn.ResolveAsync(db, identity, settings ?? Settings, CancellationToken.None);
        await db.SaveChangesAsync();
        return result;
    }

    private async Task<User> LocalUserAsync(string email, bool disabled = false)
    {
        var (_, id) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        await using var db = fixture.CreateDbContext();
        var user = await db.Users.SingleAsync(u => u.Id == id);
        if (disabled)
        {
            user.IsDisabled = true;
            await db.SaveChangesAsync();
        }
        return user;
    }

    [Fact]
    public async Task A_verified_email_links_the_local_account_and_later_the_subject_alone_signs_in()
    {
        var email = Unique("linked");
        var local = await LocalUserAsync(email);
        var subject = Guid.NewGuid().ToString("N");

        var (first, _) = await ResolveAsync(new OidcIdentity(Issuer, subject, email, true, "Linked"));
        Assert.Equal(local.Id, first?.Id);
        // The provider's email changed later; the link by subject still finds the account.
        var (second, _) = await ResolveAsync(new OidcIdentity(Issuer, subject, Unique("renamed"), true, "Linked"));
        Assert.Equal(local.Id, second?.Id);
    }

    [Fact]
    public async Task An_unverified_email_never_links_to_a_local_account()
    {
        var email = Unique("unverified");
        await LocalUserAsync(email);
        var (user, refusal) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), email, false, "X"));
        Assert.Null(user);
        Assert.Equal("email_not_verified", refusal);

        // The same answer without an account, so an unverified address cannot be used to find out who has one.
        (_, refusal) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), Unique("nobody"), false, "X"));
        Assert.Equal("email_not_verified", refusal);
    }

    [Fact]
    public async Task Without_auto_create_an_unknown_person_is_refused()
    {
        var (user, refusal) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), Unique("stranger"), true, "S"));
        Assert.Null(user);
        Assert.Equal("no_account", refusal);
    }

    [Fact]
    public async Task Auto_create_makes_an_account_without_a_password_within_the_allowed_domains()
    {
        var settings = Settings with { AutoCreate = true, AllowedDomains = ["example.test"] };
        var email = Unique("new");
        var (user, _) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), email, true, "New Person"), settings);
        Assert.Equal(email, user?.Email);
        Assert.Equal("", user?.PasswordHash);
        Assert.False(user?.IsAdmin);

        var (other, refusal) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), "someone@elsewhere.test", true, "O"), settings);
        Assert.Null(other);
        Assert.Equal("domain_not_allowed", refusal);
    }

    [Fact]
    public async Task A_disabled_account_is_refused()
    {
        var email = Unique("disabled");
        await LocalUserAsync(email, disabled: true);
        var (user, refusal) = await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), email, true, "D"));
        Assert.Null(user);
        Assert.Equal("disabled", refusal);
    }

    [Fact]
    public async Task An_account_made_by_single_sign_on_cannot_sign_in_with_a_password()
    {
        var settings = Settings with { AutoCreate = true };
        var email = Unique("ssoonly");
        await ResolveAsync(new OidcIdentity(Issuer, Guid.NewGuid().ToString("N"), email, true, "Only SSO"), settings);
        var login = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "" });
        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        login = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "anything-at-all-123" });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    // ---- the flow through ASP.NET Core's handler ---------------------------------------------------------------

    private sealed class FakeIdp : HttpMessageHandler
    {
        public RsaSecurityKey Key { get; } = new(RSA.Create(2048)) { KeyId = "test-key" };
        public Dictionary<string, object> NextIdToken { get; set; } = [];
        public string? LastTokenRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath != "/token") return new HttpResponseMessage(HttpStatusCode.NotFound);
            LastTokenRequest = await request.Content!.ReadAsStringAsync(ct);
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = ClientId, Expires = DateTime.UtcNow.AddMinutes(5), IssuedAt = DateTime.UtcNow,
                Claims = NextIdToken, SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256)
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { id_token = token, token_type = "Bearer", expires_in = 300 }),
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private WebApplicationFactory<Program> WithOidc(FakeIdp idp, bool autoCreate = false) => fixture.WithWebHostBuilder(b =>
    {
        b.UseSetting("HAUNTOPS_OIDC_AUTHORITY", Issuer);
        b.UseSetting("HAUNTOPS_OIDC_CLIENT_ID", ClientId);
        b.UseSetting("HAUNTOPS_OIDC_CLIENT_SECRET", "test-client-secret");
        b.UseSetting("HAUNTOPS_OIDC_AUTO_CREATE", autoCreate ? "true" : "false");
        b.ConfigureTestServices(s => s.PostConfigure<OpenIdConnectOptions>(OidcSignIn.Scheme, o =>
        {
            var config = new OpenIdConnectConfiguration
            {
                Issuer = Issuer, AuthorizationEndpoint = $"{Issuer}/authorize", TokenEndpoint = $"{Issuer}/token"
            };
            config.SigningKeys.Add(idp.Key);
            o.Configuration = config;
            o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
            o.Backchannel = new HttpClient(idp);
        }));
    });

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : ""));

    [Fact]
    public async Task Single_sign_on_ends_in_a_session_and_returns_to_the_page_asked_for()
    {
        var idp = new FakeIdp();
        await using var app = WithOidc(idp);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var email = Unique("sso");
        await LocalUserAsync(email);

        var config = await client.GetFromJsonAsync<JsonElement>("/api/v1/config");
        Assert.True(config.GetProperty("oidc").GetProperty("enabled").GetBoolean());

        var start = await client.GetAsync("/api/v1/auth/oidc/start?next=/incidents");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var authorize = start.Headers.Location!;
        Assert.StartsWith($"{Issuer}/authorize", authorize.ToString());
        var query = Query(authorize);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal($"{PostgresFixture.PublicUrl}/api/v1/auth/oidc/callback", query["redirect_uri"]);

        idp.NextIdToken = new Dictionary<string, object>
        {
            ["sub"] = Guid.NewGuid().ToString("N"), ["email"] = email, ["email_verified"] = true, ["name"] = "SSO Person",
            ["nonce"] = query["nonce"]
        };
        var callback = await client.GetAsync($"/api/v1/auth/oidc/callback?code=test-code&state={Uri.EscapeDataString(query["state"])}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal($"{PostgresFixture.PublicUrl}/incidents", callback.Headers.Location!.ToString());
        Assert.Contains("code_verifier=", idp.LastTokenRequest);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal(email, me.GetProperty("email").GetString());
    }

    [Fact]
    public async Task A_refused_person_goes_back_to_the_sign_in_page_with_the_reason()
    {
        var idp = new FakeIdp();
        await using var app = WithOidc(idp);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var query = Query((await client.GetAsync("/api/v1/auth/oidc/start")).Headers.Location!);
        idp.NextIdToken = new Dictionary<string, object>
        {
            ["sub"] = Guid.NewGuid().ToString("N"), ["email"] = Unique("stranger"), ["email_verified"] = true, ["nonce"] = query["nonce"]
        };
        var callback = await client.GetAsync($"/api/v1/auth/oidc/callback?code=test-code&state={Uri.EscapeDataString(query["state"])}");
        Assert.Equal($"{PostgresFixture.PublicUrl}/login?sso=no_account", callback.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_forged_state_is_refused()
    {
        var idp = new FakeIdp();
        await using var app = WithOidc(idp);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/api/v1/auth/oidc/start");
        var callback = await client.GetAsync("/api/v1/auth/oidc/callback?code=test-code&state=forged");
        Assert.Equal($"{PostgresFixture.PublicUrl}/login?sso=failed", callback.Headers.Location!.ToString());
        Assert.Null(idp.LastTokenRequest);
    }

    [Fact]
    public async Task Another_site_cannot_be_the_return_address()
    {
        var idp = new FakeIdp();
        await using var app = WithOidc(idp, autoCreate: true);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var query = Query((await client.GetAsync("/api/v1/auth/oidc/start?next=//evil.example/x")).Headers.Location!);
        idp.NextIdToken = new Dictionary<string, object>
        {
            ["sub"] = Guid.NewGuid().ToString("N"), ["email"] = Unique("auto"), ["email_verified"] = true, ["nonce"] = query["nonce"]
        };
        var callback = await client.GetAsync($"/api/v1/auth/oidc/callback?code=test-code&state={Uri.EscapeDataString(query["state"])}");
        Assert.Equal($"{PostgresFixture.PublicUrl}/", callback.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Without_settings_single_sign_on_is_off()
    {
        var config = await fixture.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/config");
        Assert.False(config.GetProperty("oidc").GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.CreateClient().GetAsync("/api/v1/auth/oidc/start")).StatusCode);
    }
}

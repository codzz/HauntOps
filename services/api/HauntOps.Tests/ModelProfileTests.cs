using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Model profiles (named models with their own provider, key and prices), fallbacks, prices of the installation model,
/// and the model a project uses. Every key and service account is a test value; model calls go to the fake handler.
/// </summary>
[Collection("postgres")]
public class ModelProfileTests(PostgresFixture fixture)
{
    private const string Key = "sk-test-profile-key-0000000000000000LMNO";

    private async Task<HttpClient> AdminAsync() => (await fixture.CreateSignedInClientAsync(isAdmin: true)).Client;

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode == HttpStatusCode.NoContent ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static async Task<string> CreateAsync(HttpClient admin, object body) =>
        (await Ok(await admin.PostAsJsonAsync("/api/v1/admin/model/profiles", body))).GetProperty("id").GetString()!;

    private static object OpenAiProfile(string name) =>
        new { name, provider = "openai-compatible", model = "test-model", endpoint = "https://models.example.test/v1", apiKey = Key,
            inputPricePerMillion = 2.5m, outputPricePerMillion = 10m };

    private static string Unique(string name) => $"{name} {Guid.NewGuid():N}"[..Math.Min(40, name.Length + 33)];

    [Fact]
    public async Task An_administrator_creates_reads_updates_and_deletes_a_profile_and_the_key_is_never_returned()
    {
        var admin = await AdminAsync();
        var name = Unique("Primary");
        var id = await CreateAsync(admin, OpenAiProfile(name));

        var list = await Ok(await admin.GetAsync("/api/v1/admin/model/profiles"));
        var row = list.EnumerateArray().Single(p => p.GetProperty("id").GetString() == id);
        Assert.Equal(name, row.GetProperty("name").GetString());
        Assert.Equal("••••LMNO", row.GetProperty("keyHint").GetString());
        Assert.Equal(2.5m, row.GetProperty("inputPricePerMillion").GetDecimal());
        Assert.DoesNotContain(Key, list.GetRawText());

        await using (var db = fixture.CreateDbContext())
        {
            var stored = await db.ModelProfiles.SingleAsync(p => p.Id == Guid.Parse(id));
            Assert.NotNull(stored.SecretCiphertext);
            Assert.DoesNotContain(Key, stored.SecretCiphertext);
        }

        var updated = await Ok(await admin.PutAsJsonAsync($"/api/v1/admin/model/profiles/{id}",
            new { name, provider = "openai-compatible", model = "other-model", endpoint = "https://models.example.test/v1", outputPricePerMillion = 12m }));
        Assert.Equal("other-model", updated.GetProperty("model").GetString());
        Assert.Equal("••••LMNO", updated.GetProperty("keyHint").GetString()); // the key stays when none is sent

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/admin/model/profiles/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/admin/model/profiles/{id}")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(ModelSettingsTests.EndpointChanges), MemberType = typeof(ModelSettingsTests))]
    public async Task A_profiles_key_stays_only_when_the_model_stays_on_the_same_server(string from, string fromEndpoint, string to, string toEndpoint, bool kept)
    {
        var admin = await AdminAsync();
        var name = Unique("Moved");
        var id = await CreateAsync(admin, new { name, provider = from, model = "m", endpoint = fromEndpoint, apiKey = Key });
        var changed = await admin.PutAsJsonAsync($"/api/v1/admin/model/profiles/{id}", new { name, provider = to, model = "m", endpoint = toEndpoint });
        if (!kept && to == "bedrock") Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
        else Assert.Equal(kept, (await Ok(changed)).GetProperty("keyConfigured").GetBoolean());
    }

    [Fact]
    public async Task Profiles_are_validated()
    {
        var admin = await AdminAsync();
        var name = Unique("Dup");
        await CreateAsync(admin, OpenAiProfile(name));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles", OpenAiProfile(name))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = "", provider = "openai-compatible", model = "m" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = Unique("Bad provider"), provider = "nonsense", model = "m" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = Unique("Bad price"), provider = "openai-compatible", model = "m", endpoint = "http://localhost:1/v1", inputPricePerMillion = -1m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = Unique("No region"), provider = "bedrock", model = "m", apiKey = "bedrock-test-key" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = Unique("Bad account"), provider = "vertex", model = "gemini-test", apiKey = "not a service account" })).StatusCode);
    }

    [Fact]
    public async Task A_bedrock_profile_is_tested_with_the_converse_api()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { name = Unique("Bedrock"), provider = "bedrock", model = "anthropic.test-v1:0", endpoint = "eu-west-1", apiKey = "bedrock-test-key" });
        fixture.Http.Respond(_ => Json(new { output = new { message = new { content = new[] { new { text = "{\"ok\": true}" } } } } }));

        var tested = await Ok(await admin.PostAsync($"/api/v1/admin/model/profiles/{id}/test", null));
        Assert.Equal("Connected", tested.GetProperty("status").GetString());
        var request = fixture.Http.Requests.Single();
        Assert.Equal("https://bedrock-runtime.eu-west-1.amazonaws.com/model/anthropic.test-v1%3A0/converse", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer bedrock-test-key", request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task A_vertex_profile_signs_a_jwt_for_its_token_and_is_tested_with_generate_content()
    {
        var admin = await AdminAsync();
        using var rsa = RSA.Create(2048);
        var account = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account", ["project_id"] = "test-project", ["private_key_id"] = "test-kid",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["client_email"] = "hauntops@test-project.iam.gserviceaccount.com",
            ["token_uri"] = "https://oauth2.googleapis.com/token"
        });
        var id = await CreateAsync(admin, new { name = Unique("Vertex"), provider = "vertex", model = "gemini-test", endpoint = "europe-west4", apiKey = account });
        fixture.Http.Respond(r => r.RequestUri!.Host == "oauth2.googleapis.com"
            ? Json(new { access_token = "test-access-token", expires_in = 3600, token_type = "Bearer" })
            : Json(new { candidates = new[] { new { content = new { parts = new[] { new { text = "{\"ok\": true}" } } } } } }));

        var tested = await Ok(await admin.PostAsync($"/api/v1/admin/model/profiles/{id}/test", null));
        Assert.Equal("Connected", tested.GetProperty("status").GetString());
        var token = fixture.Http.Bodies[0]!;
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Ajwt-bearer", token);
        var assertion = Uri.UnescapeDataString(token.Split("assertion=")[1].Split('&')[0]);
        var parts = assertion.Split('.');
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var call = fixture.Http.Requests[1];
        Assert.Equal("https://europe-west4-aiplatform.googleapis.com/v1/projects/test-project/locations/europe-west4/publishers/google/models/gemini-test:generateContent",
            call.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer test-access-token", call.Headers.Authorization!.ToString());
        var listed = await Ok(await admin.GetAsync("/api/v1/admin/model/profiles"));
        Assert.DoesNotContain("PRIVATE KEY", listed.GetRawText());
    }

    private static byte[] Base64UrlDecode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
    }

    [Fact]
    public async Task The_installation_model_takes_prices_and_ordered_fallbacks_and_a_deleted_profile_leaves_them()
    {
        var admin = await AdminAsync();
        var first = await CreateAsync(admin, OpenAiProfile(Unique("Fallback A")));
        var second = await CreateAsync(admin, OpenAiProfile(Unique("Fallback B")));
        try
        {
            var saved = await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "replay", fallbackProfileIds = new[] { second, first }, inputPricePerMillion = 1m, outputPricePerMillion = 4m }));
            Assert.Equal([second, first], saved.GetProperty("fallbackProfileIds").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(4m, saved.GetProperty("outputPricePerMillion").GetDecimal());

            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { fallbackProfileIds = new[] { first, first } })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { fallbackProfileIds = new[] { Guid.NewGuid().ToString() } })).StatusCode);

            await admin.DeleteAsync($"/api/v1/admin/model/profiles/{second}");
            var after = await Ok(await admin.GetAsync("/api/v1/admin/model"));
            Assert.Equal([first], after.GetProperty("fallbackProfileIds").EnumerateArray().Select(e => e.GetString()).ToArray());
        }
        finally
        {
            await using var db = fixture.CreateDbContext();
            await db.ModelSettings.ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Owners_pick_a_profile_for_their_project_members_see_names_only_and_a_deleted_profile_clears_it()
    {
        var admin = await AdminAsync();
        var profileName = Unique("Project model");
        var profile = await CreateAsync(admin, OpenAiProfile(profileName));
        var (owner, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = (await Ok(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Model project" }))).GetProperty("id").GetString();

        var names = await Ok(await owner.GetAsync("/api/v1/model/profiles"));
        var entry = names.EnumerateArray().Single(p => p.GetProperty("id").GetString() == profile);
        Assert.Equal(["id", "name"], entry.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/model/profiles")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/projects/{project}/model", new { profileId = profile })).StatusCode);
        var shown = await Ok(await owner.GetAsync($"/api/v1/projects/{project}"));
        Assert.Equal(profileName, shown.GetProperty("modelProfileName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/v1/projects/{project}/model", new { profileId = Guid.NewGuid() })).StatusCode);

        var (member, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = Guid.Parse(project!), UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/v1/projects/{project}/model", new { profileId = (Guid?)null })).StatusCode);

        await admin.DeleteAsync($"/api/v1/admin/model/profiles/{profile}");
        var cleared = await Ok(await owner.GetAsync($"/api/v1/projects/{project}"));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("modelProfileId").ValueKind);
    }

    private static string ServiceAccount(string tokenUri = "https://oauth2.googleapis.com/token")
    {
        using var rsa = RSA.Create(2048);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account", ["project_id"] = "test-project", ["private_key_id"] = "test-kid",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["client_email"] = "hauntops@test-project.iam.gserviceaccount.com",
            ["token_uri"] = tokenUri
        });
    }

    [Fact]
    public async Task A_service_account_whose_token_uri_is_not_a_valid_address_is_refused()
    {
        var admin = await AdminAsync();
        var response = await admin.PostAsJsonAsync("/api/v1/admin/model/profiles",
            new { name = Unique("Bad token uri"), provider = "vertex", model = "gemini-test", apiKey = ServiceAccount("https://[::1/token") });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("token_uri", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Changing_a_profiles_provider_does_not_carry_its_key_to_the_new_provider()
    {
        var admin = await AdminAsync();
        var name = Unique("Switch");
        var id = await CreateAsync(admin, new { name, provider = "vertex", model = "gemini-test", apiKey = ServiceAccount() });

        // A provider that needs a key: the service account is not sent there, a new key is asked for.
        var toBedrock = await admin.PutAsJsonAsync($"/api/v1/admin/model/profiles/{id}",
            new { name, provider = "bedrock", model = "m", endpoint = "us-east-1" });
        Assert.Equal(HttpStatusCode.BadRequest, toBedrock.StatusCode);
        Assert.Contains("apiKey", await toBedrock.Content.ReadAsStringAsync());

        // A keyless server: saved, and the stored service account is dropped rather than sent as a bearer token.
        var toLocal = await Ok(await admin.PutAsJsonAsync($"/api/v1/admin/model/profiles/{id}",
            new { name, provider = "openai-compatible", model = "m", endpoint = "https://llm.example.test/v1" }));
        Assert.False(toLocal.GetProperty("keyConfigured").GetBoolean());
        await using var db = fixture.CreateDbContext();
        Assert.Null((await db.ModelProfiles.SingleAsync(p => p.Id == Guid.Parse(id))).SecretCiphertext);
    }

    [Fact]
    public async Task Changing_the_installations_provider_asks_for_a_new_key()
    {
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = "openai-compatible", model = "m", endpoint = "https://models.example.test/v1", apiKey = Key }));
            var switched = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "anthropic", model = "anthropic-model-name", endpoint = "" });
            Assert.Equal(HttpStatusCode.BadRequest, switched.StatusCode);
            Assert.Contains("apiKey", await switched.Content.ReadAsStringAsync());
            // The same provider keeps its key.
            var same = await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "m2" }));
            Assert.True(same.GetProperty("keyConfigured").GetBoolean());
        }
        finally
        {
            await admin.DeleteAsync("/api/v1/admin/model");
        }
    }
}

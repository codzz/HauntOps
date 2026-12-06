using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HauntOps.Tests;

/// <summary>Double clicks and parallel requests that create the same thing end in success or 409, never a server error.</summary>
[Collection("postgres")]
public class DoubleSubmitTests(PostgresFixture fixture)
{
    private const int Parallel = 8;

    private static void NoServerErrors(IEnumerable<HttpResponseMessage> responses) =>
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Conflict,
            $"Unexpected {(int)r.StatusCode}"));

    private async Task<(HttpClient Owner, Guid ProjectId)> ProjectAsync(string? repositoryUrl = null)
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Double submit", repositoryUrl })).Content.ReadFromJsonAsync<JsonElement>();
        return (owner, project.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Creating_the_alert_token_in_parallel()
    {
        var (owner, id) = await ProjectAsync();
        NoServerErrors(await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => owner.PostAsync($"/api/v1/projects/{id}/alert-token", null))));
    }

    [Fact]
    public async Task Saving_a_new_integration_in_parallel()
    {
        var (owner, id) = await ProjectAsync();
        NoServerErrors(await Task.WhenAll(Enumerable.Range(0, Parallel).Select(i => owner.PutAsJsonAsync($"/api/v1/projects/{id}/integrations/slack",
            new { secret = $"https://hooks.slack.com/services/TEST{i}/TESTONLY/notarealwebhook{i:D6}" }))));
    }

    [Fact]
    public async Task Adding_the_same_member_in_parallel()
    {
        var (owner, id) = await ProjectAsync();
        var (member, _) = await fixture.CreateSignedInClientAsync();
        var email = (await member.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("email").GetString();
        NoServerErrors(await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => owner.PostAsJsonAsync($"/api/v1/projects/{id}/members", new { email }))));
    }

    [Fact]
    public async Task Creating_the_same_user_in_parallel()
    {
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true);
        var email = $"twice-{Guid.NewGuid():N}@example.test";
        NoServerErrors(await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => admin.PostAsJsonAsync("/api/v1/users",
            new { email, displayName = "Twice", password = "twice-password-12", isAdmin = false }))));
    }
}

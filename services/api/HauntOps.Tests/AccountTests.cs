using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HauntOps.Domain;

namespace HauntOps.Tests;

[Collection("postgres")]
public class AccountTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static string NewEmail() => $"u-{Guid.NewGuid():N}@example.test";

    [Fact]
    public async Task Only_admins_can_list_and_create_users()
    {
        var (member, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/v1/users",
            new { email = NewEmail(), displayName = "x", password = "long-enough-password" })).StatusCode);

        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var email = NewEmail();
        var created = await admin.PostAsJsonAsync("/api/v1/users", new { email = email.ToUpperInvariant(), displayName = "Teammate", password = "teammate-password-1" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadAsStringAsync();
        // No hash or password in responses (the mustChangePassword flag is the only field that mentions one).
        Assert.DoesNotContain("teammate-password-1", body);
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AQAAAA", body); // the prefix of ASP.NET Core Identity password hashes

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/users",
            new { email, displayName = "Again", password = "teammate-password-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/users",
            new { email = NewEmail(), displayName = "Weak", password = "short" })).StatusCode);

        var list = await admin.GetStringAsync("/api/v1/users");
        Assert.Contains(email, list);
        Assert.DoesNotContain("passwordHash", list, StringComparison.OrdinalIgnoreCase);

        // The new user can sign in with the initial password (email is case-insensitive).
        var login = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "teammate-password-1" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False((await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isAdmin").GetBoolean());
    }

    [Fact]
    public async Task Changing_a_password_requires_the_current_one_and_replaces_it()
    {
        var email = NewEmail();
        var (client, _) = await fixture.CreateSignedInClientAsync(email, origin: DataOrigin.Live);

        var wrong = await client.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = "not-it-at-all", newPassword = "brand-new-password-1" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var weak = await client.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = PostgresFixture.TestPassword, newPassword = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await client.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = PostgresFixture.TestPassword, newPassword = "brand-new-password-1" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        var anon = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "brand-new-password-1" })).StatusCode);
    }

    [Fact]
    public async Task Demo_users_cannot_set_a_password()
    {
        var (demo, _) = await fixture.CreateSignedInClientAsync(origin: DataOrigin.Demo);
        var response = await demo.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = PostgresFixture.TestPassword, newPassword = "brand-new-password-1" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Owners_share_projects_and_members_get_access_only_while_they_are_members()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var memberEmail = NewEmail();
        var (member, memberId) = await fixture.CreateSignedInClientAsync(memberEmail);
        var (outsider, _) = await fixture.CreateSignedInClientAsync();
        var project = await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Shared project" });
        var projectBody = await project.Content.ReadFromJsonAsync<JsonElement>();
        var projectId = projectBody.GetProperty("id").GetGuid();
        Assert.Equal("Owner", projectBody.GetProperty("myRole").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/projects/{projectId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/v1/projects/{projectId}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = memberEmail })).StatusCode);

        var unknown = await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = NewEmail() });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var add = await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = memberEmail.ToUpperInvariant(), role = "Member" });
        Assert.Equal(HttpStatusCode.Created, add.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = memberEmail })).StatusCode);

        var seen = await member.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}", Json);
        Assert.Equal("Member", seen.GetProperty("myRole").GetString());
        var members = await member.GetFromJsonAsync<List<JsonElement>>($"/api/v1/projects/{projectId}/members", Json);
        Assert.Equal(2, members!.Count);

        // Members cannot add or remove others.
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = NewEmail() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/projects/{projectId}/members/{ownerId}")).StatusCode);

        // The last owner cannot be removed, even by themselves.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{ownerId}")).StatusCode);

        // Removing the member ends their access immediately.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{memberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/v1/projects/{projectId}")).StatusCode);
    }

    [Fact]
    public async Task Concurrent_removal_of_two_owners_leaves_one_owner()
    {
        var (a, aId) = await fixture.CreateSignedInClientAsync();
        var bEmail = NewEmail();
        var (b, bId) = await fixture.CreateSignedInClientAsync(bEmail);
        var project = await a.PostAsJsonAsync("/api/v1/projects", new { name = "Two owners" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await a.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = bEmail, role = "Owner" })).EnsureSuccessStatusCode();

        var results = await Task.WhenAll(
            a.DeleteAsync($"/api/v1/projects/{projectId}/members/{bId}"),
            b.DeleteAsync($"/api/v1/projects/{projectId}/members/{aId}"));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(1, db.ProjectMembers.Count(m => m.ProjectId == projectId && m.Role == ProjectRole.Owner));
    }
}

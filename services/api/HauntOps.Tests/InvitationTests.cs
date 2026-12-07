using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Invitations by email or link. Accounts, passwords and links are test values.</summary>
[Collection("postgres")]
public class InvitationTests(PostgresFixture fixture)
{
    private const string Password = "invited-person-password-1";

    private static string NewEmail() => $"invitee-{Guid.NewGuid():N}@example.test";

    private async Task<HttpClient> AdminAsync() => (await fixture.CreateSignedInClientAsync(null, true, DataOrigin.Live)).Client;

    private static async Task<JsonElement> InviteAsync(HttpClient admin, object body)
    {
        var response = await admin.PostAsJsonAsync("/api/v1/users/invitations", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string TokenOf(JsonElement invitation)
    {
        var link = invitation.GetProperty("link").GetString()!;
        return Uri.UnescapeDataString(link[(link.IndexOf("#token=", StringComparison.Ordinal) + 7)..]);
    }

    private Task<HttpResponseMessage> AcceptAsync(HttpClient client, string token, string? email = null) =>
        client.PostAsJsonAsync("/api/v1/invitations/accept", new { token, displayName = "Invited Person", password = Password, email });

    [Fact]
    public async Task Accepting_creates_the_account_with_the_invited_email_and_signs_in()
    {
        var admin = await AdminAsync();
        var email = NewEmail();
        var invitation = await InviteAsync(admin, new { email, isAdmin = false });
        Assert.True(invitation.GetProperty("emailed").GetBoolean());
        Assert.Equal(TokenOf(invitation), fixture.Email.LatestToken(email));

        var client = fixture.CreateClient();
        var preview = await (await client.PostAsJsonAsync("/api/v1/invitations/preview", new { token = TokenOf(invitation) }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(email, preview.GetProperty("email").GetString());

        // An email in the request is ignored: the account gets the invited address.
        var accepted = await AcceptAsync(client, TokenOf(invitation), email: "someone-else@example.test");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.Equal(email, me.GetProperty("email").GetString());
        Assert.False(me.GetProperty("isAdmin").GetBoolean());
        Assert.False(me.GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task An_invitation_works_once()
    {
        var admin = await AdminAsync();
        var invitation = await InviteAsync(admin, new { email = NewEmail(), isAdmin = false });
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(fixture.CreateClient(), TokenOf(invitation))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AcceptAsync(fixture.CreateClient(), TokenOf(invitation))).StatusCode);
    }

    [Fact]
    public async Task A_revoked_invitation_cannot_be_used()
    {
        var admin = await AdminAsync();
        var invitation = await InviteAsync(admin, new { email = NewEmail(), isAdmin = false });
        var id = invitation.GetProperty("id").GetString();

        var pending = await admin.GetFromJsonAsync<JsonElement>("/api/v1/users/invitations");
        Assert.Contains(pending.EnumerateArray(), i => i.GetProperty("id").GetString() == id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/users/invitations/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound,
            (await fixture.CreateClient().PostAsJsonAsync("/api/v1/invitations/preview", new { token = TokenOf(invitation) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AcceptAsync(fixture.CreateClient(), TokenOf(invitation))).StatusCode);
    }

    [Fact]
    public async Task An_email_that_already_has_an_account_is_refused_at_invite_and_at_accept()
    {
        var admin = await AdminAsync();
        var (_, existingId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        string existing;
        await using (var db = fixture.CreateDbContext()) existing = (await db.Users.SingleAsync(u => u.Id == existingId)).Email;
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/users/invitations", new { email = existing })).StatusCode);

        var email = NewEmail();
        var invitation = await InviteAsync(admin, new { email, isAdmin = false });
        await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live); // someone created the account meanwhile
        Assert.Equal(HttpStatusCode.Conflict, (await AcceptAsync(fixture.CreateClient(), TokenOf(invitation))).StatusCode);
    }

    [Fact]
    public async Task An_invitation_to_a_project_adds_the_membership_with_the_chosen_role()
    {
        var admin = await AdminAsync();
        var project = await (await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Invitation project" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetString();
        var invitation = await InviteAsync(admin, new { email = NewEmail(), isAdmin = false, projectId, role = "Member" });

        var client = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(client, TokenOf(invitation))).StatusCode);
        var projects = await client.GetFromJsonAsync<JsonElement>("/api/v1/projects");
        Assert.Contains(projects.EnumerateArray(), p => p.GetProperty("id").GetString() == projectId);
    }

    [Fact]
    public async Task An_administrator_invitation_makes_an_administrator()
    {
        var admin = await AdminAsync();
        var invitation = await InviteAsync(admin, new { email = NewEmail(), isAdmin = true });
        var client = fixture.CreateClient();
        await AcceptAsync(client, TokenOf(invitation));
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("isAdmin").GetBoolean());
    }

    [Fact]
    public async Task Only_administrators_invite()
    {
        var (member, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/v1/users/invitations", new { email = NewEmail() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/v1/users/invitations")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_project_or_a_bad_email_is_refused()
    {
        var admin = await AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/users/invitations", new { email = "not an email" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/v1/users/invitations", new { email = NewEmail(), projectId = Guid.NewGuid(), role = "Member" })).StatusCode);
    }
}

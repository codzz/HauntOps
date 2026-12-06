using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>
/// User administration, ending sessions, member roles, the audit records for them, and live connections that lose
/// access. All accounts and passwords are test values.
/// </summary>
[Collection("postgres")]
public class UserAdministrationTests(PostgresFixture fixture)
{
    private const string Temporary = "temporary-password-42!";

    private Task<(HttpClient Client, Guid UserId)> UserAsync(string? email = null, bool admin = false) =>
        fixture.CreateSignedInClientAsync(email, admin, DataOrigin.Live);

    private async Task<HttpClient> LoginAsync(string email, string password)
    {
        var client = fixture.CreateClient();
        var r = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return client;
    }

    private static async Task<string> EmailOf(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("email").GetString()!;

    [Fact]
    public async Task A_disabled_user_is_signed_out_and_cannot_sign_in_until_enabled_again()
    {
        var (admin, _) = await UserAsync(admin: true);
        var (user, userId) = await UserAsync();
        var email = await EmailOf(user);

        var disabled = await admin.PatchAsJsonAsync($"/api/v1/users/{userId}", new { disabled = true });
        Assert.True((await disabled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isDisabled").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.GetAsync("/api/v1/auth/me")).StatusCode);
        var refused = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        await admin.PatchAsJsonAsync($"/api/v1/users/{userId}", new { disabled = false });
        await LoginAsync(email, PostgresFixture.TestPassword);

        await using var db = fixture.CreateDbContext();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "user.updated" && a.TargetId == userId.ToString()));
    }

    [Fact]
    public async Task Administrators_cannot_disable_or_demote_themselves()
    {
        var (admin, adminId) = await UserAsync(admin: true);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"/api/v1/users/{adminId}", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"/api/v1/users/{adminId}", new { isAdmin = false })).StatusCode);
    }

    [Fact]
    public async Task Only_administrators_manage_users_and_read_the_installation_audit()
    {
        var (user, userId) = await UserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsJsonAsync($"/api/v1/users/{userId}", new { isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { password = Temporary })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/admin/audit")).StatusCode);
    }

    [Fact]
    public async Task A_reset_password_ends_the_users_sessions_and_must_be_changed_at_the_next_sign_in()
    {
        var (admin, _) = await UserAsync(admin: true);
        var (user, userId) = await UserAsync();
        var email = await EmailOf(user);

        var reset = await admin.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { password = Temporary });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.GetAsync("/api/v1/auth/me")).StatusCode);

        var again = await LoginAsync(email, Temporary);
        Assert.True((await again.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await again.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = Temporary, newPassword = "my-own-new-password-7" })).StatusCode);
        Assert.False((await again.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("mustChangePassword").GetBoolean());

        await using var db = fixture.CreateDbContext();
        var audit = await db.AuditEvents.Where(a => a.TargetId == userId.ToString()).Select(a => a.Action).ToListAsync();
        Assert.Contains("user.password_reset", audit);
        Assert.Contains("user.password_changed", audit);
        Assert.DoesNotContain(await db.AuditEvents.Where(a => a.TargetId == userId.ToString()).Select(a => a.Details).ToListAsync(),
            d => d.Contains(Temporary));
    }

    [Fact]
    public async Task A_user_created_by_an_administrator_must_choose_their_own_password()
    {
        var (admin, _) = await UserAsync(admin: true);
        var email = $"new-{Guid.NewGuid():N}@example.test";
        var created = await admin.PostAsJsonAsync("/api/v1/users", new { email, displayName = "New User", password = Temporary, isAdmin = false });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        var client = await LoginAsync(email, Temporary);
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task Signing_out_everywhere_ends_every_session_of_the_user()
    {
        var (first, _) = await UserAsync();
        var email = await EmailOf(first);
        var second = await LoginAsync(email, PostgresFixture.TestPassword);

        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsync("/api/v1/auth/logout-everywhere", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Failed_and_successful_sign_ins_are_in_the_installation_audit_without_the_password()
    {
        var (admin, _) = await UserAsync(admin: true);
        var email = $"nobody-{Guid.NewGuid():N}@example.test";
        await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password = "wrong-password-xyz" });

        var audit = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/audit");
        var failed = audit.EnumerateArray().First(a => a.GetProperty("action").GetString() == "auth.sign_in_failed"
                                                        && a.GetProperty("details").GetProperty("email").GetString() == email);
        Assert.DoesNotContain("wrong-password-xyz", failed.GetRawText());
        Assert.Contains(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "auth.signed_in");
    }

    [Fact]
    public async Task Owners_change_member_roles_but_never_leave_a_project_without_an_owner()
    {
        var (owner, ownerId) = await UserAsync();
        var (member, memberId) = await UserAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Roles" })).Content.ReadFromJsonAsync<JsonElement>();
        var id = project.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync($"/api/v1/projects/{id}/members", new { email = await EmailOf(member) })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync($"/api/v1/projects/{id}/members/{memberId}", new { role = "Owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PatchAsJsonAsync($"/api/v1/projects/{id}/members/{ownerId}", new { role = "Member" })).StatusCode);
        var promoted = await owner.PatchAsJsonAsync($"/api/v1/projects/{id}/members/{memberId}", new { role = "Owner" });
        Assert.Equal("Owner", (await promoted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
        // With two owners, the first one may step down.
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsJsonAsync($"/api/v1/projects/{id}/members/{ownerId}", new { role = "Member" })).StatusCode);

        await using var db = fixture.CreateDbContext();
        var actions = await db.AuditEvents.Where(a => a.ProjectId == id).Select(a => a.Action).ToListAsync();
        Assert.Contains("member.added", actions);
        Assert.Equal(2, actions.Count(a => a == "member.role_changed"));
    }

    [Fact]
    public async Task A_removed_member_stops_receiving_live_events_on_an_open_connection()
    {
        var (owner, _) = await UserAsync();
        var (member, memberId) = await UserAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Live revoke" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = await EmailOf(member) });
        var incident = await (await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "t", description = "d", severity = "Low" })).Content.ReadFromJsonAsync<JsonElement>();
        var investigation = await (await owner.PostAsync($"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}/investigate", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var investigationId = investigation.GetProperty("id").GetGuid();

        var ownerEvents = 0;
        var memberEvents = 0;
        await using var ownerHub = await ConnectAsync(owner);
        await using var memberHub = await ConnectAsync(member);
        ownerHub.On<JsonElement>(InvestigationHub.EventMethod, _ => Interlocked.Increment(ref ownerEvents));
        memberHub.On<JsonElement>(InvestigationHub.EventMethod, _ => Interlocked.Increment(ref memberEvents));
        await ownerHub.InvokeAsync("JoinInvestigation", investigationId);
        await memberHub.InvokeAsync("JoinInvestigation", investigationId);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{memberId}")).StatusCode);
        // The background publisher may deliver the investigation's own events too, so compare counts from here on.
        await Task.Delay(500);
        var ownerBefore = ownerEvents;
        var memberBefore = memberEvents;
        var hub = fixture.Services.GetRequiredService<IHubContext<InvestigationHub>>();
        await hub.Clients.Group(InvestigationHub.GroupName(investigationId)).SendAsync(InvestigationHub.EventMethod, new { test = true });

        await WaitUntil(() => ownerEvents > ownerBefore);
        await Task.Delay(500);
        Assert.Equal(memberBefore, memberEvents);
    }

    private async Task<HubConnection> ConnectAsync(HttpClient client)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(fixture.Server.BaseAddress, "api/hubs/investigations"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => fixture.Server.CreateHandler();
                o.Headers["Cookie"] = fixture.SessionCookieFor(client);
            })
            .Build();
        await connection.StartAsync();
        return connection;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "The expected event did not arrive.");
    }
}

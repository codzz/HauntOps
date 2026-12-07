using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Administrators see and look after every project, also ones they are not a member of. Test data only.</summary>
[Collection("postgres")]
public class ProjectAdministrationTests(PostgresFixture fixture)
{
    private async Task<(HttpClient Owner, Guid OwnerId, string ProjectId, string Name)> ProjectOfSomeoneElseAsync()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var name = $"Someone else's project {Guid.NewGuid():N}";
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name })).Content.ReadFromJsonAsync<JsonElement>();
        return (owner, ownerId, project.GetProperty("id").GetString()!, name);
    }

    private async Task<(HttpClient Client, Guid Id)> AdminAsync() => await fixture.CreateSignedInClientAsync(null, true, DataOrigin.Live);

    [Fact]
    public async Task The_list_shows_projects_the_administrator_is_not_a_member_of_with_their_owners()
    {
        var (_, ownerId, projectId, name) = await ProjectOfSomeoneElseAsync();
        var (admin, _) = await AdminAsync();

        var response = await admin.GetAsync($"/api/v1/admin/projects?q={Uri.EscapeDataString(name)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("X-Total-Count").Single());
        var row = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single();
        Assert.Equal(projectId, row.GetProperty("id").GetString());
        Assert.Equal(ownerId.ToString(), row.GetProperty("owners")[0].GetProperty("id").GetString());
        Assert.Equal(1, row.GetProperty("memberCount").GetInt32());
        Assert.Equal(0, row.GetProperty("incidentCount").GetInt32());
    }

    [Fact]
    public async Task An_administrator_adds_an_owner_and_the_project_audit_trail_shows_it()
    {
        var (owner, _, projectId, _) = await ProjectOfSomeoneElseAsync();
        var (admin, adminId) = await AdminAsync();

        var added = await admin.PostAsJsonAsync($"/api/v1/admin/projects/{projectId}/owners", new { userId = adminId });
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        var projects = await admin.GetFromJsonAsync<JsonElement>("/api/v1/projects");
        Assert.Contains(projects.EnumerateArray(), p => p.GetProperty("id").GetString() == projectId && p.GetProperty("myRole").GetString() == "Owner");

        var audit = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/audit");
        var entries = audit.ValueKind == JsonValueKind.Array ? audit : audit.GetProperty("items");
        Assert.Contains(entries.EnumerateArray(), e => e.GetProperty("action").GetString() == "member.added_by_admin");
    }

    [Fact]
    public async Task An_existing_member_is_promoted_to_owner()
    {
        var (owner, _, projectId, _) = await ProjectOfSomeoneElseAsync();
        var (_, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = Guid.Parse(projectId), UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var (admin, _) = await AdminAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/projects/{projectId}/owners", new { userId = memberId })).StatusCode);
        await using var check = fixture.CreateDbContext();
        Assert.Equal(ProjectRole.Owner, (await check.ProjectMembers.SingleAsync(m => m.ProjectId == Guid.Parse(projectId) && m.UserId == memberId)).Role);
    }

    [Fact]
    public async Task A_disabled_or_unknown_user_cannot_be_made_owner()
    {
        var (_, _, projectId, _) = await ProjectOfSomeoneElseAsync();
        var (admin, _) = await AdminAsync();
        var (_, disabledId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await admin.PatchAsJsonAsync($"/api/v1/users/{disabledId}", new { disabled = true });

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/admin/projects/{projectId}/owners", new { userId = disabledId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/admin/projects/{projectId}/owners", new { userId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"/api/v1/admin/projects/{Guid.NewGuid()}/owners", new { userId = disabledId })).StatusCode);
    }

    [Fact]
    public async Task An_administrator_deletes_a_project_and_it_is_audited()
    {
        var (_, _, projectId, name) = await ProjectOfSomeoneElseAsync();
        var (admin, _) = await AdminAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/admin/projects/{projectId}")).StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Projects.AnyAsync(p => p.Id == Guid.Parse(projectId)));
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "project.deleted_by_admin" && a.TargetId == projectId));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/admin/projects/{projectId}")).StatusCode);
    }

    [Fact]
    public async Task Only_administrators_reach_these_endpoints()
    {
        var (owner, ownerId, projectId, _) = await ProjectOfSomeoneElseAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/v1/admin/projects/{projectId}/owners", new { userId = ownerId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.DeleteAsync($"/api/v1/admin/projects/{projectId}")).StatusCode);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Projects that need two people to approve an outside action. Slack is the fake HTTP handler.</summary>
[Collection("postgres")]
public class TwoApproverTests(PostgresFixture fixture)
{
    private const string SlackWebhook = "https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000"; // test value only

    private sealed record Person(HttpClient Client, Guid Id);
    private sealed record Team(Guid ProjectId, Guid IncidentId, Person[] Owners, Person Member);

    /// <summary>A project with this many owners, one ordinary member, one incident and a working Slack integration.</summary>
    private async Task<Team> TeamAsync(int owners)
    {
        var people = new List<Person>();
        for (var i = 0; i <= owners; i++)
        {
            var (client, id) = await fixture.CreateSignedInClientAsync();
            people.Add(new Person(client, id));
        }
        var first = people[0].Client;
        var projectId = await IdOf(await first.PostAsJsonAsync("/api/v1/projects", new { name = "Two approvers" }));
        await using (var db = fixture.CreateDbContext())
        {
            for (var i = 1; i <= owners; i++)
                db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = people[i].Id, Role = i < owners ? ProjectRole.Owner : ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var incidentId = await IdOf(await first.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "Checkout errors (test data)", description = "test", severity = "High" }));
        Assert.Equal(HttpStatusCode.OK, (await first.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/slack", new { secret = SlackWebhook, channelLabel = "#incidents" })).StatusCode);
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        return new Team(projectId, incidentId, [.. people.Take(owners)], people[owners]);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    private static async Task<Guid> IdOf(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return (await Json(r)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> SetAsync(Team t, bool on, Person? by = null) =>
        (by ?? t.Owners[0]).Client.PatchAsJsonAsync($"/api/v1/projects/{t.ProjectId}", new { twoApprovers = on });
    private static Task<HttpResponseMessage> ProposeAsync(Team t, Person by) =>
        by.Client.PostAsJsonAsync($"/api/v1/incidents/{t.IncidentId}/approvals", new { actionType = "slack.notify", reason = "test" });
    private static Task<HttpResponseMessage> ApproveAsync(Person by, Guid id) => by.Client.PostAsJsonAsync($"/api/v1/approvals/{id}/approve", new { note = "ok" });

    [Fact]
    public async Task Off_by_default_and_only_owners_can_change_it()
    {
        var t = await TeamAsync(2);
        Assert.False((await t.Owners[0].Client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{t.ProjectId}")).GetProperty("twoApprovers").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await SetAsync(t, true, t.Member)).StatusCode);
        var on = await SetAsync(t, true);
        Assert.True((await Json(on)).GetProperty("twoApprovers").GetBoolean());
        await SetAsync(t, false);
        var audit = await t.Owners[0].Client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{t.ProjectId}/audit");
        var changes = audit.EnumerateArray().Where(a => a.GetProperty("action").GetString() == "project.updated")
            .SelectMany(a => a.GetProperty("details").GetProperty("changed").EnumerateArray().Select(c => c.GetString())).ToArray();
        Assert.Equal(["twoApproversOff", "twoApproversOn"], changes);
    }

    [Fact]
    public async Task Two_different_owners_must_approve_before_anything_is_sent()
    {
        var t = await TeamAsync(2);
        await SetAsync(t, true);
        var proposed = await Json(await ProposeAsync(t, t.Member));
        var id = proposed.GetProperty("id").GetGuid();
        Assert.Equal(2, proposed.GetProperty("requiredApprovals").GetInt32());

        var first = await Json(await ApproveAsync(t.Owners[0], id));
        Assert.Equal("Pending", first.GetProperty("status").GetString());
        Assert.Equal(t.Owners[0].Id, first.GetProperty("approvals").EnumerateArray().Single().GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(t.Owners[0], id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(t.Member, id)).StatusCode);
        Assert.Empty(fixture.Http.Requests);

        var second = await Json(await ApproveAsync(t.Owners[1], id));
        Assert.Equal("Executed", second.GetProperty("status").GetString());
        Assert.Equal(2, second.GetProperty("approvals").GetArrayLength());
        Assert.Single(fixture.Http.Requests);

        var audit = await t.Owners[0].Client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{t.ProjectId}/audit");
        Assert.Equal(["action.executed", "approval.approved", "approval.first_approved", "approval.requested"],
            audit.EnumerateArray().Take(4).Select(a => a.GetProperty("action").GetString()).ToArray());
    }

    [Fact]
    public async Task Approvals_at_the_same_moment_send_once_and_one_person_counts_once()
    {
        var t = await TeamAsync(4);
        await SetAsync(t, true);
        var id = await IdOf(await ProposeAsync(t, t.Member));
        var same = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ApproveAsync(t.Owners[0], id)));
        Assert.Single(same, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Empty(fixture.Http.Requests);

        var others = await Task.WhenAll(t.Owners.Skip(1).Select(o => ApproveAsync(o, id)));
        Assert.Single(others, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(others.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Single(fixture.Http.Requests);
    }

    [Fact]
    public async Task The_proposer_cannot_approve_but_can_reject()
    {
        var t = await TeamAsync(3);
        await SetAsync(t, true);
        var id = await IdOf(await ProposeAsync(t, t.Owners[0]));
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(t.Owners[0], id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(t.Owners[1], id)).StatusCode);
        // One rejection stops it, also after a first approval.
        Assert.Equal(HttpStatusCode.OK, (await t.Owners[0].Client.PostAsJsonAsync($"/api/v1/approvals/{id}/reject", new { note = "wrong text" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(t.Owners[2], id)).StatusCode);
        Assert.Empty(fixture.Http.Requests);
    }

    [Fact]
    public async Task It_needs_enough_approvers_to_turn_on_and_to_stay_on()
    {
        var one = await TeamAsync(1);
        var refused = await SetAsync(one, true);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("two active owners", (await Json(refused)).GetProperty("errors").GetProperty("twoApprovers")[0].GetString());

        var t = await TeamAsync(2);
        await using (var db = fixture.CreateDbContext())
            await db.Users.Where(u => u.Id == t.Owners[1].Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true));
        Assert.Equal(HttpStatusCode.BadRequest, (await SetAsync(t, true)).StatusCode);
        await using (var db = fixture.CreateDbContext())
            await db.Users.Where(u => u.Id == t.Owners[1].Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, false));
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(t, true)).StatusCode);

        var members = $"/api/v1/projects/{t.ProjectId}/members/{t.Owners[1].Id}";
        Assert.Equal(HttpStatusCode.Conflict, (await t.Owners[0].Client.DeleteAsync(members)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await t.Owners[0].Client.PatchAsJsonAsync(members, new { role = "Member" })).StatusCode);
        // An owner's own proposal could never get two approvals here, so it is refused instead of waiting forever.
        var own = await ProposeAsync(t, t.Owners[0]);
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Contains("cannot approve your own", await own.Content.ReadAsStringAsync());

        await SetAsync(t, false);
        Assert.Equal(HttpStatusCode.NoContent, (await t.Owners[0].Client.DeleteAsync(members)).StatusCode);
    }

    [Fact]
    public async Task Waiting_actions_follow_when_it_is_turned_on_and_are_not_loosened_when_it_is_turned_off()
    {
        var t = await TeamAsync(2);
        var id = await IdOf(await ProposeAsync(t, t.Member));
        await SetAsync(t, true);
        Assert.Equal("Pending", (await Json(await ApproveAsync(t.Owners[0], id))).GetProperty("status").GetString());
        await SetAsync(t, false);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(t.Owners[0], id)).StatusCode);
        Assert.Empty(fixture.Http.Requests);
        Assert.Equal("Executed", (await Json(await ApproveAsync(t.Owners[1], id))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_approval_stops_counting_when_its_person_is_no_longer_an_owner()
    {
        var t = await TeamAsync(4);
        await SetAsync(t, true);
        var id = await IdOf(await ProposeAsync(t, t.Member));
        await ApproveAsync(t.Owners[1], id);
        await t.Owners[0].Client.PatchAsJsonAsync($"/api/v1/projects/{t.ProjectId}/members/{t.Owners[1].Id}", new { role = "Member" });
        Assert.Equal("Pending", (await Json(await ApproveAsync(t.Owners[2], id))).GetProperty("status").GetString());
        Assert.Empty(fixture.Http.Requests);
        Assert.Equal("Executed", (await Json(await ApproveAsync(t.Owners[3], id))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_action_one_person_approved_cannot_be_retried_once_two_are_needed()
    {
        var t = await TeamAsync(2);
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var id = await IdOf(await ProposeAsync(t, t.Member));
        Assert.Equal("ExecutionFailed", (await Json(await ApproveAsync(t.Owners[0], id))).GetProperty("status").GetString());
        await SetAsync(t, true);
        var sent = fixture.Http.Requests.Count;
        Assert.Equal(HttpStatusCode.Conflict, (await t.Owners[0].Client.PostAsync($"/api/v1/approvals/{id}/retry", null)).StatusCode);
        Assert.Equal(sent, fixture.Http.Requests.Count);
        // With two approvals behind it, a failed action can be tried again.
        var next = await IdOf(await ProposeAsync(t, t.Member));
        await ApproveAsync(t.Owners[0], next);
        Assert.Equal("ExecutionFailed", (await Json(await ApproveAsync(t.Owners[1], next))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await t.Owners[0].Client.PostAsync($"/api/v1/approvals/{next}/retry", null)).StatusCode);
    }
}

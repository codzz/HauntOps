using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Changing the text of a waiting Jira issue or Slack message. The providers are the fake HTTP handler.</summary>
[Collection("postgres")]
public class EditActionTests(PostgresFixture fixture)
{
    private const string SlackWebhook = "https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000"; // test value only

    private sealed record Person(HttpClient Client, Guid Id);
    private sealed record Team(Guid ProjectId, Guid IncidentId, Person[] Owners, Person Member);

    private async Task<Team> TeamAsync(int owners, bool demo = false)
    {
        var people = new List<Person>();
        for (var i = 0; i <= owners; i++)
        {
            var (client, id) = await fixture.CreateSignedInClientAsync();
            people.Add(new Person(client, id));
        }
        var first = people[0].Client;
        var projectId = await IdOf(await first.PostAsJsonAsync("/api/v1/projects", new { name = "Edit actions" }));
        await using (var db = fixture.CreateDbContext())
        {
            for (var i = 1; i <= owners; i++)
                db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = people[i].Id, Role = i < owners ? ProjectRole.Owner : ProjectRole.Member });
            await db.SaveChangesAsync();
            if (demo) await db.Projects.Where(p => p.Id == projectId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Origin, DataOrigin.Demo));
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

    private static async Task<Guid> ProposeAsync(Team t, Person by, string type = "slack.notify") =>
        await IdOf(await by.Client.PostAsJsonAsync($"/api/v1/incidents/{t.IncidentId}/approvals", new { actionType = type, reason = "test" }));
    private static Task<HttpResponseMessage> EditAsync(Person by, Guid id, object body) => by.Client.PatchAsJsonAsync($"/api/v1/approvals/{id}", body);
    private static Task<HttpResponseMessage> ApproveAsync(Person by, Guid id, int? version = null) =>
        by.Client.PostAsJsonAsync($"/api/v1/approvals/{id}/approve", new { version });
    private static Task TwoApproversAsync(Team t) => t.Owners[0].Client.PatchAsJsonAsync($"/api/v1/projects/{t.ProjectId}", new { twoApprovers = true });

    [Fact]
    public async Task The_edited_text_is_sent_and_the_original_is_kept_and_audited()
    {
        var t = await TeamAsync(1);
        var id = await ProposeAsync(t, t.Member);
        var edited = await EditAsync(t.Member, id, new { version = 1, text = "  Rolling back checkout.\r\n\r\n\r\n\r\nMore soon.  " });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var dto = await Json(edited);
        Assert.Equal("Rolling back checkout.\n\nMore soon.", dto.GetProperty("payload").GetProperty("text").GetString());
        Assert.Equal(2, dto.GetProperty("version").GetInt32());
        Assert.Contains("Checkout errors", dto.GetProperty("originalPayload").GetProperty("text").GetString());
        Assert.Equal(t.Member.Id, dto.GetProperty("edits").EnumerateArray().Single().GetProperty("userId").GetGuid());

        await EditAsync(t.Owners[0], id, new { version = 2, text = "Second wording." });
        var sent = await Json(await ApproveAsync(t.Owners[0], id, 3));
        Assert.Equal("Executed", sent.GetProperty("status").GetString());
        Assert.Contains("Checkout errors", sent.GetProperty("originalPayload").GetProperty("text").GetString());
        Assert.Contains("Second wording.", Assert.Single(fixture.Http.Bodies));

        var audit = await t.Owners[0].Client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{t.ProjectId}/audit");
        Assert.Equal(2, audit.EnumerateArray().Count(a => a.GetProperty("action").GetString() == "approval.edited"));
        await using var db = fixture.CreateDbContext();
        Assert.Equal(2, await db.IncidentEvents.CountAsync(e => e.IncidentId == t.IncidentId && e.Type == "approval.edited"));
    }

    [Fact]
    public async Task A_page_opened_before_the_edit_cannot_approve_the_new_text()
    {
        var t = await TeamAsync(1);
        var id = await ProposeAsync(t, t.Member);
        await EditAsync(t.Member, id, new { version = 1, text = "New text" });
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(t.Owners[0], id, 1)).StatusCode);
        // A client that does not say which text it read is refused too, once the text has changed.
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(t.Owners[0], id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(t.Owners[0], id, new { version = 1, text = "Lost update" })).StatusCode);
        Assert.Empty(fixture.Http.Requests);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(t.Owners[0], id, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(t.Owners[0], id, new { version = 2, text = "Too late" })).StatusCode);
    }

    [Fact]
    public async Task Editing_and_approving_at_the_same_moment_never_sends_text_the_approver_did_not_read()
    {
        var t = await TeamAsync(1);
        for (var i = 0; i < 8; i++)
        {
            var id = await ProposeAsync(t, t.Member);
            var before = fixture.Http.Bodies.Count;
            var results = await Task.WhenAll(EditAsync(t.Member, id, new { version = 1, text = "SWAPPED" }), ApproveAsync(t.Owners[0], id, 1));
            Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(fixture.Http.Bodies.Skip(before), b => Assert.DoesNotContain("SWAPPED", b));
            await t.Owners[0].Client.PostAsJsonAsync($"/api/v1/approvals/{id}/reject", new { note = "next round" });
        }
    }

    [Fact]
    public async Task An_edit_clears_approvals_and_its_author_cannot_approve_when_two_are_needed()
    {
        var t = await TeamAsync(3);
        await TwoApproversAsync(t);
        var id = await ProposeAsync(t, t.Member);
        await ApproveAsync(t.Owners[0], id, 1);
        var edited = await Json(await EditAsync(t.Owners[1], id, new { version = 1, text = "Changed by an owner" }));
        Assert.Equal(0, edited.GetProperty("approvals").GetArrayLength());
        Assert.Equal("editor", edited.GetProperty("viewerBlocked").GetString());
        Assert.Equal(2, edited.GetProperty("eligibleApprovers").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(t.Owners[1], id, 2)).StatusCode);

        // A later edit by someone else does not make the earlier author an approver, and one more owner's edit leaves too few.
        await EditAsync(t.Member, id, new { version = 2, text = "Changed by the member" });
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(t.Owners[1], id, 3)).StatusCode);
        var tooFew = await EditAsync(t.Owners[2], id, new { version = 3, text = "No approvers left" });
        Assert.Equal(HttpStatusCode.Conflict, tooFew.StatusCode);
        Assert.Contains("cannot approve", await tooFew.Content.ReadAsStringAsync());

        Assert.Equal("Pending", (await Json(await ApproveAsync(t.Owners[0], id, 3))).GetProperty("status").GetString());
        Assert.Equal("Executed", (await Json(await ApproveAsync(t.Owners[2], id, 3))).GetProperty("status").GetString());
        Assert.Contains("Changed by the member", Assert.Single(fixture.Http.Bodies));
    }

    [Fact]
    public async Task Saving_the_same_text_changes_nothing()
    {
        var t = await TeamAsync(3);
        await TwoApproversAsync(t);
        var id = await ProposeAsync(t, t.Member);
        var dto = await Json(await ApproveAsync(t.Owners[0], id, 1));
        var same = await Json(await EditAsync(t.Member, id, new { version = 1, text = dto.GetProperty("payload").GetProperty("text").GetString() + "  \n" }));
        Assert.Equal(1, same.GetProperty("version").GetInt32());
        Assert.Equal(1, same.GetProperty("approvals").GetArrayLength());
    }

    [Fact]
    public async Task Only_the_proposer_and_owners_can_edit()
    {
        var t = await TeamAsync(1);
        var id = await ProposeAsync(t, t.Owners[0]);
        Assert.Equal(HttpStatusCode.Forbidden, (await EditAsync(t.Member, id, new { version = 1, text = "x" })).StatusCode);
        var (stranger, strangerId) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(new Person(stranger, strangerId), id, new { version = 1, text = "x" })).StatusCode);
    }

    [Fact]
    public async Task Edited_text_is_checked_and_secrets_are_removed()
    {
        var t = await TeamAsync(1);
        var slack = await ProposeAsync(t, t.Member);
        var fakeKey = "AKIA" + "ABCDEFGHIJKLMNOP"; // not a real key
        var dto = await Json(await EditAsync(t.Member, slack, new { version = 1, text = $"The key was {fakeKey}" }));
        Assert.DoesNotContain(fakeKey, dto.GetRawText());
        Assert.Contains("[REDACTED", dto.GetProperty("payload").GetProperty("text").GetString());

        foreach (var body in new object[]
                 {
                     new { text = "no version" }, new { version = 2, text = " " }, new { version = 2, text = new string('x', 3001) },
                     new { version = 2, summary = "a Slack message has no title" }, new { version = 2, text = "hidden \u202e order" }
                 })
            Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(t.Member, slack, body)).StatusCode);

        var jira = await ProposeAsync(t, t.Member, "jira.create_issue");
        foreach (var body in new object[]
                 {
                     new { version = 1, summary = new string('x', 251), description = "ok" }, new { version = 1, summary = "two\nlines", description = "ok" },
                     new { version = 1, summary = "ok", description = new string('x', 8001) }, new { version = 1, summary = "ok", text = "wrong field" }
                 })
            Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(t.Member, jira, body)).StatusCode);
        var ok = (await Json(await EditAsync(t.Member, jira, new { version = 1, summary = "New title", description = "New text" }))).GetProperty("payload");
        Assert.Equal(("New title", "New text", "Task"), (ok.GetProperty("summary").GetString(), ok.GetProperty("description").GetString(), ok.GetProperty("issueType").GetString()));
    }

    [Fact]
    public async Task Demo_data_keeps_its_label()
    {
        var t = await TeamAsync(1, demo: true);
        var id = await ProposeAsync(t, t.Member);
        Assert.Equal(HttpStatusCode.BadRequest, (await EditAsync(t.Member, id, new { version = 1, text = "Looks real" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(t.Member, id, new { version = 1, text = "[DEMO DATA] Shorter" })).StatusCode);
    }
}

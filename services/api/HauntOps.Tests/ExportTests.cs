using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>CSV and JSON exports of incidents and audit trails. Incident text is test data.</summary>
[Collection("postgres")]
public class ExportTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> ProjectAsync(HttpClient session, string name = "Export project") =>
        (await Ok(await session.PostAsJsonAsync("/api/v1/projects", new { name }))).GetProperty("id").GetString()!;

    private static Task<HttpResponseMessage> IncidentAsync(HttpClient session, string project, string title, string severity = "Low") =>
        session.PostAsJsonAsync("/api/v1/incidents", new { projectId = project, title, description = "Exported incident (test data).", severity });

    /// <summary>RFC 4180 reader: quoted fields may hold commas, quotes ("") and newlines.</summary>
    internal static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    [Fact]
    public async Task Incidents_export_as_csv_and_json_with_the_list_filters_and_project_access()
    {
        var (session, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = await ProjectAsync(session);
        await IncidentAsync(session, project, "Checkout fails", "High");
        // New titles are one line; incidents stored by older versions can still hold a line break.
        await using (var db = fixture.CreateDbContext())
            await db.Incidents.Where(i => i.ProjectId == Guid.Parse(project))
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Title, "Checkout fails, \"badly\"\nsecond line"));
        await IncidentAsync(session, project, "=HYPERLINK(\"http://example.test\")", "High");
        await IncidentAsync(session, project, "Low one", "Low");
        var (other, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await IncidentAsync(other, await ProjectAsync(other), "Someone else's");

        var csvResponse = await session.GetAsync($"/api/v1/incidents/export?format=csv&projectId={project}&severity=High");
        Assert.Equal(HttpStatusCode.OK, csvResponse.StatusCode);
        Assert.Equal("text/csv", csvResponse.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", csvResponse.Content.Headers.ContentDisposition!.DispositionType);
        var bytes = await csvResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var rows = ParseCsv(Encoding.UTF8.GetString(bytes[3..]));
        var header = rows[0];
        Assert.Equal(["id", "project", "title", "description", "severity", "status", "service", "source", "assignee", "origin", "occurredAt", "createdAt", "resolvedAt"], header);
        var titles = rows.Skip(1).Select(r => r[header.IndexOf("title")]).ToList();
        Assert.Equal(2, titles.Count);
        Assert.Contains("Checkout fails, \"badly\"\nsecond line", titles);
        Assert.Contains("'=HYPERLINK(\"http://example.test\")", titles); // a spreadsheet must not run it as a formula
        Assert.All(rows.Skip(1), r => Assert.Equal("High", r[header.IndexOf("severity")]));

        var json = await Ok(await session.GetAsync($"/api/v1/incidents/export?format=json&projectId={project}&severity=High"));
        Assert.False(json.GetProperty("truncated").GetBoolean());
        var items = json.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.GetProperty("title").GetString() == "=HYPERLINK(\"http://example.test\")"); // JSON keeps the raw text

        var all = await Ok(await session.GetAsync("/api/v1/incidents/export?format=json"));
        Assert.DoesNotContain("Someone else's", all.GetRawText());
        Assert.Equal(HttpStatusCode.BadRequest, (await session.GetAsync("/api/v1/incidents/export?format=xml")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync("/api/v1/incidents/export?format=csv")).StatusCode);
    }

    [Fact]
    public async Task An_export_beyond_the_row_limit_is_cut_and_says_so()
    {
        await using var factory = fixture.WithWebHostBuilder(b => b.UseSetting("Exports:MaxRows", "2"));
        var (session, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = await ProjectAsync(session);
        for (var i = 0; i < 3; i++) await IncidentAsync(session, project, $"Incident {i}");
        var limited = factory.CreateClient();
        limited.DefaultRequestHeaders.Add("Cookie", fixture.SessionCookieFor(session));

        var csv = await limited.GetAsync($"/api/v1/incidents/export?format=csv&projectId={project}");
        Assert.Equal("true", csv.Headers.GetValues("X-Export-Truncated").Single());
        Assert.Equal(3, ParseCsv((await csv.Content.ReadAsStringAsync()).TrimStart('﻿')).Count); // header + 2
        var json = await Ok(await limited.GetAsync($"/api/v1/incidents/export?format=json&projectId={project}"));
        Assert.True(json.GetProperty("truncated").GetBoolean());
        Assert.Equal(2, json.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Audit_trails_export_under_the_same_rules_as_reading_them()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = await ProjectAsync(owner, "Audited project");
        await IncidentAsync(owner, project, "Audited incident");
        var csv = await owner.GetAsync($"/api/v1/projects/{project}/audit/export?format=csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var rows = ParseCsv((await csv.Content.ReadAsStringAsync()).TrimStart('﻿'));
        Assert.Equal(["id", "createdAt", "actorEmail", "action", "targetType", "targetId", "details"], rows[0]);
        Assert.Contains(rows, r => r[3] == "incident.created");

        var future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).ToString("O"));
        var none = await Ok(await owner.GetAsync($"/api/v1/projects/{project}/audit/export?format=json&from={future}"));
        Assert.Equal(0, none.GetProperty("items").GetArrayLength());

        var (member, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = Guid.Parse(project), UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/v1/projects/{project}/audit/export?format=csv")).StatusCode);
        var (stranger, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{project}/audit/export?format=csv")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/audit/export?format=csv")).StatusCode);
        var admin = (await fixture.CreateSignedInClientAsync(isAdmin: true)).Client;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/admin/audit/export?format=json")).StatusCode);
        _ = ownerId;
    }

    [Fact]
    public async Task A_read_api_key_can_export()
    {
        var (session, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = await ProjectAsync(session);
        await IncidentAsync(session, project, "Scripted export");
        var token = (await Ok(await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "export", scope = "read" }))).GetProperty("token").GetString();
        var key = fixture.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var json = await Ok(await key.GetAsync($"/api/v1/incidents/export?format=json&projectId={project}"));
        Assert.Equal("Scripted export", json.GetProperty("items")[0].GetProperty("title").GetString());
    }
}

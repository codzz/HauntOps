using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HauntOps.Tests;

[Collection("postgres")]
public class AuthAndIsolationTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [Theory]
    [InlineData("/api/v1/projects")]
    [InlineData("/api/v1/incidents")]
    [InlineData("/api/v1/dashboard")]
    [InlineData("/api/v1/auth/me")]
    public async Task Protected_endpoints_return_401_without_a_session(string url)
    {
        var response = await fixture.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_a_wrong_password_is_rejected_and_the_cookie_is_http_only()
    {
        var (_, _) = await fixture.CreateSignedInClientAsync("login-check@example.test");
        var client = fixture.CreateClient();

        var bad = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "login-check@example.test", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);

        var good = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "login-check@example.test", password = "test-password-123!" });
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        var cookie = Assert.Single(good.Headers.GetValues("Set-Cookie"), c => c.StartsWith("hauntops.auth="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Passwords_are_stored_hashed()
    {
        var (_, userId) = await fixture.CreateSignedInClientAsync();
        await using var db = fixture.CreateDbContext();
        var user = await db.Users.FindAsync(userId);
        Assert.NotNull(user);
        Assert.DoesNotContain("test-password-123!", user!.PasswordHash);
    }

    [Fact]
    public async Task Demo_login_endpoint_does_not_exist_outside_the_demo_profile()
    {
        var response = await fixture.CreateClient().PostAsync("/api/v1/auth/demo-login", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task User_sees_only_their_own_projects_and_gets_404_for_anothers()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();

        var aliceProject = await CreateProjectAsync(alice, "Alice project");
        var bobProject = await CreateProjectAsync(bob, "Bob project");

        var aliceList = await alice.GetFromJsonAsync<List<ProjectView>>("/api/v1/projects", Json);
        Assert.Contains(aliceList!, p => p.Id == aliceProject);
        Assert.DoesNotContain(aliceList!, p => p.Id == bobProject);

        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync($"/api/v1/projects/{aliceProject}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/projects/{bobProject}")).StatusCode);
    }

    [Fact]
    public async Task Incidents_are_isolated_between_projects_for_list_detail_filter_and_create()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var aliceProject = await CreateProjectAsync(alice, "Alice project");
        var bobProject = await CreateProjectAsync(bob, "Bob project");
        var bobIncident = await CreateIncidentAsync(bob, bobProject, "Bob private outage");

        // Alice cannot read it directly, in lists, via a project filter, or via search.
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/incidents/{bobIncident}")).StatusCode);
        var list = await alice.GetFromJsonAsync<IncidentList>("/api/v1/incidents", Json);
        Assert.DoesNotContain(list!.Items, i => i.Id == bobIncident);
        var filtered = await alice.GetFromJsonAsync<IncidentList>($"/api/v1/incidents?projectId={bobProject}", Json);
        Assert.Empty(filtered!.Items);
        var searched = await alice.GetFromJsonAsync<IncidentList>("/api/v1/incidents?q=private", Json);
        Assert.DoesNotContain(searched!.Items, i => i.Id == bobIncident);

        // Alice cannot create an incident in Bob's project.
        var create = await alice.PostAsJsonAsync("/api/v1/incidents",
            new { projectId = bobProject, title = "x", description = "y", severity = "Low" });
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);

        // Dashboard counts only the caller's data.
        _ = await CreateIncidentAsync(alice, aliceProject, "Alice incident");
        var dash = await alice.GetFromJsonAsync<JsonElement>("/api/v1/dashboard", Json);
        Assert.Equal(1, dash.GetProperty("projects").GetInt32());
        Assert.Equal(1, dash.GetProperty("open").GetInt32());

        // Dashboard trends aggregate only the caller's incidents too.
        var trends = dash.GetProperty("trends");
        var daily = trends.GetProperty("daily").EnumerateArray().ToList();
        Assert.Equal(trends.GetProperty("days").GetInt32(), daily.Count);
        Assert.Equal(1, daily.Sum(d => d.GetProperty("created").GetInt32()));
        Assert.Equal(1, daily[^1].GetProperty("created").GetInt32());
        var high = trends.GetProperty("unresolvedBySeverity").EnumerateArray().Single(s => s.GetProperty("severity").GetString() == "High");
        Assert.Equal(1, high.GetProperty("count").GetInt32());
        var byProject = trends.GetProperty("unresolvedByProject").EnumerateArray().ToList();
        Assert.Single(byProject);
        Assert.Equal(aliceProject, byProject[0].GetProperty("projectId").GetGuid());
        Assert.False(trends.GetProperty("includesDemo").GetBoolean());

        // Bob can still read his own.
        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync($"/api/v1/incidents/{bobIncident}")).StatusCode);
    }

    [Fact]
    public async Task Incident_filters_and_search_work_and_escape_wildcards()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await CreateProjectAsync(client, "Filter project");
        await CreateIncidentAsync(client, project, "Database timeout", "Critical");
        await CreateIncidentAsync(client, project, "100% CPU on worker", "Low");

        var critical = await client.GetFromJsonAsync<IncidentList>($"/api/v1/incidents?projectId={project}&severity=Critical", Json);
        Assert.Single(critical!.Items);
        Assert.Equal("Database timeout", critical.Items[0].Title);

        var percent = await client.GetFromJsonAsync<IncidentList>($"/api/v1/incidents?projectId={project}&q=%25", Json);
        Assert.Single(percent!.Items); // a literal "%" matches only the title containing it
        Assert.Equal("100% CPU on worker", percent.Items[0].Title);
    }

    [Fact]
    public async Task Create_validation_returns_problem_details()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = "", repositoryUrl = "not a url" });
        Assert.Equal(HttpStatusCode.BadRequest, project.StatusCode);
        Assert.Equal("application/problem+json", project.Content.Headers.ContentType?.MediaType);

        var incident = await client.PostAsJsonAsync("/api/v1/incidents", new { projectId = Guid.NewGuid(), title = "", description = "", severity = "Low" });
        Assert.Equal(HttpStatusCode.BadRequest, incident.StatusCode);
    }

    [Fact]
    public async Task Auth_endpoints_are_rate_limited()
    {
        using var limited = fixture.WithWebHostBuilder(b => b.UseSetting("RateLimit:AuthPerMinute", "3"));
        var client = limited.CreateClient();
        HttpStatusCode last = default;
        for (var i = 0; i < 5; i++)
            last = (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.test", password = "x" })).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Demo_profile_seeds_labelled_demo_data_and_allows_demo_login()
    {
        using var demo = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_PROFILE", "demo"));
        var client = demo.CreateClient();

        var config = await client.GetFromJsonAsync<JsonElement>("/api/v1/config", Json);
        Assert.True(config.GetProperty("demoMode").GetBoolean());

        var login = await client.PostAsync("/api/v1/auth/demo-login", null);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var projects = await client.GetFromJsonAsync<List<ProjectView>>("/api/v1/projects", Json);
        Assert.Equal(2, projects!.Count);
        Assert.All(projects, p => Assert.Equal(DataOrigin.Demo, p.Origin));
        Assert.All(projects, p => Assert.Contains("DEMO DATA", p.Name));
        Assert.All(projects, p => Assert.Equal("Local", p.RepositoryKind));

        var incidents = await client.GetFromJsonAsync<IncidentList>("/api/v1/incidents", Json);
        Assert.Equal(2, incidents!.Items.Count);
        Assert.All(incidents.Items, i => Assert.Equal(DataOrigin.Demo, i.Origin));
        Assert.All(incidents.Items, i => Assert.Contains("DEMO DATA", i.Title));

        // Seeding again (a restart) adds nothing.
        using var again = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_PROFILE", "demo"));
        var second = again.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync("/api/v1/auth/demo-login", null)).StatusCode);
        Assert.Equal(2, (await second.GetFromJsonAsync<List<ProjectView>>("/api/v1/projects", Json))!.Count);
    }

    private static async Task<Guid> CreateProjectAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/v1/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProjectView>(Json))!.Id;
    }

    private static async Task<Guid> CreateIncidentAsync(HttpClient client, Guid projectId, string title, string severity = "High")
    {
        var response = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title, description = "test description", severity });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IncidentView>(Json))!.Id;
    }

    private record ProjectView(Guid Id, string Name, DataOrigin Origin, string? RepositoryKind = null);
    private record IncidentView(Guid Id, string Title, DataOrigin Origin);
    private record IncidentList(int Total, List<IncidentView> Items);
}

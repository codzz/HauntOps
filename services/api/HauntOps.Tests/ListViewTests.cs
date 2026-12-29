using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// List views: sorting, pagination and totals (.kiro/specs/list-views-sorting-pagination).
/// Bug condition exploration (design Property 1 and 4): these tests encode the expected behaviour and fail on the
/// unfixed API. Each is skipped until the task 4 sub-task that fixes it removes its Skip.
/// Random data is seeded (new Random(seed)); every failure message names its seed.
/// </summary>
[Collection("postgres")]
public class ListViewTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly int[] PageSizes = [1, 7, 25];
    private static readonly string[] Directions = ["asc", "desc"];

    public static TheoryData<int, string> IncidentSortCases() => Cases([11, 23, 47], ["createdAt", "title", "severity", "status", "project"]);
    public static TheoryData<int, string> ApprovalSortCases() => Cases([11, 23, 47], ["requestedAt", "decidedAt", "status"]);
    // Jobs and users are installation-wide, so every walk covers every row in the shared test database; two seeds keep it short.
    public static TheoryData<int, string> JobSortCases() => Cases([11, 23], ["updatedAt", "createdAt", "status", "attempts"]);
    public static TheoryData<int, string> UserSortCases() => Cases([11, 23], ["email", "name", "role", "createdAt"]);

    // ---------------------------------------------------------------- incidents (fixed by task 4.2)

    [Fact]
    public async Task Incidents_sort_by_severity_uses_severity_rank()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "severity");
        var t = Now().AddHours(-1);
        var low = Incident(projectId, "low", IncidentSeverity.Low, IncidentStatus.Open, t);
        var critical = Incident(projectId, "critical", IncidentSeverity.Critical, IncidentStatus.Open, t.AddMinutes(1));
        var medium = Incident(projectId, "medium", IncidentSeverity.Medium, IncidentStatus.Open, t.AddMinutes(2));
        var high = Incident(projectId, "high", IncidentSeverity.High, IncidentStatus.Open, t.AddMinutes(3));
        await AddAsync(low, critical, medium, high);

        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/incidents?sort=severity&dir=desc", Json);
        var severities = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("severity").GetString()!).ToArray();
        Assert.Equal(["Critical", "High", "Medium", "Low"], severities);
    }

    [Theory]
    [MemberData(nameof(IncidentSortCases))]
    public async Task Incidents_paging_walk_is_a_partition_in_total_order(int seed, string sort)
    {
        var rng = new Random(seed);
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var (_, foreignUserId) = await fixture.CreateSignedInClientAsync();

        // Two caller projects whose names may tie, and a foreign project that must never appear or be counted.
        var namePool = new[] { Word(rng), Word(rng) };
        var names = new Dictionary<Guid, string>();
        for (var p = 0; p < 2; p++)
        {
            var name = namePool[rng.Next(namePool.Length)];
            names[await ProjectAsync(userId, name)] = name;
        }
        var foreignProject = await ProjectAsync(foreignUserId, Word(rng));

        var count = rng.Next(20, 61);
        var titles = Enumerable.Range(0, 8).Select(_ => Word(rng)).ToArray();
        var start = Now().AddDays(-2);
        var times = Enumerable.Range(0, Math.Max(3, count / 3)).Select(m => start.AddMinutes(m)).ToArray(); // fewer times than rows: ties
        var mine = Enumerable.Range(0, count).Select(_ => Incident(
            names.Keys.ElementAt(rng.Next(names.Count)), titles[rng.Next(titles.Length)],
            Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng), times[rng.Next(times.Length)], Pick<DataOrigin>(rng))).ToList();
        var foreign = Enumerable.Range(0, 5).Select(_ => Incident(
            foreignProject, titles[rng.Next(titles.Length)], Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng), times[rng.Next(times.Length)])).ToList();
        await AddAsync([.. mine, .. foreign]);

        var problems = new List<string>();
        foreach (var dir in Directions)
        {
            var expected = Sorted(mine, IncidentOrder(sort, dir == "desc", names)).Select(i => i.Id).ToList();
            foreach (var take in PageSizes)
                problems.AddRange(await WalkAsync(client, $"/api/v1/incidents?sort={sort}&dir={dir}", take, expected, ReadIncidentPage,
                    $"seed {seed}, sort={sort}, dir={dir}, take={take}"));
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("")]
    [InlineData("&sort=severity&dir=desc")]
    public async Task Incidents_with_equal_sort_values_page_without_overlap_or_gap(string sortQuery)
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "ties");
        var at = Now().AddHours(-3);
        var rows = Enumerable.Range(0, 30).Select(n => Incident(projectId, $"tie{n:00}", IncidentSeverity.High, IncidentStatus.Open, at)).ToList();
        // Every row has the same created time and severity, so only the id tiebreak orders them.
        var expected = rows.Select(r => r.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        // One insert per row, highest id first. EF Core sorts a batch of inserts by key, which would store the rows in id
        // order and hide a missing tiebreak; rows that arrive over time are not stored in id order.
        foreach (var row in rows.OrderByDescending(r => r.Id.ToString(), StringComparer.Ordinal)) await AddAsync(row);
        var problems = await WalkAsync(client, $"/api/v1/incidents?x=1{sortQuery}", 25, expected, ReadIncidentPage, $"ties{sortQuery}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("sort=bogus", "sort")]
    [InlineData("dir=up", "dir")]
    [InlineData("skip=-1", "skip")]
    [InlineData("take=0", "take")]
    [InlineData("take=500", "take")]
    public async Task Invalid_incident_list_input_is_rejected_with_problem_details(string query, string parameter)
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "validation");
        await AddAsync([.. Enumerable.Range(0, 3).Select(n => Incident(projectId, $"v{n}", IncidentSeverity.Low, IncidentStatus.Open, Now().AddMinutes(-n)))]);
        var problems = await ValidationProblemsAsync(await client.GetAsync($"/api/v1/incidents?{query}"), parameter);
        Assert.True(problems.Count == 0, $"/incidents?{query}: " + string.Join("; ", problems));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Sorted_incident_pages_never_return_or_count_another_users_incidents(int seed)
    {
        var rng = new Random(seed);
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (_, bobId) = await fixture.CreateSignedInClientAsync();
        var aliceProjects = new[] { await ProjectAsync(aliceId, Word(rng)), await ProjectAsync(aliceId, Word(rng)) };
        var bobProject = await ProjectAsync(bobId, Word(rng));
        var start = Now().AddHours(-6);
        var mine = Enumerable.Range(0, rng.Next(5, 31)).Select(n => Incident(aliceProjects[rng.Next(2)], Word(rng),
            Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng), start.AddSeconds(rng.Next(0, 10)), Pick<DataOrigin>(rng))).ToList();
        var bobs = Enumerable.Range(0, rng.Next(5, 21)).Select(n => Incident(bobProject, Word(rng),
            Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng), start.AddSeconds(rng.Next(0, 10)))).ToList();
        await AddAsync([.. mine, .. bobs]);
        var bobIds = bobs.Select(i => i.Id).ToHashSet();

        var problems = new List<string>();
        foreach (var sort in new[] { "createdAt", "title", "severity", "status", "project" })
            foreach (var dir in Directions)
                for (var round = 0; round < 3; round++)
                {
                    // One of the caller's projects per request; the foreign project is checked separately below.
                    var project = aliceProjects[rng.Next(2)];
                    var matching = mine.Count(i => i.ProjectId == project);
                    var url = $"/api/v1/incidents?projectId={project}&sort={sort}&dir={dir}&skip={rng.Next(0, 12)}&take={rng.Next(1, 101)}";
                    var body = await alice.GetFromJsonAsync<JsonElement>(url, Json);
                    var total = body.GetProperty("total").GetInt32();
                    Check(problems, total == matching, $"seed {seed}: {url}: total {total}, expected {matching}");
                    foreach (var id in Ids(body.GetProperty("items"), "id"))
                        Check(problems, !bobIds.Contains(id), $"seed {seed}: {url}: returned another user's incident {id}");

                    var foreignUrl = $"/api/v1/incidents?projectId={bobProject}&sort={sort}&dir={dir}&skip=0&take=100";
                    var foreign = await alice.GetFromJsonAsync<JsonElement>(foreignUrl, Json);
                    Check(problems, foreign.GetProperty("total").GetInt32() == 0 && foreign.GetProperty("items").GetArrayLength() == 0,
                        $"seed {seed}: {foreignUrl}: another user's project was listed or counted");
                }

        // Unfiltered: every returned id is the caller's, across all of the caller's incidents.
        var all = await alice.GetFromJsonAsync<JsonElement>("/api/v1/incidents?sort=severity&dir=desc&take=100", Json);
        foreach (var id in Ids(all.GetProperty("items"), "id"))
            Check(problems, !bobIds.Contains(id), $"seed {seed}: unfiltered severity sort returned another user's incident {id}");
        Check(problems, all.GetProperty("total").GetInt32() == mine.Count,
            $"seed {seed}: unfiltered total {all.GetProperty("total").GetInt32()}, expected {mine.Count}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Severity_and_status_ranks_translate_to_postgresql()
    {
        var (_, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "ranks");
        var t = Now().AddHours(-2);
        // Alphabetical text order would be Critical, High, Low, Medium and Investigating, Open, Resolved.
        await AddAsync(
            Incident(projectId, "a", IncidentSeverity.Medium, IncidentStatus.Resolved, t),
            Incident(projectId, "b", IncidentSeverity.Low, IncidentStatus.Open, t.AddMinutes(1)),
            Incident(projectId, "c", IncidentSeverity.Critical, IncidentStatus.Investigating, t.AddMinutes(2)),
            Incident(projectId, "d", IncidentSeverity.High, IncidentStatus.Open, t.AddMinutes(3)));

        await using var db = fixture.CreateDbContext();
        var options = HauntOps.Api.Incidents.IncidentListSort.Options(db);
        var scoped = db.Incidents.AsNoTracking().Where(i => i.ProjectId == projectId);
        var bySeverity = await options.Single(o => o.Name == "severity").Order(scoped, true).Select(i => i.Severity).ToListAsync();
        Assert.Equal(new[] { IncidentSeverity.Critical, IncidentSeverity.High, IncidentSeverity.Medium, IncidentSeverity.Low }, bySeverity);
        var statusOrder = await options.Single(o => o.Name == "status").Order(scoped, false).Select(i => i.Status).ToListAsync();
        Assert.Equal(new[] { IncidentStatus.Open, IncidentStatus.Open, IncidentStatus.Investigating, IncidentStatus.Resolved }, statusOrder);
    }

    // ---------------------------------------------------------------- approvals (fixed by task 4.4)

    [Fact]
    public async Task Approvals_report_their_total_and_page_past_the_first_100()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "approvals");
        var incident = Incident(projectId, "approvals", IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-1));
        await AddAsync(incident);
        var start = Now().AddHours(-5);
        var rows = Enumerable.Range(0, 105).Select(n => Approval(projectId, incident.Id, userId, ApprovalStatus.Pending, start.AddSeconds(n))).ToList();
        await AddAsync([.. rows]);
        var expected = rows.OrderByDescending(a => a.RequestedAt).Select(a => a.Id).ToList();

        var problems = new List<string>();
        var first = await client.GetAsync("/api/v1/approvals");
        Check(problems, TotalHeader(first) == 105, $"GET /approvals: X-Total-Count is {TotalHeader(first)?.ToString() ?? "missing"}, expected 105");
        var firstIds = Ids(await first.Content.ReadFromJsonAsync<JsonElement>(), "id");
        Check(problems, firstIds.SequenceEqual(expected.Take(100)), $"GET /approvals: {firstIds.Count} items, expected the newest 100");
        var second = await client.GetAsync("/api/v1/approvals?skip=100");
        var secondIds = second.IsSuccessStatusCode ? Ids(await second.Content.ReadFromJsonAsync<JsonElement>(), "id") : [];
        Check(problems, secondIds.SequenceEqual(expected.Skip(100)),
            $"GET /approvals?skip=100: HTTP {(int)second.StatusCode}, {secondIds.Count} items, {secondIds.Intersect(firstIds).Count()} already on the first page; expected the other 5");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Incident_approvals_report_their_total_and_page_past_the_first_50()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "incident approvals");
        var incident = Incident(projectId, "incident approvals", IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-1));
        await AddAsync(incident);
        var start = Now().AddHours(-5);
        var rows = Enumerable.Range(0, 60).Select(n => Approval(projectId, incident.Id, userId, ApprovalStatus.Rejected, start.AddSeconds(n))).ToList();
        await AddAsync([.. rows]);
        var expected = rows.OrderByDescending(a => a.RequestedAt).Select(a => a.Id).ToList();

        var problems = new List<string>();
        var url = $"/api/v1/incidents/{incident.Id}/approvals";
        var first = await client.GetAsync(url);
        Check(problems, TotalHeader(first) == 60, $"GET {url}: X-Total-Count is {TotalHeader(first)?.ToString() ?? "missing"}, expected 60");
        var firstIds = Ids(await first.Content.ReadFromJsonAsync<JsonElement>(), "id");
        Check(problems, firstIds.SequenceEqual(expected.Take(50)), $"GET {url}: {firstIds.Count} items, expected the newest 50");
        var second = await client.GetAsync(url + "?skip=50");
        var secondIds = second.IsSuccessStatusCode ? Ids(await second.Content.ReadFromJsonAsync<JsonElement>(), "id") : [];
        Check(problems, secondIds.SequenceEqual(expected.Skip(50)),
            $"GET {url}?skip=50: HTTP {(int)second.StatusCode}, {secondIds.Count} items, {secondIds.Intersect(firstIds).Count()} already on the first page; expected the other 10");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [MemberData(nameof(ApprovalSortCases))]
    public async Task Approvals_paging_walk_is_a_partition_in_total_order(int seed, string sort)
    {
        var rng = new Random(seed);
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var (_, foreignUserId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, Word(rng));
        var foreignProject = await ProjectAsync(foreignUserId, Word(rng));
        var incident = Incident(projectId, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-3));
        var foreignIncident = Incident(foreignProject, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-3));
        await AddAsync(incident, foreignIncident);

        var count = rng.Next(20, 61);
        var start = Now().AddDays(-2);
        var times = Enumerable.Range(0, Math.Max(3, count / 3)).Select(m => start.AddMinutes(m)).ToArray();
        Approval Random(Guid project, Guid incidentId, Guid requester)
        {
            var status = Pick<ApprovalStatus>(rng);
            var requested = times[rng.Next(times.Length)];
            // Pending approvals are undecided; decided times tie on purpose.
            DateTimeOffset? decided = status == ApprovalStatus.Pending ? null : requested.AddMinutes(rng.Next(0, 3));
            return Approval(project, incidentId, requester, status, requested, decided, Pick<DataOrigin>(rng));
        }
        var mine = Enumerable.Range(0, count).Select(_ => Random(projectId, incident.Id, userId)).ToList();
        var foreign = Enumerable.Range(0, 5).Select(_ => Random(foreignProject, foreignIncident.Id, foreignUserId)).ToList();
        await AddAsync([.. mine, .. foreign]);

        var problems = new List<string>();
        foreach (var dir in Directions)
        {
            var expected = Sorted(mine, ApprovalOrder(sort, dir == "desc")).Select(a => a.Id).ToList();
            foreach (var take in PageSizes)
                problems.AddRange(await WalkAsync(client, $"/api/v1/approvals?sort={sort}&dir={dir}", take, expected, ReadHeaderArray("id"),
                    $"seed {seed}, sort={sort}, dir={dir}, take={take}"));
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Paged_approval_lists_never_return_or_count_another_users_approvals(int seed)
    {
        var rng = new Random(seed);
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (_, bobId) = await fixture.CreateSignedInClientAsync();
        var aliceProject = await ProjectAsync(aliceId, Word(rng));
        var bobProject = await ProjectAsync(bobId, Word(rng));
        var aliceIncident = Incident(aliceProject, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-1));
        var bobIncident = Incident(bobProject, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-1));
        await AddAsync(aliceIncident, bobIncident);
        var start = Now().AddHours(-8);
        Approval Random(Guid project, Guid incidentId, Guid requester, int n)
        {
            var status = Pick<ApprovalStatus>(rng);
            var requested = start.AddSeconds(n);
            return Approval(project, incidentId, requester, status, requested,
                status == ApprovalStatus.Pending ? null : requested.AddMinutes(1), Pick<DataOrigin>(rng));
        }
        var mine = Enumerable.Range(0, rng.Next(5, 41)).Select(n => Random(aliceProject, aliceIncident.Id, aliceId, n)).ToList();
        var bobs = Enumerable.Range(0, rng.Next(5, 21)).Select(n => Random(bobProject, bobIncident.Id, bobId, 1000 + n)).ToList();
        await AddAsync([.. mine, .. bobs]);
        var bobIds = bobs.Select(a => a.Id).ToHashSet();

        var problems = new List<string>();
        foreach (var sort in new[] { "requestedAt", "decidedAt", "status" })
            foreach (var dir in Directions)
                foreach (var decided in new bool?[] { null, true, false })
                {
                    var matching = mine.Count(a => decided is null || (a.Status != ApprovalStatus.Pending) == decided);
                    var url = $"/api/v1/approvals?sort={sort}&dir={dir}&skip={rng.Next(0, 12)}&take={rng.Next(1, 101)}"
                              + (decided is null ? "" : $"&decided={decided.Value.ToString().ToLowerInvariant()}");
                    var response = await alice.GetAsync(url);
                    Check(problems, response.StatusCode == HttpStatusCode.OK, $"seed {seed}: {url}: HTTP {(int)response.StatusCode}");
                    if (!response.IsSuccessStatusCode) continue;
                    Check(problems, TotalHeader(response) == matching, $"seed {seed}: {url}: X-Total-Count {TotalHeader(response)}, expected {matching}");
                    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                    Check(problems, body.ValueKind == JsonValueKind.Array, $"seed {seed}: {url}: body is not an array");
                    foreach (var id in Ids(body, "id"))
                        Check(problems, !bobIds.Contains(id), $"seed {seed}: {url}: returned another user's approval {id}");
                }

        foreach (var query in new[] { "", "?skip=0&take=10", "?skip=5&take=100", "?skip=-1", "?take=500" })
            Check(problems, (await alice.GetAsync($"/api/v1/incidents/{bobIncident.Id}/approvals{query}")).StatusCode == HttpStatusCode.NotFound,
                $"seed {seed}: another user's incident approvals{query} did not answer 404");
        var own = await alice.GetAsync($"/api/v1/incidents/{aliceIncident.Id}/approvals?skip=0&take=100");
        Check(problems, TotalHeader(own) == mine.Count, $"seed {seed}: own incident approvals X-Total-Count {TotalHeader(own)}, expected {mine.Count}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("/api/v1/approvals?sort=bogus", "sort")]
    [InlineData("/api/v1/approvals?dir=up", "dir")]
    [InlineData("/api/v1/approvals?skip=-1", "skip")]
    [InlineData("/api/v1/approvals?take=0", "take")]
    [InlineData("/api/v1/approvals?take=101", "take")]
    [InlineData("incident?skip=-1", "skip")]
    [InlineData("incident?take=101", "take")]
    public async Task Invalid_approval_list_input_is_rejected_with_problem_details(string url, string parameter)
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "approval validation");
        var incident = Incident(projectId, "approval validation", IncidentSeverity.Low, IncidentStatus.Open, Now().AddHours(-1));
        await AddAsync(incident);
        var path = url.StartsWith("incident", StringComparison.Ordinal) ? $"/api/v1/incidents/{incident.Id}/approvals{url["incident".Length..]}" : url;
        var problems = await ValidationProblemsAsync(await client.GetAsync(path), parameter);
        Assert.True(problems.Count == 0, $"{path}: " + string.Join("; ", problems));
    }

    // ---------------------------------------------------------------- admin jobs (fixed by task 4.6)

    [Fact]
    public async Task Admin_jobs_report_their_total_and_page_past_the_first_100()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        _ = owner;
        var projectId = await ProjectAsync(ownerId, "dead letters");
        var incident = Incident(projectId, "dead letters", IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-90));
        await AddAsync(incident);
        // Updated well in the past, so jobs other tests create stay on the first page of the default view.
        var start = Now().AddDays(-60);
        await AddJobsAsync(Enumerable.Range(0, 120).Select(n => (projectId, incident.Id, JobStatus.DeadLettered, 3, start.AddMinutes(-n), start.AddMinutes(-n))));

        await using var db = fixture.CreateDbContext();
        var expected = await db.InvestigationJobs.Where(j => j.Status == JobStatus.DeadLettered)
            .OrderByDescending(j => j.UpdatedAt).ThenBy(j => j.Id).Select(j => j.Id).ToListAsync();

        var problems = new List<string>();
        var first = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/jobs", Json);
        var total = first.TryGetProperty("total", out var t) ? t.GetInt32() : (int?)null;
        Check(problems, total == expected.Count, $"GET /admin/jobs: total is {total?.ToString() ?? "missing"}, expected {expected.Count}");
        var firstIds = Ids(first.GetProperty("items"), "jobId");
        Check(problems, firstIds.SequenceEqual(expected.Take(100)), $"GET /admin/jobs: {firstIds.Count} items, expected the first 100 of {expected.Count}");
        var second = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/jobs?skip=100", Json);
        var secondIds = Ids(second.GetProperty("items"), "jobId");
        Check(problems, secondIds.SequenceEqual(expected.Skip(100).Take(100)),
            $"GET /admin/jobs?skip=100: {secondIds.Count} items, {secondIds.Intersect(firstIds).Count()} already on the first page; expected {expected.Skip(100).Take(100).Count()}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("Bogus")]
    public async Task Admin_jobs_status_is_validated(string status)
    {
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var problems = await ValidationProblemsAsync(await admin.GetAsync($"/api/v1/admin/jobs?status={status}"), "status");
        Assert.True(problems.Count == 0, $"/admin/jobs?status={status}: " + string.Join("; ", problems));
    }

    [Theory]
    [MemberData(nameof(JobSortCases))]
    public async Task Admin_jobs_paging_walk_is_a_partition_in_total_order(int seed, string sort)
    {
        var rng = new Random(seed);
        var (_, ownerId) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var projectId = await ProjectAsync(ownerId, Word(rng));
        var incident = Incident(projectId, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-90));
        await AddAsync(incident);
        var start = Now().AddDays(-45);
        var times = Enumerable.Range(0, 6).Select(m => start.AddMinutes(m)).ToArray(); // ties
        // Not DeadLettered: the default view (and the tests that read it) keep their own rows on the first page.
        JobStatus[] statuses = [JobStatus.Queued, JobStatus.Running, JobStatus.Succeeded, JobStatus.Failed];
        await AddJobsAsync(Enumerable.Range(0, rng.Next(15, 31)).Select(_ => (projectId, incident.Id, statuses[rng.Next(statuses.Length)],
            rng.Next(0, 4), times[rng.Next(times.Length)], times[rng.Next(times.Length)])));

        // Installation-wide: the expected set is every job in the database.
        await using var db = fixture.CreateDbContext();
        var all = await db.InvestigationJobs.AsNoTracking().ToListAsync();
        var problems = new List<string>();
        foreach (var dir in Directions)
        {
            var expected = Sorted(all, JobOrder(sort, dir == "desc")).Select(j => j.Id).ToList();
            foreach (var take in PageSizes)
                problems.AddRange(await WalkAsync(admin, $"/api/v1/admin/jobs?status=All&sort={sort}&dir={dir}", take, expected, ReadJobsPage,
                    $"seed {seed}, sort={sort}, dir={dir}, take={take}"));
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    // ---------------------------------------------------------------- users (fixed by task 4.7)

    [Fact]
    public async Task Users_can_be_paged_and_sorted_by_name_with_a_total()
    {
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        await using var db = fixture.CreateDbContext();
        var total = await db.Users.CountAsync();
        var expected = await db.Users.OrderBy(u => u.DisplayName.ToLower()).ThenBy(u => u.Email).ThenBy(u => u.Id).Select(u => u.Id).Take(2).ToListAsync();

        var problems = new List<string>();
        var response = await admin.GetAsync("/api/v1/users?take=2&sort=name");
        var ids = Ids(await response.Content.ReadFromJsonAsync<JsonElement>(), "id");
        Check(problems, ids.Count == 2, $"GET /users?take=2&sort=name: {ids.Count} users, expected 2");
        Check(problems, ids.SequenceEqual(expected), "GET /users?take=2&sort=name: not the first two users by name");
        Check(problems, TotalHeader(response) == total, $"GET /users?take=2&sort=name: X-Total-Count is {TotalHeader(response)?.ToString() ?? "missing"}, expected {total}");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [MemberData(nameof(UserSortCases))]
    public async Task Users_paging_walk_is_a_partition_in_total_order(int seed, string sort)
    {
        var rng = new Random(seed);
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var names = Enumerable.Range(0, 3).Select(_ => Word(rng)).ToArray();
        var at = Now().AddDays(-30);
        await using (var insert = fixture.CreateDbContext())
        {
            for (var n = rng.Next(5, 16); n > 0; n--)
                insert.Users.Add(new User
                {
                    Id = Guid.NewGuid(), Email = $"list-{Guid.NewGuid():N}@example.test", DisplayName = names[rng.Next(names.Length)],
                    PasswordHash = "not-a-usable-hash", IsAdmin = rng.Next(4) == 0, Origin = DataOrigin.Live, CreatedAt = at.AddMinutes(rng.Next(3))
                });
            await insert.SaveChangesAsync();
        }

        // Installation-wide and ordered by text, so the reference order comes from PostgreSQL (same collation as the API).
        var problems = new List<string>();
        foreach (var dir in Directions)
        {
            var expected = await UserReferenceOrderAsync(sort, dir == "desc");
            foreach (var take in PageSizes)
                problems.AddRange(await WalkAsync(admin, $"/api/v1/users?sort={sort}&dir={dir}", take, expected, ReadHeaderArray("id"),
                    $"seed {seed}, sort={sort}, dir={dir}, take={take}"));
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    /// <summary>
    /// A paged users request keeps the <c>AdminUserDto</c> fields (no password hashes or session stamps), reports the
    /// installation-wide total, and rejects an unknown sort or an out-of-range take with problem details.
    /// </summary>
    [Fact]
    public async Task Paged_users_keep_their_fields_and_validate_parameters()
    {
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        await using var db = fixture.CreateDbContext();

        var response = await admin.GetAsync("/api/v1/users?sort=role&dir=desc&skip=0&take=100");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(await db.Users.CountAsync(), TotalHeader(response));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.All(body.EnumerateArray(), item => Assert.Equal(AdminUserFields, Names(item)));

        // Without take, every user comes back and the header still holds the total.
        var all = await admin.GetAsync("/api/v1/users");
        Assert.Equal(await db.Users.CountAsync(), TotalHeader(all));
        Assert.Equal(TotalHeader(all), (await all.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());

        foreach (var (query, parameter) in new[] { ("sort=passwordHash", "sort"), ("take=101", "take"), ("take=0", "take"), ("skip=-1", "skip"), ("dir=up", "dir") })
        {
            var problems = await ValidationProblemsAsync(await admin.GetAsync($"/api/v1/users?{query}"), parameter);
            Assert.True(problems.Count == 0, $"/users?{query}: " + string.Join("; ", problems));
        }
    }

    // ---------------------------------------------------------------- search (fixed by task 4.10)

    [Fact]
    public async Task Search_reports_totals_and_pages_past_the_first_20()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "search paging");
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var start = Now().AddHours(-2);
        var rows = Enumerable.Range(0, 25).Select(n => Incident(projectId, $"Gateway outage {marker}", IncidentSeverity.High, IncidentStatus.Open, start.AddSeconds(n))).ToList();
        await AddAsync([.. rows]);

        var problems = new List<string>();
        var first = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}", Json);
        var total = first.TryGetProperty("incidentTotal", out var t) ? t.GetInt32() : (int?)null;
        Check(problems, total == 25, $"GET /search?q=: incidentTotal is {total?.ToString() ?? "missing"}, expected 25");
        var firstIds = Ids(first.GetProperty("incidents"), "id");
        Check(problems, firstIds.Count == 20, $"GET /search?q=: {firstIds.Count} incident hits, expected 20");
        var second = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}&skip=20&kind=incidents", Json);
        var secondIds = Ids(second.GetProperty("incidents"), "id");
        var all = rows.Select(r => r.Id).ToHashSet();
        Check(problems, secondIds.Count == 5 && !secondIds.Intersect(firstIds).Any() && all.SetEquals(firstIds.Concat(secondIds)),
            $"GET /search?q=&skip=20&kind=incidents: {secondIds.Count} hits, {secondIds.Intersect(firstIds).Count()} already on the first page; expected the other 5");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("kind=bogus", "kind")]
    [InlineData("skip=-1", "skip")]
    public async Task Search_kind_and_skip_are_validated(string query, string parameter)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var problems = await ValidationProblemsAsync(await client.GetAsync($"/api/v1/search?q=timeout&{query}"), parameter);
        Assert.True(problems.Count == 0, $"/search?q=timeout&{query}: " + string.Join("; ", problems));
    }

    [Theory]
    [InlineData("skip=10001", "skip")]
    [InlineData("kind=Incidents", "kind")]
    [InlineData("kind=all", "kind")]
    public async Task Search_rejects_skip_past_the_cap_and_unknown_kinds(string query, string parameter)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var problems = await ValidationProblemsAsync(await client.GetAsync($"/api/v1/search?q=timeout&{query}"), parameter);
        Assert.True(problems.Count == 0, $"/search?q=timeout&{query}: " + string.Join("; ", problems));
    }

    /// <summary>
    /// The search totals are scalar <c>SqlQuery&lt;int&gt;</c> queries that read a column named "Value". This runs the
    /// same alias through a context with the snake_case naming convention (as the API uses) to show the convention
    /// does not rename it.
    /// </summary>
    [Fact]
    public async Task Scalar_count_alias_Value_survives_the_snake_case_naming_convention()
    {
        var (_, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, "count alias");
        await AddAsync([.. Enumerable.Range(0, 3).Select(n => Incident(projectId, $"alias{n}", IncidentSeverity.Low, IncidentStatus.Open, Now().AddMinutes(-n)))]);
        await using var db = fixture.CreateDbContext();
        var count = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*)::int AS "Value" FROM incidents i WHERE i.project_id = {projectId}
            """).SingleAsync();
        Assert.Equal(3, count);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(23)]
    [InlineData(47)]
    public async Task Search_with_kind_and_skip_returns_and_counts_only_the_callers_projects(int seed)
    {
        var rng = new Random(seed);
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (bob, bobId) = await fixture.CreateSignedInClientAsync();
        var aliceProject = await ProjectAsync(aliceId, Word(rng));
        var bobProject = await ProjectAsync(bobId, Word(rng));
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var start = Now().AddHours(-4);

        // Both users' rows hold the same marker, so only project scoping keeps Bob's rows out of Alice's results and totals.
        async Task<(List<Incident> Incidents, List<Evidence> Evidence)> SeedAsync(Guid projectId, int incidentCount, int evidenceCount)
        {
            var incidents = Enumerable.Range(0, incidentCount).Select(n =>
                Incident(projectId, $"Gateway outage {marker}", IncidentSeverity.High, IncidentStatus.Open, start.AddSeconds(n), Pick<DataOrigin>(rng))).ToList();
            await AddAsync([.. incidents]);
            var investigation = new Investigation
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidents[0].Id, Status = InvestigationStatus.Completed,
                ModelOrigin = DataOrigin.Recorded, CreatedAt = start, CompletedAt = start
            };
            await AddAsync(investigation);
            var evidence = Enumerable.Range(0, evidenceCount).Select(n => new Evidence
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = investigation.IncidentId, InvestigationId = investigation.Id,
                Type = EvidenceType.Log, Provider = "test", Title = "Error group (test data)", Summary = "test", Excerpt = $"ERROR {marker} upstream refused",
                Metadata = "{}", Reliability = 0.5m, Origin = Pick<DataOrigin>(rng), CollectedAt = start.AddSeconds(n)
            }).ToList();
            await AddAsync([.. evidence]);
            return (incidents, evidence);
        }

        var mine = await SeedAsync(aliceProject, rng.Next(21, 41), rng.Next(21, 41));
        var theirs = await SeedAsync(bobProject, rng.Next(5, 15), rng.Next(5, 15));
        var foreignIds = theirs.Incidents.Select(i => i.Id).Concat(theirs.Evidence.Select(e => e.Id)).ToHashSet();

        var problems = new List<string>();
        foreach (var (kind, field, expected) in new[]
        {
            ("incidents", "incidents", mine.Incidents.Select(i => i.Id).ToHashSet()),
            ("evidence", "evidence", mine.Evidence.Select(e => e.Id).ToHashSet()),
        })
        {
            var seen = new List<Guid>();
            var take = rng.Next(1, 21);
            for (var skip = 0; skip <= expected.Count; skip += take)
            {
                var body = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}&kind={kind}&skip={skip}&take={take}", Json);
                Check(problems, body.GetProperty("incidentTotal").GetInt32() == mine.Incidents.Count,
                    $"seed {seed}, kind={kind}, skip={skip}: incidentTotal {body.GetProperty("incidentTotal").GetInt32()}, expected {mine.Incidents.Count}");
                Check(problems, body.GetProperty("evidenceTotal").GetInt32() == mine.Evidence.Count,
                    $"seed {seed}, kind={kind}, skip={skip}: evidenceTotal {body.GetProperty("evidenceTotal").GetInt32()}, expected {mine.Evidence.Count}");
                var other = kind == "incidents" ? "evidence" : "incidents";
                Check(problems, body.GetProperty(other).GetArrayLength() == 0, $"seed {seed}, kind={kind}: {other} was not empty");
                var ids = Ids(body.GetProperty(field), "id");
                Check(problems, !ids.Any(foreignIds.Contains), $"seed {seed}, kind={kind}, skip={skip}: returned another user's {field}");
                seen.AddRange(ids);
            }
            Check(problems, seen.Count == expected.Count && seen.ToHashSet().SetEquals(expected),
                $"seed {seed}, kind={kind}, take={take}: walk saw {seen.Count} hits ({seen.Distinct().Count()} distinct), expected {expected.Count}");
        }

        // Bob sees only his own rows and counts for the same text.
        var bobView = await bob.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}&kind=evidence&skip=1", Json);
        Check(problems, bobView.GetProperty("incidentTotal").GetInt32() == theirs.Incidents.Count && bobView.GetProperty("evidenceTotal").GetInt32() == theirs.Evidence.Count,
            $"seed {seed}: Bob's totals are {bobView.GetProperty("incidentTotal").GetInt32()}/{bobView.GetProperty("evidenceTotal").GetInt32()}, expected {theirs.Incidents.Count}/{theirs.Evidence.Count}");
        Check(problems, Ids(bobView.GetProperty("evidence"), "id").All(theirs.Evidence.Select(e => e.Id).Contains),
            $"seed {seed}: Bob's evidence page holds another user's evidence");
        // A user with no projects gets the empty response with zero totals.
        var (nobody, _) = await fixture.CreateSignedInClientAsync();
        var empty = await nobody.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}&kind=incidents&skip=5", Json);
        Check(problems, empty.GetProperty("incidentTotal").GetInt32() == 0 && empty.GetProperty("evidenceTotal").GetInt32() == 0,
            $"seed {seed}: a user with no projects saw non-zero totals");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    // ---------------------------------------------------------------- preservation (design Property 2 and 3, task 3)
    // Requests without the new parameters, on datasets no larger than the default page with distinct timestamps.
    // Expected values were observed on the unfixed API and must hold after the fix.

    public static TheoryData<int> PreservationSeeds() => [11, 23, 47, 61, 89];

    private static readonly string[] IncidentFields =
        ["id", "projectId", "projectName", "title", "description", "severity", "status", "source", "origin", "occurredAt", "createdAt",
         "serviceId", "serviceName", "resolvedAt", "resolutionNote", "assigneeId", "assigneeName", "autoInvestigateSkippedAtLimit"];
    private static readonly string[] ApprovalFields =
        ["id", "projectId", "incidentId", "incidentTitle", "investigationId", "actionType", "destination", "reason", "risk", "payload", "status",
         "requestedBy", "requestedAt", "decidedBy", "decidedAt", "decisionNote", "executionResult", "externalUrl", "executedAt", "origin",
         "requiredApprovals", "approvals", "eligibleApprovers", "requestedByName", "viewerBlocked",
         "version", "edits", "originalPayload", "viewerCanEdit"];
    private static readonly string[] AdminJobFields =
        ["jobId", "investigationId", "incidentId", "incidentTitle", "projectId", "projectName", "status", "investigationStatus", "attempts",
         "maxAttempts", "lastError", "createdAt", "updatedAt"];
    private static readonly string[] AdminUserFields = ["id", "email", "displayName", "isAdmin", "origin", "createdAt", "isDisabled", "mustChangePassword", "mfaEnabled", "hasPassword"];
    private static readonly string[] IncidentHitFields =
        ["id", "projectId", "projectName", "title", "status", "severity", "origin", "occurredAt", "createdAt", "rank", "snippet"];
    private static readonly string[] EvidenceHitFields =
        ["id", "projectId", "incidentId", "investigationId", "incidentTitle", "type", "title", "origin", "collectedAt", "rank", "snippet"];
    private static readonly string[] AuditFields = ["id", "actorId", "actorEmail", "action", "targetType", "targetId", "details", "createdAt"];

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Default_incident_requests_keep_their_shape_filters_and_created_time_order(int seed)
    {
        var rng = new Random(seed);
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var (_, foreignUserId) = await fixture.CreateSignedInClientAsync();
        var projects = new[] { await ProjectAsync(userId, Word(rng)), await ProjectAsync(userId, Word(rng)) };
        var foreignProject = await ProjectAsync(foreignUserId, Word(rng));
        var titles = Enumerable.Range(0, 6).Select(_ => Word(rng)).ToArray();
        var count = rng.Next(0, 51);
        // Distinct created times in shuffled insert order.
        var start = Now().AddDays(-1);
        var mine = Enumerable.Range(0, count).OrderBy(_ => rng.Next()).Select(n => Incident(projects[rng.Next(2)], titles[rng.Next(titles.Length)],
            Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng), start.AddSeconds(n), Pick<DataOrigin>(rng))).ToList();
        var foreign = Enumerable.Range(0, 5).Select(n => Incident(foreignProject, titles[0], IncidentSeverity.High, IncidentStatus.Open, start.AddSeconds(100 + n))).ToList();
        await AddAsync([.. mine, .. foreign]);

        // Reference: the original handler, OrderByDescending(CreatedAt).Skip(Math.Max(0, skip)).Take(Math.Clamp(take ?? 50, 1, 100)).
        List<Guid> Reference(IEnumerable<Incident> matching, int skip, int take) =>
            matching.OrderByDescending(i => i.CreatedAt).Skip(skip).Take(take).Select(i => i.Id).ToList();

        var problems = new List<string>();
        async Task CheckAsync(string query, IEnumerable<Incident> matching, int skip, int take)
        {
            var label = $"seed {seed}: GET /incidents{query}";
            var response = await client.GetAsync("/api/v1/incidents" + query);
            Check(problems, response.StatusCode == HttpStatusCode.OK, $"{label}: HTTP {(int)response.StatusCode}");
            if (response.StatusCode != HttpStatusCode.OK) return;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Check(problems, Names(body).SequenceEqual(["total", "items"]), $"{label}: body fields {string.Join(",", Names(body))}");
            var list = matching.ToList();
            Check(problems, body.GetProperty("total").GetInt32() == list.Count, $"{label}: total {body.GetProperty("total").GetInt32()}, expected {list.Count}");
            var items = body.GetProperty("items");
            Check(problems, Ids(items, "id").SequenceEqual(Reference(list, skip, take)), $"{label}: ids differ from the created-time-descending reference");
            foreach (var item in items.EnumerateArray())
                Check(problems, Names(item).SequenceEqual(IncidentFields), $"{label}: item fields {string.Join(",", Names(item))}");
        }

        await CheckAsync("", mine, 0, 50);
        await CheckAsync("?take=10", mine, 0, 10);
        await CheckAsync("?take=100", mine, 0, 100);

        // Random filters, skip and take accepted today.
        for (var round = 0; round < 4; round++)
        {
            var query = new List<string>();
            IEnumerable<Incident> matching = mine;
            if (rng.Next(2) == 0) { var s = Pick<IncidentStatus>(rng); query.Add($"status={s}"); matching = matching.Where(i => i.Status == s); }
            if (rng.Next(2) == 0) { var s = Pick<IncidentSeverity>(rng); query.Add($"severity={s}"); matching = matching.Where(i => i.Severity == s); }
            if (rng.Next(2) == 0) { var p = projects[rng.Next(2)]; query.Add($"projectId={p}"); matching = matching.Where(i => i.ProjectId == p); }
            if (rng.Next(2) == 0)
            {
                var q = titles[rng.Next(titles.Length)];
                query.Add($"q={q}");
                matching = matching.Where(i => i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Description.Contains(q, StringComparison.OrdinalIgnoreCase));
            }
            var skip = rng.Next(0, count + 2);
            var take = rng.Next(1, 101);
            query.Add($"skip={skip}");
            query.Add($"take={take}");
            await CheckAsync("?" + string.Join('&', query), matching, skip, take);
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Default_approval_lists_keep_their_array_body_and_requested_time_order(int seed)
    {
        var rng = new Random(seed);
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, Word(rng));
        var incidents = new[]
        {
            Incident(projectId, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-2)),
            Incident(projectId, Word(rng), IncidentSeverity.Low, IncidentStatus.Open, Now().AddDays(-2).AddSeconds(1))
        };
        await AddAsync(incidents);
        var start = Now().AddDays(-1);
        var rows = Enumerable.Range(0, rng.Next(0, 101)).OrderBy(_ => rng.Next()).Select(n =>
        {
            var status = Pick<ApprovalStatus>(rng);
            var requested = start.AddSeconds(n);
            return Approval(projectId, incidents[rng.Next(2)].Id, userId, status, requested,
                status == ApprovalStatus.Pending ? null : requested.AddMinutes(1), Pick<DataOrigin>(rng));
        }).ToList();
        await AddAsync([.. rows]);

        var problems = new List<string>();
        async Task CheckAsync(string url, IEnumerable<Approval> matching, int take)
        {
            var label = $"seed {seed}: GET {url}";
            var body = await client.GetFromJsonAsync<JsonElement>(url, Json);
            Check(problems, body.ValueKind == JsonValueKind.Array, $"{label}: body is {body.ValueKind}, expected an array");
            if (body.ValueKind != JsonValueKind.Array) return;
            var expected = matching.OrderByDescending(a => a.RequestedAt).Take(take).Select(a => a.Id).ToList();
            Check(problems, Ids(body, "id").SequenceEqual(expected), $"{label}: ids differ from the requested-time-descending reference");
            foreach (var item in body.EnumerateArray())
                Check(problems, Names(item).SequenceEqual(ApprovalFields), $"{label}: item fields {string.Join(",", Names(item))}");
        }

        await CheckAsync("/api/v1/approvals", rows, 100);
        await CheckAsync("/api/v1/approvals?status=Pending", rows.Where(a => a.Status == ApprovalStatus.Pending), 100);
        var status = Pick<ApprovalStatus>(rng);
        await CheckAsync($"/api/v1/approvals?status={status}", rows.Where(a => a.Status == status), 100);
        foreach (var incident in incidents)
            await CheckAsync($"/api/v1/incidents/{incident.Id}/approvals", rows.Where(a => a.IncidentId == incident.Id), 50);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Default_admin_jobs_view_keeps_counts_dead_lettered_default_and_updated_time_order(int seed)
    {
        var rng = new Random(seed);
        var (_, ownerId) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var projectId = await ProjectAsync(ownerId, Word(rng));
        var incident = Incident(projectId, Word(rng), IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-90));
        await AddAsync(incident);
        // Distinct updated times in the past, so jobs that other tests create stay first in the default view.
        var start = Now().AddDays(-20).AddMinutes(-seed * 100);
        await AddJobsAsync(Enumerable.Range(0, rng.Next(0, 31)).Select(n =>
            (projectId, incident.Id, Pick<JobStatus>(rng), rng.Next(0, 4), start.AddMinutes(-n), start.AddMinutes(-n))));

        // Installation-wide: the reference is the original query over the whole table.
        await using var db = fixture.CreateDbContext();
        var counts = await db.InvestigationJobs.GroupBy(j => j.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);

        var problems = new List<string>();
        async Task CheckAsync(string query, JobStatus wanted)
        {
            var label = $"seed {seed}: GET /admin/jobs{query}";
            // Id tiebreak: other tests in this class insert jobs with tied updated times, where the original order was undefined.
            var expected = await db.InvestigationJobs.Where(j => j.Status == wanted).OrderByDescending(j => j.UpdatedAt).ThenBy(j => j.Id).Take(100).Select(j => j.Id).ToListAsync();
            var body = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/jobs" + query, Json);
            // The fix may add fields (a total); these must stay.
            Check(problems, new[] { "counts", "items" }.All(Names(body).Contains), $"{label}: body fields {string.Join(",", Names(body))}");
            var countsBody = body.GetProperty("counts");
            Check(problems, Names(countsBody).SequenceEqual(Enum.GetNames<JobStatus>()), $"{label}: counts keys {string.Join(",", Names(countsBody))}");
            foreach (var s in Enum.GetValues<JobStatus>())
                Check(problems, countsBody.GetProperty(s.ToString()).GetInt32() == counts.GetValueOrDefault(s), $"{label}: counts.{s} differs");
            var items = body.GetProperty("items");
            Check(problems, Ids(items, "jobId").SequenceEqual(expected), $"{label}: ids differ from the updated-time-descending {wanted} reference");
            foreach (var item in items.EnumerateArray())
                Check(problems, Names(item).SequenceEqual(AdminJobFields), $"{label}: item fields {string.Join(",", Names(item))}");
        }

        await CheckAsync("", JobStatus.DeadLettered);
        await CheckAsync("?status=DeadLettered", JobStatus.DeadLettered);
        var other = Pick<JobStatus>(rng);
        await CheckAsync($"?status={other}", other);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(23)]
    public async Task Default_user_list_is_every_user_ordered_by_email(int seed)
    {
        var rng = new Random(seed);
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        await using (var insert = fixture.CreateDbContext())
        {
            for (var n = rng.Next(0, 6); n > 0; n--)
                insert.Users.Add(new User
                {
                    Id = Guid.NewGuid(), Email = $"{Word(rng)}-{Guid.NewGuid():N}@example.test", DisplayName = Word(rng),
                    PasswordHash = "not-a-usable-hash", IsAdmin = rng.Next(3) == 0, Origin = Pick<DataOrigin>(rng), CreatedAt = Now().AddMinutes(-n)
                });
            await insert.SaveChangesAsync();
        }
        await using var db = fixture.CreateDbContext();
        var expected = await db.Users.OrderBy(u => u.Email).Select(u => u.Id).ToListAsync();

        var body = await admin.GetFromJsonAsync<JsonElement>("/api/v1/users", Json);
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.Equal(expected, Ids(body, "id"));
        Assert.All(body.EnumerateArray(), item => Assert.Equal(AdminUserFields, Names(item)));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Default_search_keeps_its_shape_and_returns_up_to_20_hits_per_kind(int seed)
    {
        var rng = new Random(seed);
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(userId, Word(rng));
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var start = Now().AddHours(-6);
        // Identical text, so every hit has the same rank and the original order falls back to the time column.
        var incidents = Enumerable.Range(0, rng.Next(0, 21)).OrderBy(_ => rng.Next()).Select(n =>
            Incident(projectId, $"Gateway outage {marker}", IncidentSeverity.High, IncidentStatus.Open, start.AddSeconds(n), Pick<DataOrigin>(rng))).ToList();
        await AddAsync([.. incidents]);
        var evidence = new List<Evidence>();
        if (incidents.Count > 0)
        {
            var investigation = new Investigation
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidents[0].Id, Status = InvestigationStatus.Completed,
                ModelOrigin = DataOrigin.Recorded, CreatedAt = start, CompletedAt = start
            };
            await AddAsync(investigation);
            evidence = Enumerable.Range(0, rng.Next(0, 6)).Select(n => new Evidence
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = investigation.IncidentId, InvestigationId = investigation.Id,
                Type = EvidenceType.Log, Provider = "test", Title = "Error group (test data)", Summary = "test", Excerpt = $"ERROR {marker} upstream refused",
                Metadata = "{}", Reliability = 0.5m, Origin = Pick<DataOrigin>(rng), CollectedAt = start.AddSeconds(n)
            }).ToList();
            await AddAsync([.. evidence]);
        }

        var body = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}", Json);
        // The fix may add total fields; these must stay.
        Assert.True(new[] { "query", "incidents", "evidence" }.All(Names(body).Contains), $"seed {seed}: body fields {string.Join(",", Names(body))}");
        Assert.Equal(marker, body.GetProperty("query").GetString());
        Assert.Equal(incidents.OrderByDescending(i => i.CreatedAt).Take(20).Select(i => i.Id), Ids(body.GetProperty("incidents"), "id"));
        Assert.Equal(evidence.OrderByDescending(e => e.CollectedAt).Take(20).Select(e => e.Id), Ids(body.GetProperty("evidence"), "id"));
        Assert.All(body.GetProperty("incidents").EnumerateArray(), hit => Assert.Equal(IncidentHitFields, Names(hit)));
        Assert.All(body.GetProperty("evidence").EnumerateArray(), hit => Assert.Equal(EvidenceHitFields, Names(hit)));
        Assert.All(body.GetProperty("incidents").EnumerateArray(), hit =>
            Assert.Equal(incidents.Single(i => i.Id == hit.GetProperty("id").GetGuid()).Origin.ToString(), hit.GetProperty("origin").GetString()));
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Audit_trail_pages_newest_first_by_before_id_in_pages_of_100(int seed)
    {
        var rng = new Random(seed);
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(ownerId, Word(rng));
        var otherProject = await ProjectAsync(ownerId, Word(rng));
        await AddAsync(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
        var count = rng.Next(0, 251);
        await using (var insert = fixture.CreateDbContext())
        {
            for (var n = 0; n < count; n++)
            {
                // Interleave another project's entries, which must never appear.
                var target = rng.Next(4) == 0 ? otherProject : projectId;
                insert.AuditEvents.Add(new AuditEvent
                {
                    ProjectId = target, ActorId = ownerId, ActorEmail = "owner@example.test", Action = "list.test", TargetType = "test",
                    TargetId = n.ToString(), Details = "{}", CreatedAt = Now()
                });
            }
            await insert.SaveChangesAsync();
        }
        await using var db = fixture.CreateDbContext();
        var expected = await db.AuditEvents.Where(a => a.ProjectId == projectId).OrderByDescending(a => a.Id).Select(a => a.Id).ToListAsync();

        var seen = new List<long>();
        long? beforeId = null;
        while (true)
        {
            var page = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/audit" + (beforeId is null ? "" : $"?beforeId={beforeId}"), Json);
            Assert.Equal(JsonValueKind.Array, page.ValueKind);
            var ids = page.EnumerateArray().Select(e => e.GetProperty("id").GetInt64()).ToList();
            Assert.Equal(expected.Where(id => beforeId is null || id < beforeId).Take(100), ids);
            Assert.All(page.EnumerateArray(), e => Assert.Equal(AuditFields, Names(e)));
            seen.AddRange(ids);
            if (ids.Count < 100) break;
            beforeId = ids[^1];
        }
        Assert.Equal(expected, seen);

        foreach (var query in new[] { "", $"?beforeId={long.MaxValue}" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/v1/projects/{projectId}/audit{query}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/audit{query}")).StatusCode);
        }
    }

    /// <summary>Task 4.5: the audit card's "Load older events" walk over 230 events, and non-members refused as before.</summary>
    [Fact]
    public async Task Audit_before_id_paging_over_230_events_returns_100_100_30_and_refuses_non_members()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(ownerId, "audit walk");
        await AddAsync(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
        await using (var insert = fixture.CreateDbContext())
        {
            for (var n = 0; n < 230; n++)
                insert.AuditEvents.Add(new AuditEvent
                {
                    ProjectId = projectId, ActorId = ownerId, ActorEmail = "owner@example.test", Action = "list.test", TargetType = "test",
                    TargetId = n.ToString(), Details = "{}", CreatedAt = Now()
                });
            await insert.SaveChangesAsync();
        }

        var sizes = new List<int>();
        var seen = new List<long>();
        long? beforeId = null;
        for (var round = 0; round < 5; round++)
        {
            var page = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/audit" + (beforeId is null ? "" : $"?beforeId={beforeId}"), Json);
            var ids = page.EnumerateArray().Select(e => e.GetProperty("id").GetInt64()).ToList();
            Assert.Equal(ids.OrderByDescending(id => id), ids);
            sizes.Add(ids.Count);
            seen.AddRange(ids);
            if (ids.Count < 100) break;
            beforeId = ids.Min();
        }
        Assert.Equal(new[] { 100, 100, 30 }, sizes);
        Assert.Equal(230, seen.Distinct().Count());

        foreach (var query in new[] { "", $"?beforeId={seen[150]}" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/v1/projects/{projectId}/audit{query}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/audit{query}")).StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(PreservationSeeds))]
    public async Task Lists_never_return_or_count_another_users_records_and_keep_origin(int seed)
    {
        var rng = new Random(seed);
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (_, bobId) = await fixture.CreateSignedInClientAsync();
        var aliceProjects = new[] { await ProjectAsync(aliceId, Word(rng)), await ProjectAsync(aliceId, Word(rng)) };
        var bobProject = await ProjectAsync(bobId, Word(rng));
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var start = Now().AddHours(-12);
        Incident Random(Guid project, int n) => Incident(project, $"{marker} {Word(rng)}", Pick<IncidentSeverity>(rng), Pick<IncidentStatus>(rng),
            start.AddSeconds(n), Pick<DataOrigin>(rng));
        var mine = Enumerable.Range(0, rng.Next(1, 41)).Select(n => Random(aliceProjects[rng.Next(2)], n)).ToList();
        var bobs = Enumerable.Range(0, rng.Next(1, 21)).Select(n => Random(bobProject, 1000 + n)).ToList();
        await AddAsync([.. mine, .. bobs]);
        var approvals = mine.Concat(bobs).Where(_ => rng.Next(2) == 0).Select((i, n) =>
            Approval(i.ProjectId, i.Id, i.ProjectId == bobProject ? bobId : aliceId, Pick<ApprovalStatus>(rng), start.AddSeconds(n), null, Pick<DataOrigin>(rng))).ToList();
        await AddAsync([.. approvals]);
        var bobIds = bobs.Select(i => i.Id).Concat(approvals.Where(a => a.ProjectId == bobProject).Select(a => a.Id)).ToHashSet();
        var origins = mine.ToDictionary(i => i.Id, i => i.Origin.ToString());
        foreach (var a in approvals) origins[a.Id] = a.Origin.ToString();

        var problems = new List<string>();
        void CheckItems(string label, JsonElement items)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = item.GetProperty("id").GetGuid();
                Check(problems, !bobIds.Contains(id), $"{label}: returned another user's record {id}");
                Check(problems, origins.TryGetValue(id, out var origin) && item.GetProperty("origin").GetString() == origin, $"{label}: origin of {id} not kept");
            }
        }

        for (var round = 0; round < 6; round++)
        {
            var query = new List<string>();
            IEnumerable<Incident> matching = mine;
            if (rng.Next(2) == 0) { var s = Pick<IncidentStatus>(rng); query.Add($"status={s}"); matching = matching.Where(i => i.Status == s); }
            if (rng.Next(2) == 0) { var s = Pick<IncidentSeverity>(rng); query.Add($"severity={s}"); matching = matching.Where(i => i.Severity == s); }
            switch (rng.Next(3))
            {
                case 0: var p = aliceProjects[rng.Next(2)]; query.Add($"projectId={p}"); matching = matching.Where(i => i.ProjectId == p); break;
                case 1: query.Add($"projectId={bobProject}"); matching = []; break;
            }
            if (rng.Next(2) == 0) query.Add($"q={marker}");
            query.Add($"skip={rng.Next(0, 10)}");
            query.Add($"take={rng.Next(1, 101)}");
            var label = $"seed {seed}: GET /incidents?{string.Join('&', query)}";
            var body = await alice.GetFromJsonAsync<JsonElement>("/api/v1/incidents?" + string.Join('&', query), Json);
            Check(problems, body.GetProperty("total").GetInt32() == matching.Count(), $"{label}: total {body.GetProperty("total").GetInt32()}, expected {matching.Count()}");
            CheckItems(label, body.GetProperty("items"));
        }

        foreach (var url in new[] { "/api/v1/approvals", $"/api/v1/approvals?status={Pick<ApprovalStatus>(rng)}" })
            CheckItems($"seed {seed}: GET {url}", await alice.GetFromJsonAsync<JsonElement>(url, Json));
        foreach (var incident in mine.Take(3))
            CheckItems($"seed {seed}: GET incident approvals", await alice.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incident.Id}/approvals", Json));
        Check(problems, (await alice.GetAsync($"/api/v1/incidents/{bobs[0].Id}/approvals")).StatusCode == HttpStatusCode.NotFound,
            $"seed {seed}: another user's incident approvals did not answer 404");

        var search = await alice.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}&take={rng.Next(1, 51)}", Json);
        CheckItems($"seed {seed}: GET /search", search.GetProperty("incidents"));
        Check(problems, (await alice.GetAsync($"/api/v1/search?q={marker}&projectId={bobProject}")).StatusCode == HttpStatusCode.NotFound,
            $"seed {seed}: search in another user's project did not answer 404");
        foreach (var query in new[] { "", "?beforeId=1000000" })
            Check(problems, (await alice.GetAsync($"/api/v1/projects/{bobProject}/audit{query}")).StatusCode == HttpStatusCode.NotFound,
                $"seed {seed}: another user's audit{query} did not answer 404");
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Capped_investigation_lists_count_only_accessible_rows_in_X_Total_Count()
    {
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (bob, bobId) = await fixture.CreateSignedInClientAsync();
        var aliceProject = await ProjectAsync(aliceId, "Capped lists (alice)");
        var bobProject = await ProjectAsync(bobId, "Capped lists (bob)");
        var start = Now().AddHours(-6);

        async Task<Investigation> InvestigationAsync(Guid projectId)
        {
            var incident = Incident(projectId, "Capped list test", IncidentSeverity.High, IncidentStatus.Investigating, start);
            await AddAsync(incident);
            var investigation = new Investigation
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incident.Id, Status = InvestigationStatus.Completed,
                ModelOrigin = DataOrigin.Recorded, CreatedAt = start, CompletedAt = start
            };
            await AddAsync(investigation);
            return investigation;
        }

        // Rows are written under rowProject, so rows on Alice's investigation that belong to Bob's project are ones she cannot see.
        async Task SeedAsync(Investigation inv, Guid rowProject, int evidence, int hypotheses, int testRuns)
        {
            await AddAsync([.. Enumerable.Range(0, evidence).Select(n => new Evidence
            {
                Id = Guid.NewGuid(), ProjectId = rowProject, IncidentId = inv.IncidentId, InvestigationId = inv.Id, Type = EvidenceType.Log,
                Provider = "test", Title = "Capped list evidence (test data)", Summary = "test", Metadata = "{}", Reliability = 0.5m,
                CollectedAt = start.AddSeconds(n)
            })]);
            await AddAsync([.. Enumerable.Range(0, hypotheses).Select(n => new Hypothesis
            {
                Id = Guid.NewGuid(), ProjectId = rowProject, InvestigationId = inv.Id, Rank = n + 1, Kind = "other_change",
                Explanation = "Capped list hypothesis (test data)", ScoreRationale = "test"
            })]);
            await AddAsync([.. Enumerable.Range(0, testRuns).Select(n => new TestRun
            {
                Id = Guid.NewGuid(), ProjectId = rowProject, InvestigationId = inv.Id, CommitSha = new string('a', 40), Role = "suspect",
                Runner = "test", Target = "", Status = TestRunStatus.Passed, ExitCode = 0, DurationMs = 10, OutputTail = "test data",
                CreatedAt = start.AddSeconds(n)
            })]);
        }

        var mine = await InvestigationAsync(aliceProject);
        var bobs = await InvestigationAsync(bobProject);
        await SeedAsync(mine, aliceProject, 205, 23, 53);
        await SeedAsync(mine, bobProject, 9, 7, 8);
        await SeedAsync(bobs, bobProject, 3, 2, 1);

        var problems = new List<string>();
        async Task Expect(HttpClient client, string url, int length, int total)
        {
            var response = await client.GetAsync(url);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
            Check(problems, body.ValueKind == JsonValueKind.Array && body.GetArrayLength() == length,
                $"GET {url}: body is not an array of {length}");
            Check(problems, TotalHeader(response) == total, $"GET {url}: X-Total-Count is {TotalHeader(response)?.ToString() ?? "missing"}, expected {total}");
        }

        // Over the cap: the body keeps its limit, the header counts Alice's rows only, not the 9/7/8 rows of Bob's project.
        await Expect(alice, $"/api/v1/incidents/{mine.IncidentId}/evidence?investigationId={mine.Id}", 200, 205);
        await Expect(alice, $"/api/v1/incidents/{mine.IncidentId}/evidence", 200, 205);
        await Expect(alice, $"/api/v1/investigations/{mine.Id}/hypotheses", 20, 23);
        await Expect(alice, $"/api/v1/investigations/{mine.Id}/test-runs", 50, 53);
        // Under the cap the header equals the body length.
        await Expect(bob, $"/api/v1/incidents/{bobs.IncidentId}/evidence?investigationId={bobs.Id}", 3, 3);
        await Expect(bob, $"/api/v1/investigations/{bobs.Id}/hypotheses", 2, 2);
        await Expect(bob, $"/api/v1/investigations/{bobs.Id}/test-runs", 1, 1);
        // Another user's investigation answers 404 without a count.
        foreach (var url in new[]
                 {
                     $"/api/v1/incidents/{mine.IncidentId}/evidence", $"/api/v1/investigations/{mine.Id}/hypotheses",
                     $"/api/v1/investigations/{mine.Id}/test-runs"
                 })
        {
            var response = await bob.GetAsync(url);
            Check(problems, response.StatusCode == HttpStatusCode.NotFound && TotalHeader(response) is null,
                $"GET {url} as another user: {(int)response.StatusCode}, X-Total-Count {TotalHeader(response)?.ToString() ?? "missing"}");
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Admin_lists_answer_403_to_non_admins_for_any_parameters()
    {
        var (member, _) = await fixture.CreateSignedInClientAsync();
        string[] urls =
        [
            "/api/v1/admin/jobs", "/api/v1/admin/jobs?status=DeadLettered", "/api/v1/admin/jobs?status=Failed&sort=attempts&dir=asc&skip=100&take=25",
            "/api/v1/admin/jobs?sort=bogus&skip=-1&take=500",
            "/api/v1/users", "/api/v1/users?sort=name&dir=desc&skip=0&take=2", "/api/v1/users?sort=passwordHash&skip=-1&take=0"
        ];
        foreach (var url in urls)
            Assert.True((await member.GetAsync(url)).StatusCode == HttpStatusCode.Forbidden, $"{url} did not answer 403 to a non-admin");
    }

    /// <summary>
    /// Found while writing the preservation tests: the admin check is an endpoint filter, which runs after parameter
    /// binding, so a job status that is not a JobStatus name fails binding before a non-admin is refused (HTTP 500 in the
    /// Development test host, 400 elsewhere). Task 4.6 binds status as a string and validates it inside the handler,
    /// after the admin filter, so this answers 403.
    /// </summary>
    [Theory]
    [InlineData("All")]
    [InlineData("Bogus")]
    [InlineData("3")]
    public async Task Admin_jobs_answer_403_to_non_admins_for_any_status_value(string status)
    {
        var (member, _) = await fixture.CreateSignedInClientAsync();
        var response = await member.GetAsync($"/api/v1/admin/jobs?status={status}");
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"/admin/jobs?status={status}: HTTP {(int)response.StatusCode} to a non-admin, expected 403");
    }

    /// <summary>
    /// Admin endpoints are installation-wide by design but return operational metadata only: whatever the paging and sort
    /// parameters, the body is counts, total and items, and every item has exactly the <c>AdminJobDto</c> fields
    /// (no evidence, logs or credentials).
    /// </summary>
    [Theory]
    [InlineData("?status=All")]
    [InlineData("?status=all&sort=status&dir=desc&take=5")]
    [InlineData("?status=Failed&sort=attempts&dir=asc&skip=1&take=10")]
    [InlineData("?sort=createdAt&take=1")]
    public async Task Admin_jobs_return_only_operational_fields_for_every_parameter_combination(string query)
    {
        var (_, ownerId) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var projectId = await ProjectAsync(ownerId, "operational fields");
        var incident = Incident(projectId, "operational fields", IncidentSeverity.High, IncidentStatus.Open, Now().AddDays(-90));
        await AddAsync(incident);
        var at = Now().AddDays(-50);
        await AddJobsAsync([(projectId, incident.Id, JobStatus.Failed, 2, at, at), (projectId, incident.Id, JobStatus.DeadLettered, 3, at, at)]);

        var response = await admin.GetAsync("/api/v1/admin/jobs" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "counts", "total", "items" }, Names(body));
        Assert.True(body.GetProperty("items").GetArrayLength() <= body.GetProperty("total").GetInt32());
        Assert.All(body.GetProperty("items").EnumerateArray(), item => Assert.Equal(AdminJobFields, Names(item)));
    }

    // ---------------------------------------------------------------- expected orders (design "expectedBehavior")

    private static int SeverityRank(IncidentSeverity s) => s switch
    {
        IncidentSeverity.Critical => 3, IncidentSeverity.High => 2, IncidentSeverity.Medium => 1, _ => 0
    };

    private static int StatusRank(IncidentStatus s) => s switch
    {
        IncidentStatus.Open => 0, IncidentStatus.Investigating => 1, _ => 2
    };

    /// <summary>PostgreSQL orders uuid values by their bytes, which is the ordinal order of the lower-case text form.</summary>
    private static int CompareIds(Guid a, Guid b) => string.CompareOrdinal(a.ToString(), b.ToString());

    private static List<T> Sorted<T>(IEnumerable<T> rows, Comparison<T> order)
    {
        var list = rows.ToList();
        list.Sort(order);
        return list;
    }

    /// <summary>Primary key in the requested direction, then created time descending, then id ascending.</summary>
    private static Comparison<Incident> IncidentOrder(string sort, bool descending, IReadOnlyDictionary<Guid, string> projectNames) => (a, b) =>
    {
        var c = sort switch
        {
            "createdAt" => a.CreatedAt.CompareTo(b.CreatedAt),
            // Titles and project names are lower-case letters and digits, so ordinal order matches PostgreSQL collation.
            "title" => string.CompareOrdinal(a.Title.ToLowerInvariant(), b.Title.ToLowerInvariant()),
            "severity" => SeverityRank(a.Severity).CompareTo(SeverityRank(b.Severity)),
            "status" => StatusRank(a.Status).CompareTo(StatusRank(b.Status)),
            "project" => string.CompareOrdinal(projectNames[a.ProjectId].ToLowerInvariant(), projectNames[b.ProjectId].ToLowerInvariant()),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        if (descending) c = -c;
        if (c == 0 && sort != "createdAt") c = b.CreatedAt.CompareTo(a.CreatedAt);
        return c != 0 ? c : CompareIds(a.Id, b.Id);
    };

    /// <summary>Design "API: approvals": decided time keeps undecided approvals last; tiebreak requested time descending, then id.</summary>
    private static Comparison<Approval> ApprovalOrder(string sort, bool descending) => (a, b) =>
    {
        var c = 0;
        if (sort == "decidedAt") c = (a.DecidedAt is null).CompareTo(b.DecidedAt is null);
        if (c != 0) return c;
        c = sort switch
        {
            "requestedAt" => a.RequestedAt.CompareTo(b.RequestedAt),
            "decidedAt" => Nullable.Compare(a.DecidedAt, b.DecidedAt),
            "status" => ((int)a.Status).CompareTo((int)b.Status),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        if (descending) c = -c;
        if (c == 0 && sort != "requestedAt") c = b.RequestedAt.CompareTo(a.RequestedAt);
        return c != 0 ? c : CompareIds(a.Id, b.Id);
    };

    /// <summary>Design "API: admin jobs": tiebreak updated time descending, then id.</summary>
    private static Comparison<InvestigationJob> JobOrder(string sort, bool descending) => (a, b) =>
    {
        var c = sort switch
        {
            "updatedAt" => a.UpdatedAt.CompareTo(b.UpdatedAt),
            "createdAt" => a.CreatedAt.CompareTo(b.CreatedAt),
            "status" => ((int)a.Status).CompareTo((int)b.Status),
            "attempts" => a.Attempts.CompareTo(b.Attempts),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        if (descending) c = -c;
        if (c == 0 && sort != "updatedAt") c = b.UpdatedAt.CompareTo(a.UpdatedAt);
        return c != 0 ? c : CompareIds(a.Id, b.Id);
    };

    /// <summary>Design "API: users": tiebreak email, then id.</summary>
    private async Task<List<Guid>> UserReferenceOrderAsync(string sort, bool descending)
    {
        await using var db = fixture.CreateDbContext();
        var users = db.Users.AsNoTracking();
        var ordered = (sort, descending) switch
        {
            ("email", false) => users.OrderBy(u => u.Email),
            ("email", true) => users.OrderByDescending(u => u.Email),
            ("name", false) => users.OrderBy(u => u.DisplayName.ToLower()).ThenBy(u => u.Email),
            ("name", true) => users.OrderByDescending(u => u.DisplayName.ToLower()).ThenBy(u => u.Email),
            ("role", false) => users.OrderBy(u => u.IsAdmin).ThenBy(u => u.Email),
            ("role", true) => users.OrderByDescending(u => u.IsAdmin).ThenBy(u => u.Email),
            ("createdAt", false) => users.OrderBy(u => u.CreatedAt).ThenBy(u => u.Email),
            ("createdAt", true) => users.OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Email),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        return await ordered.ThenBy(u => u.Id).Select(u => u.Id).ToListAsync();
    }

    // ---------------------------------------------------------------- page walking

    private sealed record Page(int? Total, List<Guid> Ids);

    private static async Task<Page> ReadIncidentPage(HttpResponseMessage r)
    {
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        return new Page(body.GetProperty("total").GetInt32(), Ids(body.GetProperty("items"), "id"));
    }

    private static async Task<Page> ReadJobsPage(HttpResponseMessage r)
    {
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        return new Page(body.TryGetProperty("total", out var t) ? t.GetInt32() : null, Ids(body.GetProperty("items"), "jobId"));
    }

    private static Func<HttpResponseMessage, Task<Page>> ReadHeaderArray(string idField) => async r =>
        new Page(TotalHeader(r), Ids(await r.Content.ReadFromJsonAsync<JsonElement>(), idField));

    /// <summary>
    /// Walks skip = 0, take, 2*take, ... and compares what it saw with the expected total order.
    /// Returns one line per problem; empty when every record was seen once, in order, with a constant total.
    /// </summary>
    private static async Task<List<string>> WalkAsync(HttpClient client, string path, int take, IReadOnlyList<Guid> expected,
        Func<HttpResponseMessage, Task<Page>> read, string label)
    {
        var problems = new List<string>();
        var seen = new List<Guid>();
        var totals = new HashSet<int?>();
        for (var skip = 0; skip < Math.Max(expected.Count, 1); skip += take)
        {
            var response = await client.GetAsync($"{path}&skip={skip}&take={take}");
            if (response.StatusCode != HttpStatusCode.OK)
            {
                problems.Add($"{label}: skip={skip} answered HTTP {(int)response.StatusCode}");
                return problems;
            }
            var page = await read(response);
            totals.Add(page.Total);
            if (page.Ids.Count > take)
            {
                problems.Add($"{label}: skip={skip} returned {page.Ids.Count} items for take={take}");
                break;
            }
            if (page.Ids.Count == 0) break;
            seen.AddRange(page.Ids);
        }

        foreach (var total in totals.Where(t => t != expected.Count))
            problems.Add($"{label}: total {total?.ToString() ?? "missing"}, expected {expected.Count}");
        var duplicates = seen.Count - seen.Distinct().Count();
        if (duplicates > 0) problems.Add($"{label}: {duplicates} records appeared on more than one page");
        var missing = expected.Except(seen).Count();
        if (missing > 0) problems.Add($"{label}: {missing} of {expected.Count} records were never returned");
        var extra = seen.Except(expected).Count();
        if (extra > 0) problems.Add($"{label}: {extra} returned records are not in the expected set");
        if (duplicates == 0 && missing == 0 && extra == 0)
        {
            var at = Enumerable.Range(0, expected.Count).FirstOrDefault(i => seen[i] != expected[i], -1);
            if (at >= 0) problems.Add($"{label}: order differs from position {at} of {expected.Count}");
        }
        return problems;
    }

    private static async Task<List<string>> ValidationProblemsAsync(HttpResponseMessage response, string parameter)
    {
        var problems = new List<string>();
        var text = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.BadRequest)
        {
            var summary = "";
            if (response.IsSuccessStatusCode && text.Length > 0)
            {
                var body = JsonDocument.Parse(text).RootElement;
                if (body.ValueKind == JsonValueKind.Array) summary = $" with {body.GetArrayLength()} items";
                else if (body.TryGetProperty("items", out var items)) summary = $" with {items.GetArrayLength()} items";
                else if (body.TryGetProperty("incidents", out var hits)) summary = $" with {hits.GetArrayLength()} incident hits";
            }
            problems.Add($"HTTP {(int)response.StatusCode}{summary}, expected 400");
            return problems;
        }
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType != "application/problem+json") problems.Add($"content type {mediaType ?? "none"}, expected application/problem+json");
        if (text.Length == 0) problems.Add("empty body");
        else if (!JsonDocument.Parse(text).RootElement.TryGetProperty("errors", out var errors) || !errors.TryGetProperty(parameter, out _))
            problems.Add($"no errors.{parameter}");
        return problems;
    }

    // ---------------------------------------------------------------- data

    private static TheoryData<int, string> Cases(int[] seeds, string[] keys)
    {
        var data = new TheoryData<int, string>();
        foreach (var seed in seeds)
            foreach (var key in keys)
                data.Add(seed, key);
        return data;
    }

    /// <summary>UTC, truncated to milliseconds so values survive the PostgreSQL round trip unchanged.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>Lower-case letters and digits only, so ordinal and PostgreSQL collation order agree.</summary>
    private static string Word(Random rng)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        return new string(Enumerable.Range(0, rng.Next(3, 9)).Select(_ => alphabet[rng.Next(alphabet.Length)]).ToArray());
    }

    private static T Pick<T>(Random rng) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        return values[rng.Next(values.Length)];
    }

    private static void Check(List<string> problems, bool ok, string problem)
    {
        if (!ok) problems.Add(problem);
    }

    private static int? TotalHeader(HttpResponseMessage r) =>
        r.Headers.TryGetValues("X-Total-Count", out var values) && int.TryParse(values.FirstOrDefault(), out var total) ? total : null;

    private static List<string> Names(JsonElement obj) => obj.EnumerateObject().Select(p => p.Name).ToList();

    private static List<Guid> Ids(JsonElement array, string field) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(e => e.GetProperty(field).GetGuid()).ToList() : [];

    private async Task<Guid> ProjectAsync(Guid ownerId, string name, DataOrigin origin = DataOrigin.Live)
    {
        await using var db = fixture.CreateDbContext();
        var project = new Project { Id = Guid.NewGuid(), Name = name, Origin = origin, CreatedAt = DateTimeOffset.UtcNow };
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = ownerId, Role = ProjectRole.Owner });
        await db.SaveChangesAsync();
        return project.Id;
    }

    private static Incident Incident(Guid projectId, string title, IncidentSeverity severity, IncidentStatus status, DateTimeOffset createdAt,
        DataOrigin origin = DataOrigin.Live) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Title = title, Description = "list view test data", Severity = severity, Status = status,
        Source = "manual", Origin = origin, CreatedAt = createdAt
    };

    private static Approval Approval(Guid projectId, Guid incidentId, Guid requestedBy, ApprovalStatus status, DateTimeOffset requestedAt,
        DateTimeOffset? decidedAt = null, DataOrigin origin = DataOrigin.Live) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, Destination = "Slack (not configured)",
        // Only one request per action can be waiting for an incident, so each waiting row gets an action of its own.
        ActionType = status == ApprovalStatus.Pending ? $"test.{Guid.NewGuid():N}" : "slack.notify",
        Reason = "list view test data", Risk = "test", Payload = "{}", Status = status, RequestedBy = requestedBy, RequestedAt = requestedAt,
        DecidedBy = decidedAt is null ? null : requestedBy, DecidedAt = decidedAt, Origin = origin
    };

    private async Task AddAsync(params object[] rows)
    {
        await using var db = fixture.CreateDbContext();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    /// <summary>One finished investigation per job, so the "one active investigation per incident" index is not hit.</summary>
    private async Task AddJobsAsync(IEnumerable<(Guid ProjectId, Guid IncidentId, JobStatus Status, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)> jobs)
    {
        await using var db = fixture.CreateDbContext();
        foreach (var j in jobs)
        {
            var investigation = new Investigation
            {
                Id = Guid.NewGuid(), ProjectId = j.ProjectId, IncidentId = j.IncidentId, Status = InvestigationStatus.Failed,
                ModelOrigin = DataOrigin.Recorded, CreatedAt = j.CreatedAt, CompletedAt = j.UpdatedAt
            };
            db.Investigations.Add(investigation);
            db.InvestigationJobs.Add(new InvestigationJob
            {
                Id = Guid.NewGuid(), ProjectId = j.ProjectId, InvestigationId = investigation.Id, Status = j.Status, Attempts = j.Attempts,
                MaxAttempts = 3, AvailableAt = j.CreatedAt, IdempotencyKey = $"list-view-test:{Guid.NewGuid():N}", Payload = "{}",
                LastError = j.Status == JobStatus.DeadLettered ? "TimeoutError: list view test data" : null, CreatedAt = j.CreatedAt, UpdatedAt = j.UpdatedAt
            });
        }
        await db.SaveChangesAsync();
    }
}

/// <summary>
/// Unit tests for the shared <see cref="ListQuery"/> helper (task 4.1). No database, so no "postgres" collection.
/// </summary>
public class ListQueryTests
{
    private sealed record Item(int Id, string Name, int CreatedAt);

    private static readonly SortOption<Item> CreatedAt =
        new("createdAt", true, (q, desc) => q.OrderByDirection(i => i.CreatedAt, desc).ThenBy(i => i.Id));
    private static readonly SortOption<Item> Name =
        new("name", false, (q, desc) => q.OrderByDirection(i => i.Name, desc).ThenByDescending(i => i.CreatedAt).ThenBy(i => i.Id));
    private static readonly SortOption<Item>[] Options = [CreatedAt, Name];

    private static readonly Item[] Items = [new(1, "b", 10), new(2, "a", 30), new(3, "b", 20), new(4, "c", 20)];

    private static (bool Ok, ListRequest<Item> Request, IDictionary<string, string[]> Errors) Parse(
        int? skip = null, int? take = null, string? sort = null, string? dir = null, int? defaultTake = 50, int? maxTake = 100)
    {
        var ok = ListQuery.TryParse(skip, take, sort, dir, defaultTake, maxTake, Options, CreatedAt, out var request, out var problem);
        if (ok)
        {
            Assert.Null(problem);
            return (true, request, new Dictionary<string, string[]>());
        }
        var details = problem switch
        {
            ProblemHttpResult p => p.ProblemDetails as HttpValidationProblemDetails,
            ValidationProblem v => v.ProblemDetails,
            _ => null
        };
        Assert.NotNull(details);
        Assert.Equal(StatusCodes.Status400BadRequest, details!.Status);
        return (false, request, details.Errors);
    }

    private static int[] Apply(ListRequest<Item> r) => r.Sort.Order(Items.AsQueryable(), r.Descending).Select(i => i.Id).ToArray();

    [Theory]
    [InlineData(-1, null, null, null, "skip")]
    [InlineData(null, 0, null, null, "take")]
    [InlineData(null, 101, null, null, "take")]
    [InlineData(null, -5, null, null, "take")]
    [InlineData(null, null, "bogus", null, "sort")]
    [InlineData(null, null, null, "up", "dir")]
    public void Each_invalid_parameter_alone_is_named(int? skip, int? take, string? sort, string? dir, string parameter)
    {
        var (ok, _, errors) = Parse(skip, take, sort, dir);
        Assert.False(ok);
        Assert.Equal(new[] { parameter }, errors.Keys.ToArray());
    }

    [Fact]
    public void All_invalid_parameters_are_reported_together()
    {
        var (ok, _, errors) = Parse(skip: -1, take: 500, sort: "passwordHash", dir: "sideways");
        Assert.False(ok);
        Assert.Equal(new[] { "dir", "skip", "sort", "take" }, errors.Keys.Order().ToArray());
        Assert.Equal(["Skip must be 0 or greater."], errors["skip"]);
        Assert.Equal(["Take must be between 1 and 100."], errors["take"]);
        Assert.Equal(["Sort must be one of: createdAt, name."], errors["sort"]);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("NAME")]
    [InlineData("Name")]
    public void Sort_is_matched_case_insensitively(string sort)
    {
        var (ok, request, _) = Parse(sort: sort);
        Assert.True(ok);
        Assert.Same(Name, request.Sort);
    }

    [Theory]
    [InlineData("ASC", false)]
    [InlineData("asc", false)]
    [InlineData("Desc", true)]
    public void Dir_is_matched_case_insensitively(string dir, bool descending)
    {
        var (ok, request, _) = Parse(sort: "name", dir: dir);
        Assert.True(ok);
        Assert.Equal(descending, request.Descending);
    }

    [Fact]
    public void Absent_sort_uses_the_fallback_and_absent_dir_uses_the_option_default()
    {
        var (_, fallback, _) = Parse();
        Assert.Same(CreatedAt, fallback.Sort);
        Assert.True(fallback.Descending);
        Assert.Equal([2, 3, 4, 1], Apply(fallback)); // created desc, ties by id asc

        var (emptyOk, empty, _) = Parse(sort: "", dir: "");
        Assert.True(emptyOk);
        Assert.Same(CreatedAt, empty.Sort);
        Assert.True(empty.Descending);

        var (_, byName, _) = Parse(sort: "name");
        Assert.False(byName.Descending);
        Assert.Equal([2, 3, 1, 4], Apply(byName)); // name asc, then created desc, then id

        var (_, byNameDesc, _) = Parse(sort: "name", dir: "desc");
        Assert.Equal([4, 3, 1, 2], Apply(byNameDesc));
    }

    [Fact]
    public void Absent_take_gives_the_default_and_a_null_default_means_unlimited()
    {
        var (ok, request, _) = Parse();
        Assert.True(ok);
        Assert.Equal(0, request.Skip);
        Assert.Equal(50, request.Take);

        var (_, limits, _) = Parse(skip: 0, take: 1);
        Assert.Equal(1, limits.Take);
        var (_, max, _) = Parse(skip: 7, take: 100);
        Assert.Equal((7, 100), (max.Skip, max.Take));

        var (unlimitedOk, unlimited, _) = Parse(defaultTake: null, maxTake: null);
        Assert.True(unlimitedOk);
        Assert.Null(unlimited.Take);
        var (largeOk, large, _) = Parse(take: 5000, defaultTake: null, maxTake: null);
        Assert.True(largeOk);
        Assert.Equal(5000, large.Take);
        var (zeroOk, _, zeroErrors) = Parse(take: 0, defaultTake: null, maxTake: null);
        Assert.False(zeroOk);
        Assert.Equal(new[] { "take" }, zeroErrors.Keys.ToArray());
    }

    [Fact]
    public void SetTotal_writes_the_invariant_count_header()
    {
        var context = new DefaultHttpContext();
        ListQuery.SetTotal(context.Response, 12345);
        Assert.Equal("X-Total-Count", ListQuery.TotalCountHeader);
        Assert.Equal("12345", context.Response.Headers[ListQuery.TotalCountHeader].ToString());
    }
}

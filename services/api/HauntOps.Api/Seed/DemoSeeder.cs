using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Seed;

/// <summary>
/// Seeds clearly labelled demo data for the "demo" profile. Everything created here has Origin = Demo
/// and a "(DEMO DATA)" suffix in its name, so it can never be mistaken for live customer data.
/// The demo user gets a random password nobody knows; it signs in through the demo-login endpoint only.
/// </summary>
public static class DemoSeeder
{
    public const string DemoEmail = "demo@hauntops.local";
    public static readonly DateTimeOffset DemoOccurredAt = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);

    public static async Task SeedAsync(HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.Email == DemoEmail, ct)) return;

        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Id = Guid.NewGuid(), Email = DemoEmail, DisplayName = "Demo User (DEMO DATA)",
            Origin = DataOrigin.Demo, CreatedAt = now
        };
        user.PasswordHash = hasher.HashPassword(user, Guid.NewGuid().ToString("N"));

        var project = new Project
        {
            Id = Guid.NewGuid(), Name = "Sample e-commerce (DEMO DATA)",
            Description = "Demo project with simulated fixtures. Nothing here is live customer data.",
            Origin = DataOrigin.Demo, CreatedAt = now
        };

        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProjectId = project.Id,
            Title = "Checkout returns HTTP 500 after latest deploy (DEMO DATA)",
            Description = "Simulated incident for the demo project. Customers report failures when placing orders. " +
                          "Use Investigate to run the recorded demo investigation.",
            Severity = IncidentSeverity.High, Status = IncidentStatus.Open, Source = "demo",
            // Fixed start time: it is part of the model input, so recorded demo runs replay on every fresh install.
            Origin = DataOrigin.Demo, OccurredAt = DemoOccurredAt, CreatedAt = now
        };

        db.Users.Add(user);
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = ProjectRole.Owner });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
    }
}

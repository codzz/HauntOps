using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Email;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record InviteRequest(string? Email, bool IsAdmin, Guid? ProjectId, ProjectRole? Role);
public record InvitationDto(Guid Id, string Email, bool IsAdmin, Guid? ProjectId, string? ProjectName, ProjectRole? Role,
    DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, string? Link, bool Emailed);
public record TokenRequest(string? Token);
public record AcceptInvitationRequest(string? Token, string? DisplayName, string? Password);

/// <summary>Administrators invite people by email or by a link they pass on; the invited person picks a name and password.</summary>
public static class InvitationEndpoints
{
    public const string InvitePath = "/invite";

    private sealed record InvitationPayload(bool IsAdmin, Guid? ProjectId, ProjectRole? Role);

    public static void MapInvitationEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/v1/users/invitations").RequireAdmin();

        admin.MapPost("/", async (InviteRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, EmailSettings email,
            IEmailSender sender, ILogger<InviteRequest> logger, CancellationToken ct) =>
        {
            var address = AccountRules.NormalizeEmail(request.Email);
            if (address is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["A valid email address is required."] });
            string? projectName = null;
            if (request.ProjectId is { } projectId)
            {
                projectName = await db.Projects.Where(p => p.Id == projectId).Select(p => p.Name).FirstOrDefaultAsync(ct);
                if (projectName is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["projectId"] = ["The project does not exist."] });
            }
            if (await db.Users.AnyAsync(u => u.Email == address, ct))
                return Results.Problem("A user with this email already exists.", statusCode: StatusCodes.Status409Conflict);

            var role = request.ProjectId is null ? (ProjectRole?)null : request.Role ?? ProjectRole.Member;
            var payload = new InvitationPayload(request.IsAdmin, request.ProjectId, role);
            var (token, raw) = AccountTokens.Issue(db, AccountTokenPurpose.Invitation, null, address, JsonSerializer.Serialize(payload),
                AccountTokens.InvitationLifetime, principal.GetUserId());
            Audit.Record(db, principal, null, "user.invited", "invitation", token.Id,
                new { email = address, request.IsAdmin, request.ProjectId, role = role?.ToString() });
            await db.SaveChangesAsync(ct);

            var link = AccountLinks.Build(email.PublicUrl, InvitePath, raw);
            var inviter = principal.FindFirstValue(ClaimTypes.Name) ?? "An administrator";
            var emailed = email.IsConfigured && await RecoveryEndpoints.TrySendAsync(sender, email, logger, "invitation", token.Id, new EmailMessage(address,
                "You are invited to HauntOps",
                $"""
                {inviter} invited you to HauntOps{(projectName is null ? "" : $", in the project {projectName}")}.

                To choose your name and password, open this link within 7 days:

                {link ?? "(no link: HAUNTOPS_PUBLIC_URL is not set on this installation; ask the person who invited you)"}
                """), ct);
            return Results.Created($"/api/v1/users/invitations/{token.Id}",
                ToDto(token, payload, projectName, link, emailed));
        }).RequireRateLimiting("actions");

        admin.MapGet("/", async (HauntOpsDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var pending = await db.AccountTokens
                .Where(t => t.Purpose == AccountTokenPurpose.Invitation && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now)
                .OrderByDescending(t => t.CreatedAt).Take(200).ToListAsync(ct);
            var projectIds = pending.Select(t => PayloadOf(t)?.ProjectId).OfType<Guid>().Distinct().ToList();
            var names = await db.Projects.Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            return Results.Ok(pending.Select(t =>
            {
                var payload = PayloadOf(t) ?? new InvitationPayload(false, null, null);
                return ToDto(t, payload, payload.ProjectId is { } id ? names.GetValueOrDefault(id) : null, null, false);
            }));
        });

        admin.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var token = await db.AccountTokens.FirstOrDefaultAsync(t => t.Id == id && t.Purpose == AccountTokenPurpose.Invitation, ct);
            if (token is null) return Results.NotFound();
            if (token.UsedAt is null && token.RevokedAt is null)
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
                Audit.Record(db, principal, null, "user.invitation_revoked", "invitation", token.Id, new { token.Email });
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        }).RequireRateLimiting("actions");

        var anonymous = app.MapGroup("/api/v1/invitations").RequireRateLimiting("auth");

        // POST with the token in the body, so it never appears in request logs.
        anonymous.MapPost("/preview", async (TokenRequest request, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var found = await AccountTokens.FindAsync(db, AccountTokenPurpose.Invitation, request.Token, ct);
            return found is null ? Results.NotFound() : Results.Ok(new { email = found.Email, expiresAt = found.ExpiresAt });
        });

        anonymous.MapPost("/accept", async (AcceptInvitationRequest request, HttpContext http, HauntOpsDbContext db,
            IPasswordHasher<User> hasher, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (AccountRules.DisplayNameError(request.DisplayName) is { } nameError) errors["displayName"] = [nameError];
            if (AccountRules.PasswordError(request.Password) is { } passwordError) errors["password"] = [passwordError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var token = await AccountTokens.RedeemAsync(db, AccountTokenPurpose.Invitation, request.Token, ct);
            if (token is null)
                return Results.Problem("This invitation is no longer valid. Ask for a new one.", statusCode: StatusCodes.Status400BadRequest);
            if (await db.Users.AnyAsync(u => u.Email == token.Email, ct))
                return Results.Problem("An account with this email already exists. Sign in instead.", statusCode: StatusCodes.Status409Conflict);

            var payload = PayloadOf(token) ?? new InvitationPayload(false, null, null);
            var user = AccountEndpoints.NewUser(token.Email, request.DisplayName!, request.Password!, payload.IsAdmin, hasher);
            token.UserId = user.Id;
            db.Users.Add(user);
            Audit.Record(db, null, null, "user.invitation_accepted", "user", user.Id, new { user.Email, user.IsAdmin });
            if (payload.ProjectId is { } projectId && await db.Projects.AnyAsync(p => p.Id == projectId, ct))
            {
                var role = payload.Role ?? ProjectRole.Member;
                db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = user.Id, Role = role });
                Audit.Record(db, null, projectId, "member.added", "user", user.Id, new { user.Email, role = role.ToString(), via = "invitation" });
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("An account with this email already exists. Sign in instead.", statusCode: StatusCodes.Status409Conflict);
            }
            await tx.CommitAsync(ct);
            await AuthEndpoints.SignInAsync(http, user);
            return Results.Ok(AuthEndpoints.ToDto(user));
        });
    }

    private static InvitationPayload? PayloadOf(AccountToken token)
    {
        if (token.PayloadJson is null) return null;
        try
        {
            return JsonSerializer.Deserialize<InvitationPayload>(token.PayloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static InvitationDto ToDto(AccountToken t, InvitationPayload p, string? projectName, string? link, bool emailed) =>
        new(t.Id, t.Email, p.IsAdmin, p.ProjectId, projectName, p.Role, t.ExpiresAt, t.CreatedAt, link, emailed);
}

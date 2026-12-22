using SheetMusic.Api.Audit;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users;

/// <summary>
/// Audit events for changes to user accounts (#685). Users are global, so an event about another user is written once
/// for each organization the user belongs to, and self-service events have no organization (#601, decision 6).
/// </summary>
public sealed class UserAccountAudit(AuditLog auditLog, UserAdministrationAccess access, ILogger<UserAccountAudit> logger)
{
    public const string TargetType = "user";

    public const string Registered = "user.registered";
    public const string Activated = "user.activated";
    public const string Deactivated = "user.deactivated";
    public const string SoftDeleted = "user.soft-deleted";
    public const string Deleted = "user.deleted";
    public const string NameChanged = "user.name.changed";
    public const string EmailChanged = "user.email.changed";
    public const string PasswordChanged = "user.password.changed";
    public const string PictureUploaded = "user.profile-picture.uploaded";
    public const string PictureRemoved = "user.profile-picture.removed";

    public const string ForbiddenReason = "forbidden";
    public const string LastAdminReason = "last-admin";

    /// <summary>
    /// The organizations an event about <paramref name="userId"/> belongs to. Read them before a change that removes
    /// the memberships.
    /// </summary>
    public Task<IReadOnlyList<Guid>> GetOrganizationIdsAsync(ClaimsPrincipal caller, Guid userId, CancellationToken cancellationToken) =>
        access.GetAccountEventOrganizationIdsAsync(caller, userId, cancellationToken);

    /// <summary>Like <see cref="AuditLog.Add"/>: saved by the <c>SaveChangesAsync</c> that saves the change.</summary>
    public void Add(string action, Guid userId, IReadOnlyList<Guid> organizationIds)
    {
        foreach (var entry in CreateEntries(action, userId, organizationIds))
            auditLog.Add(entry);
    }

    /// <summary>The self-service registration of an account, by the new user unless the request is signed in.</summary>
    public void AddRegistration(Guid userId, ClaimsPrincipal caller) => auditLog.Add(new AuditEntry(Registered, TargetType)
    {
        TargetId = userId,
        ActorUserId = caller.Identity?.IsAuthenticated == true ? null : userId
    });

    /// <summary>
    /// Records refused <paramref name="actions"/>. Call it outside the transaction operation. Never throws.
    /// If the organizations can't be read, the event gets <see cref="AuditEvent.UnknownOrganizationId"/>: without one
    /// it would be read as an account event in the platform log.
    /// </summary>
    public async Task RecordRefusedAsync(ClaimsPrincipal caller, Guid userId, string reasonCode, params string[] actions)
    {
        IReadOnlyList<Guid> organizationIds;
        try
        {
            organizationIds = await GetOrganizationIdsAsync(caller, userId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to find the organizations of a refused account action on user {UserId}", userId);
            organizationIds = [AuditEvent.UnknownOrganizationId];
        }

        foreach (var entry in actions.SelectMany(action => CreateEntries(action, userId, organizationIds)))
            await auditLog.RecordRefusedAsync(entry with { ReasonCode = reasonCode });
    }

    private static IEnumerable<AuditEntry> CreateEntries(string action, Guid userId, IReadOnlyList<Guid> organizationIds)
    {
        var entry = new AuditEntry(action, TargetType) { TargetId = userId };

        return organizationIds.Count == 0
            ? [entry]
            : organizationIds.Select(organizationId => entry with { OrganizationId = organizationId });
    }
}

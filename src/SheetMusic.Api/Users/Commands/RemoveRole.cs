using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Revokes <see cref="RoleName"/> from a user at band level (<see cref="BandId"/> set) or organization level
/// (<see cref="BandId"/> null) in <see cref="OrganizationId"/>. The caller must already be authorized as Admin in
/// that organization. Removing a role the user doesn't hold is a no-op. Removing the last Admin of an organization
/// that still has content or members is refused (#602).
/// </summary>
public class RemoveRole(Guid userId, string roleName, Guid organizationId, Guid? bandId) : IRequest
{
    public Guid UserId { get; } = userId;
    public string RoleName { get; } = roleName;
    public Guid OrganizationId { get; } = organizationId;
    public Guid? BandId { get; } = bandId;

    /// <remarks>
    /// <c>Memberships</c> is the source of truth (#507). A legacy <c>AspNetUserRoles</c> row for the same grant (the
    /// #493 mapping scope) is deleted as well, so the read fallback in <see cref="AuthResolver"/> can't bring a revoked
    /// role back once the user's last membership is gone. Nothing is ever added to <c>AspNetUserRoles</c>.
    /// </remarks>
    public class Handler(SheetMusicContext db, ITenantContext tenant, AuditLog auditLog) : IRequestHandler<RemoveRole>
    {
        public async Task Handle(RemoveRole request, CancellationToken cancellationToken)
        {
            var written = false;
            try
            {
                // Serializable so concurrent removals cannot both see another Admin.
                await db.ExecuteSerializableAsync(async () =>
                {
                    // A retry after a commit that succeeded but was reported as failed: the caller revoked their own
                    // Admin, so the check below would now refuse the request that did it.
                    if (written && request.UserId == tenant.UserId && RevokesAdmin(request)
                        && !await db.AdminsOf(request.OrganizationId).AnyAsync(u => u.Id == request.UserId, cancellationToken))
                        return;

                    await RemoveAsync(request, cancellationToken);
                    written = true;
                }, cancellationToken);
            }
            catch (LastOrganizationAdminError)
            {
                await auditLog.RecordRefusedAsync(Entry(request, RoleScope.Canonical(request.RoleName))
                    with { ReasonCode = MembershipAuditActions.LastAdminReason });
                throw;
            }
        }

        private static bool RevokesAdmin(RemoveRole request) =>
            request.BandId is null && RoleScope.Canonical(request.RoleName) == Roles.Admin;

        private static AuditEntry Entry(RemoveRole request, string role) => new(MembershipAuditActions.RoleRemoved, "user")
        {
            TargetId = request.UserId,
            OrganizationId = request.OrganizationId,
            BandId = request.BandId,
            RoleName = role
        };

        private async Task RemoveAsync(RemoveRole request, CancellationToken cancellationToken)
        {
            await db.EnsureCallerStillAdminAsync(tenant.UserId, request.OrganizationId, cancellationToken);

            if (!await db.IsMemberOfOrganizationAsync(request.UserId, request.OrganizationId, cancellationToken))
                throw new NotFoundError($"users/{request.UserId}", "User not found");

            var role = RoleScope.Canonical(request.RoleName);
            if (RevokesAdmin(request))
                await db.EnsureNotLastAdminAsync(request.UserId, request.OrganizationId, cancellationToken);

            var memberships = await db.Memberships
                .Where(m => m.UserId == request.UserId
                    && m.OrganizationId == request.OrganizationId
                    && m.BandId == request.BandId
                    && m.Role == role)
                .ToListAsync(cancellationToken);
            db.Memberships.RemoveRange(memberships);
            var removed = memberships.Count > 0;

            if (RoleMembershipMapping.TryGetScope(role, out var legacyScope)
                && legacyScope.OrganizationId == request.OrganizationId
                && legacyScope.BandId == request.BandId)
            {
                var normalizedName = role.ToUpperInvariant();
                var legacyRows = await db.UserRoles
                    .Where(userRole => userRole.UserId == request.UserId
                        && db.Roles.Any(r => r.Id == userRole.RoleId && r.NormalizedName == normalizedName))
                    .ToListAsync(cancellationToken);
                db.UserRoles.RemoveRange(legacyRows);
                removed |= legacyRows.Count > 0;
            }

            if (!removed)
                return;

            auditLog.Add(Entry(request, role));
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

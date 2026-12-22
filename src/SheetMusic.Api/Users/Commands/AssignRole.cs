using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Grants <see cref="RoleName"/> to a user at band level (<see cref="BandId"/> set) or organization level
/// (<see cref="BandId"/> null) in <see cref="OrganizationId"/>. The caller must already be authorized as Admin in
/// that organization.
/// </summary>
public class AssignRole(Guid userId, string roleName, Guid organizationId, Guid? bandId) : IRequest
{
    public Guid UserId { get; } = userId;
    public string RoleName { get; } = roleName;
    public Guid OrganizationId { get; } = organizationId;
    public Guid? BandId { get; } = bandId;

    /// <remarks>
    /// <c>Memberships</c> is the source of truth (#507); <c>AspNetUserRoles</c> is no longer written.
    /// </remarks>
    public class Handler(SheetMusicContext db, ITenantContext tenant, AuditLog auditLog) : IRequestHandler<AssignRole>
    {
        // Serializable so a concurrent RemoveRole cannot revoke a legacy role between materializing and saving it.
        public Task Handle(AssignRole request, CancellationToken cancellationToken) =>
            db.ExecuteSerializableAsync(() => AssignAsync(request, cancellationToken), cancellationToken);

        private async Task AssignAsync(AssignRole request, CancellationToken cancellationToken)
        {
            await db.EnsureCallerStillAdminAsync(tenant.UserId, request.OrganizationId, cancellationToken);

            if (!await db.IsMemberOfOrganizationAsync(request.UserId, request.OrganizationId, cancellationToken))
                throw new NotFoundError($"users/{request.UserId}", "User not found");

            await db.MaterializeLegacyMembershipsAsync(request.UserId, cancellationToken);

            var role = RoleScope.Canonical(request.RoleName);
            var exists = await db.Memberships.AnyAsync(m => m.UserId == request.UserId
                && m.OrganizationId == request.OrganizationId
                && m.BandId == request.BandId
                && m.Role == role, cancellationToken);

            if (exists)
                return;

            db.Memberships.Add(new()
            {
                Id = Guid.NewGuid(),
                UserId = request.UserId,
                OrganizationId = request.OrganizationId,
                BandId = request.BandId,
                Role = role
            });
            auditLog.Add(new AuditEntry(MembershipAuditActions.RoleAssigned, "user")
            {
                TargetId = request.UserId,
                OrganizationId = request.OrganizationId,
                BandId = request.BandId,
                RoleName = role
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

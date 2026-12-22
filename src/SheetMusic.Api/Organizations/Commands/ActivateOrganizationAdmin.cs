using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Reactivates an inactive Admin of an organization that has no active Admin (#599). Only an existing Admin of that
/// organization can be reactivated, and no membership is added. Admins that never set a password do not count: they
/// lose their Admin role in the organization, as when they are replaced by an appointment (#600). The inactive flag
/// is account-wide, so this also restores the user's access in other organizations. The caller must already be
/// authorized as platform admin.
/// </summary>
public sealed class ActivateOrganizationAdmin(Guid organizationId, Guid userId) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;
    public Guid UserId { get; } = userId;

    public sealed class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, AuditLog auditLog)
        : IRequestHandler<ActivateOrganizationAdmin>
    {
        public async Task Handle(ActivateOrganizationAdmin request, CancellationToken cancellationToken)
        {
            var organizationFound = false;

            try
            {
                // Serializable so it cannot race another reactivation or appointment into two active Admins.
                await db.ExecuteSerializableAsync(
                    () => ActivateAsync(request, () => organizationFound = true, cancellationToken), cancellationToken);
            }
            catch (ExceptionBase error)
            {
                var reason = error is NotFoundError
                    ? organizationFound ? OrganizationAudit.AdminNotFound : OrganizationAudit.OrganizationNotFound
                    : OrganizationAudit.ReasonFor(error);

                await auditLog.RecordRefusedAsync(new AuditEntry(OrganizationAudit.AdminActivated, OrganizationAudit.UserTarget)
                {
                    TargetId = request.UserId,
                    OrganizationId = organizationFound ? request.OrganizationId : null,
                    ReasonCode = reason
                });
                throw;
            }
        }

        private async Task ActivateAsync(ActivateOrganizationAdmin request, Action organizationFound,
            CancellationToken cancellationToken)
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == request.OrganizationId, cancellationToken))
                throw new NotFoundError($"organizations/{request.OrganizationId}");
            organizationFound();

            var admins = await db.AdminsOf(request.OrganizationId).ToListAsync(cancellationToken);
            if (admins.Any(a => !a.Inactive && !a.NeverActivated))
                throw new OrganizationAlreadyHasAdminError();

            var user = admins.SingleOrDefault(a => a.Id == request.UserId)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}/admins/{request.UserId}", "Admin not found");

            // A pending invitee: there is nothing to reactivate.
            if (!user.Inactive)
                throw new OrganizationAlreadyHasAdminError();

            var removedUserIds = await db.RemoveNeverActivatedAdminsAsync(userManager, admins, user.Id, request.OrganizationId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            user.Inactive = false;

            // Saved by the update below.
            auditLog.Add(new AuditEntry(OrganizationAudit.AdminActivated, OrganizationAudit.UserTarget)
            {
                TargetId = user.Id,
                OrganizationId = request.OrganizationId
            });
            foreach (var removedUserId in removedUserIds)
            {
                auditLog.Add(new AuditEntry(OrganizationAudit.AdminReplaced, OrganizationAudit.UserTarget)
                {
                    TargetId = removedUserId,
                    OrganizationId = request.OrganizationId,
                    RoleName = Roles.Admin
                });
            }

            var result = await userManager.UpdateAsync(user);
            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));

            // The Admin was inactive (none are active here) and may hold tokens from before #672.
            await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
        }
    }
}

using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Reactivates an inactive Admin of an organization that has no active Admin (#599). Only an existing Admin of that
/// organization can be reactivated, and no membership is added. The inactive flag is account-wide, so this also
/// restores the user's access in other organizations. The caller must already be authorized as platform admin.
/// </summary>
public sealed class ActivateOrganizationAdmin(Guid organizationId, Guid userId) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;
    public Guid UserId { get; } = userId;

    public sealed class Handler(SheetMusicContext db, UserManager<ApplicationUser> userManager, ITenantContext tenantContext,
        ILogger<Handler> logger) : IRequestHandler<ActivateOrganizationAdmin>
    {
        public async Task Handle(ActivateOrganizationAdmin request, CancellationToken cancellationToken)
        {
            // Serializable so it cannot race another reactivation or appointment into two active Admins.
            await db.ExecuteSerializableAsync(() => ActivateAsync(request, cancellationToken), cancellationToken);

            // Logged outside the transaction, which may be retried or rolled back.
            logger.LogInformation("Platform admin {ActingUserId} reactivated Admin {TargetUserId} of organization {OrganizationId}",
                tenantContext.UserId, request.UserId, request.OrganizationId);
        }

        private async Task ActivateAsync(ActivateOrganizationAdmin request, CancellationToken cancellationToken)
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == request.OrganizationId, cancellationToken))
                throw new NotFoundError($"organizations/{request.OrganizationId}");

            var admins = db.AdminsOf(request.OrganizationId);
            if (await admins.AnyAsync(u => !u.Inactive, cancellationToken))
                throw new OrganizationAlreadyHasAdminError();

            var user = await admins.SingleOrDefaultAsync(u => u.Id == request.UserId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}/admins/{request.UserId}", "Admin not found");

            user.Inactive = false;

            var result = await userManager.UpdateAsync(user);
            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));

            // The Admin was inactive (none are active here) and may hold tokens from before #672.
            await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
        }
    }
}

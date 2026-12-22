using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

/// <summary>
/// Soft deletes (deactivates) a user, or with <paramref name="hardDelete"/> permanently removes the account together
/// with the user's musician records and their part assignments in every organization.
/// </summary>
public class DeleteUser(Guid userId, ClaimsPrincipal authenticatedUser, bool hardDelete = false) : IRequest
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;
    public bool HardDelete { get; } = hardDelete;

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access, IBlobClient blobClient, ILogger<Handler> logger, UserAccountAudit audit) : IRequestHandler<DeleteUser>
    {
        public async Task Handle(DeleteUser request, CancellationToken cancellationToken)
        {
            var action = request.HardDelete ? UserAccountAudit.Deleted : UserAccountAudit.SoftDeleted;
            try
            {
                await DeleteAsync(request, action, cancellationToken);
            }
            catch (AccountActionForbiddenError)
            {
                await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.ForbiddenReason, action);
                throw;
            }
            catch (LastOrganizationAdminError)
            {
                await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.LastAdminReason, action);
                throw;
            }
        }

        private async Task DeleteAsync(DeleteUser request, string action, CancellationToken cancellationToken)
        {
            ApplicationUser user = null!;
            var hardDeleteWritten = false;
            var softDeleteWritten = false;
            var isSelf = request.AuthenticatedUser.FindFirstValue(ClaimTypes.Name) is { } caller
                && Guid.TryParse(caller, out var callerId) && callerId == request.UserId;
            await db.ExecuteSerializableAsync(async () =>
            {
                // A retry after a commit that succeeded but was reported as failed (#670). `user` is still the one
                // that attempt deleted, for the blob cleanup. If the user remains, it rolled back: check everything again.
                if (hardDeleteWritten && await userManager.FindByIdAsync(request.UserId.ToString()) is null)
                    return;

                // Likewise for callers who soft-deleted themselves: now inactive, they would be refused (#662).
                if (softDeleteWritten && isSelf && await userManager.FindByIdAsync(request.UserId.ToString()) is { Inactive: true })
                    return;

                await access.EnsureAccountActionAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);
                user = await FindUserAsync();

                // A soft delete keeps the memberships, so it cannot leave an organization without an Admin.
                if (!request.HardDelete)
                {
                    if (!user.Inactive)
                        audit.Add(action, user.Id, await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, user.Id, cancellationToken));

                    user.Inactive = true;
                    EnsureSucceeded(await userManager.UpdateAsync(user));
                    await db.RevokeRefreshTokensAsync(user.Id, cancellationToken);
                    softDeleteWritten = true;
                    return;
                }

                await EnsureNotLastAdminAnywhereAsync();
                var organizationIds = await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, user.Id, cancellationToken);
                await DeleteMusiciansAsync(request.UserId, cancellationToken);
                audit.Add(action, user.Id, organizationIds);
                EnsureSucceeded(await userManager.DeleteAsync(user));
                hardDeleteWritten = true;
            }, cancellationToken);

            if (request.HardDelete && user.ProfilePictureBlobName is not null)
            {
                try
                {
                    await blobClient.DeleteProfilePictureAsync(user.ProfilePictureBlobName, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not delete profile picture blob {BlobName} for deleted user {UserId}", user.ProfilePictureBlobName, user.Id);
                }
            }

            async Task<ApplicationUser> FindUserAsync() =>
                await userManager.FindByIdAsync(request.UserId.ToString())
                    ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            static void EnsureSucceeded(IdentityResult result)
            {
                if (!result.Succeeded)
                    throw new IdentityOperationError(result.Errors.Select(e => e.Description));
            }

            async Task EnsureNotLastAdminAnywhereAsync()
            {
                var organizationIds = await db.Memberships
                    .Where(m => m.UserId == request.UserId)
                    .Select(m => m.OrganizationId)
                    .ToListAsync(cancellationToken);

                // A legacy Admin without memberships is Admin of a mapped organization.
                foreach (var organizationId in organizationIds.Union(RoleMembershipMapping.OrganizationIds))
                    await db.EnsureNotLastAdminAsync(request.UserId, organizationId, cancellationToken);
            }

            async Task DeleteMusiciansAsync(Guid applicationUserId, CancellationToken ct)
            {
                // The user may have musician records outside the caller's tenant, and every one references the user
                // (#634, #651). Allowlisted bypass (#498, see SheetMusicContext), limited to the user being deleted.
                // The assignments are loaded so EF deletes them too; the in-memory provider has no database cascade.
                var musicians = await db.Musicians
                    .IgnoreQueryFilters()
                    .Include(m => m.MusicianMusicParts)
                    .Where(m => m.ApplicationUserId == applicationUserId)
                    .ToListAsync(ct);
                if (musicians.Count == 0)
                    return;

                db.Musicians.RemoveRange(musicians);
                await db.SaveChangesAsync(ct);
            }
        }
    }
}

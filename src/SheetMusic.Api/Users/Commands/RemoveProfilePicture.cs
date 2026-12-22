using MediatR;
using Microsoft.AspNetCore.Identity;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public sealed class RemoveProfilePicture(Guid userId, ClaimsPrincipal authenticatedUser) : IRequest
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;

    public sealed class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access, IBlobClient     blobClient, ILogger<Handler> logger, UserAccountAudit audit) : IRequestHandler<RemoveProfilePicture>
    {
        public async Task Handle(RemoveProfilePicture request, CancellationToken cancellationToken)
        {
                try
                {
                    await RemoveAsync(request, cancellationToken);
                }
                catch (ProfilePictureForbiddenError)
                {
                    await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.ForbiddenReason, UserAccountAudit.PictureRemoved);
                    throw;
            }
            }

            private async Task RemoveAsync(RemoveProfilePicture request, CancellationToken cancellationToken)
            {
            if (!Guid.TryParse(request.AuthenticatedUser.FindFirst(ClaimTypes.Name)?.Value, out var authenticatedUserId))
                throw new UnableToIdentifyUserError();

            await access.EnsureProfilePictureChangeAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);

            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");
            if (user.ProfilePictureBlobName is null)
                throw new NotFoundError($"users/{request.UserId}/profile-picture", "Profile picture not found");

            var blobName = user.ProfilePictureBlobName;
            var readStamp = user.ConcurrencyStamp;
            string? writtenStamp = null;

            // Checked again in the writing transaction, so the target cannot join another organization in between (#667).
            await db.ExecuteSerializableAsync(async () =>
            {
                var current = await userManager.FindByIdAsync(request.UserId.ToString());

                // A retry after a commit that succeeded but was reported as failed.
                if (writtenStamp is not null && current?.ConcurrencyStamp == writtenStamp)
                    return;

                await access.EnsureProfilePictureChangeAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);
                if (current is null)
                    throw new NotFoundError($"users/{request.UserId}", "User not found");
                if (current.ConcurrencyStamp != readStamp)
                    throw new ProfilePictureUpdateConflictError();

                current.ProfilePictureBlobName = null;
                current.ProfilePictureVersion = null;
                audit.Add(UserAccountAudit.PictureRemoved, current.Id, await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, current.Id, cancellationToken));
                var result = await userManager.UpdateAsync(current);
                if (!result.Succeeded)
                {
                    if (result.Errors.Any(error => error.Code == "ConcurrencyFailure"))
                        throw new ProfilePictureUpdateConflictError();

                    throw new IdentityOperationError(result.Errors.Select(error => error.Description));
                }

                writtenStamp = current.ConcurrencyStamp;
            }, cancellationToken);

            try
            {
                await blobClient.DeleteProfilePictureAsync(blobName, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete removed profile picture blob {BlobName}", blobName);
            }
        }
    }
}
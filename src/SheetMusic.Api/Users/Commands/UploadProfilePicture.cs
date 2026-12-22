using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.Services;
using System;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public sealed class UploadProfilePicture(Guid userId, ClaimsPrincipal authenticatedUser, Stream content, ProfilePictureCropRequest crop) : IRequest<Guid>
{
    public Guid UserId { get; } = userId;
    public ClaimsPrincipal AuthenticatedUser { get; } = authenticatedUser;
    public Stream Content { get; } = content;
    public ProfilePictureCropRequest Crop { get; } = crop;

    public sealed class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db, UserAdministrationAccess access, IBlobClient blobClient, ProfilePictureProcessor     processor, ILogger<Handler> logger, UserAccountAudit audit) : IRequestHandler<UploadProfilePicture, Guid>
    {
        public async Task<Guid> Handle(UploadProfilePicture request, CancellationToken cancellationToken)
        {
                try
                {
                    return await UploadAsync(request, cancellationToken);
                }
                catch (ProfilePictureForbiddenError)
                {
                    await audit.RecordRefusedAsync(request.AuthenticatedUser, request.UserId, UserAccountAudit.ForbiddenReason, UserAccountAudit.PictureUploaded);
                    throw;
            }
            }

            private async Task<Guid> UploadAsync(UploadProfilePicture request, CancellationToken cancellationToken)
            {
            _ = GetAuthenticatedUserId(request.AuthenticatedUser);
            await access.EnsureProfilePictureChangeAllowedAsync(request.AuthenticatedUser, request.UserId, cancellationToken);

            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");
            var readStamp = user.ConcurrencyStamp;
            await using var processedPicture = await processor.ProcessAsync(request.Content, request.Crop, cancellationToken);

            var newVersion = Guid.NewGuid();
            var newBlobName = $"profile-pictures/{user.Id}/{newVersion:N}.webp";
            await blobClient.AddProfilePictureAsync(newBlobName, processedPicture, cancellationToken);

            string? previousBlobName = null;
            string? writtenStamp = null;
            try
            {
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

                    previousBlobName = current.ProfilePictureBlobName;
                    current.ProfilePictureBlobName = newBlobName;
                    current.ProfilePictureVersion = newVersion;
                    audit.Add(UserAccountAudit.PictureUploaded, current.Id, await audit.GetOrganizationIdsAsync(request.AuthenticatedUser, current.Id, cancellationToken));
                    var result = await userManager.UpdateAsync(current);
                    if (!result.Succeeded)
                    {
                        if (result.Errors.Any(error => error.Code == "ConcurrencyFailure"))
                            throw new ProfilePictureUpdateConflictError();

                        throw new IdentityOperationError(result.Errors.Select(error => error.Description));
                    }

                    writtenStamp = current.ConcurrencyStamp;
                }, cancellationToken);
            }
            catch
            {
                await DeleteUnreferencedAsync(request.UserId, newBlobName);
                throw;
            }

            if (previousBlobName is not null)
                await DeleteBestEffortAsync(previousBlobName, cancellationToken);

            return newVersion;
        }

        private static Guid GetAuthenticatedUserId(ClaimsPrincipal authenticatedUser)
        {
            if (!Guid.TryParse(authenticatedUser.FindFirst(ClaimTypes.Name)?.Value, out var userId))
                throw new UnableToIdentifyUserError();

            return userId;
        }

        /// <summary>
        /// Removes the new blob after a failed write. The commit may have succeeded even though it was reported as
        /// failed, so the blob is kept when the user refers to it or that cannot be determined. Never throws, to
        /// preserve the original error.
        /// </summary>
        private async Task DeleteUnreferencedAsync(Guid userId, string blobName)
        {
            try
            {
                if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.ProfilePictureBlobName == blobName, CancellationToken.None))
                    await blobClient.DeleteProfilePictureAsync(blobName, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete unused profile picture blob {BlobName}", blobName);
            }
        }

        private async Task DeleteBestEffortAsync(string blobName, CancellationToken cancellationToken)
        {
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
                logger.LogWarning(ex, "Could not delete superseded profile picture blob {BlobName}", blobName);
            }
        }
    }
}
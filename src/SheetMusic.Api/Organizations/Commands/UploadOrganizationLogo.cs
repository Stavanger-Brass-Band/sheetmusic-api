using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Uploads or replaces an organization's logo. Stored under the organization's blob prefix as
/// <c>{organizationId}/logo/{version}.{ext}</c> and referenced by <c>Organization.LogoBlobName</c>. The caller must
/// already be authorized as the organization's Admin.
/// </summary>
public sealed class UploadOrganizationLogo(Guid organizationId, Stream content) : IRequest<string>
{
    public Guid OrganizationId { get; } = organizationId;
    public Stream Content { get; } = content;

    public sealed class Handler(SheetMusicContext db, IBlobClient blobClient, AuditLog auditLog, ILogger<Handler> logger)
        : IRequestHandler<UploadOrganizationLogo, string>
    {
        public async Task<string> Handle(UploadOrganizationLogo request, CancellationToken cancellationToken)
        {
            var organization = await db.Organizations.FirstOrDefaultAsync(o => o.Id == request.OrganizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}");

            var (content, extension) = await OrganizationLogoFormat.ReadAsync(request.Content, cancellationToken);
            await using var _ = content;

            var newBlobName = $"{organization.Id}/logo/{Guid.NewGuid():N}{extension}";
            await blobClient.AddOrganizationLogoAsync(newBlobName, content, cancellationToken);

            var previousBlobName = organization.LogoBlobName;
            organization.LogoBlobName = newBlobName;
            auditLog.Add(new AuditEntry(OrganizationAudit.LogoUploaded, OrganizationAudit.OrganizationTarget)
            {
                TargetId = organization.Id,
                OrganizationId = organization.Id
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch
            {
                await DeleteBestEffortAsync(newBlobName, cancellationToken);
                throw;
            }

            if (previousBlobName is not null)
                await DeleteBestEffortAsync(previousBlobName, cancellationToken);

            return newBlobName;
        }

        private async Task DeleteBestEffortAsync(string blobName, CancellationToken cancellationToken)
        {
            try
            {
                await blobClient.DeleteOrganizationLogoAsync(blobName, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete organization logo blob {BlobName}", blobName);
            }
        }
    }
}

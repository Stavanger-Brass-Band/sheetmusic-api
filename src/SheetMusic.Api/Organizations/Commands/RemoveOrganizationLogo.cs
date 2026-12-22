using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>Removes an organization's logo. The caller must already be authorized as the organization's Admin.</summary>
public sealed class RemoveOrganizationLogo(Guid organizationId) : IRequest
{
    public Guid OrganizationId { get; } = organizationId;

    public sealed class Handler(SheetMusicContext db, IBlobClient blobClient, AuditLog auditLog, ILogger<Handler> logger)
        : IRequestHandler<RemoveOrganizationLogo>
    {
        public async Task Handle(RemoveOrganizationLogo request, CancellationToken cancellationToken)
        {
            var organization = await db.Organizations.FirstOrDefaultAsync(o => o.Id == request.OrganizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}");
            if (organization.LogoBlobName is not { } blobName)
                throw new NotFoundError($"organizations/{request.OrganizationId}/logo", "Logo not found");

            organization.LogoBlobName = null;
            auditLog.Add(new AuditEntry(OrganizationAudit.LogoRemoved, OrganizationAudit.OrganizationTarget)
            {
                TargetId = organization.Id,
                OrganizationId = organization.Id
            });
            await db.SaveChangesAsync(cancellationToken);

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

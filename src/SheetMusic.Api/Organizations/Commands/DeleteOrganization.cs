using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Permanently deletes an organization without bands, sets, parts, categories and members (inactive ones count),
/// otherwise 409 and nothing changes. Its remaining blobs, such as the logo, are deleted afterwards. The caller must
/// already be authorized as platform admin.
/// </summary>
public record DeleteOrganization(Guid OrganizationId) : IRequest
{
    public class Handler(SheetMusicContext db, IBlobClient blobClient, AuditLog auditLog,
        ILogger<DeleteOrganization.Handler> logger) : IRequestHandler<DeleteOrganization>
    {
        public async Task Handle(DeleteOrganization command, CancellationToken cancellationToken)
        {
            try
            {
                await db.ExecuteSerializableAsync(() => DeleteAsync(command.OrganizationId, cancellationToken), cancellationToken);
            }
            catch (ExceptionBase error)
            {
                var found = error is not NotFoundError;
                await auditLog.RecordRefusedAsync(new AuditEntry(OrganizationAudit.Deleted, OrganizationAudit.OrganizationTarget)
                {
                    TargetId = command.OrganizationId,
                    OrganizationId = found ? command.OrganizationId : null,
                    ReasonCode = found ? OrganizationAudit.ReasonFor(error) : OrganizationAudit.OrganizationNotFound
                });
                throw;
            }

            try
            {
                // Not cancellable: the organization is already gone, so the request can't be repeated to clean up.
                await blobClient.DeleteOrganizationContentAsync(command.OrganizationId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete the blobs of deleted organization {OrganizationId}", command.OrganizationId);
            }
        }

        private async Task DeleteAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == organizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{organizationId}");

            // The platform admin is not a member, so the tenant filters would hide the archive and report it as empty.
            var bands = await db.Bands.CountAsync(b => b.OrganizationId == organizationId, cancellationToken);
            var sets = await db.SheetMusicSets.IgnoreQueryFilters().CountAsync(s => s.OrganizationId == organizationId, cancellationToken);
            var parts = await db.MusicParts.IgnoreQueryFilters().CountAsync(p => p.OrganizationId == organizationId, cancellationToken);
            var categories = await db.Categories.IgnoreQueryFilters().CountAsync(c => c.OrganizationId == organizationId, cancellationToken);
            var members = await db.Memberships.Where(m => m.OrganizationId == organizationId).Select(m => m.UserId).Distinct().CountAsync(cancellationToken);
            if (bands > 0 || sets > 0 || parts > 0 || categories > 0 || members > 0)
                throw new OrganizationNotEmptyError(bands, sets, parts, categories, members);

            db.Organizations.Remove(organization);
            auditLog.Add(new AuditEntry(OrganizationAudit.Deleted, OrganizationAudit.OrganizationTarget)
            {
                TargetId = organizationId,
                OrganizationId = organizationId
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

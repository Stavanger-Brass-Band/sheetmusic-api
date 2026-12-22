using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Search;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

/// <summary>
/// Rebuilds one organization's documents in the part index, which all organizations of an environment share
/// (#653). The index is never deleted and other organizations' documents are left alone. The caller must already
/// be authorized as Admin in the organization.
/// </summary>
public record BuildPartIndex(Guid OrganizationId) : IRequest
{
    public class Handler(IIndexAdminService indexAdminService, SheetMusicContext db, AuditLog auditLog) : IRequestHandler<BuildPartIndex>
    {
        public async Task Handle(BuildPartIndex request, CancellationToken cancellationToken)
        {
            var entry = new AuditEntry(PartAudit.IndexRebuilt, PartAudit.OrganizationTarget)
            {
                TargetId = request.OrganizationId,
                OrganizationId = request.OrganizationId
            };

            try
            {
                await RebuildAsync(request, cancellationToken);
            }
            catch
            {
                await auditLog.RecordFailedAsync(entry with { ReasonCode = PartAudit.IndexRebuildFailed });
                throw;
            }

            auditLog.Add(entry);
            // The index is already rebuilt, so a caller that goes away must not lose the event.
            await db.SaveChangesAsync(CancellationToken.None);
        }

        private async Task RebuildAsync(BuildPartIndex request, CancellationToken cancellationToken)
        {
            await indexAdminService.EnsureIndexAsync<PartIndex>();

            // List before reading the database, so a part added during the rebuild is not taken for an outdated one.
            var indexedKeys = await indexAdminService.GetDocumentKeysAsync<PartIndex>(PartSearchFilter.ForOrganizations([request.OrganizationId])!);

            var parts = await db.MusicParts
                .AsNoTracking()
                .Include(p => p.Aliases)
                .Where(p => p.OrganizationId == request.OrganizationId)
                .ToListAsync(cancellationToken);

            var documents = parts.Where(p => p.Indexable).Select(PartIndex.From).ToList();
            await indexAdminService.FillIndexAsync(documents);

            // Documents from before #511 lack organizationId and are not listed above, so add the non-indexable
            // parts by key as well.
            var outdated = indexedKeys
                .Concat(parts.Where(p => !p.Indexable).Select(p => p.Id.ToString()))
                .Except(documents.Select(d => d.Id))
                .ToList();
            await indexAdminService.RemoveFromIndexAsync<PartIndex>(outdated);
        }
    }
}

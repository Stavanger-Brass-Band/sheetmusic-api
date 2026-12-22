using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Users.Authorization;

namespace SheetMusic.Api.Sets.Commands;

/// <summary>
/// Creates a set and imports its parts from a combined PDF score.
/// </summary>
public sealed class CreateSetFromPdf(Stream pdfContent) : IRequest<SheetMusicSet>
{
    /// <summary>The uploaded combined score PDF.</summary>
    public Stream PdfContent { get; } = pdfContent;

    /// <summary>Handles metadata extraction, archive allocation, and part import.</summary>
    public sealed class Handler(SheetMusicContext db, IBlobClient blobClient, PdfPartSplitter splitter, IPdfSetMetadataExtractor metadataExtractor, PdfPartsImportService importer, ActiveBandScope bandScope, AuditLog auditLog, ILogger<Handler> logger) : IRequestHandler<CreateSetFromPdf, SheetMusicSet>
    {
        /// <inheritdoc />
        public async Task<SheetMusicSet> Handle(CreateSetFromPdf request, CancellationToken cancellationToken)
        {
            var split = await splitter.SplitAsync(request.PdfContent, cancellationToken);
            var metadata = await metadataExtractor.ExtractAsync(split.SourceHeaders
                .Select(header => header.NormalizedPartName)
                .Where(header => !string.IsNullOrWhiteSpace(header))
                .Cast<string>()
                .ToList(), cancellationToken);
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.Title))
                throw new PdfSetMetadataError();

            var set = new SheetMusicSet(0, metadata.Title)
            {
                Composer = metadata.Composer,
                Arranger = metadata.Arranger,
                OrganizationId = bandScope.GetWriteOrganizationId()
            };
            auditLog.Add(SetAudit.Set(SetAudit.Created, set.Id, set.OrganizationId));
            await ArchiveNumberAllocator.AddWithNextArchiveNumberAsync(db, set, cancellationToken);
            try
            {
                await importer.ImportAsync(set, split, cancellationToken);
            }
            catch
            {
                await RemoveFailedImportAsync(set.Id, set.OrganizationId);
                throw;
            }
            return set;
        }

        // Never throws, so the import error reaches the caller.
        private async Task RemoveFailedImportAsync(Guid setId, Guid organizationId)
        {
            try
            {
                // Re-read on each attempt: a delete whose commit acknowledgement was lost leaves nothing to remove.
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    // Drops the failed import's pending changes, so they are not saved with the removal.
                    db.ChangeTracker.Clear();
                    var set = await db.SheetMusicSets.SingleOrDefaultAsync(s => s.Id == setId, CancellationToken.None);
                    if (set is null) return;

                    db.SheetMusicSets.Remove(set);
                    auditLog.Add(SetAudit.Set(SetAudit.CreationReverted, setId, organizationId));
                    await db.SaveChangesAsync(CancellationToken.None);
                });
            }
            catch (Exception ex)
            {
                // The set row may remain, so its blobs must too.
                logger.LogWarning(ex, "Could not remove set {SetId} after a failed PDF import", setId);
                return;
            }

            try
            {
                await blobClient.DeleteSetContentAsync(setId, organizationId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete blob content for removed set {SetId}", setId);
            }
        }
    }
}
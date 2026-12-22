using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Queries;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.Queries;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class ChangePartOnSet(string setIdentifier, string currentPartIdentifier, string replacementPartIdentifier) : IRequest
{
    public string SetIdentifier { get; } = setIdentifier;
    public string CurrentPartIdentifier { get; } = currentPartIdentifier;
    public string ReplacementPartIdentifier { get; } = replacementPartIdentifier;

    public class Handler(SheetMusicContext db, IMediator mediator, IBlobClient blobClient, AuditLog auditLog, ILogger<Handler> logger) : IRequestHandler<ChangePartOnSet>
    {
        public async Task Handle(ChangePartOnSet request, CancellationToken cancellationToken)
        {
            var partOnSet = await mediator.Send(new GetPartOnSet(request.SetIdentifier, request.CurrentPartIdentifier), cancellationToken)
                ?? throw new NotFoundError($"{request.SetIdentifier}/{request.CurrentPartIdentifier}", "Part is not assigned to the set");

            var replacementPart = await mediator.Send(new GetMusicPart(request.ReplacementPartIdentifier, partOnSet.Set.OrganizationId), cancellationToken)
                ?? throw new NotFoundError(request.ReplacementPartIdentifier, "Replacement part was not found");

            if (await db.SheetMusicParts.AnyAsync(part => part.SetId == partOnSet.SetId && part.MusicPartId == replacementPart.Id, cancellationToken))
            {
                var set = await mediator.Send(new GetSet(request.SetIdentifier), cancellationToken)
                    ?? throw new NotFoundError(request.SetIdentifier, "Set was not found");
                await auditLog.RecordRefusedAsync(SetAudit.PartFile(SetAudit.PartFileMoved, set.Id, set.OrganizationId, partOnSet.MusicPartId, replacementPart.Id)
                    with { ReasonCode = SetAudit.PartAlreadyAdded });
                throw new MusicSetPartAlreadyAddedError(set.Title, replacementPart.Name);
            }

            var currentBlob = PartRelatedToSet.For(partOnSet);
            var replacementBlob = PartRelatedToSet.ForSetOf(partOnSet, replacementPart.Id);

            await using var currentContent = await blobClient.GetMusicPartContentStreamAsync(currentBlob, cancellationToken);

            // Last point where the caller can cancel. Cancelling the upload or the save could orphan the replacement.
            cancellationToken.ThrowIfCancellationRequested();
            await blobClient.AddMusicPartContentAsync(replacementBlob, currentContent, CancellationToken.None);

            try
            {
                auditLog.Add(SetAudit.PartFile(SetAudit.PartFileMoved, partOnSet.SetId, partOnSet.Set.OrganizationId, currentBlob.PartId, replacementPart.Id));
                partOnSet.MusicPartId = replacementPart.Id;
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch
            {
                await DeleteUnreferencedAsync(replacementBlob);
                throw;
            }

            // The replacement was written to both paths (dual-write, #510), so removing the now-unassigned current part
            // at both paths keeps a rollback to the legacy-only release working.
            // The change is already committed; a leftover old blob is an orphan, not data loss.
            try
            {
                await blobClient.DeletePartContentAsync(currentBlob);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete old blob content for part {PartId} on set {SetId} after changing it to part {ReplacementPartId}", currentBlob.PartId, currentBlob.SetId, replacementPart.Id);
            }
        }

        /// <summary>
        /// Removes the replacement blob after a failed save. The commit may have succeeded even though it was reported
        /// as failed, so the blob is kept when the set refers to it or that cannot be determined (#667). Never throws,
        /// to preserve the original error.
        /// </summary>
        private async Task DeleteUnreferencedAsync(PartRelatedToSet blob)
        {
            try
            {
                // Matches any assignment of the part to the set, since they all share the blob path.
                if (await db.SheetMusicParts.AsNoTracking().AnyAsync(part => part.SetId == blob.SetId && part.MusicPartId == blob.PartId, CancellationToken.None))
                {
                    logger.LogWarning("Keeping blob content for part {PartId} on set {SetId}: saving the part change failed, but the set refers to the part", blob.PartId, blob.SetId);
                    return;
                }

                await blobClient.DeletePartContentAsync(blob);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not clean up blob content for part {PartId} on set {SetId} after a failed part change", blob.PartId, blob.SetId);
            }
        }
    }
}
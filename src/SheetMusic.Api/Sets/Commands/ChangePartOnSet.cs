using MediatR;
using Microsoft.EntityFrameworkCore;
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

    public class Handler(SheetMusicContext db, IMediator mediator, IBlobClient blobClient, ILogger<Handler> logger) : IRequestHandler<ChangePartOnSet>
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
                throw new MusicSetPartAlreadyAddedError(set.Title, replacementPart.Name);
            }

            var currentBlob = PartRelatedToSet.For(partOnSet);
            var replacementBlob = PartRelatedToSet.ForSetOf(partOnSet, replacementPart.Id);

            await using var currentContent = await blobClient.GetMusicPartContentStreamAsync(currentBlob, cancellationToken);

            // Last point where the caller can cancel. Cancelling a write could orphan the replacement, and cancelling a
            // save that the database has already committed would make the cleanup below delete the assigned file.
            cancellationToken.ThrowIfCancellationRequested();
            await blobClient.AddMusicPartContentAsync(replacementBlob, currentContent, CancellationToken.None);

            try
            {
                partOnSet.MusicPartId = replacementPart.Id;
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch
            {
                await blobClient.DeletePartContentAsync(replacementBlob);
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
    }
}
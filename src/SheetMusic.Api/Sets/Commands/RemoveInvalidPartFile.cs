using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.Services;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

/// <summary>
/// Removes a part whose stored files are still empty or not a PDF, so the real file can be uploaded (#637).
/// </summary>
public class RemoveInvalidPartFile(Guid partOnSetId) : IRequest
{
    public Guid PartOnSetId { get; } = partOnSetId;

    public class Handler(IBlobClient blobClient, SheetMusicContext db, ILogger<Handler> logger) : IRequestHandler<RemoveInvalidPartFile>
    {
        public async Task Handle(RemoveInvalidPartFile request, CancellationToken cancellationToken)
        {
            var partOnSet = await StoredPartFiles.AllParts(db).FirstOrDefaultAsync(part => part.Id == request.PartOnSetId, cancellationToken)
                ?? throw new NotFoundError(request.PartOnSetId.ToString(), "Part was not found on any set");

            var file = await StoredPartFiles.InspectAsync(blobClient, partOnSet, cancellationToken);
            if (file.State == StoredPartFileState.Missing)
                throw new PartFileNotInvalidError("The part has no stored file, so it is not removed here");
            if (file.State == StoredPartFileState.Valid)
                throw new PartFileNotInvalidError("The stored file is a valid PDF");
            if (file.State == StoredPartFileState.Unreadable)
                throw new PartFileNotInvalidError("The stored file looks like a PDF that could not be read, so it is not removed here");

            var blobIdentifier = PartRelatedToSet.For(partOnSet);

            // Any duplicate assignment shares the file, and would be left without one.
            db.RemoveRange(await StoredPartFiles.AllParts(db)
                .Where(part => part.SetId == partOnSet.SetId && part.MusicPartId == partOnSet.MusicPartId)
                .ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Removed part {PartId} with an invalid file of {Size} bytes from set {SetId} in organization {OrganizationId}",
                blobIdentifier.PartId, file.SizeInBytes, blobIdentifier.SetId, blobIdentifier.OrganizationId);

            // The part is already committed as deleted; a leftover blob is overwritten by the next upload.
            try
            {
                await blobClient.DeletePartContentAsync(blobIdentifier);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete blob content for deleted part {PartId} on set {SetId}", blobIdentifier.PartId, blobIdentifier.SetId);
            }
        }
    }
}

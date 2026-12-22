using MediatR;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets;
using SheetMusic.Api.Sets.Queries;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class DeletePartOnSet(string setIdentifier, string partIdentifier) : IRequest
{
    public string SetIdentifier { get; } = setIdentifier;
    public string PartIdentifier { get; } = partIdentifier;

    public class Handler(IBlobClient blobClient, SheetMusicContext db, IMediator mediator, AuditLog auditLog, ILogger<Handler> logger) : IRequestHandler<DeletePartOnSet>
    {
        public async Task Handle(DeletePartOnSet request, CancellationToken cancellationToken)
        {
            var partOnSet = await mediator.Send(new GetPartOnSet(request.SetIdentifier, request.PartIdentifier), cancellationToken);
            if (partOnSet is null) throw new NotFoundError($"{request.SetIdentifier}/{request.PartIdentifier}");

            var blobIdentifier = PartRelatedToSet.For(partOnSet);

            db.Remove(partOnSet);
            auditLog.Add(SetAudit.PartFile(SetAudit.PartFileDeleted, partOnSet.SetId, partOnSet.Set.OrganizationId, partOnSet.MusicPartId));
            await db.SaveChangesAsync(cancellationToken);

            // The part is already committed as deleted; leftover blobs are orphans, not data loss.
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

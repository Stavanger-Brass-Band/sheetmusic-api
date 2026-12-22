using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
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

    public class Handler(IBlobClient blobClient, SheetMusicContext db, AuditLog auditLog, ILogger<Handler> logger)
        : IRequestHandler<RemoveInvalidPartFile>
    {
        private const string Action = "set.invalid-part-file.deleted";
        private const string TargetType = "set-part";

        public async Task Handle(RemoveInvalidPartFile request, CancellationToken cancellationToken)
        {
            var partOnSet = await StoredPartFiles.AllParts(db).FirstOrDefaultAsync(part => part.Id == request.PartOnSetId, cancellationToken);
            if (partOnSet is null)
            {
                await RecordRefusedAsync(request, organizationId: null, "part-not-found");
                throw new NotFoundError(request.PartOnSetId.ToString(), "Part was not found on any set");
            }

            var file = await StoredPartFiles.InspectAsync(blobClient, partOnSet, cancellationToken);
            (string ReasonCode, string Message)? refusal = file.State switch
            {
                StoredPartFileState.Missing => ("no-stored-file", "The part has no stored file, so it is not removed here"),
                StoredPartFileState.Valid => ("valid-file", "The stored file is a valid PDF"),
                StoredPartFileState.Unreadable => ("unreadable-file", "The stored file looks like a PDF that could not be read, so it is not removed here"),
                _ => null
            };
            if (refusal is { } refused)
            {
                await RecordRefusedAsync(request, partOnSet.Set.OrganizationId, refused.ReasonCode);
                throw new PartFileNotInvalidError(refused.Message);
            }

            var blobIdentifier = PartRelatedToSet.For(partOnSet);

            // Any duplicate assignment shares the file, and would be left without one.
            db.RemoveRange(await StoredPartFiles.AllParts(db)
                .Where(part => part.SetId == partOnSet.SetId && part.MusicPartId == partOnSet.MusicPartId)
                .ToListAsync(cancellationToken));
            auditLog.Add(new AuditEntry(Action, TargetType)
            {
                TargetId = partOnSet.Id,
                OrganizationId = partOnSet.Set.OrganizationId
            });
            await db.SaveChangesAsync(cancellationToken);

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

        private Task RecordRefusedAsync(RemoveInvalidPartFile request, Guid? organizationId, string reasonCode) =>
            auditLog.RecordRefusedAsync(new AuditEntry(Action, TargetType)
            {
                TargetId = request.PartOnSetId,
                OrganizationId = organizationId,
                ReasonCode = reasonCode
            });
    }
}

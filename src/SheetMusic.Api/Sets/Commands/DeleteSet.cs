using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Queries;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class DeleteSet(string setIdentifier) : IRequest
{
    public string SetIdentifier { get; } = setIdentifier;

    public class Handler(IBlobClient blobClient, SheetMusicContext db, IMediator mediator, AuditLog auditLog, ILogger<Handler> logger) : IRequestHandler<DeleteSet>
    {
        public async Task Handle(DeleteSet request, CancellationToken cancellationToken)
        {
            var set = await mediator.Send(new GetSet(request.SetIdentifier), cancellationToken);

            if (set is null) throw new NotFoundError(request.SetIdentifier, "Set was not found");

            var setId = set.Id;
            var organizationId = set.OrganizationId;

            // The relationship is Restrict, so the links (not the categories) must be removed with the set.
            db.SheetMusicCategories.RemoveRange(set.Categories);
            // Not loaded by GetSet. A project only takes sets from its own organization (#503), so the tenant
            // filter hides none of the links of a set the caller can reach.
            var projectLinks = await db.ProjectSheetMusicSets
                .Where(link => link.SheetMusicSetId == setId)
                .ToListAsync(cancellationToken);
            db.ProjectSheetMusicSets.RemoveRange(projectLinks);
            db.SheetMusicSets.Remove(set);
            auditLog.Add(SetAudit.Set(SetAudit.Deleted, setId, organizationId));
            await db.SaveChangesAsync(cancellationToken);

            // The set is already committed as deleted; leftover blobs are orphans, not data loss.
            try
            {
                await blobClient.DeleteSetContentAsync(setId, organizationId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete blob content for deleted set {SetId}", setId);
            }
        }
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Errors;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class DeletePart(Guid partId) : IRequest
{
    public Guid PartId { get; } = partId;

    public class Handler(SheetMusicContext db, PartIndexUpdater indexUpdater, AuditLog auditLog) : IRequestHandler<DeletePart>
    {
        public async Task Handle(DeletePart request, CancellationToken cancellationToken)
        {
            var part = await db.MusicParts
                .FirstOrDefaultAsync(p => p.Id == request.PartId, cancellationToken);

            if (part == null) throw new NotFoundError(request.PartId.ToString(), "Part not found");

            // Deleting cascades to every link, including cross-organization ones the tenant filter hides (#679),
            // so the usage check must see them all. The part itself was resolved within the tenant above.
            var inUse = await db.SheetMusicParts.IgnoreQueryFilters().AnyAsync(l => l.MusicPartId == part.Id, cancellationToken)
                || await db.Set<MusicianMusicPart>().IgnoreQueryFilters().AnyAsync(l => l.MusicPartId == part.Id, cancellationToken);

            if (inUse)
            {
                await auditLog.RecordRefusedAsync(PartAudit.Entry(PartAudit.Deleted, part) with { ReasonCode = PartAudit.PartInUse });
                throw new PartInUseError(part.Name);
            }

            db.MusicParts.Remove(part);
            auditLog.Add(PartAudit.Entry(PartAudit.Deleted, part));
            await db.SaveChangesAsync(cancellationToken);
            await indexUpdater.UpdateAsync([part.Id]);
        }
    }
}

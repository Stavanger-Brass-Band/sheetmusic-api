using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Errors;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class UpdatePart(Guid partId, string name, int sortOrder, bool indexable, bool alwaysDisplay, bool isScore, InstrumentGroup? instrumentGroup) : IRequest
{
    public Guid PartId { get; } = partId;

    public string Name { get; } = name;
    public int SortOrder { get; } = sortOrder;

    public bool Indexable { get; } = indexable;
    public bool AlwaysDisplay { get; } = alwaysDisplay;
    public bool IsScore { get; } = isScore;
    public InstrumentGroup? InstrumentGroup { get; } = instrumentGroup;

    public class Handler(SheetMusicContext db, PartIndexUpdater indexUpdater, AuditLog auditLog) : IRequestHandler<UpdatePart>
    {
        public async Task Handle(UpdatePart request, CancellationToken cancellationToken)
        {
            var existingPart = await db.MusicParts.FirstOrDefaultAsync(p => p.Id == request.PartId, cancellationToken);

            if (existingPart == null)
                throw new NotFoundError(request.PartId.ToString(), "Part not found");

            if (await PartIdentifierConflicts.IsUsedByOtherPartAsync(db, existingPart.OrganizationId, existingPart.Id, request.Name, cancellationToken))
                throw new PartAlreadyExistsError(request.Name);

            existingPart.Name = request.Name;
            existingPart.SortOrder = request.SortOrder;
            existingPart.Indexable = request.Indexable;
            existingPart.AlwaysDisplay = request.AlwaysDisplay;
            existingPart.IsScore = request.IsScore;
            existingPart.InstrumentGroup = request.InstrumentGroup;

            if (db.ChangeTracker.HasChanges())
            {
                auditLog.Add(PartAudit.Entry(PartAudit.Updated, existingPart));

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException e) when (e.IsUniqueViolation())
                {
                    throw new PartAlreadyExistsError(request.Name);
                }

                await indexUpdater.UpdateAsync([existingPart.Id]);
            }
        }
    }
}

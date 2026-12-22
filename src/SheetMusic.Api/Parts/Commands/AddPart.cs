using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class AddPart(string name, int sortOrder, bool indexable, bool alwaysDisplay, bool isScore, InstrumentGroup? instrumentGroup) : IRequest<MusicPart>
{
    public string Name { get; } = name;
    public int SortOrder { get; } = sortOrder;
    public bool Indexable { get; } = indexable;
    public bool AlwaysDisplay { get; } = alwaysDisplay;
    public bool IsScore { get; } = isScore;
    public InstrumentGroup? InstrumentGroup { get; } = instrumentGroup;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope, PartIndexUpdater indexUpdater, AuditLog auditLog) : IRequestHandler<AddPart, MusicPart>
    {
        public async Task<MusicPart> Handle(AddPart request, CancellationToken cancellationToken)
        {
            var organizationId = bandScope.GetWriteOrganizationId();

            if (await PartIdentifierConflicts.IsUsedByOtherPartAsync(db, organizationId, Guid.Empty, request.Name, cancellationToken))
                throw new PartAlreadyExistsError(request.Name);

            var part = new MusicPart
            {
                Id = Guid.NewGuid(),
                Name = request.Name,
                Indexable = request.Indexable,
                AlwaysDisplay = request.AlwaysDisplay,
                IsScore = request.IsScore,
                SortOrder = request.SortOrder,
                InstrumentGroup = request.InstrumentGroup,
                OrganizationId = organizationId
            };

            db.MusicParts.Add(part);
            auditLog.Add(PartAudit.Entry(PartAudit.Created, part));

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                throw new PartAlreadyExistsError(request.Name);
            }

            if (part.Indexable)
                await indexUpdater.UpdateAsync([part.Id]);

            return part;
        }
    }
}

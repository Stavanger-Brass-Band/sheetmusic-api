using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class AddAliasToPart(Guid partId, string alias) : IRequest
{
    public Guid PartId { get; } = partId;
    public string Alias { get; } = alias;

    public class Handler(SheetMusicContext db, PartIndexUpdater indexUpdater, AuditLog auditLog) : IRequestHandler<AddAliasToPart>
    {
        public async Task Handle(AddAliasToPart request, CancellationToken cancellationToken)
        {
            var part = await db.MusicParts
                .Include(p => p.Aliases)
                .FirstOrDefaultAsync(p => p.Id == request.PartId, cancellationToken: cancellationToken);

            if (part is null)
                throw new NotFoundError(request.PartId.ToString(), "Part not found");

            if (part.Aliases.Any(a => a.Alias.ToLower() == request.Alias.ToLower()))
                throw new AliasAlreadyAddedError(request.Alias, part.Name);

            if (await PartIdentifierConflicts.IsUsedByOtherPartAsync(db, part.OrganizationId, part.Id, request.Alias, cancellationToken))
            {
                await auditLog.RecordRefusedAsync(PartAudit.Entry(PartAudit.AliasAdded, part) with { ReasonCode = PartAudit.AliasInUse });
                throw new AliasInUseError(request.Alias);
            }

            var alias = new MusicPartAlias
            {
                Id = Guid.NewGuid(),
                Alias = request.Alias,
                Enabled = true,
                MusicPartId = request.PartId
            };

            db.MusicPartAliases.Add(alias);
            auditLog.Add(PartAudit.Entry(PartAudit.AliasAdded, part));

            await db.SaveChangesAsync(cancellationToken);
            await indexUpdater.UpdateAsync([part.Id]);
        }
    }
}

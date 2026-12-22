using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.RequestModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class UpdateSetMetadata(Guid setId, SetRequest setMetadta) : IRequest
{
    public Guid SetId { get; } = setId;
    public SetRequest SetMetadata { get; } = setMetadta;

    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<UpdateSetMetadata>
    {
        public async Task Handle(UpdateSetMetadata request, CancellationToken cancellationToken)
        {
            var set = await db.SheetMusicSets.FirstOrDefaultAsync(s => s.Id == request.SetId, cancellationToken);

            if (set == null) throw new NotFoundError(request.SetId.ToString(), "Set not found");

            if (request.SetMetadata.ArchiveNumber is { } archiveNumber && archiveNumber != set.ArchiveNumber)
            {
                if (await db.SheetMusicSets.AnyAsync(s => s.OrganizationId == set.OrganizationId && s.ArchiveNumber == archiveNumber && s.Id != set.Id, cancellationToken))
                    throw new ArchiveNumberOccupiedError(archiveNumber);

                set.ArchiveNumber = archiveNumber;
            }

            set.Title = request.SetMetadata.Title;
            set.Composer = request.SetMetadata.Composer;
            set.Arranger = request.SetMetadata.Arranger;
            set.SoleSellingAgent = request.SetMetadata.SoleSellingAgent;
            set.MissingParts = request.SetMetadata.MissingParts;
            set.RecordingUrl = request.SetMetadata.RecordingUrl;

            if (set.BorrowedFrom != request.SetMetadata.BorrowedFrom)
            {
                set.BorrowedFrom = request.SetMetadata.BorrowedFrom;
                set.BorrowedDateTime = DateTimeOffset.Now;
            }

            if (db.Entry(set).State == EntityState.Modified)
                auditLog.Add(SetAudit.Set(SetAudit.Updated, set.Id, set.OrganizationId));

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                throw new ArchiveNumberOccupiedError(set.ArchiveNumber);
            }
        }
    }
}

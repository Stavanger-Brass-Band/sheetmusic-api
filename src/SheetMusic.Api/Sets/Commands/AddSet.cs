using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.RequestModels;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

/// <summary>
/// Creates a set without parts and returns its ID.
/// </summary>
public class AddSet(SetRequest input) : IRequest<Guid>
{
    public SetRequest Input { get; } = input;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope, AuditLog auditLog) : IRequestHandler<AddSet, Guid>
    {
        public async Task<Guid> Handle(AddSet request, CancellationToken cancellationToken)
        {
            var input = request.Input;
            var organizationId = bandScope.GetWriteOrganizationId();

            var set = new SheetMusicSet(input.ArchiveNumber ?? 0, input.Title)
            {
                Composer = input.Composer,
                Arranger = input.Arranger,
                SoleSellingAgent = input.SoleSellingAgent,
                MissingParts = input.MissingParts,
                RecordingUrl = input.RecordingUrl,
                BorrowedFrom = input.BorrowedFrom,
                BorrowedDateTime = string.IsNullOrEmpty(input.BorrowedFrom) ? null : (DateTimeOffset?)DateTimeOffset.Now,
                OrganizationId = organizationId
            };

            // Saved by whichever SaveChanges below stores the set.
            auditLog.Add(SetAudit.Set(SetAudit.Created, set.Id, organizationId));

            if (input.ArchiveNumber is null)
            {
                await ArchiveNumberAllocator.AddWithNextArchiveNumberAsync(db, set, cancellationToken);
                return set.Id;
            }

            if (await db.SheetMusicSets.AnyAsync(s => s.OrganizationId == organizationId && s.ArchiveNumber == set.ArchiveNumber, cancellationToken))
                throw new ArchiveNumberOccupiedError(set.ArchiveNumber);

            db.SheetMusicSets.Add(set);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException e) when (e.IsUniqueViolation())
            {
                throw new ArchiveNumberOccupiedError(set.ArchiveNumber);
            }

            return set.Id;
        }
    }
}

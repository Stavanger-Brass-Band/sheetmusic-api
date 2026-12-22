using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Permanently deletes a band without projects and members, otherwise 409 and nothing changes. Leftover musicians
/// (and their part assignments) are deleted with it. The caller must already be authorized as Admin in the organization.
/// </summary>
public record DeleteBand(Guid OrganizationId, Guid BandId) : IRequest
{
    public class Handler(SheetMusicContext db, AuditLog auditLog) : IRequestHandler<DeleteBand>
    {
        public async Task Handle(DeleteBand command, CancellationToken cancellationToken)
        {
            try
            {
                await db.ExecuteSerializableAsync(() => DeleteAsync(command, cancellationToken), cancellationToken);
            }
            catch (BandNotEmptyError)
            {
                await auditLog.RecordRefusedAsync(BandAudit.Entry(BandAudit.Deleted, command.OrganizationId, command.BandId,
                    BandAudit.NotEmptyReason));
                throw;
            }
        }

        private async Task DeleteAsync(DeleteBand command, CancellationToken cancellationToken)
        {
            var band = await db.Bands.SingleOrDefaultAsync(b => b.OrganizationId == command.OrganizationId && b.Id == command.BandId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{command.OrganizationId}/bands/{command.BandId}");

            var projects = await db.Projects.CountAsync(p => p.BandId == band.Id, cancellationToken);
            var members = await db.Memberships.Where(m => m.BandId == band.Id).Select(m => m.UserId).Distinct().CountAsync(cancellationToken);
            if (projects > 0 || members > 0)
                throw new BandNotEmptyError(projects, members);

            var musicians = await db.Musicians
                .Include(m => m.MusicianMusicParts)
                .Where(m => m.BandId == band.Id)
                .ToListAsync(cancellationToken);
            db.RemoveRange(musicians.SelectMany(m => m.MusicianMusicParts));
            db.Musicians.RemoveRange(musicians);
            db.Bands.Remove(band);
            auditLog.Add(BandAudit.Entry(BandAudit.Deleted, command.OrganizationId, band.Id));

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

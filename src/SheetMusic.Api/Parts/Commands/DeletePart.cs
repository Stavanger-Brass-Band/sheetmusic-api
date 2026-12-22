using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class DeletePart(Guid partId) : IRequest
{
    public Guid PartId { get; } = partId;

    public class Handler(SheetMusicContext db, PartIndexUpdater indexUpdater) : IRequestHandler<DeletePart>
    {
        public async Task Handle(DeletePart request, CancellationToken cancellationToken)
        {
            var part = await db.MusicParts
                .Include(p => p.MusicianMusicParts)
                .Include(p => p.Parts)
                .FirstOrDefaultAsync(p => p.Id == request.PartId, cancellationToken);

            if (part == null) throw new NotFoundError(request.PartId.ToString(), "Part not found");

            if (part.MusicianMusicParts.Any() || part.Parts.Any())
                throw new PartInUseError(part.Name);

            db.MusicParts.Remove(part);
            await db.SaveChangesAsync(cancellationToken);
            await indexUpdater.UpdateAsync([part.Id]);
        }
    }
}

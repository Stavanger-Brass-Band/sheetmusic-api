using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts.Queries;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Queries;

public class GetPartOnSet(string setIdentifier, string partIdentifier) : IRequest<SheetMusicPart?>
{
    public string SetIdentifier { get; } = setIdentifier;
    public string PartIdentifier { get; } = partIdentifier;

    public class Handler(IMediator mediator, SheetMusicContext db) : IRequestHandler<GetPartOnSet, SheetMusicPart?>
    {
        public async Task<SheetMusicPart?> Handle(GetPartOnSet request, CancellationToken cancellationToken)
        {
            var set = await mediator.Send(new GetSet(request.SetIdentifier), cancellationToken);
            if (set is null) throw new NotFoundError(request.SetIdentifier);

            // Names are resolved in the set's organization. An id is unambiguous and stays unscoped, so that an existing
            // link to another organization's part can still be viewed, replaced and removed (#677).
            Guid? organizationId = Guid.TryParse(request.PartIdentifier, out _) ? null : set.OrganizationId;
            var part = await mediator.Send(new GetMusicPart(request.PartIdentifier, organizationId), cancellationToken);
            if (part is null) throw new NotFoundError(request.PartIdentifier);

            return await db.SheetMusicParts
                .Include(smp => smp.Part)
                .Include(smp => smp.Set)
                .FirstOrDefaultAsync(smp => smp.SetId == set.Id && smp.MusicPartId == part.Id, cancellationToken: cancellationToken);
        }
    }
}

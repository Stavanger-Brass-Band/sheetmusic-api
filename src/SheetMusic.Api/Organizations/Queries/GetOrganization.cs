using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;

namespace SheetMusic.Api.Organizations.Queries;

/// <summary>Gets an organization. The caller must already have checked that the user is a member.</summary>
public sealed class GetOrganization(Guid organizationId) : IRequest<Organization>
{
    public Guid OrganizationId { get; } = organizationId;

    public sealed class Handler(SheetMusicContext db) : IRequestHandler<GetOrganization, Organization>
    {
        public async Task<Organization> Handle(GetOrganization request, CancellationToken cancellationToken) =>
            await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == request.OrganizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{request.OrganizationId}");
    }
}

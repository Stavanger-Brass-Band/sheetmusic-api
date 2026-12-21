using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.RequestModels;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>Updates an organization's name and short name. The caller must already be authorized as its Admin.</summary>
public sealed class UpdateOrganization(Guid organizationId, UpdateOrganizationRequest request) : IRequest<Organization>
{
    public Guid OrganizationId { get; } = organizationId;
    public UpdateOrganizationRequest Request { get; } = request;

    public sealed class Handler(SheetMusicContext db) : IRequestHandler<UpdateOrganization, Organization>
    {
        public async Task<Organization> Handle(UpdateOrganization command, CancellationToken cancellationToken)
        {
            var organization = await db.Organizations.FirstOrDefaultAsync(o => o.Id == command.OrganizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{command.OrganizationId}");

            organization.Name = command.Request.Name.Trim();
            organization.ShortName = command.Request.ShortName.Trim();
            await db.SaveChangesAsync(cancellationToken);

            return organization;
        }
    }
}

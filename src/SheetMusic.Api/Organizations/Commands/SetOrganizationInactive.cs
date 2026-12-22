using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations.Commands;

/// <summary>
/// Deactivates or reactivates an organization; a no-op when it already is in that state. Data and memberships are
/// kept, but an inactive organization is not reachable (see <c>AuthResolver</c>). The caller must already be
/// authorized as platform admin.
/// </summary>
public record SetOrganizationInactive(Guid OrganizationId, bool Inactive) : IRequest
{
    public class Handler(SheetMusicContext db) : IRequestHandler<SetOrganizationInactive>
    {
        public async Task Handle(SetOrganizationInactive command, CancellationToken cancellationToken)
        {
            var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == command.OrganizationId, cancellationToken)
                ?? throw new NotFoundError($"organizations/{command.OrganizationId}");

            organization.Inactive = command.Inactive;
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

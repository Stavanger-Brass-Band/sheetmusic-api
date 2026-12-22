using MediatR;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Audit.ViewModels;
using SheetMusic.Api.Database;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit.Queries;

/// <summary>The audit log of one organization (#691). The caller must have checked that the reader is its Admin.</summary>
public class GetOrganizationAuditEvents(Guid organizationId, AuditEventFilter filter) : IRequest<ApiAuditEventPage>
{
    public Guid OrganizationId { get; } = organizationId;
    public AuditEventFilter Filter { get; } = filter;

    public class Handler(SheetMusicContext db, IActionDescriptorCollectionProvider actions) : IRequestHandler<GetOrganizationAuditEvents, ApiAuditEventPage>
    {
        // The tenant filter spans all the reader's organizations, so narrow to the requested one. Refusals on
        // platform endpoints are platform events, though older ones were stored with the caller's organization.
        public Task<ApiAuditEventPage> Handle(GetOrganizationAuditEvents request, CancellationToken cancellationToken)
        {
            var platformRefusals = PlatformEndpoints.RefusalActions(actions);

            return db.AuditEvents.Where(e => e.OrganizationId == request.OrganizationId && !platformRefusals.Contains(e.Action))
                .ToPageAsync(request.Filter, cancellationToken);
        }
    }
}

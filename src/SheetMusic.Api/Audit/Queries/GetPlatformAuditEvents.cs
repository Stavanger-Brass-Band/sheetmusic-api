using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Audit.ViewModels;
using SheetMusic.Api.Database;
using SheetMusic.Api.Organizations;
using SheetMusic.Api.Sets;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit.Queries;

/// <summary>
/// The platform's audit log (#691): platform and account events, and platform-admin actions on organizations.
/// Everything done inside an organization stays out of it (#601, decision 1). For platform admins only.
/// </summary>
public class GetPlatformAuditEvents(AuditEventFilter filter) : IRequest<ApiAuditEventPage>
{
    /// <summary>
    /// Actions only a platform admin can perform, so their events are platform reading even though they belong to an
    /// organization. Never add an action that an organization's members can perform.
    /// </summary>
    private static readonly string[] PlatformAdminActions =
    [
        OrganizationAudit.Created,
        OrganizationAudit.Deleted,
        OrganizationAudit.Deactivated,
        OrganizationAudit.Activated,
        OrganizationAudit.AdminAppointed,
        OrganizationAudit.AdminActivated,
        OrganizationAudit.AdminReplaced,
        SetAudit.InvalidPartFileDeleted
    ];

    /// <summary>
    /// The <c>endpoint.*</c> names of the endpoints only a platform admin can call. A 403 anywhere else can have no
    /// organization and still be about one, e.g. when the caller is in several, so those stay hidden.
    /// </summary>
    private static readonly string[] PlatformAdminEndpoints =
    [
        "endpoint.auditevents.getplatformauditevents",
        "endpoint.invalidpartfiles.getinvalidpartfiles",
        "endpoint.invalidpartfiles.removeinvalidpartfile",
        "endpoint.organizations.activateadmin",
        "endpoint.organizations.activateorganization",
        "endpoint.organizations.appointfirstadmin",
        "endpoint.organizations.createorganization",
        "endpoint.organizations.deactivateorganization",
        "endpoint.organizations.deleteorganization",
        "endpoint.users.getuserswithoutmemberships"
    ];

    public AuditEventFilter Filter { get; } = filter;

    public class Handler(SheetMusicContext db) : IRequestHandler<GetPlatformAuditEvents, ApiAuditEventPage>
    {
        // A platform admin has no tenant: the bypass is approved, and the Where below is what keeps organizations apart.
        public Task<ApiAuditEventPage> Handle(GetPlatformAuditEvents request, CancellationToken cancellationToken) =>
            db.AuditEvents.IgnoreQueryFilters()
                .Where(e => PlatformAdminActions.Contains(e.Action)
                    || (e.OrganizationId == null
                        && (!e.Action.StartsWith("endpoint.") || PlatformAdminEndpoints.Contains(e.Action))))
                .ToPageAsync(request.Filter, cancellationToken);
    }
}

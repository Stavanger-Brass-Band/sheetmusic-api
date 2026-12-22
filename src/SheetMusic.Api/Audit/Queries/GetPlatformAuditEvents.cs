using MediatR;
using Microsoft.AspNetCore.Mvc.Infrastructure;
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
/// The platform's audit log (#691): platform and account events, platform-admin actions on organizations, and
/// refused requests to platform endpoints.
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

    public AuditEventFilter Filter { get; } = filter;

    public class Handler(SheetMusicContext db, IActionDescriptorCollectionProvider actions) : IRequestHandler<GetPlatformAuditEvents, ApiAuditEventPage>
    {
        // A platform admin has no tenant: the bypass is approved, and the Where below is what keeps organizations apart.
        // Refusals on platform endpoints are included whatever their organization: older events got the caller's.
        // Other 403s without an organization can still be about one, e.g. when the caller is in several.
        public Task<ApiAuditEventPage> Handle(GetPlatformAuditEvents request, CancellationToken cancellationToken)
        {
            var platformRefusals = PlatformEndpoints.RefusalActions(actions);

            return db.AuditEvents.IgnoreQueryFilters()
                .Where(e => PlatformAdminActions.Contains(e.Action)
                    || platformRefusals.Contains(e.Action)
                    || (e.OrganizationId == null && !e.Action.StartsWith("endpoint.")))
                .ToPageAsync(request.Filter, cancellationToken);
        }
    }
}

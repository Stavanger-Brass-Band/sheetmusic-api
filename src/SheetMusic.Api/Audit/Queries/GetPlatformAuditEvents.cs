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
/// The platform's audit log (#691): events without an organization, and platform-admin actions on organizations.
/// Everything else done inside an organization stays with its Admins (#601, decision 1). For platform admins only.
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

    public class Handler(SheetMusicContext db) : IRequestHandler<GetPlatformAuditEvents, ApiAuditEventPage>
    {
        // A platform admin has no tenant: the bypass is approved, and the Where below is what keeps organizations apart.
        public Task<ApiAuditEventPage> Handle(GetPlatformAuditEvents request, CancellationToken cancellationToken) =>
            db.AuditEvents.IgnoreQueryFilters()
                .Where(e => e.OrganizationId == null || PlatformAdminActions.Contains(e.Action))
                .ToPageAsync(request.Filter, cancellationToken);
    }
}

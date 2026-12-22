using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.Authorization;
using System;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>Audit services for tests that construct command handlers directly.</summary>
public static class TestAudit
{
    public static UserAccountAudit UserAccounts(IServiceProvider services, SheetMusicContext context, UserAdministrationAccess access) =>
        new(new AuditLog(context, new HttpContextAccessor(), services.GetRequiredService<IServiceScopeFactory>(),
                TestAuditLog.Throttle(services.GetRequiredService<IServiceScopeFactory>()), TimeProvider.System, NullLogger<AuditLog>.Instance),
            access, NullLogger<UserAccountAudit>.Instance);
}

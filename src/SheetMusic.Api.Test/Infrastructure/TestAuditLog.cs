using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;

namespace SheetMusic.Api.Test.Infrastructure;

public static class TestAuditLog
{
    /// <summary>
    /// An audit log for handlers constructed directly in a test. Success events are saved to <paramref name="db"/>;
    /// refused and failed ones are dropped.
    /// </summary>
    public static AuditLog For(SheetMusicContext db) =>
        new(db, new HttpContextAccessor(), Mock.Of<IServiceScopeFactory>(), NullLogger<AuditLog>.Instance);
}

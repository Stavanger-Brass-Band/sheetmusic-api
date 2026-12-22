using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>An <see cref="AuditLog"/> for handlers created by hand. It has no request, so events are anonymous.</summary>
public static class TestAuditLog
{
    public static AuditLog For(SheetMusicContext db) =>
        new(db, new HttpContextAccessor(), Mock.Of<IServiceScopeFactory>(), NullLogger<AuditLog>.Instance);
}

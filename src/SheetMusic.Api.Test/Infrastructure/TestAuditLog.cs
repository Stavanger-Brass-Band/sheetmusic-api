using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using System;

namespace SheetMusic.Api.Test.Infrastructure;

public static class TestAuditLog
{
    /// <summary>For handlers built without a host. Success events are saved on <paramref name="db"/>; refusals are dropped.</summary>
    public static AuditLog For(SheetMusicContext db) =>
        new(db, new HttpContextAccessor(), Mock.Of<IServiceScopeFactory>(), Throttle(Mock.Of<IServiceScopeFactory>()),
            TimeProvider.System, NullLogger<AuditLog>.Instance);

    public static AuditThrottle Throttle(IServiceScopeFactory scopeFactory) =>
        new(scopeFactory, TimeProvider.System, new ConfigurationBuilder().Build(), NullLogger<AuditThrottle>.Instance);
}

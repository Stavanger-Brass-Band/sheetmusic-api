using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

    /// <summary>For tests that build their own provider. Logging, the context and an HTTP context accessor are the caller's.</summary>
    public static IServiceCollection AddTestAuditLog(this IServiceCollection services)
    {
        services.TryAddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AuditThrottle>();
        services.AddScoped<AuditLog>();
        return services;
    }
}

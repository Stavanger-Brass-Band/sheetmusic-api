using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Users;

/// <summary>
/// Covers <see cref="AuthResolver"/>'s resolution of an <see cref="ApplicationUser"/> and its roles,
/// which are turned into role claims during authentication and drive the <see cref="AuthPolicy"/> policies.
/// </summary>
public class AuthResolverTests : IDisposable
{
    private readonly ServiceProvider serviceProvider;
    private readonly IServiceScope scope;
    private readonly CapturingLoggerProvider logs = new();

    private static readonly Guid OtherOrganizationId = Guid.NewGuid();
    private static readonly Guid OtherBandId = Guid.NewGuid();

    public AuthResolverTests()
    {
        var services = new ServiceCollection();

        services.AddDbContext<SheetMusicContext>(options =>
            options.UseInMemoryDatabase($"AuthResolverTests_{Guid.NewGuid()}"));

        services.AddLogging(builder => builder.AddProvider(logs));

        services.AddIdentity<ApplicationUser, IdentityRole<Guid>>()
            .AddEntityFrameworkStores<SheetMusicContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<AuthResolver>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<TenantContext>());

        serviceProvider = services.BuildServiceProvider();
        scope = serviceProvider.CreateScope();

        foreach (var roleName in Roles.All)
            RoleManager.CreateAsync(new IdentityRole<Guid> { Name = roleName }).GetAwaiter().GetResult();

        SeedTenantsAsync().GetAwaiter().GetResult();
    }

    private async Task SeedTenantsAsync()
    {
        var db = Db;
        db.Organizations.AddRange(
            new Organization { Id = TenantSeed.StavangerBrassBandOrganizationId, Name = "Stavanger Brass Band", ShortName = "SBB", Slug = "sbb" },
            new Organization { Id = OtherOrganizationId, Name = "Other", ShortName = "OTH", Slug = "other" });
        db.Bands.AddRange(
            new Band { Id = TenantSeed.SbbBandId, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, Name = "SBB", ShortName = "SBB" },
            new Band { Id = TenantSeed.SbbUngBandId, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, Name = "SBB Ung", ShortName = "Ung" },
            new Band { Id = OtherBandId, OrganizationId = OtherOrganizationId, Name = "Other band", ShortName = "OB" });
        await db.SaveChangesAsync();
    }

    private SheetMusicContext Db => scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
    private ITenantContext Tenant => scope.ServiceProvider.GetRequiredService<ITenantContext>();

    private async Task<ApplicationUser> CreateUserWithMembershipsAsync(params (Guid OrganizationId, Guid? BandId, string Role)[] memberships)
    {
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = $"{Guid.NewGuid():N}@user.com", Email = $"{Guid.NewGuid():N}@user.com", Inactive = false };
        await UserManager.CreateAsync(user, "SomePassword123!");

        Db.Memberships.AddRange(memberships.Select(m => new Membership
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = m.OrganizationId,
            BandId = m.BandId,
            Role = m.Role
        }));
        await Db.SaveChangesAsync();

        return user;
    }

    private UserManager<ApplicationUser> UserManager => scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    private RoleManager<IdentityRole<Guid>> RoleManager => scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    private AuthResolver Resolver => scope.ServiceProvider.GetRequiredService<AuthResolver>();

    public void Dispose()
    {
        scope.Dispose();
        serviceProvider.Dispose();
    }

    private async Task<ApplicationUser> CreateApplicationUserAsync(string role, bool inactive = false)
    {
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = $"{Guid.NewGuid():N}@user.com",
            Email = $"{Guid.NewGuid():N}@user.com",
            Inactive = inactive
        };

        await UserManager.CreateAsync(user, "SomePassword123!");
        await UserManager.AddToRoleAsync(user, role);

        return user;
    }

    // --- Identity resolution ---

    [Fact]
    public async Task ResolveAsync_ShouldResolveApplicationUser_WhenIdIsApplicationUserId()
    {
        var appUser = await CreateApplicationUserAsync(Roles.Admin);

        var resolved = await Resolver.ResolveAsync(appUser.Id);

        resolved.Should().NotBeNull();
        resolved!.User.Id.Should().Be(appUser.Id);
    }

    [Fact]
    public async Task ResolveAsync_ShouldReturnNull_WhenIdMatchesNothing()
    {
        var resolved = await Resolver.ResolveAsync(Guid.NewGuid());

        resolved.Should().BeNull();
    }

    [Fact]
    public async Task ResolveAsync_ShouldReturnNull_WhenIdMatchesOnlyAMusicianRecord()
    {
        // Regression test for issue #273: Musician is now purely a part-assignment join entity and
        // must never be resolvable as an identity, even if its Id happens to match no ApplicationUser.
        using var scope = serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var musician = new Musician { Id = Guid.NewGuid(), Name = "Unlinked Musician", BandId = TenantSeed.SbbBandId };
        db.Musicians.Add(musician);
        await db.SaveChangesAsync();

        var resolved = await Resolver.ResolveAsync(musician.Id);

        resolved.Should().BeNull();
    }

    [Fact]
    public async Task IsInactive_ShouldReflectApplicationUserInactiveFlag()
    {
        var activeUser = await CreateApplicationUserAsync(Roles.Admin, inactive: false);
        var inactiveUser = await CreateApplicationUserAsync(Roles.Admin, inactive: true);

        (await Resolver.ResolveAsync(activeUser.Id))!.IsInactive.Should().BeFalse();
        (await Resolver.ResolveAsync(inactiveUser.Id))!.IsInactive.Should().BeTrue();
    }

    // --- Role resolution ---

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Noteansvarlig)]
    [InlineData(Roles.Musikant)]
    public async Task ResolveAsync_ShouldReturnIdentityRoles_ForApplicationUser(string role)
    {
        var appUser = await CreateApplicationUserAsync(role);

        var resolved = await Resolver.ResolveAsync(appUser.Id);

        resolved!.Roles.Should().BeEquivalentTo([role]);
    }

    [Fact]
    public async Task ResolveAsync_ShouldReturnAllIdentityRoles_WhenApplicationUserHasSeveral()
    {
        var appUser = await CreateApplicationUserAsync(Roles.Musikant);
        await UserManager.AddToRoleAsync(appUser, Roles.Noteansvarlig);

        var resolved = await Resolver.ResolveAsync(appUser.Id);

        resolved!.Roles.Should().BeEquivalentTo([Roles.Musikant, Roles.Noteansvarlig]);
    }

    // --- Tenant context ---

    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    [Fact]
    public async Task ResolveAsync_ShouldLetOrganizationAdminReachAllBandsInTheOrganization()
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, null, Roles.Admin));

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Memberships.Should().BeEquivalentTo([new TenantMembership(Sbb, null, Roles.Admin)]);
        Tenant.UserId.Should().Be(user.Id);
        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId, TenantSeed.SbbUngBandId]);
        Tenant.HasOrgRole(Sbb, Roles.Admin).Should().BeTrue();
        Tenant.HasOrgRole(OtherOrganizationId, Roles.Admin).Should().BeFalse();
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Admin).Should().BeTrue();
        Tenant.HasBandRole(OtherBandId, Roles.Admin).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldNotLetOrganizationArkivleserReachBands()
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, null, Roles.Arkivleser));

        await Resolver.ResolveAsync(user.Id);

        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb]);
        Tenant.BandIds.Should().BeEmpty();
        Tenant.HasOrgRole(Sbb, Roles.Arkivleser).Should().BeTrue();
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Arkivleser).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldScopeBandRoleToThatBand()
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, TenantSeed.SbbBandId, Roles.Musikant));

        await Resolver.ResolveAsync(user.Id);

        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Musikant).Should().BeFalse();
        Tenant.HasOrgRole(Sbb, Roles.Musikant).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldCombineMembershipsAcrossOrganizationsAndBands()
    {
        var user = await CreateUserWithMembershipsAsync(
            (Sbb, TenantSeed.SbbBandId, Roles.Musikant),
            (Sbb, TenantSeed.SbbUngBandId, Roles.Prosjektleder),
            (OtherOrganizationId, null, Roles.Noteansvarlig));

        await Resolver.ResolveAsync(user.Id);

        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb, OtherOrganizationId]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId, TenantSeed.SbbUngBandId, OtherBandId]);
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Prosjektleder).Should().BeTrue();
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Prosjektleder).Should().BeFalse();
        Tenant.HasBandRole(OtherBandId, Roles.Noteansvarlig).Should().BeTrue();
        Tenant.HasOrgRole(OtherOrganizationId, Roles.Noteansvarlig).Should().BeTrue();
        Tenant.HasOrgRole(Sbb, Roles.Noteansvarlig).Should().BeFalse();
        logs.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ShouldDeriveMembershipsFromRolesAndWarn_WhenUserHasNoMembershipRows()
    {
        var user = await CreateApplicationUserAsync(Roles.Musikant);
        await UserManager.AddToRoleAsync(user, Roles.Noteansvarlig);

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Memberships.Should().BeEquivalentTo(
        [
            new TenantMembership(Sbb, TenantSeed.SbbBandId, Roles.Musikant),
            new TenantMembership(Sbb, null, Roles.Noteansvarlig)
        ]);
        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId, TenantSeed.SbbUngBandId]);
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
        Tenant.HasOrgRole(Sbb, Roles.Noteansvarlig).Should().BeTrue();
        logs.Warnings.Should().ContainSingle(message => message.Contains(user.Id.ToString()) && message.Contains("no Membership rows"));
    }

    [Fact]
    public async Task ResolveAsync_ShouldUseMembershipRowsAndKeepRoles_WhenUserHasBoth()
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, TenantSeed.SbbUngBandId, Roles.Musikant));
        await UserManager.AddToRoleAsync(user, Roles.Musikant);

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Roles.Should().BeEquivalentTo([Roles.Musikant]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbUngBandId]);
        logs.Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Noteansvarlig)]
    public async Task HasBandRole_ShouldBeSatisfiedForAnyBandRole_WhenUserHasBandReachingOrganizationRole(string organizationRole)
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, null, organizationRole));

        await Resolver.ResolveAsync(user.Id);

        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Prosjektleder).Should().BeTrue();
        Tenant.HasBandRole(OtherBandId, Roles.Musikant).Should().BeFalse();
        Tenant.HasOrgRole(Sbb, Roles.Musikant).Should().BeFalse();
    }

    [Fact]
    public async Task HasBandRole_ShouldNotBeSatisfiedByOrganizationArkivleserOrOtherBandRole()
    {
        var user = await CreateUserWithMembershipsAsync(
            (Sbb, null, Roles.Arkivleser),
            (Sbb, TenantSeed.SbbBandId, Roles.Prosjektleder));

        await Resolver.ResolveAsync(user.Id);

        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeFalse();
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Musikant).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldNotFallBackForMissingRoles_WhenUserHasSomeMembershipRows()
    {
        var user = await CreateUserWithMembershipsAsync((Sbb, TenantSeed.SbbBandId, Roles.Musikant));
        await UserManager.AddToRoleAsync(user, Roles.Noteansvarlig);

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Memberships.Should().BeEquivalentTo([new TenantMembership(Sbb, TenantSeed.SbbBandId, Roles.Musikant)]);
        Tenant.HasOrgRole(Sbb, Roles.Noteansvarlig).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldNotReachInactiveBand()
    {
        await SetInactiveAsync(bandId: TenantSeed.SbbUngBandId);
        var user = await CreateUserWithMembershipsAsync(
            (Sbb, TenantSeed.SbbUngBandId, Roles.Musikant),
            (Sbb, null, Roles.Admin));

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Memberships.Should().BeEquivalentTo([new TenantMembership(Sbb, null, Roles.Admin)]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        Tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Musikant).Should().BeFalse();
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_ShouldNotReachInactiveOrganizationOrItsBands()
    {
        await SetInactiveAsync(organizationId: OtherOrganizationId);
        var user = await CreateUserWithMembershipsAsync(
            (OtherOrganizationId, null, Roles.Admin),
            (OtherOrganizationId, OtherBandId, Roles.Musikant),
            (Sbb, TenantSeed.SbbBandId, Roles.Musikant));

        var resolved = await Resolver.ResolveAsync(user.Id);

        resolved!.Memberships.Should().BeEquivalentTo([new TenantMembership(Sbb, TenantSeed.SbbBandId, Roles.Musikant)]);
        Tenant.OrganizationIds.Should().BeEquivalentTo([Sbb]);
        Tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        Tenant.HasOrgRole(OtherOrganizationId, Roles.Admin).Should().BeFalse();
        Tenant.HasBandRole(OtherBandId, Roles.Musikant).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldNotReachInactiveOrganization_WhenMembershipsAreDerivedFromRoles()
    {
        await SetInactiveAsync(organizationId: Sbb);
        var user = await CreateApplicationUserAsync(Roles.Admin);

        await Resolver.ResolveAsync(user.Id);

        Tenant.IsAuthenticated.Should().BeTrue();
        Tenant.Memberships.Should().BeEmpty();
        Tenant.OrganizationIds.Should().BeEmpty();
        Tenant.BandIds.Should().BeEmpty();
    }

    private async Task SetInactiveAsync(Guid? organizationId = null, Guid? bandId = null)
    {
        var db = Db;
        if (organizationId is not null)
            (await db.Organizations.SingleAsync(o => o.Id == organizationId)).Inactive = true;
        if (bandId is not null)
            (await db.Bands.SingleAsync(b => b.Id == bandId)).Inactive = true;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ResolveAsync_ShouldLeaveTenantContextEmpty_WhenUserIsInactive()
    {
        var user = await CreateApplicationUserAsync(Roles.Admin, inactive: true);

        await Resolver.ResolveAsync(user.Id);

        Tenant.IsAuthenticated.Should().BeFalse();
        Tenant.OrganizationIds.Should().BeEmpty();
    }

    [Fact]
    public async Task TenantContext_ShouldReachNoTenant_WhenUserIsUnknown()
    {
        await Resolver.ResolveAsync(Guid.NewGuid());

        Tenant.UserId.Should().BeNull();
        Tenant.IsAuthenticated.Should().BeFalse();
        Tenant.Memberships.Should().BeEmpty();
        Tenant.OrganizationIds.Should().BeEmpty();
        Tenant.BandIds.Should().BeEmpty();
        Tenant.HasOrgRole(Sbb, Roles.Admin).Should().BeFalse();
        Tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Admin).Should().BeFalse();
    }

    [Fact]
    public void Initialize_ShouldThrowAndKeepFirstUser_WhenCalledTwice()
    {
        var firstUserId = Guid.NewGuid();
        var context = new TenantContext();
        context.Initialize(firstUserId, [new TenantMembership(Sbb, null, Roles.Admin)], new Dictionary<Guid, Guid>());

        var initializeAgain = () => context.Initialize(Guid.NewGuid(), [new TenantMembership(OtherOrganizationId, null, Roles.Admin)], new Dictionary<Guid, Guid>());

        initializeAgain.Should().Throw<InvalidOperationException>();
        context.UserId.Should().Be(firstUserId);
        context.OrganizationIds.Should().BeEquivalentTo([Sbb]);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> entries = new();

        public string[] Warnings => [.. entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(entries);

        public void Dispose() { }

        private sealed class CapturingLogger(ConcurrentQueue<(LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}

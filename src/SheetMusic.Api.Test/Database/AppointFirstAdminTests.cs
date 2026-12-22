using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Commands;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// The parts of <see cref="AppointFirstAdmin"/> (#590) the in-memory provider can't prove: the serializable
/// transaction under concurrency, with the production retry strategy, and the legacy Admin query on SQL Server.
/// </summary>
[Collection(Collections.SqlServer)]
public class AppointFirstAdminTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private ServiceProvider services = null!;

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();

        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        collection.AddScoped<AuditLog>();
        collection.AddDbContext<SheetMusicContext>(options => options.UseSqlServer(db.Database.GetConnectionString(),
            sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null)));
        collection.AddDataProtection();
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<SheetMusicContext>().AddDefaultTokenProviders();
        services = collection.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentAppointments_ShouldLeaveExactlyOneAdmin()
    {
        for (var round = 0; round < 5; round++)
        {
            var organization = new Organization { Id = Guid.NewGuid(), Name = $"Organization {round}", ShortName = "O", Slug = $"org-{round}" };
            db.Organizations.Add(organization);
            var users = Enumerable.Range(0, 4).Select(_ => NewUser()).ToList();
            db.Users.AddRange(users);
            await db.SaveChangesAsync();

            var results = await Task.WhenAll(users.Select(user => Task.Run(() => Record.ExceptionAsync(() => AppointAsync(organization.Id, user.Id)))));

            results.Count(error => error is null).Should().Be(1, string.Join(Environment.NewLine, results.Select(error => error?.ToString())));
            results.Where(error => error is not null).Should().AllBeOfType<OrganizationAlreadyHasAdminError>();
            (await db.Memberships.CountAsync(m => m.OrganizationId == organization.Id)).Should().Be(1);
            (await db.AuditEvents.IgnoreQueryFilters()
                    .Where(e => e.OrganizationId == organization.Id && e.Outcome == AuditOutcome.Succeeded).ToListAsync())
                .Should().ContainSingle("the rolled back appointments leave no succeeded event");
        }
    }

    [Fact]
    public async Task Appoint_ShouldBeRefused_WhenTheOnlyAdminIsALegacyIdentityAdmin()
    {
        await AddLegacyAdminAsync();
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var appoint = () => AppointAsync(TenantSeed.StavangerBrassBandOrganizationId, user.Id);

        await appoint.Should().ThrowAsync<OrganizationAlreadyHasAdminError>();
    }

    [Fact]
    public async Task Appoint_ShouldSucceed_WhenTheOnlyAdminIsAnInactiveLegacyIdentityAdmin()
    {
        await AddLegacyAdminAsync(inactive: true);
        var user = NewUser();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        await AppointAsync(TenantSeed.StavangerBrassBandOrganizationId, user.Id);

        (await db.Memberships.AnyAsync(m => m.UserId == user.Id
            && m.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId
            && m.BandId == null
            && m.Role == Roles.Admin)).Should().BeTrue();
    }

    [Fact]
    public async Task Activate_ShouldBeRefused_WhenALegacyIdentityAdminIsActive()
    {
        await AddLegacyAdminAsync();
        var inactiveAdmin = NewUser();
        inactiveAdmin.Inactive = true;
        db.Users.Add(inactiveAdmin);
        db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = inactiveAdmin.Id, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, Role = Roles.Admin });
        await db.SaveChangesAsync();

        var activate = () => ActivateAsync(TenantSeed.StavangerBrassBandOrganizationId, inactiveAdmin.Id);

        await activate.Should().ThrowAsync<OrganizationAlreadyHasAdminError>();
        (await IsInactiveAsync(inactiveAdmin.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Activate_ShouldReactivateAnInactiveLegacyIdentityAdmin_WithoutAddingAMembership()
    {
        var legacyAdmin = await AddLegacyAdminAsync(inactive: true);

        await ActivateAsync(TenantSeed.StavangerBrassBandOrganizationId, legacyAdmin.Id);

        (await IsInactiveAsync(legacyAdmin.Id)).Should().BeFalse();
        (await db.Memberships.AnyAsync(m => m.UserId == legacyAdmin.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task ConcurrentRecovery_ShouldLeaveExactlyOneActiveAdmin()
    {
        for (var round = 0; round < 5; round++)
        {
            var organization = new Organization { Id = Guid.NewGuid(), Name = $"Organization {round}", ShortName = "O", Slug = $"org-{round}" };
            db.Organizations.Add(organization);
            var inactiveAdmins = new[] { NewUser(), NewUser() };
            var candidate = NewUser();
            foreach (var admin in inactiveAdmins)
            {
                admin.Inactive = true;
                db.Memberships.Add(new Membership { Id = Guid.NewGuid(), UserId = admin.Id, OrganizationId = organization.Id, Role = Roles.Admin });
            }
            db.Users.AddRange([.. inactiveAdmins, candidate]);
            await db.SaveChangesAsync();

            var attempts = inactiveAdmins
                .Select(admin => Task.Run(() => Record.ExceptionAsync(() => ActivateAsync(organization.Id, admin.Id))))
                .Append(Task.Run(() => Record.ExceptionAsync(() => AppointAsync(organization.Id, candidate.Id))));
            var results = await Task.WhenAll(attempts);

            results.Count(error => error is null).Should().Be(1, string.Join(Environment.NewLine, results.Select(error => error?.ToString())));
            results.Where(error => error is not null).Should().AllBeOfType<OrganizationAlreadyHasAdminError>();
            (await db.Users.CountAsync(u => !u.Inactive
                && db.Memberships.Any(m => m.UserId == u.Id && m.OrganizationId == organization.Id))).Should().Be(1);
        }
    }

    [Fact]
    public async Task ConcurrentInvitations_ShouldCreateOneAccountWithOneMembership()
    {
        for (var round = 0; round < 5; round++)
        {
            var organization = new Organization { Id = Guid.NewGuid(), Name = $"Organization {round}", ShortName = "O", Slug = $"org-{round}" };
            db.Organizations.Add(organization);
            await db.SaveChangesAsync();
            var email = $"invitee-{round}@user.com";

            var results = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => Record.ExceptionAsync(() => AppointAsync(organization.Id, null, email, "Invitee")))));

            results.Should().OnlyContain(error => error == null, "each call after the first resends the invitation");
            var account = await db.Users.SingleAsync(u => u.Email == email);
            (await db.Memberships.CountAsync(m => m.OrganizationId == organization.Id && m.UserId == account.Id)).Should().Be(1);
            (await db.AuditEvents.IgnoreQueryFilters().CountAsync(e => e.TargetId == account.Id && e.Action == "user.registered"))
                .Should().Be(1, "the rolled back invitations leave no event");
        }
    }

    private async Task AppointAsync(Guid organizationId, Guid? userId, string? email = null, string? name = null)
    {
        using var scope = services.CreateScope();
        IRequestHandler<AppointFirstAdmin> handler = new AppointFirstAdmin.Handler(
            scope.ServiceProvider.GetRequiredService<SheetMusicContext>(),
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            new FakeEmailSender(),
            scope.ServiceProvider.GetRequiredService<AuditLog>(),
            TestTenant.For());

        await handler.Handle(new AppointFirstAdmin(organizationId, email, userId, name), CancellationToken.None);
    }

    private async Task ActivateAsync(Guid organizationId, Guid userId)
    {
        using var scope = services.CreateScope();
        IRequestHandler<ActivateOrganizationAdmin> handler = new ActivateOrganizationAdmin.Handler(
            scope.ServiceProvider.GetRequiredService<SheetMusicContext>(),
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<AuditLog>());

        await handler.Handle(new ActivateOrganizationAdmin(organizationId, userId), CancellationToken.None);
    }

    /// <summary>An Identity Admin without any membership.</summary>
    private async Task<ApplicationUser> AddLegacyAdminAsync(bool inactive = false)
    {
        var legacyAdmin = NewUser();
        legacyAdmin.Inactive = inactive;
        db.Users.Add(legacyAdmin);
        var roleId = await db.Roles.Where(r => r.Name == Roles.Admin).Select(r => (Guid?)r.Id).SingleOrDefaultAsync();
        if (roleId is null)
        {
            roleId = Guid.NewGuid();
            db.Roles.Add(new IdentityRole<Guid> { Id = roleId.Value, Name = Roles.Admin, NormalizedName = Roles.Admin.ToUpperInvariant() });
        }
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = legacyAdmin.Id, RoleId = roleId.Value });
        await db.SaveChangesAsync();
        return legacyAdmin;
    }

    private Task<bool> IsInactiveAsync(Guid userId) => db.Users.Where(u => u.Id == userId).Select(u => u.Inactive).SingleAsync();

    private static ApplicationUser NewUser()
    {
        var id = Guid.NewGuid();
        return new ApplicationUser { Id = id, UserName = $"{id:N}@user.com", Email = $"{id:N}@user.com", DisplayName = "Admin candidate", Inactive = false, SecurityStamp = Guid.NewGuid().ToString(), PasswordHash = "not-verified" };
    }
}

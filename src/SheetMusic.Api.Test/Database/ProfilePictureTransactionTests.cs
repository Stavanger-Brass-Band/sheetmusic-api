using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Changing another user's profile picture on SQL Server (#667): the authorization check and the user update share
/// one serializable transaction.
/// </summary>
[Collection(Collections.SqlServer)]
public class ProfilePictureTransactionTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string OriginalBlob = "profile-pictures/original.webp";

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly Organization otherOrganization = new() { Id = Guid.NewGuid(), Name = "Other", ShortName = "O", Slug = "other" };
    private readonly ApplicationUser target = new()
    {
        Id = Guid.NewGuid(),
        UserName = "target@user.com",
        NormalizedUserName = "TARGET@USER.COM",
        Email = "target@user.com",
        NormalizedEmail = "TARGET@USER.COM",
        DisplayName = "Target",
        SecurityStamp = Guid.NewGuid().ToString(),
        ProfilePictureBlobName = OriginalBlob,
        ProfilePictureVersion = Guid.NewGuid()
    };
    private readonly HashSet<string> blobs = [OriginalBlob];
    private Guid callerId;

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        callerId = TestCaller.AddAdmin(db, TenantSeed.StavangerBrassBandOrganizationId).Id;
        db.AddRange(otherOrganization, target, new Membership
        {
            Id = Guid.NewGuid(),
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
            BandId = TenantSeed.SbbBandId,
            UserId = target.Id,
            Role = Roles.Musikant
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangePicture_ShouldBeForbidden_WhenTargetJoinsAnotherOrganizationBeforeTheWrite(bool upload)
    {
        // The early check has passed when the writing transaction starts.
        var change = () => ChangeAsync(upload, new OnTransaction(starting: JoinOtherOrganizationAsync));

        await change.Should().ThrowAsync<ProfilePictureForbiddenError>();
        (await StoredBlobNameAsync()).Should().Be(OriginalBlob);
        blobs.Should().BeEquivalentTo(OriginalBlob);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangePicture_ShouldSucceed_WhenTheCommitSucceedsButIsReportedAsFailed(bool upload)
    {
        var failure = new OnTransaction(committed: () => throw new TimeoutException("Simulated lost commit acknowledgement"));

        await ChangeAsync(upload, failure);

        var stored = await StoredBlobNameAsync();
        if (upload)
        {
            stored.Should().NotBe(OriginalBlob);
            blobs.Should().BeEquivalentTo(stored);
        }
        else
        {
            stored.Should().BeNull();
            blobs.Should().BeEmpty();
        }

        var audited = (await db.AuditEvents.IgnoreQueryFilters().ToListAsync()).Should().ContainSingle().Subject;
        audited.Action.Should().Be(upload ? "user.profile-picture.uploaded" : "user.profile-picture.removed");
    }

    [Fact]
    public async Task UploadPicture_ShouldKeepTheNewBlob_WhenANonTransientErrorFollowsTheCommit()
    {
        // Not retried, so only the cleanup in the handler sees that the commit went through.
        var failure = new OnTransaction(committed: () => throw new InvalidOperationException("Simulated failure after commit"));

        var upload = () => ChangeAsync(upload: true, failure);

        await upload.Should().ThrowAsync<InvalidOperationException>().WithMessage("Simulated failure after commit");
        var stored = await StoredBlobNameAsync();
        stored.Should().NotBe(OriginalBlob);
        blobs.Should().Contain(stored!);
    }

    private async Task ChangeAsync(bool upload, IInterceptor interceptor)
    {
        var tenant = TestTenant.ForUser(callerId, TenantSeed.StavangerBrassBandOrganizationId);
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddAuthorizationCore();
        collection.AddSingleton<IAuthorizationHandler>(new OrganizationRoleAuthorizationHandler(tenant));
        collection.AddDbContext<SheetMusicContext>(options => options
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null))
            .AddInterceptors(interceptor));
        collection.AddIdentityCore<ApplicationUser>(options => options.User.RequireUniqueEmail = true)
            .AddEntityFrameworkStores<SheetMusicContext>();

        await using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var access = new UserAdministrationAccess(context, tenant, scope.ServiceProvider.GetRequiredService<IAuthorizationService>());
        var caller = TestCaller.Principal(callerId);

        var blobClient = new Mock<IBlobClient>();
        blobClient.Setup(client => client.AddProfilePictureAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Callback<string, Stream, CancellationToken>((blobName, _, _) => blobs.Add(blobName))
            .Returns(Task.CompletedTask);
        blobClient.Setup(client => client.DeleteProfilePictureAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((blobName, _) => blobs.Remove(blobName))
            .Returns(Task.CompletedTask);

        if (!upload)
        {
            IRequestHandler<RemoveProfilePicture> remove = new RemoveProfilePicture.Handler(userManager, context, access,
                blobClient.Object, NullLogger<RemoveProfilePicture.Handler>.Instance,
                TestAudit.UserAccounts(scope.ServiceProvider, context, access));
            await remove.Handle(new RemoveProfilePicture(target.Id, caller), CancellationToken.None);
            return;
        }

        using var content = new MemoryStream();
        using (var image = new Image<Rgba32>(1, 1))
            await image.SaveAsPngAsync(content);
        content.Position = 0;

        var handler = new UploadProfilePicture.Handler(userManager, context, access, blobClient.Object,
            new ProfilePictureProcessor(), NullLogger<UploadProfilePicture.Handler>.Instance,
            TestAudit.UserAccounts(scope.ServiceProvider, context, access));
        await handler.Handle(new UploadProfilePicture(target.Id, caller, content, new ProfilePictureCropRequest { X = 0, Y = 0, Size = 1 }),
            CancellationToken.None);
    }

    private async Task JoinOtherOrganizationAsync()
    {
        await using var concurrent = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options);
        concurrent.Add(new Membership { Id = Guid.NewGuid(), OrganizationId = otherOrganization.Id, UserId = target.Id, Role = Roles.Musikant });
        await concurrent.SaveChangesAsync();
    }

    private Task<string?> StoredBlobNameAsync() =>
        db.Users.AsNoTracking().Where(u => u.Id == target.Id).Select(u => u.ProfilePictureBlobName).SingleAsync();

    /// <summary>Runs a callback once, when the first transaction starts or has committed.</summary>
    private sealed class OnTransaction(Func<Task>? starting = null, Func<Task>? committed = null) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (starting is { } callback)
            {
                starting = null;
                await callback();
            }

            return result;
        }

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (committed is { } callback)
            {
                committed = null;
                await callback();
            }
        }
    }
}

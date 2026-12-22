using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.Authentication;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Reasons = SheetMusic.Api.Users.AuthenticationAudit.Reasons;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Which authentication and password-reset requests leave an audit event (#686).</summary>
public class AuthenticationAuditTests(SheetMusicWebAppFactory factory) : IClassFixture<SheetMusicWebAppFactory>
{
    private const string Password = "SecurePassword123!";

    [Fact]
    public async Task Login_ShouldRecordOneSucceededEvent_WithTheUserAsActor()
    {
        var user = await CreateUserAsync();

        await LoginAsync(user.Email!, Password);

        var audited = (await EventsForAsync(user.Id)).Should().ContainSingle().Subject;
        audited.Should().BeEquivalentTo(new
        {
            Action = AuthenticationAudit.SessionStarted,
            TargetType = "user",
            ActorUserId = (Guid?)user.Id,
            ActorKind = AuditActorKind.User,
            OrganizationId = (Guid?)null,
            Outcome = AuditOutcome.Succeeded,
            ReasonCode = (string?)null
        });
    }

    [Fact]
    public async Task Login_ShouldRecordEachFailure_IncludingTheLockout()
    {
        var user = await CreateUserAsync();

        for (var i = 0; i < 5; i++)
            await PostLoginAsync(user.Email!, "wrong-password");
        await PostLoginAsync(user.Email!, Password);

        var events = await EventsForAsync(user.Id);
        events.Select(e => (e.ReasonCode, e.Outcome)).Should().Equal(
            (Reasons.WrongPassword, AuditOutcome.Failed),
            (Reasons.WrongPassword, AuditOutcome.Failed),
            (Reasons.WrongPassword, AuditOutcome.Failed),
            (Reasons.WrongPassword, AuditOutcome.Failed),
            (Reasons.LockoutTriggered, AuditOutcome.Failed),
            (Reasons.LockedOut, AuditOutcome.Refused));
        events.Should().OnlyContain(e => e.ActorUserId == null && e.OrganizationId == null);
    }

    [Fact]
    public async Task Login_ShouldRecordARefusal_WhenTheUserIsInactive()
    {
        var user = await CreateUserAsync(inactive: true);

        await PostLoginAsync(user.Email!, Password);

        var audited = (await EventsForAsync(user.Id)).Should().ContainSingle().Subject;
        audited.ReasonCode.Should().Be(Reasons.Inactive);
        audited.Outcome.Should().Be(AuditOutcome.Refused);
    }

    [Theory]
    [InlineData("token", AuthenticationAudit.SessionStarted)]
    [InlineData("users/forgot-password", AuthenticationAudit.PasswordResetRequested)]
    [InlineData("users/reset-password", AuthenticationAudit.PasswordReset)]
    public async Task UnknownAccount_ShouldBeRecordedWithoutATargetOrAnythingSubmitted(string endpoint, string action)
    {
        var email = $"nobody-{Guid.NewGuid():N}@user.com";
        var before = (await AllEventsAsync()).Select(e => e.Id).ToHashSet();

        using var response = endpoint switch
        {
            "token" => await PostLoginAsync(email, Password),
            "users/forgot-password" => await Client().PostAsJsonAsync(endpoint, new { Email = email }),
            _ => await Client().PostAsJsonAsync(endpoint, new { Email = email, Token = "submitted-token", NewPassword = Password })
        };

        var audited = (await AllEventsAsync()).Where(e => !before.Contains(e.Id)).Should().ContainSingle().Subject;
        audited.Action.Should().Be(action);
        audited.ReasonCode.Should().Be(Reasons.UnknownAccount);
        audited.TargetId.Should().BeNull();
        audited.ActorUserId.Should().BeNull();
        JsonSerializer.Serialize(audited).Should().NotContainAny(email, Password, "submitted-token");
    }

    [Fact]
    public async Task Refresh_ShouldOnlyRecordFailures_IncludingReuseOfARevokedToken()
    {
        var user = await CreateUserAsync();
        var session = await LoginAsync(user.Email!, Password);

        (await PostRefreshAsync(session.refresh_token)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsForAsync(user.Id)).Should().ContainSingle("a successful refresh is not recorded");

        (await PostRefreshAsync(session.refresh_token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var audited = (await EventsForAsync(user.Id)).Last();
        audited.Action.Should().Be(AuthenticationAudit.SessionRefreshed);
        audited.ReasonCode.Should().Be(Reasons.TokenRevoked);
        audited.Outcome.Should().Be(AuditOutcome.Refused);
        JsonSerializer.Serialize(await AllEventsAsync()).Should().NotContain(session.refresh_token);
    }

    [Fact]
    public async Task ForgotPassword_AndReset_ShouldRecordTheRequestEachFailureAndTheSuccess()
    {
        var user = await CreateUserAsync();
        factory.FakeEmail.Clear();

        await Client().PostAsJsonAsync("users/forgot-password", new { user.Email });
        var token = factory.FakeEmail.SentEmails.Single().ResetToken;
        await ResetAsync(user.Email!, "not-the-token", "NewPassword999!");
        await ResetAsync(user.Email!, token, "weak");
        (await ResetAsync(user.Email!, token, "NewPassword999!")).StatusCode.Should().Be(HttpStatusCode.OK);

        var events = await EventsForAsync(user.Id);
        events.Select(e => (e.Action, e.Outcome, e.ReasonCode, e.ActorUserId)).Should().Equal(
            (AuthenticationAudit.PasswordResetRequested, AuditOutcome.Succeeded, null, null),
            (AuthenticationAudit.PasswordReset, AuditOutcome.Failed, Reasons.InvalidToken, null),
            (AuthenticationAudit.PasswordReset, AuditOutcome.Refused, Reasons.PasswordRequirements, user.Id),
            (AuthenticationAudit.PasswordReset, AuditOutcome.Succeeded, null, user.Id));
        JsonSerializer.Serialize(events).Should().NotContainAny(user.Email!, token, "NewPassword999!");
    }

    [Fact]
    public async Task ForgotPassword_ShouldAnswerAsUsual_WhenTheAuditLogCannotBeWritten()
    {
        using var isolatedFactory = new SheetMusicWebAppFactory();
        using var failing = isolatedFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<SheetMusicContext>(options => options.AddInterceptors(new FailAuditWrites()))));
        var client = failing.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");

        var response = await client.PostAsJsonAsync("users/forgot-password", new { TestUser.Musikant.Email });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        isolatedFactory.FakeEmail.SentEmails.Should().ContainSingle();
    }

    [Fact]
    public async Task AuthenticationEvents_ShouldBeHiddenFromOrganizationAdmins()
    {
        var user = await CreateUserAsync();
        await LoginAsync(user.Email!, Password);
        await PostLoginAsync(user.Email!, "wrong-password");

        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SheetMusicContext>>();
        await using var adminDb = new SheetMusicContext(options, TestTenant.For(TenantSeed.StavangerBrassBandOrganizationId));

        (await adminDb.AuditEvents.Where(e => e.TargetId == user.Id).ToListAsync()).Should().BeEmpty();
        (await EventsForAsync(user.Id)).Should().HaveCount(2);
    }

    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        return client;
    }

    private Task<HttpResponseMessage> PostLoginAsync(string email, string password) =>
        Client().PostAsync("token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "basic",
            ["username"] = email,
            ["password"] = password
        }));

    private Task<HttpResponseMessage> PostRefreshAsync(string refreshToken) =>
        Client().PostAsync("token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken
        }));

    private Task<HttpResponseMessage> ResetAsync(string email, string token, string newPassword) =>
        Client().PostAsJsonAsync("users/reset-password", new { Email = email, Token = token, NewPassword = newPassword });

    private async Task<ApiAccessTokens> LoginAsync(string email, string password)
    {
        var response = await PostLoginAsync(email, password);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ApiAccessTokens>())!;
    }

    private async Task<ApplicationUser> CreateUserAsync(bool inactive = false)
    {
        var email = $"audit-{Guid.NewGuid():N}@user.com";
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email, DisplayName = "Audited", Inactive = inactive };

        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await userManager.CreateAsync(user, Password)).Succeeded.Should().BeTrue();
        return user;
    }

    private async Task<List<AuditEvent>> AllEventsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        return await db.AuditEvents.IgnoreQueryFilters().OrderBy(e => e.OccurredAt).ToListAsync();
    }

    private async Task<List<AuditEvent>> EventsForAsync(Guid userId) =>
        (await AllEventsAsync()).Where(e => e.TargetId == userId).ToList();

    private sealed class FailAuditWrites : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<AuditEvent>().Any()
                ? throw new InvalidOperationException("Simulated audit write failure")
                : ValueTask.FromResult(result);
    }
}

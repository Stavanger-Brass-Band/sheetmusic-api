using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Reasons = SheetMusic.Api.Users.AuthenticationAudit.Reasons;

namespace SheetMusic.Api.Test.Audit;

/// <summary>Repeated anonymous authentication events are bounded without losing that they happened (#709).</summary>
public class AuditAggregationTests
{
    private const string Password = "SecurePassword123!";

    [Fact]
    public async Task RepeatedWrongPassword_ShouldBeWrittenIndividually_ThenSummarizedWhenTheHourHasEnded()
    {
        using var host = new Host(perKey: 2, budget: 100);
        var user = await host.CreateUserAsync();

        for (var i = 0; i < 4; i++)
        {
            (await host.LoginAsync(user.Email!, "wrong")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            host.Clock.Now += TimeSpan.FromMinutes(1);
        }

        await host.Throttle.SweepAsync();
        (await host.EventsAsync()).Should().HaveCount(2).And.OnlyContain(e => e.RepeatCount == null, "the hour has not ended");

        var lastAttempt = host.Clock.Now - TimeSpan.FromMinutes(1);
        host.Clock.Now += TimeSpan.FromHours(1);
        await host.Throttle.SweepAsync();
        await host.Throttle.SweepAsync();

        var summary = (await host.EventsAsync()).Should().HaveCount(3).And.ContainSingle(e => e.RepeatCount != null).Subject;
        summary.Should().BeEquivalentTo(new
        {
            RepeatCount = (int?)2,
            TargetId = (Guid?)user.Id,
            ReasonCode = Reasons.WrongPassword,
            Outcome = AuditOutcome.Failed,
            OrganizationId = (Guid?)null,
            OccurredAt = lastAttempt
        });
        summary.TraceId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task UnknownAccounts_ShouldShareOneKey_AndKeepTheTotal()
    {
        using var host = new Host(perKey: 3, budget: 100);

        for (var i = 0; i < 12; i++)
            await host.LoginAsync($"nobody{i}@user.com", "wrong");
        await host.Throttle.FlushAsync();

        var events = await host.EventsAsync();
        events.Should().HaveCount(4).And.OnlyContain(e => e.TargetId == null && e.ReasonCode == Reasons.UnknownAccount);
        Total(events).Should().Be(12);
    }

    [Fact]
    public async Task ExhaustedBudget_ShouldStillWriteARealAccountsFirstFailureAndLockout_AndCloseTheDayWithCounts()
    {
        using var host = new Host(perKey: 5, budget: 2);
        for (var i = 0; i < 6; i++)
            await host.LoginAsync($"nobody{i}@user.com", "wrong");
        var user = await host.CreateUserAsync();

        for (var i = 0; i < 7; i++)
            await host.LoginAsync(user.Email!, "wrong");

        (await host.EventsForAsync(user.Id)).Select(e => e.ReasonCode).Should()
            .Equal(Reasons.WrongPassword, Reasons.LockoutTriggered, Reasons.LockedOut);

        host.Clock.Now += TimeSpan.FromHours(1);
        await host.Throttle.SweepAsync();
        (await host.EventsAsync()).Should().NotContain(e => e.RepeatCount != null, "hourly summaries need budget");

        host.Clock.Now += TimeSpan.FromDays(1);
        await host.Throttle.SweepAsync();

        var events = await host.EventsForAsync(user.Id);
        events.Where(e => e.RepeatCount != null).Select(e => (e.ReasonCode, e.RepeatCount)).Should()
            .BeEquivalentTo([(Reasons.WrongPassword, (int?)3), (Reasons.LockedOut, (int?)1)]);
        Total(events).Should().Be(7);
        Total((await host.EventsAsync()).Where(e => e.TargetId == null)).Should().Be(6);

        await host.LoginAsync("nobody@user.com", "wrong");
        (await host.EventsAsync()).Where(e => e.TargetId == null && e.RepeatCount == null).Should()
            .HaveCount(3, "the budget is new each day");
    }

    [Fact]
    public async Task OneAccountAttackedFromManyAddresses_ShouldShareOneKey()
    {
        using var host = new Host(perKey: 2, budget: 100);
        var user = await host.CreateUserAsync();

        for (var i = 1; i <= 4; i++)
            await host.LoginAsync(user.Email!, "wrong", forwardedFor: $"198.51.100.{i}");
        await host.Throttle.FlushAsync();

        var events = await host.EventsForAsync(user.Id);
        events.Should().HaveCount(3);
        Total(events).Should().Be(4);
    }

    [Fact]
    public async Task ForgotPassword_ShouldSendEveryEmailAndAnswerAlike_WhenTheEventIsAggregated()
    {
        using var host = new Host(perKey: 1, budget: 100);
        var user = await host.CreateUserAsync();
        var responses = new List<(HttpStatusCode, string)>();

        for (var i = 0; i < 3; i++)
        {
            using var response = await host.Client.PostAsJsonAsync("users/forgot-password", new { user.Email });
            responses.Add((response.StatusCode, await response.Content.ReadAsStringAsync()));
        }

        responses.Should().OnlyContain(r => r.Item1 == HttpStatusCode.OK && r.Item2 == responses[0].Item2);
        host.Root.FakeEmail.SentEmails.Should().HaveCount(3);
        (await host.EventsForAsync(user.Id)).Should().ContainSingle();

        await host.Throttle.FlushAsync();

        var summary = (await host.EventsForAsync(user.Id)).Should().ContainSingle(e => e.RepeatCount != null).Subject;
        summary.RepeatCount.Should().Be(2);
        summary.Outcome.Should().Be(AuditOutcome.Succeeded);
    }

    [Fact]
    public async Task ReusedRevokedRefreshToken_ShouldBeWrittenAtOnce_WhenTheBudgetIsExhausted()
    {
        using var host = new Host(perKey: 5, budget: 0);
        var user = await host.CreateUserAsync();
        var login = await host.LoginAsync(user.Email!, Password);
        var token = (await login.Content.ReadFromJsonAsync<ApiAccessTokens>())!.refresh_token;
        (await host.RefreshAsync(token)).StatusCode.Should().Be(HttpStatusCode.OK);

        await host.RefreshAsync(token);
        await host.RefreshAsync(token);

        (await host.EventsForAsync(user.Id)).Should().ContainSingle(e => e.ReasonCode == Reasons.TokenRevoked)
            .Which.RepeatCount.Should().BeNull();
    }

    [Fact]
    public async Task SuccessfulLoginsAndPasswordResets_ShouldNeverBeSuppressed()
    {
        using var host = new Host(perKey: 0, budget: 0);
        var user = await host.CreateUserAsync();

        for (var i = 0; i < 3; i++)
            (await host.LoginAsync(user.Email!, Password)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 2; i++)
        {
            await host.Client.PostAsJsonAsync("users/forgot-password", new { user.Email });
            var token = host.Root.FakeEmail.SentEmails.Last().ResetToken;
            (await host.Client.PostAsJsonAsync("users/reset-password", new { user.Email, Token = token, NewPassword = $"NewPassword{i}!" }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var events = await host.EventsForAsync(user.Id);
        events.Count(e => e.Action == "user.session.started").Should().Be(3);
        events.Count(e => e.Action == "user.password.reset").Should().Be(2);
    }

    [Fact]
    public async Task InactiveAccounts_ShouldGetNoGuaranteedRow_AndCloseAsOneSummary()
    {
        using var host = new Host(perKey: 5, budget: 0);
        var first = await host.CreateUserAsync(inactive: true);
        var second = await host.CreateUserAsync(inactive: true);

        foreach (var user in new[] { first, second })
        {
            await host.LoginAsync(user.Email!, Password);
            await host.Client.PostAsJsonAsync("users/forgot-password", new { user.Email });
            await host.Client.PostAsJsonAsync("users/reset-password", new { user.Email, Token = "no", NewPassword = Password });
        }

        (await host.EventsAsync()).Should().BeEmpty();
        await host.Throttle.FlushAsync();

        var events = await host.EventsAsync();
        events.Should().HaveCount(3).And.OnlyContain(e => e.RepeatCount == 2 && e.TargetId == null && e.ActorUserId == null);
    }

    [Fact]
    public async Task Shutdown_ShouldWritePendingCounts()
    {
        // The database can't be read once the host is gone, so record what is saved.
        var writes = new AuditWrites();
        using var host = new Host(perKey: 1, budget: 100, writes);
        for (var i = 0; i < 4; i++)
            await host.LoginAsync("nobody@user.com", "wrong");

        await host.StopAsync();

        Total(writes.Saved).Should().Be(4);
    }

    [Fact]
    public async Task FailedFlush_ShouldNotAffectRequests_AndBeRetriedOnce()
    {
        var failure = new AuditWrites();
        using var host = new Host(perKey: 1, budget: 100, failure);
        for (var i = 0; i < 3; i++)
            await host.LoginAsync("nobody@user.com", "wrong");

        failure.Fail = true;
        await host.Throttle.FlushAsync();
        (await host.LoginAsync("nobody@user.com", "wrong")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await host.EventsAsync()).Should().ContainSingle();

        failure.Fail = false;
        await host.Throttle.FlushAsync();
        await host.Throttle.FlushAsync();

        Total(await host.EventsAsync()).Should().Be(4);
    }

    [Fact]
    public async Task ConcurrentRequests_ShouldKeepExactCounts()
    {
        using var host = new Host(perKey: 5, budget: 100);

        var responses = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => host.LoginAsync($"nobody{i}@user.com", "wrong")));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.BadRequest);
        await host.Throttle.FlushAsync();
        var events = await host.EventsAsync();
        events.Should().HaveCount(6);
        Total(events).Should().Be(60);
    }

    private static int Total(IEnumerable<AuditEvent> events) => events.Sum(e => e.RepeatCount ?? 1);

    private sealed class Host : IDisposable
    {
        private readonly WebApplicationFactory<Program> factory;

        public Host(int perKey, int budget, IInterceptor? interceptor = null)
        {
            if (interceptor is not null)
                Root.DbInterceptors.Add(interceptor);

            factory = Root.WithWebHostBuilder(builder =>
            {
                builder.UseSetting("AuditLog:Aggregation:IndividualEventsPerKeyPerHour", perKey.ToString());
                builder.UseSetting("AuditLog:Aggregation:DailyBudget", budget.ToString());
                // Only the tests sweep.
                builder.UseSetting("AuditLog:Aggregation:FlushIntervalSeconds", "3600");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);
                });
            });
            Client = factory.CreateClient();
            Client.DefaultRequestHeaders.Add("x-api-version", "2.0");
        }

        public SheetMusicWebAppFactory Root { get; } = new();
        public TestClock Clock { get; } = new();
        public HttpClient Client { get; }
        public IServiceProvider Services => factory.Services;
        public AuditThrottle Throttle => Services.GetRequiredService<AuditThrottle>();

        public async Task<HttpResponseMessage> LoginAsync(string email, string password, string? forwardedFor = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "basic",
                    ["username"] = email,
                    ["password"] = password
                })
            };
            if (forwardedFor is not null)
                request.Headers.Add("X-Forwarded-For", forwardedFor);

            return await Client.SendAsync(request);
        }

        public Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
            Client.PostAsync("token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken
            }));

        public async Task<ApplicationUser> CreateUserAsync(bool inactive = false)
        {
            var email = $"aggregated-{Guid.NewGuid():N}@user.com";
            var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email, DisplayName = "Aggregated", Inactive = inactive };

            using var scope = Services.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await userManager.CreateAsync(user, Password)).Succeeded.Should().BeTrue();
            return user;
        }

        public async Task<List<AuditEvent>> EventsAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            return await db.AuditEvents.IgnoreQueryFilters().OrderBy(e => e.OccurredAt).ThenBy(e => e.RepeatCount).ToListAsync();
        }

        public async Task<List<AuditEvent>> EventsForAsync(Guid userId) =>
            (await EventsAsync()).Where(e => e.TargetId == userId).ToList();

        public Task StopAsync() => Services.GetRequiredService<IHost>().StopAsync();

        public void Dispose()
        {
            factory.Dispose();
            Root.Dispose();
        }
    }

    /// <summary>Stands still at mid-morning, so that no test crosses an hour or a day by accident.</summary>
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddHours(10);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AuditWrites : SaveChangesInterceptor
    {
        public bool Fail { get; set; }
        public System.Collections.Concurrent.ConcurrentQueue<AuditEvent> Saved { get; } = new();

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var events = eventData.Context!.ChangeTracker.Entries<AuditEvent>().Select(e => e.Entity).ToList();
            if (Fail && events.Count > 0)
                throw new InvalidOperationException("Simulated audit write failure");

            events.ForEach(Saved.Enqueue);
            return ValueTask.FromResult(result);
        }
    }
}

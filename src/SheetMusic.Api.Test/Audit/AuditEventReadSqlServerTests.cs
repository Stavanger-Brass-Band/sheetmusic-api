using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Moq;
using SheetMusic.Api.Audit.Queries;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>The audit log queries translate, page and isolate on SQL Server (#691).</summary>
[Collection(Collections.SqlServer)]
public class AuditEventReadSqlServerTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();

    public Task InitializeAsync() => db.Database.MigrateAsync();

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task PlatformQuery_ShouldPageAllItsEventsAndNoOthers()
    {
        var organizationId = Guid.NewGuid();
        var time = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var visible = Enumerable.Range(0, 4).Select(_ => Event("user.session.started", null, time))
            .Append(Event("organization.created", organizationId, time))
            .Append(Event("endpoint.organizations.deleteorganization", organizationId, time))
            .ToList();
        db.AuditEvents.AddRange(visible);
        db.AuditEvents.Add(Event("set.created", organizationId, time));
        await db.SaveChangesAsync();

        var actions = new Mock<IActionDescriptorCollectionProvider>();
        actions.Setup(a => a.ActionDescriptors).Returns(new ActionDescriptorCollection(
        [
            new ControllerActionDescriptor
            {
                ControllerName = "Organizations",
                ActionName = "DeleteOrganization",
                EndpointMetadata = [new AuthorizeAttribute { Roles = Roles.PlatformAdmin }]
            }
        ], 0));
        var handler = new GetPlatformAuditEvents.Handler(db, actions.Object);

        var ids = new List<Guid>();
        var filter = new AuditEventFilter { Limit = 2, From = time, Outcome = AuditOutcome.Succeeded };
        do
        {
            var page = await handler.Handle(new GetPlatformAuditEvents(filter), default);
            ids.AddRange(page.Items.Select(e => e.Id));
            filter.After = page.NextCursor;
        } while (filter.After is not null && ids.Count <= visible.Count);

        ids.Should().BeEquivalentTo(visible.Select(e => e.Id));
        ids.Should().OnlyHaveUniqueItems();
    }

    private static AuditEvent Event(string action, Guid? organizationId, DateTimeOffset occurredAt) => new()
    {
        Id = Guid.NewGuid(),
        OccurredAt = occurredAt,
        ActorKind = AuditActorKind.Anonymous,
        Action = action,
        TargetType = "test",
        OrganizationId = organizationId,
        Outcome = AuditOutcome.Succeeded,
        TraceId = "trace"
    };
}

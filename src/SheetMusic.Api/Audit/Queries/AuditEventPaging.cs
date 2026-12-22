using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Audit.ViewModels;
using SheetMusic.Api.Database.Entities;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit.Queries;

/// <summary>Where the previous page ended. Keyset paging, so new and purged events don't shift the pages.</summary>
public readonly record struct AuditEventCursor(DateTimeOffset OccurredAt, Guid Id)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{OccurredAt.UtcTicks}-{Id:N}");

    public static bool TryParse(string value, out AuditEventCursor cursor)
    {
        cursor = default;
        var parts = value.Split('-');
        if (parts.Length != 2
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(parts[1], "N", out var id))
            return false;

        cursor = new AuditEventCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        return true;
    }
}

internal static class AuditEventPaging
{
    /// <summary>
    /// Filters and pages <paramref name="events"/>, which the caller has already narrowed to what the reader may see.
    /// </summary>
    public static async Task<ApiAuditEventPage> ToPageAsync(this IQueryable<AuditEvent> events, AuditEventFilter filter,
        CancellationToken cancellationToken)
    {
        if (filter.From is { } from)
            events = events.Where(e => e.OccurredAt >= from);
        if (filter.To is { } to)
            events = events.Where(e => e.OccurredAt < to);
        if (filter.ActorUserId is { } actorUserId)
            events = events.Where(e => e.ActorUserId == actorUserId);
        if (!string.IsNullOrEmpty(filter.Action))
            events = events.Where(e => e.Action == filter.Action);
        if (!string.IsNullOrEmpty(filter.TargetType))
            events = events.Where(e => e.TargetType == filter.TargetType);
        if (filter.TargetId is { } targetId)
            events = events.Where(e => e.TargetId == targetId);
        if (filter.Outcome is { } outcome)
            events = events.Where(e => e.Outcome == outcome);
        if (filter.After is not null && AuditEventCursor.TryParse(filter.After, out var after))
            events = events.Where(e => e.OccurredAt < after.OccurredAt
                || (e.OccurredAt == after.OccurredAt && e.Id.CompareTo(after.Id) < 0));

        // One more than asked for, to know whether there is a next page.
        var page = await events
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Take(filter.Limit + 1)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var items = page.Take(filter.Limit).ToList();
        var nextCursor = page.Count > filter.Limit ? new AuditEventCursor(items[^1].OccurredAt, items[^1].Id).ToString() : null;

        return new ApiAuditEventPage([.. items.Select(e => new ApiAuditEvent(e))], nextCursor);
    }
}

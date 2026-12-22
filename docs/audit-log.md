# Audit log

Who did what, when, and whether it was allowed (#601). Events are rows in `AuditEvents`, written through
`AuditLog` (`src/SheetMusic.Api/Audit`). They are append-only and have no foreign keys, so they outlive the
users and organizations they describe.

## What is recorded

| Field | Content |
| --- | --- |
| `OccurredAt` | UTC, set by the writer |
| `ActorUserId`, `ActorKind` | The signed-in caller (`User`), or `Anonymous`, set by the writer |
| `Action` | Stable action name |
| `TargetType`, `TargetId` | What was acted on, e.g. `user` and the user id |
| `OrganizationId`, `BandId` | Whose log it belongs to. No organization means platform or account level |
| `Outcome` | `Succeeded`, `Refused` or `Failed`, set by the writer method you call |
| `ReasonCode` | Why it was refused or failed, e.g. `last-admin` |
| `RoleName` | The role assigned or removed |
| `RouteIds` | Ids beside the target, as `name=id;…`: the route values of a 403, or the part (`partId`, `replacementPartId`) of a set's part file event |
| `TraceId` | Ties the event to the request's logs and traces, set by the writer |

**Only ids, role names and codes.** Never names, e-mail addresses, titles, file names, IP addresses, passwords
or tokens, in any field.

Admins of an organization may read its events. Platform admins read platform-level events and platform-admin
actions; see [Reading the log](#reading-the-log).

## Reading the log

Both endpoints are API version 2.0, read-only and return ids, role names and codes only.

| Endpoint | Who | Returns |
| --- | --- | --- |
| `GET organizations/{organizationId}/audit-events` | Admin of the organization (other members get 403, everyone else 404) | That organization's events |
| `GET platform/audit-events` | `PlatformAdmin` | Events without an organization, and platform-admin actions |

Platform-admin actions are `organization.created`, `.deleted`, `.activated`, `.deactivated`,
`organization.admin.appointed`, `.activated`, `.replaced` and `set.invalid-part-file.deleted`. A new action that
only a platform admin can perform, on an organization, must be added to `GetPlatformAuditEvents`. Never add one that
an organization's members can perform: that would show their activity to platform admins.

Events come newest first. Query parameters, all optional: `from` (inclusive) and `to` (exclusive) with a time zone,
e.g. `2026-01-31T12:00:00Z` (encode a `+` offset as `%2B`); `actorUserId`; `action`; `targetType`; `targetId`;
`outcome`; `limit` (1–200, default 50). For older events, repeat the request with `after` set to `nextCursor`, until
it is null.

## Authentication and password reset

The names and reason codes are in `Users/AuthenticationAudit.cs`. These events have no organization, so
organization Admins don't see them, and an unknown account has no `TargetId`.

| Request | Action | Recorded |
| --- | --- | --- |
| `POST token`, password | `user.session.started` | Success, failure, inactive account and lockout |
| `POST token`, refresh token | `user.session.refreshed` | Failures only, e.g. `token-revoked` for a reused or signed-out token |
| `POST users/forgot-password` | `user.password-reset.requested` | Every request |
| `POST users/reset-password` | `user.password.reset` | Success and failure |

All four requests are anonymous, so each is rate limited per client IP (`RateLimiting:*`) to bound how fast the
table can grow. Do the same for any other anonymous request that writes events.

## How to audit a new operation

### 1. Name the action

`{area}.{target}[.{sub}].{past-tense-verb}`, lowercase, for example `organization.admin.appointed`,
`membership.role.removed`, `user.password.reset`. Hyphenate multi-word parts (`set.part-file.deleted`).

- The same name is used for success, refusal and failure; `Outcome` tells them apart.
- Names and reason codes are stored data: never rename one once released.
- Keep the constants next to the feature that uses them.
- `endpoint.*` is reserved for automatically recorded 403s.

### 2. Record success in the same transaction as the change

Inject `AuditLog` and call `Add`. It only tracks the event on the request's `SheetMusicContext`; your
`SaveChangesAsync` writes it, so the change and its event commit or roll back together. If the event can't be
written, the operation fails.

```csharp
await db.ExecuteSerializableAsync(async () =>
{
    var membership = await db.Memberships.FirstOrDefaultAsync(..., cancellationToken);
    if (membership is null)
        return; // nothing changed, nothing to record

    db.Memberships.Remove(membership);
    auditLog.Add(new AuditEntry("membership.role.removed", "user")
    {
        TargetId = membership.UserId,
        OrganizationId = membership.OrganizationId,
        BandId = membership.BandId,
        RoleName = membership.Role
    });
    await db.SaveChangesAsync(cancellationToken);
}, cancellationToken);
```

- Call `Add` **inside** the operation, in the branch that actually changes something. A retry clears the change
  tracker and runs the operation again, so the event is added again for the attempt that commits, and only that one.
- If the operation can run again after a commit that succeeded but was reported as failed, make sure the second
  run sees that the change is already made and adds nothing.
- `UserManager` saves through the same context, so its save also writes a tracked event. Add the event before
  the call that saves. If that call can return a failure without saving, check the result and throw, so no
  later save writes an event for a change that never happened.
- `ExecuteDeleteAsync`, `ExecuteUpdateAsync` and raw SQL don't save tracked entities. Call
  `SaveChangesAsync` yourself after `Add`, inside the same transaction.
- One event per organization the change concerns. For account changes (password, profile), that is one event
  for each organization the target user belongs to.

### 3. Record refused and failed attempts

```csharp
try
{
    await db.ExecuteSerializableAsync(..., cancellationToken);
}
catch (LastAdminError)
{
    await auditLog.RecordRefusedAsync(new AuditEntry("organization.admin.removed", "user")
    {
        TargetId = userId,
        OrganizationId = organizationId,
        ReasonCode = "last-admin"
    });
    throw;
}
```

`RecordRefusedAsync` and `RecordFailedAsync` write immediately on their own context. Call them **outside** the
transaction operation, so a rollback doesn't affect them and a retry doesn't repeat them. They never throw: a
failed write is logged as an error and the response is unchanged.

Set `OrganizationId` only to an organization you know the request concerns and the caller may see into, never
to an unchecked id from the URL or body: that would let a caller write into another organization's log.

For a request that isn't authenticated, such as a password login, set `ActorUserId` only once the caller has
proved to be that user (a correct password or reset token). A failed guess is `Anonymous`, with the account as
`TargetId`.

A successful request that changes nothing in the database has no save to join: use `RecordSucceededAsync`, which
behaves like the two methods above.

### 4. 403s need nothing

`RefusedRequestAuditMiddleware` records every authenticated request answered 403 as
`endpoint.{controller}.{action}` with reason `forbidden` and the guid route values. If you call
`RecordRefusedAsync` with a more specific action or reason, the generic event is skipped.

Nothing is recorded for a 401, or for the 404 given for another organization's resources.

### 5. Test it

Cover that the success event is written once with the change, and not written when the change is refused or
rolled back. `AuditEventTransactionTests` shows this against SQL Server, including a retried commit.

## Append-only

`SheetMusicContext` refuses to save a changed or removed event. A guard test
(`AuditEventAppendOnlyGuardTests`) stops bulk and raw SQL statements in files that use `AuditEvents`. Only the
retention purge (12 months) is to be added to its allowlist.

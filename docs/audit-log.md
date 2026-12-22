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
| `OrganizationId`, `BandId` | Whose log it belongs to. No organization means platform or account level. All zeros means an organization that couldn't be [determined](#unknown-organization) |
| `Outcome` | `Succeeded`, `Refused` or `Failed`, set by the writer method you call |
| `ReasonCode` | Why it was refused or failed, e.g. `last-admin` |
| `RoleName` | The role assigned or removed |
| `RouteIds` | Ids beside the target, as `name=id;…`: the route values of a 403, the part (`partId`, `replacementPartId`) of a set's part file event, or the `categoryId` of a refused category assignment |
| `TraceId` | Ties the event to the request's logs and traces, set by the writer |
| `RepeatCount` | The number of occurrences a summary event stands for; null for a single occurrence |

**Only ids, role names and codes.** Never names, e-mail addresses, titles, file names, IP addresses, passwords
or tokens, in any field.

Admins of an organization may read its events. Platform admins read platform-level events and platform-admin
actions; see [Reading the log](#reading-the-log).

## Reading the log

Both endpoints are API version 2.0, read-only and return ids, role names and codes only.

| Endpoint | Who | Returns |
| --- | --- | --- |
| `GET organizations/{organizationId}/audit-events` | Admin of the organization (other members get 403, everyone else 404) | That organization's events |
| `GET platform/audit-events` | `PlatformAdmin` | Platform and account events, platform-admin actions, and 403s from platform endpoints |

Platform-admin actions are `organization.created`, `.deleted`, `.activated`, `.deactivated`,
`organization.admin.appointed`, `.activated`, `.replaced` and `set.invalid-part-file.deleted`. A new action that
only a platform admin can perform, on an organization, must be added to `GetPlatformAuditEvents`. Never add one that
an organization's members can perform: that would show their activity to platform admins.

A platform endpoint is one with `[Authorize(Roles = Roles.PlatformAdmin)]`; the list is derived from that attribute
(`Audit/PlatformEndpoints.cs`). A 403 there is a platform event: it gets no organization or band, even when the URL
names an organization or the caller belongs to one (the id stays in `RouteIds`). Events stored before this rule may have
the caller's organization; they are not rewritten, but are read the same way: the platform endpoint returns them and the
organization endpoint doesn't. Because the rule is applied when reading, renaming a platform endpoint's controller or
action hides its older events, and restricting an existing endpoint to `PlatformAdmin` reclassifies them.

Any other `endpoint.*` event without an organization can still concern one (the caller is in several, or in none, and
the request names no organization they belong to), so neither endpoint returns it; only direct database access shows
it.

### Unknown organization

A refused account action gets one event per organization the caller shares with the target user. If reading them fails,
one event is written with the all-zero `OrganizationId` (`AuditEvent.UnknownOrganizationId`), which neither endpoint
returns. A caller without an organization can't share one, so their events stay platform events. Events stored before
this rule by a failed read have no organization and look like other account events; they are left as they are.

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

All four requests are anonymous, so each is rate limited per client IP (`RateLimiting:*`, an IPv6 client counted
by its /64), as is anonymous registration (`POST users/register`). Rate limiting alone doesn't bound the table, so
the repeatable events are also [aggregated](#aggregation-of-anonymous-authentication-events). Do both for any other
anonymous request that writes events.

## Aggregation of anonymous authentication events

Every event in the table above that isn't saved together with a change goes through `AuditThrottle` (#709): all
failures and refusals, and every password reset request, including accepted ones (the e-mail is still sent and the
response is unchanged). Events saved with a change (`AuditLog.Add`: logins, completed password resets,
registrations and all other changes) are always written, one row each.

Events are counted per **key**: action, reason code, target and actor (not source address). Days and hours are UTC.

| Occurrence | Written |
| --- | --- |
| First of the day for a key, about an active account | Always, as a normal row |
| The first 5 of a key in an hour | As normal rows, while the daily budget lasts |
| The rest | Counted; one summary row per key when the hour has ended, while the budget lasts |
| What is still counted when the day ends | One closing summary per key, outside the budget |

- A **summary row** has `RepeatCount`, the number of occurrences it stands for that have no row of their own. Its
  `OccurredAt` and `TraceId` are those of the latest of them. Count occurrences as `SUM(COALESCE(RepeatCount, 1))`.
- The **daily budget** is 500 rows per replica, shared by all keys.
- **Unknown and inactive accounts** get no guaranteed first row, since anyone can create them by registering. Unknown
  accounts share one key per action and reason. Closing summaries merge all of them, unknown and inactive, into one
  row per action and reason; it has a `TargetId` only if it stands for a single account.
- So a reused revoked refresh token is written the first time it happens each day, and the limits never drop a
  failed login against an active account: it gets its own row or is counted. A failed write or a crash can still
  lose it (see the accepted gaps).
- Memory is bounded: at 10,000 tracked keys, new unknown or inactive accounts share a key.
- Pending counts are written within about a minute of being due, and on shutdown. If that write fails it is logged
  and tried again; requests are not affected.

Settings, under `AuditLog:Aggregation:`: `IndividualEventsPerKeyPerHour` (5), `DailyBudget` (500),
`MaxTrackedKeys` (10000) and `FlushIntervalSeconds` (60).

**Upper bound** on rows per day from the aggregated events:

replicas × (2 × account keys + 500 + a few shared keys)

An *account key* is one action, reason, target (an active account) and actor that occurred that day (the first row
and the closing summary). The actor is normally empty, but a signed-in caller who sends a bearer token with these
requests creates a key for each actor and target pair. That needs valid credentials, so for anonymous flooding the
account keys are still bounded by active accounts × actions and reasons. The shared keys are one per action and reason for
unknown and inactive accounts. Up to 3 replicas run.

Accepted gaps:

- A crash (not a normal shutdown) loses the counts not yet written.
- If writing an individual row fails, that occurrence is lost: it has already used its place (the day's first row,
  or one of the hour's and the budget's), and the failure is only logged, neither counted nor retried.
- State is in memory: a restart, a new revision or scaling out starts new budgets and counts.
- Someone with valid credentials can still add a row per successful login, limited only by the rate limit.
- Whether an event is written takes slightly different time, which could tell an inactive account from an unknown
  one. Registration already reveals whether an e-mail address is taken.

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
failed write is logged as an error and the response is unchanged. If an anonymous request can repeat the event, set
`Throttling` on the entry (see [aggregation](#aggregation-of-anonymous-authentication-events)).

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

On a platform endpoint the event has no organization. Elsewhere it gets the organization of the band or organization
the request was about, if the caller belongs to it, otherwise the caller's only organization. With several or none it
has no organization; see [Reading the log](#reading-the-log).

Nothing is recorded for a 401, or for the 404 given for another organization's resources.

One 404 is recorded explicitly: assigning a category of another organization to a set, by a caller who can see
both (`set.category.assigned`, `Refused`, `category-other-organization`). The event belongs to the set's
organization.

### 5. Test it

Cover that the success event is written once with the change, and not written when the change is refused or
rolled back. `AuditEventTransactionTests` shows this against SQL Server, including a retried commit.

## Append-only

`SheetMusicContext` refuses to save a changed or removed event. A guard test
(`AuditEventAppendOnlyGuardTests`) stops bulk and raw SQL statements in files that use `AuditEvents`. Only the
retention purge is on its allowlist.

## Retention and access

Events are kept for 12 months and then purged (#601, decision 2). Who is data controller is still open (#516, Q4).

### Who can read the log

| Reader | May read |
| --- | --- |
| Organization Admins | Their own organization's events |
| Platform admins | Platform-level events and platform-admin actions, not other organization activity |
| Operators with direct access to the database or its backups | Everything; this bypasses the API and is not audited |

This is the accepted rule (#601, decision 1). The API's read endpoints are #691.

### Backups keep events longer

A purged event is still in the Azure SQL backups until they expire. The AppHost configures neither
long-term retention nor a short-term period, so the Azure default for point-in-time restore applies (7 days,
which is also the maximum on the Basic tier). Check the live setting with `az sql db str-policy show` and
`az sql db ltr-policy show`, and update this section if long-term retention is ever turned on. A database
restored from a backup gets the expired events back; the next purge removes them again.

### The purge job

`dotnet SheetMusic.Api.dll --purge-audit-events` deletes, in batches of 1000, every event with an `OccurredAt`
older than `AuditLog:RetentionMonths` calendar months, in all organizations and at platform level.
It runs as an Azure Container Apps Job per environment, each against its own database (`AppHost.cs`):

| Job | Database | Schedule (UTC) |
| --- | --- | --- |
| `sheetmusic-api-audit-purge` | Production | Daily 03:00 |
| `sheetmusic-api-test-audit-purge` | Test | Sundays 03:00, so the auto-pausing database isn't woken every day |

- The AppHost sets `AuditLog__RetentionMonths=12` on both jobs. There is no default elsewhere: if the value is
  missing or isn't a whole number from 1 to 1200, nothing is deleted and the run fails.
- Each run prints one line, `Audit retention purge: …`, with the number of events removed. A failed run prints
  the number removed before the failure and exits with code 1, so the job execution is marked `Failed`. No
  alert is configured.
- Re-running is safe: it only ever deletes expired events.

```powershell
# Recent runs and whether they succeeded
az containerapp job execution list --name sheetmusic-api-audit-purge --resource-group <rg> -o table
# Run now
az containerapp job start --name sheetmusic-api-audit-purge --resource-group <rg>
# Stop purging until the next deploy (runs then delete nothing and are marked failed)
az containerapp job update --name sheetmusic-api-audit-purge --resource-group <rg> --set-env-vars AuditLog__RetentionMonths=0
```

The removed counts are in Log Analytics (kept much shorter than the events themselves):
`ContainerAppConsoleLogs_CL | where Log_s startswith "Audit retention purge"`.

Deleted events can only be recovered by a point-in-time restore to a new database, within the backup period.

Locally the test job doesn't start by itself; start `sheetmusic-api-test-audit-purge` from the Aspire dashboard.

### Database size

Measured on SQL Server 2022 with 200,000 synthetic events: about **0.45 KB per event** including indexes.
Allow 0.6 KB for page fragmentation from single-row inserts. Kept for 12 months:

| Events per day | Size |
| --- | --- |
| 100 | 22 MB |
| 1,000 | 220 MB |
| 5,000 | 1.1 GB |

Production is on the Basic tier, which holds at most **2 GB** for the whole database. Expected use by one
organization is well below 1,000 events a day, so the log fits, but the live database size and event rate have
not been measured; do that with the capacity review in #516 (Q8).

Retention does not bound a flood. Anonymous requests are rate limited per client IP and their repeatable events are
[aggregated](#aggregation-of-anonymous-authentication-events), but events saved with a change, such as successful
logins and registrations, are one row each.

## Database storage alert

The Azure Monitor alert `sheetmusic-db-storage` (`AppHost.cs`) fires when the production database has used at
least 70% of its data storage (`storage_percent`, checked every 15 minutes), about 1.4 GB on Basic (#709).
The free-limit test database has no alert.

### Setup

Add the recipient as the GitHub Actions **repository** secret `ALERT_EMAIL_ADDRESS` (one address; not an
environment secret, since test and production deploy the same alert), then deploy. The deploy workflow passes
it as `Parameters__alert_email`. **Without it the deploy succeeds, but the alert notifies nobody** and only
shows under Monitor > Alerts in the portal. Azure emails the recipient when they're added to the action group
`sheetmusic-alerts`.

Aspire caches parameter values in the deployment state, so if a changed address doesn't take effect, delete the
`aspire-deployments-*` Actions caches and deploy again. Removing the secret doesn't delete the action group.

### When it fires

1. Check the size and what is growing (connect to `SheetMusicContext`):

   ```sql
   SELECT t.name, SUM(s.used_page_count) * 8 / 1024 AS used_mb, SUM(CASE WHEN s.index_id < 2 THEN s.row_count END) AS row_count
   FROM sys.dm_db_partition_stats s JOIN sys.tables t ON t.object_id = s.object_id
   GROUP BY t.name ORDER BY used_mb DESC;

   SELECT Action, COUNT(*) AS events FROM AuditEvents
   WHERE OccurredAt > DATEADD(day, -1, SYSUTCDATETIME()) GROUP BY Action ORDER BY events DESC;
   ```

2. If a flood of anonymous authentication events is the cause, find the source addresses in the log and block
   them on the API container app (`az containerapp ingress access-restriction set --action Deny`).
3. Buy time by moving to a larger tier before the database is full, for example
   `az sql db update --resource-group <rg> --server <server> --name SheetMusicContext --service-objective S0 --max-size 250GB`
   (higher cost). The next deploy sets the SKU back to Basic, so change `AppHost.cs` too if it must last, and
   delete data or shrink below 2 GB before going back.
4. Don't delete audit events by hand without a decision from the data owner; the log is append-only and the
   purge job is the only sanctioned removal.


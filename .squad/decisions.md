# Squad Decisions

## Active Decisions

### 2026-12-21: User directive — focused tests locally, full suite on CI

- **By:** leifbjarte (via Copilot)
- Agents run only focused tests locally (the test classes/methods covering their change, e.g. `dotnet test --filter`). Never run the full test suite locally; the full run happens in GitHub Actions CI on the PR.
- **Why:** User request — captured for team memory.

### 2026-12-21: Tenant seed ids and Membership conventions (#491)

#### Fixed tenant seed ids and Membership conventions (#491)

- **By:** Baadsvik (Data Engineer) · 2026-12-21
- Seeded ids are constants in `SheetMusic.Api.Database.TenantSeed` and literals in migration `AddOrganizationBandMembership`. Never change them; #492/#493 must use them.
  - Organization "Stavanger Brass Band" (slug `sbb`): `08a9fb01-84fc-4e10-a95c-d352a9ff7a6f`
  - Band "SBB": `fab2a057-9d8e-4cd6-9f06-f57e999d8f4b`
  - Band "SBB Ung": `682fc5b7-dd9c-4c35-8ad7-b2b46d387e77`
- `Membership.Role` is a string (nvarchar(256), same as `AspNetRoles.Name`) using the `Roles` constants, so #493 can copy role names unchanged.
- Unique index `(UserId, OrganizationId, BandId, Role)` uses `HasFilter(null)` so NULL BandId org roles cannot be duplicated.
- Delete behavior: Organization->Band cascade, Organization->Membership cascade, User->Membership cascade, Band->Membership restrict (avoids multiple cascade paths; deleting a band requires removing its memberships first).
- Seed rows use `InsertData` in the migration (not `HasData`), so later edits via organization endpoints (#505) don't fight the model snapshot.
- Migrations should now be generated with dotnet-ef 11 (matches EF 11 runtime; the generator reformats the snapshot and prefixes migration class names with the timestamp).

### 2026-12-21: Role → Membership mapping and dual-write (#493)

#### Role → Membership mapping and dual-write (#493)

- **By:** Baadsvik (Data Engineer)
- Mapping lives in `SheetMusic.Api.Users.Authorization.RoleMembershipMapping` (Musikant, Prosjektleder → band SBB; Arkivleser, Noteansvarlig, Admin → organization Stavanger Brass Band, `BandId = null`). Unknown roles throw. Migration `CopyUserRolesToMemberships` duplicates the literals on purpose (migrations must not depend on app code that can change).
- Until #507/#515, every writer of `AspNetUserRoles` must also write `Memberships`: `AssignRole`, `RemoveRole`, `POST users/register` (default Musikant) and the dev `DatabaseSeeder`. The `Membership` is added to the scoped `SheetMusicContext` before the `UserManager` call, so both land in one `SaveChanges`.
- `AssignRole` also heals a missing membership when the user already has the Identity role; `RemoveRole` removes a stray membership even when the Identity role is already gone.
- Migration `Down()` deletes only SBB-scoped memberships still backed by an `AspNetUserRoles` row; re-running `Up` recreates them. Memberships created any other way survive.
- Any new role added to `Roles.All` must be added to both the mapping and (via a new migration) the backfill; `RoleMembershipMappingTests` fails if the mapping is missing.

### 2026-12-21: Reconcile Memberships before Membership becomes source of truth (#507)

- **By:** Lead (review, user-approved)
- #507 must reconcile `Memberships` against `AspNetUserRoles` before Membership becomes the source of truth: re-run the #493 backfill, and delete SBB memberships with a mapped role that is not backed by an `AspNetUserRoles` row.
- Unmapped roles on assign/remove return `409 RoleNotMappedError` (refines the #493 "unknown roles throw" behavior at the API boundary).

### 2026-12-21: Tenant columns required + per-org unique indexes (#495)

#### Decision: tenant columns required + per-org unique indexes (#495)

- **By:** Baadsvik (Data Engineer) · 2026-12-21
- `OrganizationId` (SheetMusicSet, MusicPart, Category) and `BandId` (Project, Musician) are NOT NULL; all tenant FKs stay `DeleteBehavior.Restrict` (no cascade paths).
- Unique indexes: `SheetMusicSets (OrganizationId, ArchiveNumber)`, `MusicParts (OrganizationId, Name)`, `Categories (OrganizationId, Name)` (filtered `Name IS NOT NULL`), `Musicians (BandId, ApplicationUserId)` (filtered `ApplicationUserId IS NOT NULL`). `Musicians.ApplicationUserId` alone is no longer unique; `ApplicationUser.Musician` became `ApplicationUser.Musicians`.
- `MusicParts.Name` and `Categories.Name` are `nvarchar(200)` so they can be index keys.
- Migration `MakeTenantColumnsRequired` starts with a guard that `THROW 50495` listing NULL owners, duplicate groups and over-long names; it never modifies data (EF's `defaultValue: Guid.Empty` was removed). Down refuses (50495) while any user is a musician in more than one band.
- Follow-up for app code: unique violations currently surface as 500 (not 409) — tracked in #534; `AssignPartsToUser`/`DeleteUser` look up a single Musician by user and must become band-scoped — tracked in #533. Related: test factory seeds Musician without BandId — #532.

### 2026-12-22: `GET /users` is narrowed by the active band (#591)
**By:** Gillespie
**What:** `GetUserCollection` uses `ActiveBandScope.GetListScope()`. With an active band it lists users with a role in that band or any organization-wide role in its organization, only if the caller administers that organization. A reachable band outside the caller's admin organizations gives 200 with an empty list, not 404. Returned roles are not narrowed (#517).
**Why:** #502: the header only narrows, and 404 is for unknown or unreachable bands.

### 2026-12-22: First Admin of a new organization (#590)

#### First Admin of a new organization (#590)

- **By:** Gillespie (API Dev), requested by Leif Bjarte Johansson
- **What:** `POST organizations/{organizationId}/admins` (v2, `PlatformAdmin` only) gives an existing, active user an organization-wide Admin membership, only while the organization has no Admin (otherwise 409). No EF model change; concurrent calls are serialized by a serializable transaction run through the execution strategy.
- **Why:** `PlatformAdmin` must not give access to sheet music (#505) or a way into an established organization such as SBB.
- **Note:** Endpoints gated by a class-level policy (e.g. parts) return 403, not 404, to a user with no role anywhere, including a role-less platform admin. The response is the same for unknown ids, so nothing is revealed; the gate was left unchanged.
- **Lead review follow-ups:**
  - No guard against removing or deactivating the last Admin; a platform admin could then appoint a new one and so reach existing data.
  - An organization whose only Admin is inactive is stuck.
- **Update (2026-12-22, #599):** "no Admin" is superseded: it is now no *active* Admin, and the "inactive Admin is stuck" follow-up is resolved. A legacy Identity-only Admin keeps the derived roles when appointed or given a membership, because `MaterializeLegacyMembershipsAsync` saves them first (#602).

### 2026-12-22: Check-then-delete runs in a serializable transaction (#589)
**By:** Gillespie
**What:** "Delete only when empty" uses `db.ExecuteSerializableAsync` (retrying execution strategy + serializable
transaction) around the explicit content checks and the delete. Don't rely on FKs: Organization -> Band/Membership
cascades. The in-memory provider runs without a transaction, so concurrency can only be tested on SQL Server.
**Why:** Range locks keep content from being added between check and delete; deadlocks are retried and re-checked.

### 2026-12-22: The last organization Admin is protected (#602)
**By:** Gillespie and Baadsvik; behavior decided by Leif Bjarte Johansson
**What:**
- Removing the `Admin` role or hard-deleting the user returns 409 for an organization's last Admin, unless it has no
  bands, sets, parts, categories or other members.
- Deactivation and soft delete stay allowed; an inactive Admin's membership still counts.
- "Organization Admin" is defined in `OrganizationAdmins.AdminsOf` (membership, or the legacy
  `AspNetUserRoles` fallback). New paths that remove Admin memberships must run `EnsureNotLastAdminAsync` inside
  `ExecuteSerializableAsync`.
- Code writing a membership for an existing account must first call `MaterializeLegacyMembershipsAsync` in the same
  serializable transaction, or a legacy-only user loses the derived roles.
**Why:** A platform admin could otherwise appoint a new first Admin (#590) and reach existing sheet music (#505).
### 2026-12-22: Recovering an organization without an active Admin (#599)

- **By:** Gillespie (API Dev), requested by Leif Bjarte Johansson
- **What:** Inactive Admins no longer count. `POST organizations/{organizationId}/admins` works while there is no *active* Admin, and new `PUT organizations/{organizationId}/admins/{userId}/activate` reactivates an existing Admin then (both `PlatformAdmin` only, serializable, logged with user and organization ids). Supersedes the "has no Admin" rule of #590.
- **Why:** An organization whose only Admin was inactive needed a database change to recover.
- **Accepted:** `Inactive` is account-wide, so reactivation also restores access in other organizations.

### 2026-12-22: OpenAPI responses are declared with attributes (#593)

- **By:** Gillespie (API Dev)
- **What:** Controller actions declare their success code and errors with `[ProducesResponseType]` (or a typed `[Produces]` for 200); XML `<response>` comments supply descriptions. `PipelineResponsesOperationTransformer` adds 401, 403 (policy/roles) and 429.
  - Errors thrown below the action must be declared too: 424 on operations that read or write blob storage. Errors return `ProblemDetails`; `[AlsoProducesPlainText]` was removed in #626, so throw an `ExceptionBase` error rather than returning a plain-text body.
  - `OpenApiResponseDocumentationTests` holds the tables: add new 201/204 actions and new blob-storage operations there.
- **Why:** ApiExplorer ignores XML comments, and success codes can only be stated truthfully per action.

### 2026-12-22: Required input is validated explicitly (#613)
**By:** Gillespie
**What:** MVC is registered only through API versioning (`AddMvcCore`), so DataAnnotations and implicit required
validation for non-nullable types are off. Check required input with a FluentValidation validator, or with
`ModelState.AddModelError` + `ValidationProblem` for simple and file parameters.
**Why:** Turning DataAnnotations on globally would change the contract of every endpoint.

### 2026-12-22: Registering with a taken user id returns 409 (#628)
**By:** Gillespie
**What:** `POST users/register` returns `409 UserIdAlreadyExistsError` when the supplied `id` belongs to any user (active or soft-deleted, any organization). The message reveals nothing about that user. The check runs before anything is tracked. An all-zero `id` returns 400 (as for the optional `UserId` on add-member and appoint-first-admin); only an omitted `id` is generated.
**Why:** Silently ignoring `id` would change the contract for callers that rely on getting back the id they sent.

### 2026-12-22: Cleanup of stored empty and non-PDF part files (#637)
**By:** Gillespie (requested by Leif Bjarte Johansson)
**What:**
- PlatformAdmin-only, API 2.0: `GET sheetmusic/invalid-part-files?after=&limit=` (default 50, max 200) and `DELETE sheetmusic/invalid-part-files/{id}` (one part per call).
- Removable ("invalid") only if empty or without `%PDF-` in the first 1024 bytes. Other files failing the upload check (`PdfContent`) are `unreadable`: listed, never deleted (409). Revised by Hardenberger after Marsalis' review.
- Removal checks both the organization and the legacy blob (#510), since both are deleted.
- Storage failures never classify a file: the list reports them per item in `failed` and continues; DELETE returns 424.
- Missing blobs are listed separately and never deleted (409).
- The list shows set titles and part names across organizations to PlatformAdmin. This is metadata only; PlatformAdmin still has no access to file content (#505).

**Why:** Parts stored before #638 block re-upload. The platform admin has no tenant, so `StoredPartFiles.AllParts` is an allowlisted `IgnoreQueryFilters` use.

### 2026-12-22: Part index is updated per part and rebuilt per organization (#653)

- Any write that changes a part's name, `Indexable` or aliases calls `PartIndexUpdater.UpdateAsync(ids)` after the
  database save (outside any transaction). It logs failures and never throws.
- The shared index is never deleted. `POST /parts/index` needs Admin in the caller's organization only.
  `IIndexAdminService.ClearIndexAsync` is gone, and `BuildPartIndex` is no longer an `IgnoreQueryFilters` path.
- Documents without `organizationId` that match none of the organization's parts are left in place (never searchable).
- Parts should not be changed while a rebuild runs; if they are, a further rebuild repairs the index.

### 2026-12-22: Blob cleanup around serializable writes (#667)

**What:** Upload blobs before `ExecuteSerializableAsync` and delete superseded ones after it returns. When the write
throws, delete the new blob only after confirming no row refers to it (the commit may have succeeded), using
`CancellationToken.None` and never masking the original error. Capture the row's `ConcurrencyStamp` before slow work
and compare it inside the delegate to keep 409 behaviour.

**Why:** The delegate re-reads the row, which would otherwise silently overwrite concurrent changes, and an ambiguous
commit must not leave a row pointing at a deleted blob.

### 2026-12-22: A password write revokes all of the user's refresh tokens (#668)
**By:** Gillespie (user decision by Leif Bjarte Johansson)
**What:** Own password change, admin change and forgot-password reset sign the user out everywhere, including the current session. Any new password-writing path must call `db.RevokeRefreshTokensAsync` after the write, inside the same `db.ExecuteSerializableAsync` operation. No schema or contract change; access tokens live until they expire.

### 2026-12-22: A set only takes parts from its own organization (#677)

**What:** Code that links a part to a set passes the set's organization to `GetMusicPart(identifier, organizationId)`
(`AddPartOnSet`, zip upload, `ChangePartOnSet`); PDF import filters its part list the same way. Another organization's
part is 404. `GetPartOnSet` scopes names to the set's organization but not ids, so existing cross-organization links can
still be viewed, replaced and removed. Repair: `docs/runbooks/677-cross-organization-set-parts.md`.

**Why:** Part names are unique per organization only, and the tenant filter spans all the caller's organizations.

### 2026-12-22: Deactivation and reactivation revoke refresh tokens (#672)
**By:** Gillespie
**What:** Deactivation, soft delete and inactive->active reactivation call `db.RevokeRefreshTokensAsync` after the user write, inside the same `db.ExecuteSerializableAsync` operation. New paths that change `ApplicationUser.Inactive` must do the same.
**Why:** `Inactive` alone only blocks tokens until reactivation; revoking on reactivation covers accounts deactivated before #672.

### 2026-12-22: Part deletion checks usage across organizations (#679)
**By:** Gillespie (requested by Leif Bjarte Johansson)
**What:**
- `DeletePart` resolves the part through the tenant filter (not visible => 404), then checks both `SheetMusicPart` and
  `MusicianMusicPart` links with `IgnoreQueryFilters`. Any link gives the existing "part in use" 409.
- `Parts/Commands/DeletePart.cs` is an approved `IgnoreQueryFilters` path (`SheetMusicContext`, guard test).

**Why:** Both foreign keys cascade on delete, so a filtered check let cross-organization links be removed silently.
An in-use check that guards a cascading delete must see every row the cascade would remove.

### 2026-12-22: Selected writes re-check the caller's Admin role inside their transaction (#662)

**By:** Gillespie (API Dev), on Leif Bjarte Johansson's decision: "Re-check in selected writes."

**What:**
- Roles are resolved once per request, before the request body is read. These account and role writes re-check the caller's active Admin standing in the database inside their `ExecuteSerializableAsync` operation, and return 403 if it is gone: `AssignRole`, `RemoveRole`, `AddMember`, `UpdateUser` (on someone else), `DeleteUser`, `DeactivateUser`, `ActivateUser`, and profile picture upload/removal (on someone else).
- New Admin-gated writes of another user's account or access must do the same: `db.EnsureCallerStillAdminAsync(...)`, or `UserAdministrationAccess.EnsureAllowedAsync` for account writes.
- All other writes and all reads accept the roles from the start of the request. That staleness never outlasts the request.

**Why:** A revoked Admin could keep a request open and complete it later, for example to grant themselves Admin again.
### 2026-12-22: Audit log storage and writer (#683)
**By:** Baadsvik (requested by Leif Bjarte Johansson)
**What:**
- `AuditEvent` is append-only, without foreign keys, filtered by `OrganizationId` (events without one are hidden).
  `SheetMusicContext` rejects updates and deletes; bulk statements are stopped by `AuditEventAppendOnlyGuardTests`.
- Success events go through `AuditLog.Add` and are saved by the caller's `SaveChangesAsync`, so they commit with the
  change (fail closed). Refused and failed events are written on a separate context and only log on failure (fail open).
- Authenticated 403s are recorded centrally by `RefusedRequestAuditMiddleware`, attributed only to an organization
  the caller belongs to.
- Beyond the #601 fields: `RoleName` (role events) and `RouteIds` (ids of a refused request).
- How to audit an operation, including action names: `docs/audit-log.md`.

**Why:** One writer and one naming rule for the #601 sub-issues, which are built in parallel.
### 2026-12-22: Hard delete of a user removes musician records (#651)

**By:** Gillespie (API Dev), decided by Leif Bjarte Johansson

**What:** `DELETE /users/{id}?hardDelete=true` deletes the user's `Musician` records and their `MusicianMusicPart` assignments in all organizations, instead of detaching them. Parts are kept. Soft delete and leaving an organization are unchanged.

**Not done:** Records already detached by earlier hard deletes are left as they are, pending a production check. No migration, backfill or cleanup.

### 2026-12-22: Audit log retention purge (#687)

**By:** Hardenberger (Platform), requested by Leif Bjarte Johansson

**What:**
- `--purge-audit-events` (`AuditRetentionPurge`) deletes events older than `AuditLog:RetentionMonths`. It is the only code allowed to delete audit events; a missing or invalid value deletes nothing and fails the run.
- One scheduled Container Apps Job per environment: production daily, test weekly (free-limit database). The AppHost sets 12 months on both; `deploy.yml` provisions each job after its app.
- Runbook, access, backups and size estimate: `docs/audit-log.md`.

**Why:** #601 decision 2. A scheduled job runs even when the API is scaled to zero, and failed runs show in the job history.

### 2026-12-22: Aggregation of anonymous authentication audit events (#709)

**By:** Gillespie; design A chosen by Leif Bjarte Johansson

**What:**
- `AuditThrottle` (singleton, in memory per replica) limits events whose `AuditEntry.Throttling` is set and that are
  written outside a change. `AuditLog.Add` is never throttled.
- The account key is action, reason, target and actor.
- `Account` keys (active accounts) always get their first event of the day; `Unproven` ones (unknown or inactive
  accounts, including reset-password against an inactive account) get no guarantee.
- A failed individual write is logged only, so the event can be lost.
- Anonymous registration is rate limited (`RateLimiting:Register`); IPv6 clients are partitioned by /64 in all
  rate limit policies.
- A new anonymous request that writes events needs both rate limiting and `Throttling`. Semantics and bound:
  `docs/audit-log.md`.

### 2026-12-22: Database storage alert (#709)

**By:** Hardenberger

**What:**
- Azure Monitor alerts live in the `ConfigureInfrastructure` of the resource they watch, so the deploy workflow's `aspire do` steps provision them.
- Alert recipient: repository secret `ALERT_EMAIL_ADDRESS` -> `Parameters__alert_email`, optional. Action group: `sheetmusic-alerts`.
- Added `Azure.Provisioning.Monitor` 1.0.0-beta.2 to the AppHost (no stable version exists).

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction

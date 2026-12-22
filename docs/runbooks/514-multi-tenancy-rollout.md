# Multi-tenancy rollout to production (#514)

Takes production from the release before multi-tenancy to 1.0.0 (release PR
#616): 11 migrations, a new blob layout and a changed search index, in one
release. Rehearse it on Test with a production copy first (section 3).

> **Status: draft.** Don't start section 4 before the open points marked
> **Blocks go** are closed and the go/no-go checklist is complete.
> `VERIFY:` marks something that could not be checked from source.

## Open points

| # | Point | Effect | Blocks go |
|---|-------|--------|-----------|
| O1 | **No job runs `--copy-note-blobs` in Azure.** The AppHost only defines jobs with `--migrate` (`AppHost.cs:285`). Smallest option: a one-off override of the migration job, section 6. Never run in Azure. | Files stay readable through the fallback, but #515 can't start | No, but decide before go-live |
| O2 | **Production most likely runs v0.3.7, not v0.3.8.** The v0.3.8 deploy failed three times (7 and 8 Dec 2026) in the migration job, and the app step was skipped. `VERIFY:` the running image (step P2). | Decides what to roll back to | Yes |
| O3 | **v0.3.8 can't be a rollback target.** It uses SqlClient 7 without the Entra ID package, so it can't sign in to Azure SQL (fixed in #585). | Roll back to v0.3.7 only | Yes, confirm |
| O4 | **No approval gate.** The `prod` environment has no protection rules, so merging #616 deploys to production by itself. Smallest option: add a required reviewer to the `prod` environment. | No pause between release and deploy | Decide |
| O5 | **App rollback is untested, and no workflow does it.** GitHub allows re-runs for 30 days, and the v0.3.7 run is from 21 Nov 2026. | Section 7A must work in the rehearsal | Yes |
| O6 | Blob soft delete and versioning are not configured in the AppHost. `VERIFY:` the real setting (section 2). | The container copy is the only blob backup | Yes, copy needed |
| O7 | Frontends must handle the breaking changes in 1.0.0. For example, `POST /users/register` without `bandId` now returns 400. `VERIFY:` production frontends are ready. | Broken registration, wrong band | Yes |
| O8 | Azure commands below were checked against CLI help and Microsoft docs, not run. AzCopy commands were not run at all. | Prove them in the rehearsal | Yes |
| O9 | The corrected search runbook is in PR #694, not merged. | Use that version | Yes, merge it |

## 1. Overview

### What changes in production

| Area | Change |
|------|--------|
| Database | 11 migrations, `20261221093907_AddOrganizationBandMembership` to `20261222120718_AddAuditEvents`. All existing data goes to the organization "Stavanger Brass Band" and the band "SBB". |
| Access | Roles are read from `Memberships`, not `AspNetUserRoles` |
| Blobs | Note PDFs move from `{setId}/{partId}.pdf` to `{organizationId}/{setId}/{partId}.pdf`. Reads fall back to the old path, and writes go to both. |
| Search | `partindex` gets an `organizationId` field at the first rebuild |
| Runtime | .NET 11 and a smaller container (0.25 vCPU, 0.5 GiB). Both came with v0.3.8, so they are new to production if O2 is right. |

Ids, links, passwords and sessions are kept. An access token and a refresh token
issued by v0.3.8 both worked in the new version in a local test.

Fixed ids:

| What | Id |
|------|----|
| Organization Stavanger Brass Band | `08a9fb01-84fc-4e10-a95c-d352a9ff7a6f` |
| Band SBB | `fab2a057-9d8e-4cd6-9f06-f57e999d8f4b` |
| Band SBB Ung | `682fc5b7-dd9c-4c35-8ad7-b2b46d387e77` |

### Can the old version run on the new schema?

**It can read, but it can't add archive data.** The new owner columns are
`NOT NULL` without a default, and the old version doesn't fill them in.
Tested with the v0.3.8 build on a local, migrated database. v0.3.7 has the same
API code; only package versions differ.

| Old version on the new schema | Result |
|-------------------------------|--------|
| Log in; read sets, parts, projects, categories, users; download zip | Works |
| Change a set, upload a file for an existing part, register or activate a user | Works |
| Create a set, part, category or project | **500**, nothing saved |
| Assign parts to a user without a musician record | **500**, nothing saved |
| Add a role | Works, but the new version **ignores it** if the user already has memberships |
| Remove a role | Works, but **the user keeps the role in the new version** |

### The window

1. The production deploy starts the migration job `sheetmusic-api-migrate`.
2. The old version keeps serving while the job runs, and until the new revision
   is healthy. This is the window in the table above.
3. The new revision takes over. There is no planned downtime.

For v0.3.7, the time from job start to app deployed was 3 min 26 s, with no
large migrations. Measure this release in the rehearsal.

So: **freeze changes** from P1 until P11. Role changes matter most, because they
go wrong silently.

### What triggers production

Merging #616 to `main` makes Release Please publish release `v1.0.0`. The
published release starts `deploy-prod` in `.github/workflows/deploy.yml`. The
same merge also deploys Test, so **Test must be back to normal before the
merge**.

### Roles

| Role | Who | Does |
|------|-----|------|
| Operator | Leif Bjarte Johansson | Runs the steps, writes the log |
| Reviewer | Marsalis (Lead) | Reviews this runbook and every write in SQL, go/no-go |
| SBB Admin | An active Admin in SBB | Index rebuild, admin smoke tests |
| Testers | One real user per role | Smoke tests in production |

Data questions go to Baadsvik, platform questions to Hardenberger.

### Placeholders and access

| Placeholder | Meaning |
|-------------|---------|
| `<rg>` | Resource group |
| `<sql-server>` | SQL server name, without `.database.windows.net` |
| `<storage>` | Storage account name |
| `<api>` | Base URL of the API in the environment you work on |

The operator needs:

- Azure CLI and AzCopy, signed in with Entra ID (storage keys are disabled:
  `allowSharedKeyAccess: false`)
- *Storage Blob Data Contributor* on the storage account
- *Search Service Contributor* and *Search Index Data Contributor* on search
- Entra access to both databases, and a firewall opening for your address. The
  AppHost sets a managed identity as SQL admin and only opens for Azure services.
- Merge rights on #616

All API calls below use the header `x-api-version: 2.0`.

### Order of work

1. Close the open points.
2. Rehearse on Test (section 3), including rollback. Log the times (section 9).
3. Put Test back.
4. Go/no-go.
5. Production (section 4).
6. Follow-up (section 8). #515 comes one release later.

### Go/no-go

- [ ] Open points marked **Yes** are closed; O1 and O4 are decided
- [ ] Runbook approved by the reviewer
- [ ] Rehearsal passed on the **same commit** that will be released, with nothing merged to `main` since, except #616
- [ ] CI is green on that commit, including the cross-organization isolation tests
- [ ] Rollback A and B worked in the rehearsal
- [ ] Rehearsal times fit the planned window
- [ ] Test is back to normal (R14)
- [ ] Production frontends are ready for 1.0.0
- [ ] SBB Admin and testers are available; people with write roles know about the freeze
- [ ] Decision made on who stops the rollout, and when

## 2. Backup and restore

### What exists

| Data | In the AppHost | Check |
|------|----------------|-------|
| Production database `SheetMusicContext` | Basic tier. No retention set, so Azure's default applies: point-in-time restore for 7 days, which is also the maximum on Basic. | `az sql db str-policy show -g <rg> -s <sql-server> -n SheetMusicContext` |
| Test database `SheetMusicContextTest` | Free-limit serverless. It **can't be copied**, and an existing database can't be made free again. Rename it, never delete it. | Portal |
| Blobs | `Standard_GRS`. No soft delete or versioning. GRS does not protect against deletes. | `az storage account blob-service-properties show -n <storage> -g <rg>` |
| Search index | No backup; it is rebuilt from the database | - |

### Back up

Database copy. It stays after the 7 days have passed:

```powershell
az sql db copy -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContext-pre514
az sql db show -g <rg> -s <sql-server> -n SheetMusicContext-pre514 --query "{status:status, sku:sku.name}"
```

Blob copy to a new container in the same account:

```powershell
$env:AZCOPY_AUTO_LOGIN_TYPE = 'AZCLI'
az storage container create --account-name <storage> --name sheet-music-pre514 --auth-mode login
azcopy copy 'https://<storage>.blob.core.windows.net/sheet-music/*' 'https://<storage>.blob.core.windows.net/sheet-music-pre514' --recursive
```

`VERIFY:` in the rehearsal that blob names are unchanged, with no extra folder in
front. Then compare the number of blobs in both containers.

Both copies hold personal data (users, profile pictures). Delete them when #515
starts.

### Restore

Azure can't restore over an existing database. You always swap names; see
section 7B. For a point in time instead of the copy:

```powershell
az sql db restore -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContext-restored --time "<UTC time, yyyy-MM-ddTHH:mm:ss>"
```

## 3. Rehearsal on Test

**Covers:** restoring a backup, migrating real data, old-index upgrade, blob copy,
files, e-mail, roles and rollback.

**Doesn't cover:** the old version serving during the migration, because Test
already runs the new version. That was tested locally (section 1).

### Differences between Test and production

| Setting | Production | Test |
|---------|------------|------|
| Container app | `sheetmusic-api` | `sheetmusic-api-test` |
| Migration job | `sheetmusic-api-migrate` | `sheetmusic-api-test-migrate` |
| Database | `SheetMusicContext` (Basic) | `SheetMusicContextTest` (serverless) |
| Note container | `sheet-music` | `sheet-music-test` |
| Key container | `data-protection-keys` | `data-protection-keys-test` |
| Search index | `partindex` | `test-partindex` (same search service) |
| Replicas | 1-3 | 0-3 (first call can be slow) |
| E-mail | Resend | **Resend, same API key** |

### Personal data

- The restored database holds real names, e-mail addresses and password hashes.
  Test can send real e-mail. **Anonymise it before it gets the name Test uses.**
- `src/SheetMusic.Api/Database/Scripts/anonymize-test-data.sql` replaces e-mail
  addresses, removes password hashes and refresh tokens, and sets one known
  admin. It **does not** remove `AspNetUsers.DisplayName`, `Musicians.Name`,
  profile picture references or project comments. R3 does.
- Profile pictures are not copied to Test.

### Steps

**R1. Freeze `main`.** Every merge deploys Test and would interfere. A deploy also
applies the free-limit settings to whatever database has the Test name. Note the
commit, and check that its Test deploy succeeded.

**R2. Restore production to a new database.** This also proves that the backup
works.

```powershell
az sql db restore -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContextRehearsal --time "<UTC time, at least 15 minutes ago>"
```

Expected: a Basic database, same tier as production, so the migration times are
realistic.

**R3. Anonymise.** Run on `SheetMusicContextRehearsal` only. The script header
explains how to make the password hash.

```powershell
sqlcmd -S <sql-server>.database.windows.net -d SheetMusicContextRehearsal -G -I -b `
  -i src\SheetMusic.Api\Database\Scripts\anonymize-test-data.sql `
  -v AdminEmail="admin@invalid.example" AdminPasswordHash="<hash>"
```

Then run this. It removes the remaining personal data, and gives one account per
role the same password as the admin:

```sql
-- REHEARSAL COPY ONLY. Never run this in production.
IF DB_NAME() <> N'SheetMusicContextRehearsal' THROW 50514, 'Wrong database.', 1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

UPDATE dbo.AspNetUsers
SET DisplayName = CONCAT(N'User ', LEFT(CONVERT(nvarchar(36), Id), 8)),
    ProfilePictureBlobName = NULL, ProfilePictureVersion = NULL,
    UserName = Email, NormalizedUserName = NormalizedEmail;
UPDATE m SET Name = u.DisplayName
FROM dbo.Musicians m LEFT JOIN dbo.AspNetUsers u ON u.Id = m.ApplicationUserId;
UPDATE dbo.Projects SET Comments = NULL;
DELETE FROM dbo.AspNetUserLogins;
DELETE FROM dbo.AspNetUserTokens;
DELETE FROM dbo.AspNetUserClaims;

WITH candidates AS (
    SELECT ur.UserId, r.Name AS RoleName,
           ROW_NUMBER() OVER (PARTITION BY r.Id ORDER BY
               (SELECT COUNT(*) FROM dbo.AspNetUserRoles x WHERE x.UserId = ur.UserId), ur.UserId) AS n
    FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
    WHERE r.NormalizedName IN (N'MUSIKANT', N'PROSJEKTLEDER', N'ARKIVLESER', N'NOTEANSVARLIG')
      AND ur.UserId NOT IN (SELECT a.UserId FROM dbo.AspNetUserRoles a
                            JOIN dbo.AspNetRoles ar ON ar.Id = a.RoleId WHERE ar.NormalizedName = N'ADMIN')),
picked AS (SELECT UserId, MAX(RoleName) AS RoleName FROM candidates WHERE n = 1 GROUP BY UserId)
UPDATE u
SET Email              = CONCAT(N'test-', LOWER(p.RoleName), N'@invalid.example'),
    NormalizedEmail    = CONCAT(N'TEST-', UPPER(p.RoleName), N'@INVALID.EXAMPLE'),
    UserName           = CONCAT(N'test-', LOWER(p.RoleName), N'@invalid.example'),
    NormalizedUserName = CONCAT(N'TEST-', UPPER(p.RoleName), N'@INVALID.EXAMPLE'),
    EmailConfirmed = 1, Inactive = 0, LockoutEnd = NULL, AccessFailedCount = 0,
    PasswordHash = (SELECT a.PasswordHash FROM dbo.AspNetUsers a WHERE a.NormalizedEmail = N'ADMIN@INVALID.EXAMPLE')
FROM dbo.AspNetUsers u JOIN picked p ON p.UserId = u.Id;
COMMIT TRANSACTION;

SELECT
  (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE Email NOT LIKE N'%@invalid.example' OR UserName NOT LIKE N'%@invalid.example') AS real_addresses,
  (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE DisplayName NOT LIKE N'User %' OR ProfilePictureBlobName IS NOT NULL OR PhoneNumber IS NOT NULL) AS real_names,
  (SELECT COUNT(*) FROM dbo.Musicians WHERE Name NOT LIKE N'User %') AS real_musician_names,
  (SELECT COUNT(*) FROM dbo.RefreshTokens) AS refresh_tokens,
  (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE PasswordHash IS NOT NULL) AS accounts_with_password;
```

Expected: the first four are 0, and `accounts_with_password` is at most 5.
**Stop if not.**

**R4. Prechecks.** Run Q0, and the script from the
[#494 runbook](494-duplicate-cleanup.md). Section 1.1 must show 0 for every key.
Save the output.

**R5. Swap the blobs.** Back up the Test container, empty it, and copy production
files without profile pictures:

```powershell
$env:AZCOPY_AUTO_LOGIN_TYPE = 'AZCLI'
$blob = 'https://<storage>.blob.core.windows.net'
az storage container create --account-name <storage> --name sheet-music-test-original --auth-mode login
azcopy copy "$blob/sheet-music-test/*" "$blob/sheet-music-test-original" --recursive
# Compare the number of blobs in the two containers before you continue.
azcopy remove "$blob/sheet-music-test/*" --recursive
azcopy copy "$blob/sheet-music/*" "$blob/sheet-music-test" --recursive --exclude-path "profile-pictures"
```

Check the container names twice: `remove` must only ever name `sheet-music-test`.

**R6. Make an old search index.** This tests the upgrade that production will do.

1. In the portal, open `partindex` and copy its JSON definition. Only read it.
   Check that it has no `organizationId` field.
2. Delete `test-partindex`. **Check the name twice**; `partindex` is production.
3. Create an index from the JSON with the name changed to `test-partindex` and
   any `@odata` properties removed.

The free tier allows 3 indexes, and this uses 2. An empty index is enough to test
the new field.

**R7. Swap the databases.**

```powershell
az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextTest-original
az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextRehearsal --new-name SheetMusicContextTest
```

The deployment gives the identities of both environments access to both
databases, so the copy should already contain the Test users. Check it:
`SELECT name FROM sys.database_principals WHERE type = 'E';` must list the
identities of `sheetmusic-api-test` and `sheetmusic-api-test-migrate`.

**R8. Migrate.** Log the start and end time.

```powershell
$execution = az containerapp job start -n sheetmusic-api-test-migrate -g <rg> --query name -o tsv
az containerapp job execution show -n sheetmusic-api-test-migrate -g <rg> --job-execution-name $execution --query properties.status -o tsv
```

Repeat the last command until it says `Succeeded`. If it says `Failed`, see P6.

**R9. Verify the data.** Run Q1-Q6 (section 5). Compare Q0 with R4.

**R10. Upgrade the index.** As `admin@invalid.example`:

1. `GET /parts/index?searchTerm=<misspelled part name>` returns **500**. This
   proves that the index is an old one.
2. `POST /parts/index` returns 204.
3. The same search returns 200.
4. Do the rest of the checks in the [search runbook](511-part-search-reindex.md)
   (the version in PR #694).

If step 2 fails, **stop**. The upgrade doesn't work, and production would lose
near-match search.

**R11. Copy the note files** (section 6), with the Test names. Then compare the
counts.

**R12. Test the API.** Do the smoke tests in section 5 with the role accounts from
R3. Also test what has not been verified before:

- Open a single PDF, and download a zip for a set with many parts.
- E-mail: change **one** test account to your own address
  (`PUT /users/{id}`), then call `POST /users/forgot-password`. The mail must
  arrive, link to the Test frontend, and work.
- Grant `PlatformAdmin` as in P13.

**R13. Rehearse rollback.** Do 7A and 7B with Test names. For 7A, copy the previous
Test revision, check that it starts, then copy the latest one again. For 7B, swap
the names back and forth. Log the times.

**R14. Put Test back.**

1. Swap the databases back:

   ```powershell
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextRehearsal
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest-original --new-name SheetMusicContextTest
   ```

2. Restore the files:

   ```powershell
   azcopy remove "$blob/sheet-music-test/*" --recursive
   azcopy copy "$blob/sheet-music-test-original/*" "$blob/sheet-music-test" --recursive
   ```

3. Rebuild the index: `POST /parts/index` for each organization on Test.
4. Log in on Test, and open a set and a PDF.
5. Delete the database `SheetMusicContextRehearsal` and the container
   `sheet-music-test-original`.
6. Keep `main` frozen until production is done. If something must be merged,
   rehearse again.

## 4. Production

Log the time of every step in section 9.

| Step | Action | Who |
|------|--------|-----|
| P1 | Freeze | Operator |
| P2 | Record the current state | Operator |
| P3 | Prechecks | Operator |
| P4 | Backup | Operator |
| P5 | Merge #616 | Operator, after the reviewer's go |
| P6 | Migration | Workflow |
| P7 | New version | Workflow |
| P8 | Verify the data | Operator, reviewer |
| P9 | Rebuild the index | SBB Admin |
| P10 | Smoke tests | SBB Admin, testers |
| P11 | **Point of no return:** lift the freeze | Reviewer decides |
| P12 | Copy the note files | Operator |
| P13 | Grant PlatformAdmin | Operator, reviewer |

### P1. Freeze

- **Do:** ask everyone with the roles Admin, Noteansvarlig or Prosjektleder to
  make no changes, especially **no role changes**. Members can keep reading.
- **Expect:** everyone confirms.
- **If it fails:** postpone.

### P2. Record the current state

- **Do:**

  ```powershell
  az containerapp show -n sheetmusic-api -g <rg> --query "properties.template.containers[0].image" -o tsv
  az containerapp revision list -n sheetmusic-api -g <rg> --query "[?properties.active].{name:name, created:properties.createdTime}" -o table
  ```

- **Expect:** one active revision, created 21 Nov 2026 (v0.3.7).
- **Verify:** write down the image and the revision name in the run log. Rollback
  needs them.
- **If it differs:** find out which version it is before you go on (O2, O3).

### P3. Prechecks

- **Do:** run Q0, and re-run
  `scripts/data-quality/494-find-duplicate-unique-keys.sql`
  ([#494 runbook](494-duplicate-cleanup.md)). Both are read-only.
- **Expect:** 0 for every key in section 1.1. In Q0, no unmapped roles and no
  names that are too long.
- **If it fails:** stop and lift the freeze. The migration would fail on the same
  data.

### P4. Backup

- **Do:** note the UTC time, then make both copies in section 2.
- **Verify:** the database copy is `Online`, and Q0 gives the same row counts on
  the copy. Both containers have the same number of blobs.
- **If it fails:** don't continue without both backups.

### P5. Merge the release

- **Do:** last go/no-go, then merge #616. If the `prod` environment has got a
  required reviewer (O4), approve the deployment when it asks.
- **Expect:** release `v1.0.0`, and a *Build and Deploy* run with the event
  `release`. A second run, for the push, deploys Test.
- **Verify:** `gh run list --workflow deploy.yml --event release --limit 1`
- **If it fails:** if there is no release, check the *Release Please* run.
  Production is unchanged.

### P6. Migration

- **Expect:** the step *Wait for production migration job to complete* is green.
- **Verify:** run Q1. All 11 migrations must be there. **Don't trust the green
  step alone:** it reads the first execution in the list, not the one it started.
- **If it fails:** the old version keeps running, and the workflow stops before it
  deploys the app. Each migration is saved separately, so the schema can be
  halfway. Find out how far it got with Q1, and read the error:

  ```powershell
  az containerapp job execution list -n sheetmusic-api-migrate -g <rg> --query "[].{name:name, status:properties.status, start:properties.startTime}" -o table
  az containerapp job logs show -n sheetmusic-api-migrate -g <rg> --container sheetmusic-api-migrate --execution <execution> --tail 300
  ```

  | Sign | Do |
  |------|----|
  | *Timed out waiting for migration job to complete* | The workflow gives up after 10 minutes, but the job can run for 30. Wait for it to end, check Q1, then re-run the failed job. |
  | `MakeTenantColumnsRequired: data must be cleaned up` | The message names the problem. Fix the data with a reviewed script, then re-run. |
  | The same, with `is NULL in ... rows` | The old version added rows after a halfway migration. The five `UPDATE` statements in `20261221100102_AddTenantOwnershipColumns` fill in the owner. Review, run, then re-run the job. |
  | `roles with no Membership mapping` | Someone has a role the migration doesn't know. Ask Baadsvik. |
  | SQL timeout | Re-run once. If it happens again, roll back. |
  | Anything you can't explain quickly | Roll back (section 7) |

  Re-run: `gh run rerun <run-id> --failed`. Finished migrations are skipped.

### P7. New version

- **Expect:** the step *Deploy production infrastructure and new image* is green.
- **Verify:** `GET <api>/alive` returns 200. The commands from P2 show a new
  revision and a new image.
- **If it fails:** the old version is now running on the new schema: people can
  read, but not add archive data. Re-run the failed job once. If that doesn't
  help, roll back (7B).

### P8. Verify the data

- **Do:** run Q2-Q6. Compare Q0 with P3.
- **Expect:** the results listed with each query.
- **If Q3 shows a difference:** someone changed roles in the window. List the
  users with Q3b, and fix each one through the API (`PUT /users/{id}/roles`,
  `DELETE /users/{id}/roles/{roleName}`). Do this **before** P10: a removed role
  is still active.
- **If anything else fails:** stop, find the cause, or roll back (7B).

Q5 also answers the [#677 runbook](677-cross-organization-set-parts.md): with one
organization the counts must be 0, and there is nothing to repair.

### P9. Rebuild the search index

- **Do:** follow steps 2-4 in the [search runbook](511-part-search-reindex.md)
  (PR #694). Only SBB has parts, so one `POST /parts/index` is enough.
- **Expect:** 204. Until then, near-match search returns 500. Uploads still work.
- **If it fails:** check the API log and the search roles. The rest of the
  application works, so this alone is not a reason to roll back.

### P10. Smoke tests

- **Do:** the smoke tests in section 5, with real users. At least one of them must
  use a browser that was **already logged in** before the release.
- **Expect:** everyone sees what they saw before, without logging in again.
- **If it fails:** for wrong access, or access to too much, roll back (7B). For a
  small fault, the reviewer decides.

### P11. Point of no return: lift the freeze

Before this step, a restore loses almost nothing: only what members have changed
on their own accounts since P4.

**After this step, a restore deletes everything people have added since P4.** From
here on, the normal answer to a fault is to fix it and release again.

- [ ] P6-P10 are OK
- [ ] The reviewer says go

- **Do:** tell people that they can work as normal.

### P12. Copy the note files

- **Do:** section 6, with the production names.
- **Expect:** `failed=0`, and `missing` is 0 or explained.
- **If it fails:** nobody is affected, because reads fall back to the old path.
  Fix and run again. The job never overwrites or deletes the original files.

### P13. Grant PlatformAdmin

There is no API for this. The role gives no access to sheet music. It is needed to
create organizations. The role row is added by the migrations, so don't do this
earlier.

- **Do:** the reviewer checks the user id and the script. Then run:

  ```sql
  -- WRITE. Review first. Change to COMMIT only when rows_added is 1 and the right user is shown.
  SET XACT_ABORT ON;
  DECLARE @UserId uniqueidentifier = '<user id>';
  BEGIN TRANSACTION;
  INSERT INTO dbo.AspNetUserRoles (UserId, RoleId)
  SELECT @UserId, Id FROM dbo.AspNetRoles WHERE NormalizedName = N'PLATFORMADMIN';
  SELECT @@ROWCOUNT AS rows_added;
  SELECT u.Id, u.Email, u.Inactive, r.Name
  FROM dbo.AspNetUserRoles ur
  JOIN dbo.AspNetUsers u ON u.Id = ur.UserId
  JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
  WHERE r.NormalizedName = N'PLATFORMADMIN';
  ROLLBACK TRANSACTION;
  ```

- **Verify:** as that user, `GET /users/without-memberships` returns 200. As
  another user it returns 403.
- **If it fails:** delete the row again:
  `DELETE ur FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId WHERE ur.UserId = '<user id>' AND r.NormalizedName = N'PLATFORMADMIN';`

Don't create other organizations yet; see section 7.

## 5. Verification

All queries are read-only. Don't paste user ids into GitHub.

```powershell
sqlcmd -S <sql-server>.database.windows.net -d SheetMusicContext -G -W -s "|" -f 65001 -i <file>.sql -o <result>.txt
```

### Q0. Before and after: row counts and prechecks

Works on the old and the new schema.

```sql
SELECT t.name AS table_name, SUM(p.rows) AS row_count
FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
WHERE SCHEMA_NAME(t.schema_id) = N'dbo'
GROUP BY t.name ORDER BY t.name;

SELECT (SELECT COUNT(*) FROM dbo.MusicParts WHERE DATALENGTH(Name) > 400) AS long_part_names,
       (SELECT COUNT(*) FROM dbo.Categories WHERE DATALENGTH(Name) > 400) AS long_category_names;

SELECT r.Name AS unmapped_role, COUNT(*) AS users
FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
WHERE r.NormalizedName IS NULL
   OR r.NormalizedName NOT IN (N'MUSIKANT', N'PROSJEKTLEDER', N'ARKIVLESER', N'NOTEANSVARLIG', N'ADMIN')
GROUP BY r.Name;
```

Expected before: both name counts are 0, and there are no unmapped roles.

Expected after: the same row counts for all tables that existed before. These may
differ: `__EFMigrationsHistory` (+11), `AspNetRoles` (+1), `RefreshTokens`, and
users who registered in the window. After P13, `PlatformAdmin` is listed as
unmapped. That is correct.

### Q1. Migrations

```sql
SELECT MigrationId FROM dbo.__EFMigrationsHistory
WHERE MigrationId > N'20260821081759_AddAlwaysDisplayToMusicPart'
ORDER BY MigrationId;
```

Expected, 11 rows:

```text
20261221093907_AddOrganizationBandMembership
20261221094308_AddIsScoreToMusicPart
20261221100102_AddTenantOwnershipColumns
20261221102117_CopyUserRolesToMemberships
20261221110417_MakeTenantColumnsRequired
20261221113122_EnforceMembershipBandOrganization
20261221121500_ReconcileUserRoleMemberships
20261221121930_AddBandNameUniqueIndex
20261221123500_AddPlatformAdminRole
20261221131248_AddBandAllowSelfRegistration
20261222120718_AddAuditEvents
```

If `main` has got more migrations since this was written, update the list.

### Q2. Owners

```sql
SELECT 'SheetMusicSets' AS table_name, COUNT(*) AS total,
       COUNT(CASE WHEN OrganizationId IS NULL THEN 1 END) AS null_owner,
       COUNT(CASE WHEN OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' THEN 1 END) AS sbb_owner
FROM dbo.SheetMusicSets
UNION ALL
SELECT 'MusicParts', COUNT(*), COUNT(CASE WHEN OrganizationId IS NULL THEN 1 END),
       COUNT(CASE WHEN OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' THEN 1 END) FROM dbo.MusicParts
UNION ALL
SELECT 'Categories', COUNT(*), COUNT(CASE WHEN OrganizationId IS NULL THEN 1 END),
       COUNT(CASE WHEN OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' THEN 1 END) FROM dbo.Categories
UNION ALL
SELECT 'Projects', COUNT(*), COUNT(CASE WHEN BandId IS NULL THEN 1 END),
       COUNT(CASE WHEN BandId = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' THEN 1 END) FROM dbo.Projects
UNION ALL
SELECT 'Musicians', COUNT(*), COUNT(CASE WHEN BandId IS NULL THEN 1 END),
       COUNT(CASE WHEN BandId = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' THEN 1 END) FROM dbo.Musicians;
```

Expected: `null_owner` is 0, and `sbb_owner` equals `total`.

### Q3. Memberships against the old roles

Uses the mapping from the migration and `RoleMembershipMapping`: Musikant and
Prosjektleder belong to the band SBB; Arkivleser, Noteansvarlig and Admin belong
to the whole organization.

```sql
WITH map AS (
    SELECT * FROM (VALUES
        (N'MUSIKANT',      N'Musikant',      CAST('fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' AS uniqueidentifier)),
        (N'PROSJEKTLEDER', N'Prosjektleder', 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
        (N'ARKIVLESER',    N'Arkivleser',    NULL),
        (N'NOTEANSVARLIG', N'Noteansvarlig', NULL),
        (N'ADMIN',         N'Admin',         NULL)) v (NormalizedName, Role, BandId)),
legacy AS (
    SELECT ur.UserId, m.Role
    FROM dbo.AspNetUserRoles ur
    JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
    JOIN map m ON m.NormalizedName = r.NormalizedName),
members AS (
    SELECT ms.UserId, ms.Role
    FROM dbo.Memberships ms
    JOIN map m ON m.Role = ms.Role AND (m.BandId = ms.BandId OR (m.BandId IS NULL AND ms.BandId IS NULL))
    WHERE ms.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f')
SELECT map.Role,
       (SELECT COUNT(*) FROM legacy l WHERE l.Role = map.Role) AS old_roles,
       (SELECT COUNT(*) FROM members x WHERE x.Role = map.Role) AS memberships,
       (SELECT COUNT(*) FROM (SELECT UserId FROM legacy WHERE Role = map.Role
                              EXCEPT SELECT UserId FROM members WHERE Role = map.Role) d) AS missing_membership,
       (SELECT COUNT(*) FROM (SELECT UserId FROM members WHERE Role = map.Role
                              EXCEPT SELECT UserId FROM legacy WHERE Role = map.Role) d) AS extra_membership
FROM map ORDER BY map.Role;
```

Expected: `old_roles` equals `memberships`, and the last two columns are 0. This is
only true **right after the migration**: the new version no longer writes to
`AspNetUserRoles`, so new members and roles show up as `extra_membership`.

**Q3b. Who differs**, if Q3 is not 0:

```sql
WITH map AS (
    SELECT * FROM (VALUES
        (N'MUSIKANT',      N'Musikant',      CAST('fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' AS uniqueidentifier)),
        (N'PROSJEKTLEDER', N'Prosjektleder', 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
        (N'ARKIVLESER',    N'Arkivleser',    NULL),
        (N'NOTEANSVARLIG', N'Noteansvarlig', NULL),
        (N'ADMIN',         N'Admin',         NULL)) v (NormalizedName, Role, BandId))
SELECT ur.UserId, map.Role, 'role added in the window' AS problem,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.Memberships x WHERE x.UserId = ur.UserId)
            THEN 'add the role again with the API' ELSE 'none: works through the fallback' END AS action
FROM dbo.AspNetUserRoles ur
JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
JOIN map ON map.NormalizedName = r.NormalizedName
WHERE NOT EXISTS (SELECT 1 FROM dbo.Memberships m
                  WHERE m.UserId = ur.UserId AND m.Role = map.Role
                    AND m.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
                    AND (m.BandId = map.BandId OR (m.BandId IS NULL AND map.BandId IS NULL)))
UNION ALL
SELECT m.UserId, m.Role, 'role removed in the window, still active', 'remove the role with the API'
FROM dbo.Memberships m
JOIN map ON map.Role = m.Role AND (m.BandId = map.BandId OR (m.BandId IS NULL AND map.BandId IS NULL))
WHERE m.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
  AND NOT EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
                  WHERE ur.UserId = m.UserId AND r.NormalizedName = map.NormalizedName);
```

### Q4. Organizations and bands

```sql
SELECT
  (SELECT COUNT(*) FROM dbo.Bands b WHERE NOT EXISTS
     (SELECT 1 FROM dbo.Organizations o WHERE o.Id = b.OrganizationId)) AS bands_without_organization,
  (SELECT COUNT(*) FROM dbo.Organizations o WHERE NOT EXISTS
     (SELECT 1 FROM dbo.Bands b WHERE b.OrganizationId = o.Id)) AS organizations_without_band,
  (SELECT COUNT(*) FROM dbo.Organizations o WHERE NOT EXISTS
     (SELECT 1 FROM dbo.Memberships m JOIN dbo.AspNetUsers u ON u.Id = m.UserId
      WHERE m.OrganizationId = o.Id AND m.BandId IS NULL AND m.Role = N'Admin' AND u.Inactive = 0)) AS organizations_without_active_admin,
  (SELECT COUNT(*) FROM sys.foreign_keys WHERE is_disabled = 1 OR is_not_trusted = 1) AS untrusted_foreign_keys;

SELECT o.Name AS organization, o.Slug, o.Inactive AS organization_inactive,
       b.Name AS band, b.Inactive AS band_inactive, b.AllowSelfRegistration
FROM dbo.Organizations o LEFT JOIN dbo.Bands b ON b.OrganizationId = o.Id
ORDER BY o.Name, b.SortOrder;
```

Expected: four zeros. One organization with two bands, SBB and SBB Ung, all active.
Self-registration is open for **both** bands.

### Q5. Links across organizations

```sql
SELECT 'set - part' AS link, COUNT(*) AS cross_organization
FROM dbo.SheetMusicParts sp
JOIN dbo.SheetMusicSets s ON s.Id = sp.SetId
JOIN dbo.MusicParts p ON p.Id = sp.MusicPartId
WHERE s.OrganizationId <> p.OrganizationId
UNION ALL
SELECT 'set - category', COUNT(*)
FROM dbo.SheetMusicCategories sc
JOIN dbo.SheetMusicSets s ON s.Id = sc.SheetMusicSetId
JOIN dbo.Categories c ON c.Id = sc.CategoryId
WHERE s.OrganizationId <> c.OrganizationId
UNION ALL
SELECT 'project - set', COUNT(*)
FROM dbo.ProjectSheetMusicSets ps
JOIN dbo.SheetMusicSets s ON s.Id = ps.SheetMusicSetId
JOIN dbo.Projects p ON p.Id = ps.ProjectId
JOIN dbo.Bands b ON b.Id = p.BandId
WHERE s.OrganizationId <> b.OrganizationId
UNION ALL
SELECT 'musician - part', COUNT(*)
FROM dbo.MusicianMusicPart mp
JOIN dbo.Musicians m ON m.Id = mp.MusicianId
JOIN dbo.Bands b ON b.Id = m.BandId
JOIN dbo.MusicParts p ON p.Id = mp.MusicPartId
WHERE b.OrganizationId <> p.OrganizationId
UNION ALL
SELECT 'membership - band', COUNT(*)
FROM dbo.Memberships m
JOIN dbo.Bands b ON b.Id = m.BandId
WHERE b.OrganizationId <> m.OrganizationId;
```

Expected: 0 in every row.

### Q6. Unique indexes

```sql
SELECT e.index_name, i.is_unique, i.is_disabled, i.filter_definition
FROM (VALUES
  ('SheetMusicSets', 'IX_SheetMusicSets_OrganizationId_ArchiveNumber'),
  ('MusicParts',     'IX_MusicParts_OrganizationId_Name'),
  ('Categories',     'IX_Categories_OrganizationId_Name'),
  ('Musicians',      'IX_Musicians_BandId_ApplicationUserId'),
  ('Memberships',    'IX_Memberships_UserId_OrganizationId_BandId_Role'),
  ('Organizations',  'IX_Organizations_Slug'),
  ('Bands',          'IX_Bands_OrganizationId_Name'),
  ('Bands',          'AK_Bands_Id_OrganizationId')) e (table_name, index_name)
LEFT JOIN sys.indexes i ON i.object_id = OBJECT_ID('dbo.' + e.table_name) AND i.name = e.index_name;
```

Expected: 8 rows with `is_unique` = 1 and `is_disabled` = 0. `NULL` means that the
index is missing. Only Categories and Musicians have a filter.

### Smoke tests

"Sets" means `GET /sheetmusic/sets`.

| Who | Must work | Must be refused |
|-----|-----------|-----------------|
| Not logged in | `GET /alive`, `GET /organizations/by-slug/sbb` | Sets: 401 |
| Musikant | Log in, `GET /users/me` shows SBB with role Musikant, sets in active projects, own part as PDF | `POST /sheetmusic/sets`: 403, `GET /users`: 403, `GET /parts`: 403 |
| Prosjektleder | Create and delete a project (`POST`, `DELETE /projects`) | `POST /sheetmusic/sets`: 403 |
| Arkivleser | All sets, any PDF, zip | `POST /sheetmusic/sets`: 403 |
| Noteansvarlig | Create a set, upload a PDF, open it, delete the set | `GET /users`: 403 |
| Admin | `GET /users`, `GET /musicians`, near-match search after the rebuild | `GET /users/without-memberships`: 403 |

Files need a token that works once: `GET /sheetmusic/sets/{id}/zip/token`. Then use
it for the zip, `GET /sheetmusic/sets/{id}/zip?downloadToken={token}`, or for one PDF,
`GET /sheetmusic/sets/{id}/parts/{part}/pdf?downloadToken={token}`.

In production, name test data `TEST 514` and delete it again.

## 6. Copy the note files

The job copies `{setId}/{partId}.pdf` to
`{organizationId}/{setId}/{partId}.pdf` and checks every copy. It can be run
again at any time. Details are in the readme, "Note PDF blob layout and copy job".

**There is no supported way to run it in Azure today (O1).** Two options:

| Option | Needs |
|--------|-------|
| **A. One-off override of the migration job** (smallest) | No code change. The job already has the image, database, storage access and settings that the copy needs. |
| B. Own job in the AppHost, for example by giving `AddMigrationJob` an argument parameter, plus a deploy step | Code and workflow change, review, and a new rehearsal |

Option A only changes one execution, not the job. `VERIFY:` on Test (R11) before
production. Use `sheetmusic-api-test-migrate` there.

```powershell
$job = 'sheetmusic-api-migrate'
az containerapp job show -n $job -g <rg> --query properties.template -o yaml | Set-Content copy-job.yaml
```

Edit `copy-job.yaml`: change `--migrate` under `args` to `--copy-note-blobs`.
Change nothing else, because the file replaces the whole template. Then:

```powershell
$execution = az containerapp job start -n $job -g <rg> --yaml copy-job.yaml --query name -o tsv
az containerapp job execution show -n $job -g <rg> --job-execution-name $execution --query properties.status -o tsv
az containerapp job logs show -n $job -g <rg> --container $job --execution $execution --tail 300
Remove-Item copy-job.yaml
```

Expected: `Succeeded`, and a last line like
`Note blob copy: copied=1234 skipped=0 failed=0`.

- `failed` above 0: the job ends as `Failed`. Read the log, and run it again.
- `skipped`: the target exists already, or the log says
  `Skipping {Blob}: set {SetId} is missing` (a file without a set).
- The job is stopped after 30 minutes. Run it again; it continues where it was.

Compare the counts:

```powershell
az storage blob list --account-name <storage> --container-name sheet-music --auth-mode login --num-results "*" --query "[].name" -o tsv > blobs.txt
$org = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
$guid = '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}'
$names = @(Get-Content .\blobs.txt)
$old = @($names -match "^$guid/$guid\.pdf$")
$new = [Collections.Generic.HashSet[string]]::new([string[]]@($names -match "^$org/$guid/$guid\.pdf$"))
$missing = @($old | Where-Object { -not $new.Contains("$org/$_") })
"old=$($old.Count) new=$($new.Count) missing=$($missing.Count)"
Remove-Item blobs.txt
```

Expected: `missing` is 0, or equals the number of `set ... is missing` lines in the
log.

## 7. Rollback

**Before P11:** roll back the database and the app (7B, which includes 7A).
**After P11:** fix and release again. Restore only if data is being damaged, since
it deletes everything added since P4.

| Failed at | Production is now | Do |
|-----------|-------------------|----|
| P1-P4 | Unchanged | Lift the freeze |
| P5 | Unchanged | Fix the release |
| P6, before any migration (Q1 is empty) | Unchanged | Lift the freeze |
| P6, halfway or finished | Old version, new schema | Fix and re-run, or 7B |
| P7 | Old version, new schema | Re-run, or 7B |
| P8, P10 | New version | 7B (includes 7A) |
| P9 | New version, no near-match search | Fix. No rollback. |
| P12 | New version, files read from the old path | Run again. No rollback. |
| P13 | New version | Delete the role row |

**Can we roll back only the app?** Only as a short emergency measure. People can
read, but can't create sets, parts, categories, projects or some musicians (see
section 1). It also has no organization filter: **if a second organization exists,
everyone sees its data.** So don't create other organizations until you are sure
that you won't roll back.

Don't use the migrations' `Down` methods. They have not been tested on real data.

### 7A. App back to v0.3.7

Use the revision name from P2.

```powershell
az containerapp revision copy -n sheetmusic-api -g <rg> --from-revision <old revision>
```

`VERIFY:` in the rehearsal (R13). If the old revision is gone, use the image from P2:
`az containerapp update -n sheetmusic-api -g <rg> --image <old image>`.

Check that `/alive` returns 200, the image is the one from P2, and login works.

**Not v0.3.8**, and don't re-run its workflow (O3).

### 7B. Database back to before the migration

1. Tell people that the application is unavailable.
2. Swap the names. Keep the migrated database.

   ```powershell
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext --new-name SheetMusicContext-failed514
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext-pre514 --new-name SheetMusicContext
   ```

3. Roll back the app (7A) if the new version is running. It can't use the old
   schema.
4. Check that Q1 returns no rows and that Q0 matches P3. Log in, and open a set
   and a PDF.
5. Lift the freeze.

**Lost:** everything saved after P4, including new users, password changes and
sessions. Those users must log in again. If this happens after P11, get a list from
`SheetMusicContext-failed514` of what must be entered again.

The backup now has the production name. Make a new copy before the next attempt.

### 7C. Files

Usually nothing to do. The new version also writes to the old path, and the copy job
never deletes. If a file was deleted after go-live and the database was restored,
copy that file from `sheet-music-pre514`.

### 7D. Search index

Nothing to do. The old version ignores the new field. It deletes and rebuilds the
whole index when someone edits a part. See the search runbook.

### 7E. Before the next attempt

The old version only changes files at the old path. If a file was replaced while the
old version ran, **the new version would show the outdated copy**, and the copy job
doesn't correct it: it only logs `already exists with different content (newer
upload?); left untouched`. This was confirmed in a local test. So, if P12 had run,
or files had been uploaded in the new version:

1. Before the next deploy, while the old version is running, delete the note files
   under `08a9fb01-84fc-4e10-a95c-d352a9ff7a6f/` in `sheet-music`. Keep
   `08a9fb01-84fc-4e10-a95c-d352a9ff7a6f/logo/` if the database was not restored.
   Have the command reviewed.
2. Run the rollout again from P1. P12 copies the files again.

## 8. After go-live

### Monitoring

Check these every day in the first week, then weekly until #515. Log Analytics, for
production:

```kusto
ContainerAppConsoleLogs_CL
| where TimeGenerated > ago(1d) and ContainerAppName_s == "sheetmusic-api"
| where Log_s has_any ("Note blob served from legacy path", "but no Membership rows",
    "with no Membership mapping", "Failed to update the part index",
    "Unhandled error occured", "Failed to write")
| project TimeGenerated, RevisionName_s, Log_s
| order by TimeGenerated desc
```

`VERIFY:` the table and column names in the rehearsal. The workspace stops
collecting at 1 GB per day, so no hits can also mean no logs.

| Log text (exact) | Means | Do |
|------------------|-------|----|
| `Note blob served from legacy path {LegacyBlobPath} because {BlobPath} does not exist (set {SetId}, part {PartId}); run the note blob copy job (#510)` | File not copied | Normal before P12. After P12: run the job again |
| `User {UserId} has roles {Roles} but no Membership rows; derived memberships from AspNetUserRoles. Backfill Memberships (#493) before #515 removes this fallback.` | User without memberships, typically registered in the window | Give the user the role with the API. The user then gets memberships. |
| `User {UserId} has role {Role} with no Membership mapping; it reaches no tenant.` | Unknown role | Ask Baadsvik |
| `Failed to update the part index for parts {PartIds}. Rebuild the organization's index to repair it.` | Search is outdated | `POST /parts/index` |
| `Unhandled error occured` (spelled like this) | 500 | Investigate |

A user who has some memberships but lacks one gets **no** log line. Only Q3 finds
those.

Also watch memory and restarts for `sheetmusic-api`. The container is smaller than
before.

### SBB Ung

Do this after P11. The band exists already. An SBB Admin does it, with the band id
`682fc5b7-dd9c-4c35-8ad7-b2b46d387e77`:

1. **Existing account:** `POST /users/memberships` with
   `{ "email": "<e-mail>", "bandId": "<band id>" }`. The user becomes Musikant and
   keeps the SBB roles.
2. **New person:** registers with `POST /users/register`, including `bandId`. The
   Admin activates the account with `PUT /users/{id}/activate`.
3. **Other roles in the band:** `PUT /users/{id}/roles` with
   `{ "roleName": "Prosjektleder", "bandId": "<band id>" }`. Arkivleser,
   Noteansvarlig and Admin apply to the whole organization, including SBB.
4. **Parts:** `PUT /users/{id}/parts?bandId=<band id>`.
5. **Projects:** send `X-Band-Id: <band id>` with `POST /projects`.
6. Check with one member: `GET /users/me` shows SBB Ung, and only the right projects
   are visible.

Anyone can register in both bands, but gets no access until an Admin activates the
account. Close it with `allowSelfRegistration` on
`PUT /organizations/{organizationId}/bands/{bandId}` if that is not wanted.

### Don't delete yet (#515)

#515 comes one release later. Until then, keep:

- Rows in `AspNetUserRoles`
- Files at `{setId}/{partId}.pdf`
- The role fallback, the blob fallback and the writing to both paths
- `SheetMusicContext-pre514` and `sheet-music-pre514`

#515 can start when:

- [ ] P12 is done, with `missing` = 0 or explained
- [ ] Neither fallback line has been logged for a period the reviewer accepts, and logging has worked throughout
- [ ] No user has old roles without memberships:

  ```sql
  SELECT COUNT(DISTINCT ur.UserId) AS users_on_role_fallback
  FROM dbo.AspNetUserRoles ur
  JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
  WHERE r.NormalizedName <> N'PLATFORMADMIN'
    AND NOT EXISTS (SELECT 1 FROM dbo.Memberships m WHERE m.UserId = ur.UserId);
  ```

After #515, going back to a version before 1.0.0 is no longer possible without
copying the files back.

## 9. Logs

### Times from the rehearsal

Use these to plan the window. Don't guess.

| What | Start | End | Duration |
|------|-------|-----|----------|
| Restore the database (R2) | | | |
| Copy the blobs (R5) | | | |
| Migration job (R8) | | | |
| Verification Q1-Q6 (R9) | | | |
| Index rebuild (R10) | | | |
| Note file copy (R11) | | | |
| Smoke tests (R12) | | | |
| App rollback (R13) | | | |
| Database rollback (R13) | | | |

### Run log

No names, e-mail addresses or user ids here, since the repository is public.

| Step | Environment | Commit | Start (UTC) | End (UTC) | Result | Done by role |
|------|-------------|--------|-------------|-----------|--------|--------------|
| R1-R14 | Test | | | | | |
| P1 Freeze | Production | | | | | |
| P2 Current state: image and revision | Production | | | | | |
| P3 Prechecks | Production | | | | | |
| P4 Backup | Production | | | | | |
| P5 Merge #616 | Production | | | | | |
| P6 Migration | Production | | | | | |
| P7 New version | Production | | | | | |
| P8 Verify the data | Production | | | | | |
| P9 Index rebuild | Production | | | | | |
| P10 Smoke tests | Production | | | | | |
| P11 Freeze lifted | Production | | | | | |
| P12 Note file copy | Production | | | | | |
| P13 PlatformAdmin | Production | | | | | |

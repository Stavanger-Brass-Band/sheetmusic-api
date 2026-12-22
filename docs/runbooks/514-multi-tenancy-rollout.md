# Multi-tenancy rollout to production (#514)

Takes production from v0.3.7 to 1.0.0 (release PR #616): 11 migrations, a new
blob layout and a changed search index, in one release. Rehearse it on Test with
a production copy first (section 3).

> **Status: approved for rehearsal on Test only. NOT approved for production.**
> Merging this file does not change that. Don't start section 4 until the
> rehearsal has passed, every open point marked **Blocks go** is closed, and the
> reviewer has given a separate go for production in the run log.
> `VERIFY:` marks something that could not be checked from source.
>
> During the rollout: [production steps](#4-production), [rollback](#7-rollback).

## Do this first

**Add a required reviewer to the `prod` environment, before anything else.**
Today, merging #616 deploys to production at once, without asking anyone.

1. In GitHub: *Settings*, *Environments*, `prod`, *Required reviewers*. Add Leif
   Bjarte Johansson, and leave *Prevent self-review* off, since he also merges.
2. Check it. The answer must contain `required_reviewers`:

   ```powershell
   # PROD, read-only
   gh api repos/Stavanger-Brass-Band/sheetmusic-api/environments/prod --jq '[.protection_rules[].type]'
   ```

Don't merge #616 while the answer is `[]`.

## Open points

| # | Point | Effect | Blocks go |
|---|-------|--------|-----------|
| O1 | **No job runs `--copy-note-blobs` in Azure.** The AppHost only defines jobs with `--migrate` (`AddMigrationJob` in `AppHost.cs`). Smallest option: a one-off override of the migration job, section 6. Never run in Azure. | Files stay readable through the fallback, but #515 can't start | No, but decide before go-live |
| O2 | **Production runs v0.3.7.** GitHub shows it as the last successful deployment. v0.3.8 failed three times (7 and 8 Dec 2026): once while deploying the migration job, twice in the job. The app was never updated. `VERIFY:` the running image (P2). | Decides what to roll back to | Yes |
| O3 | **v0.3.8 can't be a rollback target.** It uses SqlClient 7 without the Entra ID package, so it can't sign in to Azure SQL (fixed in #585). | Roll back to v0.3.7 only | Yes, confirm |
| O4 | **No approval gate** on the `prod` environment. See *Do this first*. | Merging #616 deploys production | Yes |
| O5 | **App rollback is untested, and no workflow does it.** The v0.3.7 run is from 21 Nov 2026, and GitHub only allows re-runs for 30 days. | R13 must prove section 7 | Yes |
| O6 | Blob soft delete and versioning are not configured in the AppHost. `VERIFY:` the real setting (section 2). | The container copy is the only blob backup | Yes, copy needed |
| O7 | Frontends must handle the breaking changes in 1.0.0. For example, `POST /users/register` without `bandId` now returns 400. `VERIFY:` production frontends are ready. | Broken registration, wrong band | Yes |
| O8 | The `az` commands were checked against CLI help, not run. AzCopy filters and deletes were tested against a local storage emulator, but copying between containers was not: the emulator doesn't support it. | Prove them in the rehearsal | Yes |
| O9 | `VERIFY:` the v0.3.7 image is still in the registry (P2). The registry is shared, and its clean-up rules are not in this repository. | Without the image there is no app rollback | Yes |

## 1. Overview

### Production or Test?

Every step and code block says which environment it touches:

| Mark | Meaning |
|------|---------|
| **[TEST]** / `# TEST` | Only changes Test and rehearsal copies |
| **[PROD]** / `# PROD` | Touches production |
| `read-only` | Changes nothing |

- **Use a new PowerShell window for production.** Variables from the rehearsal
  must not be left behind.
- Run one block at a time, and read the result before the next.
- Never edit a `# PROD` command to use it on Test. The rehearsal has its own
  commands.

| Setting | Production | Test |
|---------|------------|------|
| Container app | `sheetmusic-api` | `sheetmusic-api-test` |
| Migration job | `sheetmusic-api-migrate` | `sheetmusic-api-test-migrate` |
| Audit purge job (scheduled) | `sheetmusic-api-audit-purge` | `sheetmusic-api-test-audit-purge` |
| Database | `SheetMusicContext` (Basic) | `SheetMusicContextTest` (serverless) |
| Note container | `sheet-music` | `sheet-music-test` |
| Key container | `data-protection-keys` | `data-protection-keys-test` |
| Search index | `partindex` | `test-partindex` (same search service) |
| Replicas | 1-3 | 0-3 (first call can be slow) |
| E-mail | Resend | **Resend, same API key** |

### What changes in production

| Area | Change |
|------|--------|
| Database | 11 migrations, `20261221093907_AddOrganizationBandMembership` to `20261222120718_AddAuditEvents`. All existing data goes to the organization "Stavanger Brass Band" and the band "SBB". |
| Access | Roles are read from `Memberships`, not `AspNetUserRoles` |
| Blobs | Note PDFs move from `{setId}/{partId}.pdf` to `{organizationId}/{setId}/{partId}.pdf`. Reads fall back to the old path, and writes go to both. |
| Search | `partindex` gets an `organizationId` field at the first rebuild |
| Audit log | Logins and changes are saved in `AuditEvents`. **Without that table nobody can log in**, so all 11 migrations are needed. A new job deletes events older than 12 months, every night at 03:00 UTC. See [audit-log.md](../audit-log.md). |
| Runtime | .NET 11 and a smaller container (0.25 vCPU, 0.5 GiB). Both came with v0.3.8, so they are new to production. |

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
published release starts `deploy-prod` in `.github/workflows/deploy.yml`, which
waits for approval once the required reviewer is in place. The same merge also
deploys Test, so **Test must be back to normal before the merge**.

### Roles

| Role | Who | Does |
|------|-----|------|
| Operator | Leif Bjarte Johansson | Runs the steps, writes the log, approves the deployment in GitHub |
| Reviewer | Marsalis (Lead) | Reviews this runbook and every write in SQL. **Gives the go at P5, P11 and P13** |
| SBB Admin | An active Admin in SBB | Role repairs, index rebuild, admin smoke tests |
| Testers | One real user per role | Smoke tests in production |

The go is written in the run log. Without it, the operator doesn't continue. Data
questions go to Baadsvik, platform questions to Hardenberger.

### Placeholders and access

| Placeholder | Meaning |
|-------------|---------|
| `<rg>` | Resource group |
| `<sql-server>` | SQL server name, without `.database.windows.net` |
| `<storage>` | Storage account name |
| `<api-prod>`, `<api-test>` | Base URL of the API in production and on Test |

The operator needs:

- PowerShell 7, and Azure CLI and AzCopy signed in with Entra ID (storage keys are
  disabled: `allowSharedKeyAccess: false`)
- *Storage Blob Data Contributor* on the storage account
- *Search Service Contributor* and *Search Index Data Contributor* on search
- Entra access to both databases, and a firewall opening for your address. The
  AppHost sets a managed identity as SQL admin and only opens for Azure services.
- Read access to the container registry
- Merge rights on #616

All API calls below use the header `x-api-version: 2.0`.

### Set up each PowerShell window

Work in a folder **outside** the repository, because results can hold user ids.
Save the queries from section 5 there, with the file names given in the headings.
Then run this in every new window. It changes nothing in Azure.

```powershell
# TEST and PROD, read-only: variables and functions
$repo = '<path to the repository, without spaces>'
$blob = 'https://<storage>.blob.core.windows.net'
$env:AZCOPY_AUTO_LOGIN_TYPE = 'AZCLI'
$env:GH_REPO = 'Stavanger-Brass-Band/sheetmusic-api'
Copy-Item "$repo\scripts\data-quality\494-find-duplicate-unique-keys.sql" q494.sql

function Get-Blobs($container, $skip) {
    $json = az storage blob list --account-name <storage> --container-name $container --auth-mode login --num-results "*" --query "[].{name:name, size:properties.contentLength}" -o json
    if ($LASTEXITCODE) { throw "Could not list $container" }
    $json | Out-String | ConvertFrom-Json | Where-Object { -not $skip -or $_.name -notlike "$skip/*" }
}

function Test-SameBlobs($from, $to, $skip) {
    $a = @(Get-Blobs $from $skip)
    $b = @(Get-Blobs $to)
    Write-Host "${from}: $($a.Count) files, $(($a | Measure-Object size -Sum).Sum) bytes"
    Write-Host "${to}: $($b.Count) files, $(($b | Measure-Object size -Sum).Sum) bytes"
    if ($a.Count -eq 0 -or $a.Count -ne $b.Count) { return $false }
    -not (Compare-Object @($a | ForEach-Object { "$($_.size) $($_.name)" }) @($b | ForEach-Object { "$($_.size) $($_.name)" }))
}
```

`Test-SameBlobs` prints the number of files and the total size. It answers `True`
only if both containers have the same files with the same sizes.

### Order of work

1. Add the required reviewer (*Do this first*).
2. Close the open points.
3. Rehearse on Test (section 3), including rollback. Log the times (section 9).
4. Put Test back.
5. Go/no-go.
6. Production (section 4).
7. Follow-up (section 8). #515 comes one release later (appendix B).

### Go/no-go

- [ ] The `prod` environment has a required reviewer
- [ ] Open points marked **Yes** are closed; O1 is decided
- [ ] The reviewer has approved the runbook **for production**, after the rehearsal
- [ ] Rehearsal passed on the **same commit** that will be released, with nothing merged to `main` since, except #616
- [ ] CI is green on that commit, including the cross-organization isolation tests
- [ ] The rollback in R13 worked, with the image that production runs today
- [ ] Rehearsal times fit the planned window
- [ ] Test is back to normal (R14)
- [ ] Production frontends are ready for 1.0.0
- [ ] SBB Admin and testers are available; people with write roles know about the freeze
- [ ] Decision made on who stops the rollout, and when

## 2. Backup and restore

The commands that make the production backups are in P4.

| Data | In the AppHost | Check (production, read-only) |
|------|----------------|-------|
| Production database `SheetMusicContext` | Basic tier. No retention set, so Azure's default applies: point-in-time restore for 7 days, which is also the maximum on Basic. | `az sql db str-policy show -g <rg> -s <sql-server> -n SheetMusicContext` |
| Test database `SheetMusicContextTest` | Free-limit serverless. It **can't be copied**, and an existing database can't be made free again. Rename it, never delete it. | Portal |
| Blobs | `Standard_GRS`. No soft delete or versioning. GRS does not protect against deletes. | `az storage account blob-service-properties show -n <storage> -g <rg>` |
| Search index | No backup; it is rebuilt from the database | - |

The backups hold personal data (users, profile pictures). Delete them when #515
starts.

Azure can't restore over an existing database. You always swap names (7B). To
restore a point in time instead of the copy:

```powershell
# PROD: creates a new database next to production
az sql db restore -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContext-restored --time "<UTC time, yyyy-MM-ddTHH:mm:ss>"
```

## 3. Rehearsal on Test

**Covers:** restoring a backup, migrating real data, old-index upgrade, blob copy,
files, e-mail, roles, and rollback to the image that production runs.

**Doesn't cover:** the old version serving during the migration, because Test
already runs the new version. That was tested locally (section 1).

### Personal data

- The restored database holds real names, e-mail addresses and password hashes.
  Test can send real e-mail. **Anonymise it before it gets the name Test uses.**
- `src/SheetMusic.Api/Database/Scripts/anonymize-test-data.sql` replaces e-mail
  addresses, removes password hashes and refresh tokens, and sets one known
  admin. It **does not** remove `AspNetUsers.DisplayName`, `Musicians.Name`,
  profile picture references, project comments or `SheetMusicSets.BorrowedFrom`,
  and it can pick an inactive admin. R3 fixes all of this.
- Profile pictures are not copied to Test.

### R0. [PROD, read-only] Record what production runs

Do P2 now. The rehearsal must roll back to that exact image. If it is no longer in
the registry, **stop**: there is no app rollback.

Check that `gh` works in this window too. It must show a run, not an error:

```powershell
# PROD, read-only
gh run list --workflow deploy.yml --event release --limit 1
```

### R1. [TEST] Freeze `main`

Every merge deploys Test and would interfere. A deploy also applies the free-limit
settings to whatever database has the Test name. Note the commit, and check that
its Test deploy succeeded.

### R2. [PROD, read-only] Restore production to a new database

This also proves that the backup works. Production itself is not changed.

```powershell
# PROD is only the source. Creates SheetMusicContextRehearsal.
az sql db restore -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContextRehearsal --time "<UTC time, at least 15 minutes ago>"
```

Expected: a Basic database, same tier as production, so the migration times are
realistic.

### R3. [TEST] Anonymise

The script doesn't check which database it is in, so always run it together with a
guard. Save this as `guard-rehearsal.sql`:

```sql
IF DB_NAME() <> N'SheetMusicContextRehearsal' THROW 50514, 'Wrong database.', 1;
```

The script header explains how to make the password hash. `-I` is required:
without it, the script fails with error 1934. The hash is given as an environment
variable, because `sqlcmd -v` can't read a value that ends with `==`.

```powershell
# TEST: rehearsal copy only
$env:AdminEmail = 'admin@invalid.example'
$env:AdminPasswordHash = '<hash>'
sqlcmd -S <sql-server>.database.windows.net -G -I -b -d SheetMusicContextRehearsal -i "guard-rehearsal.sql,$repo\src\SheetMusic.Api\Database\Scripts\anonymize-test-data.sql"
if ($LASTEXITCODE) { 'STOP: not anonymised' } else { 'OK' }
```

Save the next script as `r3.sql`. It removes the remaining personal data, makes
sure that the admin can log in, and gives one account per role the same password:

```sql
-- TEST: rehearsal copy only. Never run this in production.
IF DB_NAME() <> N'SheetMusicContextRehearsal' THROW 50514, 'Wrong database.', 1;
SELECT DB_NAME(), SYSUTCDATETIME();
SET XACT_ABORT ON;
BEGIN TRANSACTION;

UPDATE dbo.AspNetUsers
SET DisplayName = CONCAT(N'User ', LEFT(CONVERT(nvarchar(36), Id), 8)),
    ProfilePictureBlobName = NULL, ProfilePictureVersion = NULL,
    UserName = Email, NormalizedUserName = NormalizedEmail;
UPDATE dbo.AspNetUsers SET Inactive = 0 WHERE NormalizedEmail = N'ADMIN@INVALID.EXAMPLE';
UPDATE m SET Name = COALESCE(u.DisplayName, N'User without account')
FROM dbo.Musicians m LEFT JOIN dbo.AspNetUsers u ON u.Id = m.ApplicationUserId;
UPDATE dbo.Projects SET Comments = NULL;
UPDATE dbo.SheetMusicSets SET BorrowedFrom = NULL;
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
  (SELECT COUNT(*) FROM dbo.Projects WHERE Comments IS NOT NULL) AS project_comments,
  (SELECT COUNT(*) FROM dbo.SheetMusicSets WHERE BorrowedFrom IS NOT NULL) AS borrowed_from,
  (SELECT COUNT(*) FROM dbo.RefreshTokens) AS refresh_tokens,
  (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE PasswordHash IS NOT NULL) AS accounts_with_password,
  (SELECT COUNT(*) FROM dbo.AspNetUsers u
   WHERE u.NormalizedEmail = N'ADMIN@INVALID.EXAMPLE' AND u.Inactive = 0 AND u.LockoutEnd IS NULL AND u.PasswordHash IS NOT NULL
     AND EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
                 WHERE ur.UserId = u.Id AND r.NormalizedName = N'ADMIN')) AS active_admin;
```

```powershell
# TEST: rehearsal copy only
sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContextRehearsal -i r3.sql
if ($LASTEXITCODE) { 'STOP: r3.sql failed' }
```

Expected: the first six are 0, `accounts_with_password` is at most 5, and
`active_admin` is 1. **Stop if not.**

### R4. [TEST] Prechecks, and a copy for the rollback test

1. Set these, then run the query command in section 5:

   ```powershell
   # TEST
   $step = 'R4'; $db = 'SheetMusicContextRehearsal'; $queries = 'q0', 'q494', 'users'
   ```

   `q494` is the script from the [#494 runbook](494-duplicate-cleanup.md). Section
   1.1 must show 0 for every key.

2. Copy the unmigrated database. R13 needs it, because after R8 there is no other
   unmigrated copy:

   ```powershell
   # TEST
   az sql db copy -g <rg> -s <sql-server> -n SheetMusicContextRehearsal --dest-name SheetMusicContextRehearsal-pre514
   az sql db show -g <rg> -s <sql-server> -n SheetMusicContextRehearsal-pre514 --query "{status:status, sku:sku.name}"
   ```

   Expected: `Online` and `Basic`.

### R5. [TEST] Swap the blobs

1. Back up the Test container:

   ```powershell
   # TEST
   az storage container create --account-name <storage> --name sheet-music-test-original --auth-mode login
   azcopy copy "$blob/sheet-music-test/*" "$blob/sheet-music-test-original" --recursive
   ```

2. Empty the Test container. Nothing is deleted if the backup is not complete:

   ```powershell
   # TEST: DELETES FILES. The container after "remove" must be sheet-music-test.
   if (Test-SameBlobs 'sheet-music-test' 'sheet-music-test-original') {
       azcopy remove "$blob/sheet-music-test/*" --recursive
   } else { 'STOP: the backup is not complete. Nothing was deleted.' }
   ```

   Write the number of files and the size in the run log. R14 needs them.

3. Copy the production files, without profile pictures:

   ```powershell
   # TEST: reads from PROD (sheet-music), writes to sheet-music-test
   azcopy copy "$blob/sheet-music/*" "$blob/sheet-music-test" --recursive --exclude-path "profile-pictures"
   Test-SameBlobs 'sheet-music' 'sheet-music-test' 'profile-pictures'
   ```

   Expected: `True`. If `False`, run the copy again.

### R6. [TEST] Make an old search index

This tests the upgrade that production will do.

1. In the portal, open `partindex` (production) and copy its JSON definition. Only
   read it. Check that it has no `organizationId` field.
2. Delete `test-partindex`. **Check the name twice**; `partindex` is production.
3. Create an index from the JSON with the name changed to `test-partindex` and
   any `@odata` properties removed.

The free tier allows 3 indexes, and this uses 2. An empty index is enough to test
the new field.

### R7. [TEST] Swap the databases

1. Swap the names:

   ```powershell
   # TEST
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextTest-original
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextRehearsal --new-name SheetMusicContextTest
   ```

   If the second command fails, rename `SheetMusicContextTest-original` back to
   `SheetMusicContextTest`, and find the cause first.

2. Restart the app, so that it doesn't keep connections to the old database:

   ```powershell
   # TEST: restart
   $revision = az containerapp show -n sheetmusic-api-test -g <rg> --query properties.latestRevisionName -o tsv
   az containerapp revision restart -n sheetmusic-api-test -g <rg> --revision $revision
   ```

3. Check that Test has access. The deployment gives the identities of both
   environments access to both databases, so the copy should already have them.
   Save this as `identities.sql`:

   ```sql
   SELECT DB_NAME(), SYSUTCDATETIME();
   SELECT p.name, r.name AS role_name
   FROM sys.database_principals p
   LEFT JOIN sys.database_role_members m ON m.member_principal_id = p.principal_id
   LEFT JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
   WHERE p.type = 'E'
   ORDER BY p.name;
   ```

   Set these, then run the query command in section 5:

   ```powershell
   # TEST
   $step = 'R7'; $db = 'SheetMusicContextTest'; $queries = 'identities'
   ```

   Expected: the identities of `sheetmusic-api-test` and
   `sheetmusic-api-test-migrate`, both with `db_owner`.

**If a Test identity is missing**, Test can't use the copy. As Entra admin, add it
to `SheetMusicContextTest` **and** to `SheetMusicContextRehearsal-pre514`, then
check again. `VERIFY:` a local database can't run this script, so only its syntax
was checked:

```sql
-- TEST: run once in each of the two databases, with the name of the missing identity.
IF DB_NAME() NOT IN (N'SheetMusicContextTest', N'SheetMusicContextRehearsal-pre514') THROW 50514, 'Wrong database.', 1;
CREATE USER [<identity name>] FROM EXTERNAL PROVIDER;
ALTER ROLE db_owner ADD MEMBER [<identity name>];
```

If that fails too, put the names back (step 1 in R14), stop, and ask Hardenberger.

### R8. [TEST] Migrate

Log the start and end time.

```powershell
# TEST
$execution = az containerapp job start -n sheetmusic-api-test-migrate -g <rg> --query name -o tsv
az containerapp job execution show -n sheetmusic-api-test-migrate -g <rg> --job-execution-name $execution --query properties.status -o tsv
```

Repeat the last command until it says `Succeeded`. If it says `Failed`, read the
log, and look up the message in the table in P6. **Don't use the commands in P6**;
they are for production.

```powershell
# TEST
az containerapp job logs show -n sheetmusic-api-test-migrate -g <rg> --container sheetmusic-api-test-migrate --execution $execution --tail 300
```

### R9. [TEST] Verify the data

Set these, then run the query command in section 5:

```powershell
# TEST
$step = 'R9'; $db = 'SheetMusicContextTest'; $usersBefore = 'R4-SheetMusicContextRehearsal-users.txt'
$queries = 'q0', 'q1', 'q2', 'q3', 'q3b', 'q3c', 'q4', 'q5', 'q6', 'q7'
```

Compare with the expected results there, and Q0 with the one from R4.

### R10. [TEST] Upgrade the index

As `admin@invalid.example`:

1. `GET <api-test>/parts/index?searchTerm=<misspelled part name>` returns **500**.
   This proves that the index is an old one.
2. `POST <api-test>/parts/index` returns 204.
3. The same search returns 200.
4. Do the rest of the checks in the [search runbook](511-part-search-reindex.md).

If step 2 fails, **stop**. The upgrade doesn't work, and production would lose
near-match search.

### R11. [TEST] Copy the note files

Set these, then do section 6:

```powershell
# TEST
$job = 'sheetmusic-api-test-migrate'; $container = 'sheet-music-test'
```

### R12. [TEST] Test the API

Do the smoke tests in section 5 on `<api-test>`, with the role accounts from R3.
Also test what has not been verified before:

- Open a single PDF, and download a zip for a set with many parts.
- E-mail: change **one** test account to your own address
  (`PUT <api-test>/users/{id}`), then call
  `POST <api-test>/users/forgot-password`. The mail must arrive, link to the Test
  frontend, and work.
- `PlatformAdmin`: save the script in P13 as `p13-test.sql`, with
  `SheetMusicContextTest` in its first line. Run it with this command, **not** the
  one in P13:

  ```powershell
  # TEST
  sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContextTest -i p13-test.sql
  ```

### R13. [TEST] Rehearse rollback

This tests 7A and 7B with the image that production runs today. Log the times.
**Only use the commands here.** The ones in section 7 are for production.

1. Note the image that Test runs now. Step 6 needs it:

   ```powershell
   # TEST
   $newImage = az containerapp show -n sheetmusic-api-test -g <rg> --query "properties.template.containers[0].image" -o tsv
   $newImage
   ```

2. Test the stop command. The database is already migrated, so the job has nothing
   to do. It may finish before it is stopped:

   ```powershell
   # TEST
   $execution = az containerapp job start -n sheetmusic-api-test-migrate -g <rg> --query name -o tsv
   az containerapp job stop -n sheetmusic-api-test-migrate -g <rg> --job-execution-name $execution
   ```

   ```powershell
   # TEST, read-only: repeat until both lists are empty
   az containerapp job execution list -n sheetmusic-api-test-migrate -g <rg> --query "[?properties.status!='Succeeded' && properties.status!='Failed' && properties.status!='Stopped'].{name:name, status:properties.status}" -o table
   az deployment group list -g <rg> --query "[?properties.provisioningState=='Running' || properties.provisioningState=='Accepted'].name" -o tsv
   ```

3. Swap in the unmigrated copy:

   ```powershell
   # TEST
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextTest-failed514
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextRehearsal-pre514 --new-name SheetMusicContextTest
   ```

   If the second command fails, rename `SheetMusicContextTest-failed514` back to
   `SheetMusicContextTest`, and find the cause.

4. Start the old version, with the image from P2:

   ```powershell
   # TEST
   az containerapp update -n sheetmusic-api-test -g <rg> --image <image from P2> --cpu 0.5 --memory 1.0Gi
   ```

   Then run the restart block in R7.

5. Check all of this. **If anything fails, the rollback doesn't work: no go.**

   - [ ] `GET <api-test>/alive` returns 200
   - [ ] Test runs the image from P2:

     ```powershell
     # TEST, read-only
     az containerapp show -n sheetmusic-api-test -g <rg> --query "properties.template.containers[0].image" -o tsv
     ```

   - [ ] Login works as `admin@invalid.example`
   - [ ] You can open a set and a PDF
   - [ ] Q1 has no rows, and Q0 matches R4 (`RefreshTokens` may differ). Set these,
     then run the query command in section 5:

     ```powershell
     # TEST
     $step = 'R13'; $db = 'SheetMusicContextTest'; $queries = 'q0', 'q1'
     ```

6. Reverse both:

   ```powershell
   # TEST
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextRehearsal-pre514
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest-failed514 --new-name SheetMusicContextTest
   az containerapp update -n sheetmusic-api-test -g <rg> --image $newImage
   ```

   Run the restart block in R7. Check `/alive`, login, a set and a PDF again.

### R14. [TEST] Put Test back

1. Swap the databases back:

   ```powershell
   # TEST
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest --new-name SheetMusicContextRehearsal
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContextTest-original --new-name SheetMusicContextTest
   ```

   Run the restart block in R7. Then check that the original is back. It is
   serverless (`GP_S...`); the rehearsal copy is `Basic`:

   ```powershell
   # TEST, read-only
   az sql db show -g <rg> -s <sql-server> -n SheetMusicContextTest --query sku.name -o tsv
   ```

2. Check that the backup of the Test files is still there:

   ```powershell
   # TEST, read-only
   Get-Blobs 'sheet-music-test-original' | Measure-Object size -Sum | Select-Object Count, Sum
   ```

   **Stop if the numbers differ from the run log (R5).** Otherwise, empty the Test
   container:

   ```powershell
   # TEST: DELETES FILES. The container after "remove" must be sheet-music-test.
   azcopy remove "$blob/sheet-music-test/*" --recursive
   ```

3. Copy the files back:

   ```powershell
   # TEST
   azcopy copy "$blob/sheet-music-test-original/*" "$blob/sheet-music-test" --recursive
   Test-SameBlobs 'sheet-music-test-original' 'sheet-music-test'
   ```

   Expected: `True`. If `False`, run the copy again. Don't go on.

4. Delete the backup container. Nothing is deleted if the files are not back:

   ```powershell
   # TEST: DELETES A CONTAINER. Its name must be sheet-music-test-original.
   if (Test-SameBlobs 'sheet-music-test-original' 'sheet-music-test') {
       az storage container delete --account-name <storage> --name sheet-music-test-original --auth-mode login
   } else { 'STOP: the files are not back. Nothing was deleted.' }
   ```

5. Rebuild the index: `POST <api-test>/parts/index` for each organization on Test.
6. Log in on Test, and open a set and a PDF.
7. Delete the two rehearsal databases. Each command asks first. Read the name:

   ```powershell
   # TEST: DELETES A DATABASE. The name must contain "Rehearsal".
   az sql db delete -g <rg> -s <sql-server> -n SheetMusicContextRehearsal
   ```

   ```powershell
   # TEST: DELETES A DATABASE. The name must contain "Rehearsal".
   az sql db delete -g <rg> -s <sql-server> -n SheetMusicContextRehearsal-pre514
   ```

8. Keep `main` frozen until production is done. If something must be merged,
   rehearse again.

## 4. Production

**Open a new PowerShell window**, and run the setup block in section 1. Log the
time of every step in section 9.

| Step | Action | Who | Go from |
|------|--------|-----|---------|
| P1 | Freeze | Operator | - |
| P2 | Record the current state | Operator | - |
| P3 | Prechecks | Operator | - |
| P4 | Backup | Operator | - |
| P5 | Merge #616 and approve the deployment | Operator | **Reviewer** |
| P6 | Migration | Workflow | - |
| P7 | New version | Workflow | - |
| P8 | Verify the data | Operator, SBB Admin | - |
| P9 | Rebuild the index | SBB Admin | - |
| P10 | Smoke tests | SBB Admin, testers | - |
| P11 | **Point of no return:** lift the freeze | Operator | **Reviewer** |
| P12 | Copy the note files | Operator | - |
| P13 | Grant PlatformAdmin | Operator | **Reviewer** |

### P1. [PROD] Freeze

- **Do:** ask everyone with the roles Admin, Noteansvarlig or Prosjektleder to
  make no changes, especially **no role changes**. Members can keep reading.
- **Expect:** everyone confirms.
- **If it fails:** postpone.

### P2. [PROD, read-only] Record the current state

- **Do:**

  ```powershell
  # PROD, read-only
  az containerapp show -n sheetmusic-api -g <rg> --query "properties.template.containers[0].{image:image, cpu:resources.cpu, memory:resources.memory}"
  az containerapp revision list -n sheetmusic-api -g <rg> --query "[?properties.active].{name:name, created:properties.createdTime}" -o table
  ```

  Check that the registry still has the image:

  ```powershell
  # PROD, read-only
  $oldImage = az containerapp show -n sheetmusic-api -g <rg> --query "properties.template.containers[0].image" -o tsv
  $registry, $repository = $oldImage -split '\.azurecr\.io/', 2
  az acr repository show -n $registry --image $repository
  ```

- **Expect:** one active revision, created 21 Nov 2026 (v0.3.7), and details about
  the image from the registry.
- **Verify:** write down the image, CPU, memory and revision name, but **not in
  GitHub**. Rollback needs them. In production, the image must be the one that R13
  was tested with.
- **If it differs:** find out which version it is before you go on (O2, O3). If CPU
  and memory are not 0.5 and 1Gi, change them in R13 and 7A.
- **If the registry doesn't have the image:** stop. There is no app rollback.

### P3. [PROD, read-only] Prechecks

- **Do:** set these, then run the query command in section 5:

  ```powershell
  # PROD, read-only
  $step = 'P3'; $db = 'SheetMusicContext'; $queries = 'q0', 'q494', 'users'
  ```

- **Expect:** in `q494` ([#494 runbook](494-duplicate-cleanup.md)), 0 for every key
  in section 1.1. In Q0, no unmapped roles and no names that are too long. The file
  `P3-SheetMusicContext-users.txt` has all user ids. P8 needs it.
- **Keep the results internal.** Never put the user ids in GitHub.
- **If it fails:** stop and lift the freeze. The migration would fail on the same
  data.

### P4. [PROD] Backup

- **Do:** note the UTC time. Copy the database. The copy stays after the 7 days of
  point-in-time restore have passed:

  ```powershell
  # PROD
  az sql db copy -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContext-pre514
  az sql db show -g <rg> -s <sql-server> -n SheetMusicContext-pre514 --query "{status:status, sku:sku.name}"
  ```

  Copy the files:

  ```powershell
  # PROD
  az storage container create --account-name <storage> --name sheet-music-pre514 --auth-mode login
  azcopy copy "$blob/sheet-music/*" "$blob/sheet-music-pre514" --recursive
  ```

- **Verify the files:**

  ```powershell
  # PROD, read-only
  if (Test-SameBlobs 'sheet-music' 'sheet-music-pre514') { 'OK' } else { 'STOP: the backup is not complete.' }
  ```

- **Verify the database:** the copy is `Online`. Set these, run the query command
  in section 5, and compare Q0 with P3. Only `RefreshTokens` may differ:

  ```powershell
  # PROD, read-only: the backup
  $step = 'P4'; $db = 'SheetMusicContext-pre514'; $queries = 'q0'
  ```

- **If it fails:** don't continue without both backups. If someone changed their
  profile picture meanwhile, run the file copy again.

### P5. [PROD] Merge the release

- [ ] The go/no-go checklist is complete
- [ ] **Marsalis (reviewer) has given the go**, in the run log
- [ ] The `prod` environment has a required reviewer (*Do this first*)

- **Do:**
  1. Merge #616. That gives release `v1.0.0` and two *Build and Deploy* runs: one
     for the push, which deploys Test, and one for the release, which waits for
     approval.
  2. Wait until the Test run is green. If it fails, don't approve production.
  3. Approve the deployment to `prod`.
- **Verify:** note the run id. Rollback needs it:

  ```powershell
  # PROD, read-only
  gh run list --workflow deploy.yml --event release --limit 1
  ```

  The title must be `v1.0.0`. If it shows `v0.3.8`, wait and run it again.

- **If it fails:** if there is no release, check the *Release Please* run.
  Production is unchanged.

### P6. [PROD] Migration

- **Expect:** the step *Wait for production migration job to complete* is green.
- **Verify:** all 11 migrations must be there. **Don't trust the green step alone:**
  it reads the first execution in the list, not the one it started. Set these, and
  run the query command in section 5:

  ```powershell
  # PROD, read-only
  $step = 'P6'; $db = 'SheetMusicContext'; $queries = 'q1'
  ```

- **If it fails:** the old version keeps running, and the workflow stops before it
  deploys the app. Each migration is saved separately, so the schema can be
  halfway. Find out how far it got with Q1, and read the error:

  ```powershell
  # PROD, read-only
  az containerapp job execution list -n sheetmusic-api-migrate -g <rg> --query "[].{name:name, status:properties.status, start:properties.startTime}" -o table
  az containerapp job logs show -n sheetmusic-api-migrate -g <rg> --container sheetmusic-api-migrate --execution <execution> --tail 300
  ```

  | Sign | Do |
  |------|----|
  | *Timed out waiting for migration job to complete* | The workflow gives up after 10 minutes, but the job can run for 30. Wait for it to end, check Q1, then re-run. |
  | `MakeTenantColumnsRequired: data must be cleaned up` | The message names the problem. Fix the data with a reviewed script, then re-run. |
  | The same, with `is NULL in ... rows` | The old version added rows after a halfway migration. Run the owner repair below, then re-run. |
  | `roles with no Membership mapping` | Someone has a role the migration doesn't know. Ask Baadsvik. |
  | SQL timeout | Re-run once. If it happens again, roll back. |
  | Anything you can't explain quickly | Roll back (7B) |

  Re-run. Finished migrations are skipped. Approve again if GitHub asks:

  ```powershell
  # PROD
  gh run rerun <run-id from P5> --failed
  ```

**Owner repair**, only for `is NULL in ... rows`. The updates are the ones in
`20261221100102_AddTenantOwnershipColumns`. Save as `p6.sql`:

```sql
-- PROD: WRITE. The reviewer reads it first. Change ROLLBACK to COMMIT only when the last row is all zeros.
IF DB_NAME() <> N'SheetMusicContext' THROW 50514, 'Wrong database.', 1;
SELECT DB_NAME(), SYSUTCDATETIME();
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE dbo.SheetMusicSets SET OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE OrganizationId IS NULL;
UPDATE dbo.MusicParts     SET OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE OrganizationId IS NULL;
UPDATE dbo.Categories     SET OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f' WHERE OrganizationId IS NULL;
UPDATE dbo.Projects       SET BandId = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' WHERE BandId IS NULL;
UPDATE dbo.Musicians      SET BandId = 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' WHERE BandId IS NULL;
SELECT (SELECT COUNT(*) FROM dbo.SheetMusicSets WHERE OrganizationId IS NULL) AS sets_without_owner,
       (SELECT COUNT(*) FROM dbo.MusicParts     WHERE OrganizationId IS NULL) AS parts_without_owner,
       (SELECT COUNT(*) FROM dbo.Categories     WHERE OrganizationId IS NULL) AS categories_without_owner,
       (SELECT COUNT(*) FROM dbo.Projects       WHERE BandId IS NULL)         AS projects_without_owner,
       (SELECT COUNT(*) FROM dbo.Musicians      WHERE BandId IS NULL)         AS musicians_without_owner;
ROLLBACK TRANSACTION;
```

`-I` is required. Without it, the updates fail with error 1934:

```powershell
# PROD: WRITE
sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContext -i p6.sql
```

### P7. [PROD] New version

- **Expect:** the step *Deploy production infrastructure and new image* is green.
- **Verify:** `GET <api-prod>/alive` returns 200. The first block in P2 shows a new
  revision and a new image.
- **If that step fails:** the old version is now running on the new schema: people
  can read, but not add archive data. Re-run the failed job once (P6). If that
  doesn't help, roll back (7B).
- **If only the last step fails**, *Deploy production audit purge job...*, the run is
  red, but the new version is running. Don't roll back. Go on, and fix it later.

### P8. [PROD] Verify the data

- **Do:** set these, then run the query command in section 5. Compare Q0 with P3:

  ```powershell
  # PROD, read-only
  $step = 'P8'; $db = 'SheetMusicContext'; $usersBefore = 'P3-SheetMusicContext-users.txt'
  $queries = 'q0', 'q2', 'q3', 'q3b', 'q3c', 'q4', 'q5', 'q6', 'q7'
  ```

- **Expect:** the results listed with each query. **Q3b and Q3c must have no rows**,
  except new registrations.
- **If Q3, Q3b or Q3c shows a difference:** do the role repair below **before** P10.
  A role that was removed in the window is still active.
- **If anything else fails:** stop, find the cause, or roll back (7B).

Q5 also answers the [#677 runbook](677-cross-organization-set-parts.md): with one
organization the counts must be 0, and there is nothing to repair.

**Role repair**

1. Sort the rows from Q3b and Q3c. People can register while you work, and their
   memberships are correct:

   ```powershell
   # TEST or PROD, read-only: uses the result files from the step you came from
   $ids = @(@(Get-Content $usersBefore) -match '^[0-9A-Fa-f-]{36}$')
   if ($ids.Count -eq 0) { 'STOP: no user ids in the file from before the migration.' } else {
       Get-Content "$step-$db-q3b.txt", "$step-$db-q3c.txt" | Where-Object { $_ -match '^[0-9A-Fa-f-]{36}\|' } | ForEach-Object {
           $id, $role = $_.Split('|')[0, 1]
           if ($ids -notcontains $id -and $role -eq 'Musikant') { "new registration, leave it: $_" } else { "CHECK: $_" }
       }
   }
   ```

2. Leave the lines with `new registration, leave it`.
3. For each `CHECK` line, ask the SBB Admin what the person should have. **Don't
   remove anything before the SBB Admin has confirmed it.**
4. The SBB Admin logs in, and then runs only the call that is needed:

   ```powershell
   # PROD
   $api = '<api-prod>'
   $login = Invoke-RestMethod "$api/token" -Method Post -Headers @{ 'x-api-version' = '2.0' } -Body @{ grant_type = 'basic'; username = '<e-mail>'; password = (Read-Host 'Password' -MaskInput) }
   $headers = @{ Authorization = "Bearer $($login.access_token)"; 'x-api-version' = '2.0' }
   $user = '<user id>'
   ```

   The call must say where the role applies, or it returns 400. **Musikant and
   Prosjektleder** belong to a band. This is band SBB:

   ```powershell
   # PROD: ADD a band role
   Invoke-RestMethod "$api/users/$user/roles" -Method Put -Headers $headers -ContentType 'application/json' -Body '{ "roleName": "Prosjektleder", "bandId": "fab2a057-9d8e-4cd6-9f06-f57e999d8f4b" }'
   ```

   ```powershell
   # PROD: REMOVE a band role
   Invoke-RestMethod "$api/users/$user/roles/Prosjektleder?bandId=fab2a057-9d8e-4cd6-9f06-f57e999d8f4b" -Method Delete -Headers $headers
   ```

   **Arkivleser, Noteansvarlig and Admin** belong to the organization:

   ```powershell
   # PROD: ADD an organization role
   Invoke-RestMethod "$api/users/$user/roles" -Method Put -Headers $headers -ContentType 'application/json' -Body '{ "roleName": "Arkivleser", "organizationId": "08a9fb01-84fc-4e10-a95c-d352a9ff7a6f" }'
   ```

   ```powershell
   # PROD: REMOVE an organization role
   Invoke-RestMethod "$api/users/$user/roles/Arkivleser?organizationId=08a9fb01-84fc-4e10-a95c-d352a9ff7a6f" -Method Delete -Headers $headers
   ```

   No error means that it worked. To remove a role in SBB Ung (Q3c), use
   `682fc5b7-dd9c-4c35-8ad7-b2b46d387e77` as the band.

5. **A role at the wrong level** (Q3c), such as Prosjektleder without a band or
   Admin with a band, can't be removed with the API: it returns 400. If the person
   should have the role, add it at the right level first (step 4). Then save this
   as `p8.sql`, with the `MembershipId` from Q3c:

   ```sql
   -- PROD: WRITE. The reviewer reads it first. Change ROLLBACK to COMMIT only when the right row is shown and rows_removed is 1.
   IF DB_NAME() <> N'SheetMusicContext' THROW 50514, 'Wrong database.', 1;
   SELECT DB_NAME(), SYSUTCDATETIME();
   SET XACT_ABORT ON;
   DECLARE @MembershipId uniqueidentifier = '<membership id>';
   BEGIN TRANSACTION;
   SELECT Id, UserId, Role, OrganizationId, BandId FROM dbo.Memberships WHERE Id = @MembershipId;
   DELETE FROM dbo.Memberships WHERE Id = @MembershipId;
   SELECT @@ROWCOUNT AS rows_removed;
   ROLLBACK TRANSACTION;
   ```

   ```powershell
   # PROD: WRITE
   sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContext -i p8.sql
   ```

6. Run Q3, Q3b and Q3c again. Only new registrations may be left.

### P9. [PROD] Rebuild the search index

- **Do:** follow steps 2-4 in the [search runbook](511-part-search-reindex.md) on
  `<api-prod>`. Only SBB has parts, so one `POST <api-prod>/parts/index` is enough.
- **Expect:** 204. Until then, near-match search returns 500. Uploads still work.
- **If it fails:** check the API log and the search roles. The rest of the
  application works, so this alone is not a reason to roll back.

### P10. [PROD] Smoke tests

- **Do:** the smoke tests in section 5 on `<api-prod>`, with real users. At least
  one of them must use a browser that was **already logged in** before the release.
- **Expect:** everyone sees what they saw before, without logging in again.
- **If it fails:** for wrong access, or access to too much, roll back (7B). For a
  small fault, the reviewer decides.

### P11. [PROD] Point of no return: lift the freeze

Before this step, a restore loses almost nothing: only new registrations, and what
members have changed on their own accounts since P4.

**After this step, a restore deletes everything people have added since P4.** From
here on, the normal answer to a fault is to fix it and release again.

- [ ] P6-P10 are OK
- [ ] **Marsalis (reviewer) has given the go**, in the run log

- **Do:** tell people that they can work as normal.

### P12. [PROD] Copy the note files

- **Do:** set these, then do section 6:

  ```powershell
  # PROD
  $job = 'sheetmusic-api-migrate'; $container = 'sheet-music'
  ```

- **Expect:** `failed=0`, and `missing` is 0 or explained.
- **If it fails:** nobody is affected, because reads fall back to the old path.
  Fix and run again. The job never overwrites or deletes the original files.

### P13. [PROD] Grant PlatformAdmin

There is no API for this. The role gives no access to sheet music. It is needed to
create organizations. The role row is added by the migrations, so don't do this
earlier.

- [ ] **Marsalis (reviewer) has checked the user id and the script, and given the
  go**, in the run log (without the user id)

- **Do:** save as `p13.sql`:

  ```sql
  IF DB_NAME() <> N'SheetMusicContext' THROW 50514, 'Wrong database.', 1;
  -- WRITE. Change ROLLBACK to COMMIT only when rows_added is 1 and the right user is shown.
  SELECT DB_NAME(), SYSUTCDATETIME();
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

  ```powershell
  # PROD: WRITE
  sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContext -i p13.sql
  ```

- **Verify:** as that user, `GET <api-prod>/users/without-memberships` returns 200.
  As another user it returns 403.
- **If it fails:** remove the row again. Save as `p13-undo.sql`:

  ```sql
  IF DB_NAME() <> N'SheetMusicContext' THROW 50514, 'Wrong database.', 1;
  SELECT DB_NAME(), SYSUTCDATETIME();
  DELETE ur FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
  WHERE ur.UserId = '<user id>' AND r.NormalizedName = N'PLATFORMADMIN';
  SELECT @@ROWCOUNT AS rows_removed;
  ```

  ```powershell
  # PROD: WRITE
  sqlcmd -S <sql-server>.database.windows.net -G -I -b -W -s "|" -f 65001 -d SheetMusicContext -i p13-undo.sql
  ```

Don't create other organizations yet; see section 7.

## 5. Verification

### The query command

All queries here are read-only. The step you came from sets `$step`, `$db` and
`$queries`:

| Step | `$db` |
|------|-------|
| R4 | `SheetMusicContextRehearsal` |
| R7, R9, R13 | `SheetMusicContextTest` |
| P3, P6, P8, 7B | `SheetMusicContext` |
| P4 | `SheetMusicContext-pre514` |

```powershell
# TEST or PROD, read-only: uses $db from the step you came from
if ($step -and $db -and $queries) {
    foreach ($q in $queries) {
        sqlcmd -S <sql-server>.database.windows.net -d $db -G -I -b -W -s "|" -f 65001 -i "$q.sql" -o "$step-$db-$q.txt"
        if ($LASTEXITCODE) { "FAILED: $q" } else { "OK: $step-$db-$q.txt" }
    }
} else { 'STOP: set $step, $db and $queries first.' }
```

**Every result starts with the database name and the UTC time. Check that it is the
database you meant.** Don't paste user ids into GitHub.

### Users before the migration (`users.sql`)

For the role repair in P8. Internal only.

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
SELECT Id FROM dbo.AspNetUsers ORDER BY Id;
```

### Q0. Before and after: row counts and prechecks (`q0.sql`)

Works on the old and the new schema.

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q1. Migrations (`q1.sql`)

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q2. Owners (`q2.sql`)

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q3. Memberships against the old roles (`q3.sql`)

Uses the mapping from the migration and `RoleMembershipMapping`: Musikant and
Prosjektleder belong to the band SBB; Arkivleser, Noteansvarlig and Admin belong
to the whole organization.

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

**Q3b. Who differs** (`q3b.sql`):

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
WITH map AS (
    SELECT * FROM (VALUES
        (N'MUSIKANT',      N'Musikant',      CAST('fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' AS uniqueidentifier)),
        (N'PROSJEKTLEDER', N'Prosjektleder', 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
        (N'ARKIVLESER',    N'Arkivleser',    NULL),
        (N'NOTEANSVARLIG', N'Noteansvarlig', NULL),
        (N'ADMIN',         N'Admin',         NULL)) v (NormalizedName, Role, BandId))
SELECT ur.UserId, map.Role, 'role added in the window' AS problem,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.Memberships x WHERE x.UserId = ur.UserId)
            THEN 'check, then add the role with the API' ELSE 'none: works through the fallback' END AS action
FROM dbo.AspNetUserRoles ur
JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
JOIN map ON map.NormalizedName = r.NormalizedName
WHERE NOT EXISTS (SELECT 1 FROM dbo.Memberships m
                  WHERE m.UserId = ur.UserId AND m.Role = map.Role
                    AND m.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
                    AND (m.BandId = map.BandId OR (m.BandId IS NULL AND map.BandId IS NULL)))
UNION ALL
SELECT m.UserId, m.Role, 'new registration, or role removed in the window and still active', 'check, then remove the role with the API'
FROM dbo.Memberships m
JOIN map ON map.Role = m.Role AND (m.BandId = map.BandId OR (m.BandId IS NULL AND map.BandId IS NULL))
WHERE m.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
  AND NOT EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
                  WHERE ur.UserId = m.UserId AND r.NormalizedName = map.NormalizedName);
```

Expected: no rows, except new registrations.

**Q3c. Memberships that don't fit the mapping** (`q3c.sql`). Q3 and Q3b only look
where a role should be. This finds every other membership, such as Prosjektleder
for the whole organization, Musikant in SBB Ung, or Admin in one band:

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
WITH map AS (
    SELECT * FROM (VALUES
        (N'Musikant',      CAST('fab2a057-9d8e-4cd6-9f06-f57e999d8f4b' AS uniqueidentifier)),
        (N'Prosjektleder', 'fab2a057-9d8e-4cd6-9f06-f57e999d8f4b'),
        (N'Arkivleser',    NULL),
        (N'Noteansvarlig', NULL),
        (N'Admin',         NULL)) v (Role, BandId))
SELECT m.UserId, m.Role, m.OrganizationId, m.BandId, b.Name AS band, m.Id AS MembershipId
FROM dbo.Memberships m
LEFT JOIN dbo.Bands b ON b.Id = m.BandId
WHERE NOT EXISTS (SELECT 1 FROM map
                  WHERE map.Role = m.Role
                    AND m.OrganizationId = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
                    AND (map.BandId = m.BandId OR (map.BandId IS NULL AND m.BandId IS NULL)))
ORDER BY m.UserId, m.Role;
```

Expected at P8: **0 rows**, except new registrations in SBB Ung, which is open for
registration. After SBB Ung has started (appendix A), its members are listed here.
That is correct.

### Q4. Organizations and bands (`q4.sql`)

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q5. Links across organizations (`q5.sql`)

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q6. Unique indexes (`q6.sql`)

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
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

### Q7. Scores (`q7.sql`)

`IsScore` gives every member access to the part. The old version used the name
`Partitur` for this, so the two must match:

```sql
SELECT DB_NAME(), SYSUTCDATETIME();
SELECT COUNT(CASE WHEN IsScore = 1 THEN 1 END) AS scores,
       COUNT(CASE WHEN IsScore = 1 AND Name <> N'Partitur' THEN 1 END) AS too_much_access,
       COUNT(CASE WHEN IsScore = 0 AND Name = N'Partitur' THEN 1 END) AS too_little_access
FROM dbo.MusicParts;

SELECT Name, IsScore FROM dbo.MusicParts
WHERE IsScore = 1 OR Name LIKE N'%partitur%' OR Name LIKE N'%score%'
ORDER BY IsScore DESC, Name;
```

Expected: `scores` is 1, or 0 if there is no part named `Partitur`. The last two
columns are 0. If not, stop: members see too much or too little. Parts with a
similar name and `IsScore` = 0 were closed before too, so leave them.

### Smoke tests

Run them on `<api-test>` in R12 and on `<api-prod>` in P10. "Sets" means
`GET /sheetmusic/sets`.

| Who | Must work | Must be refused |
|-----|-----------|-----------------|
| Not logged in | `GET /alive`, `GET /organizations/by-slug/sbb` | Sets: 401 |
| Musikant | Log in, `GET /users/me` shows SBB with role Musikant, sets in active projects, own part as PDF | `POST /sheetmusic/sets`: 403, `GET /users`: 403, `GET /parts`: 403 |
| Prosjektleder | Create and delete a project (`POST`, `DELETE /projects`) | `POST /sheetmusic/sets`: 403 |
| Arkivleser | All sets, any PDF, zip | `POST /sheetmusic/sets`: 403 |
| Noteansvarlig | Create a set, upload a PDF, open it, delete the set | `GET /users`: 403 |
| Admin | `GET /users`, `GET /musicians`, near-match search after the rebuild, `GET /organizations/08a9fb01-84fc-4e10-a95c-d352a9ff7a6f/audit-events` | `GET /users/without-memberships`: 403, `GET /platform/audit-events`: 403 |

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
| B. Own job in the AppHost, with `AddApiJob(..., "--copy-note-blobs")`, plus a deploy step | Code and workflow change, review, and a new rehearsal |

Option A only changes one execution, not the job. `VERIFY:` on Test (R11) before
production.

**R11 and P12 set `$job` and `$container`. Check them before you start:**

| Step | `$job` | `$container` |
|------|--------|--------------|
| R11, Test | `sheetmusic-api-test-migrate` | `sheet-music-test` |
| P12, production | `sheetmusic-api-migrate` | `sheet-music` |

1. Make the job file. It holds the settings of **one** environment, so always make
   a new one:

   ```powershell
   # TEST or PROD, read-only: uses $job and $container
   if ($job -and $container) {
       $yaml = az containerapp job show -n $job -g <rg> --query properties.template -o yaml
       $yaml -replace '--migrate', '--copy-note-blobs' | Set-Content "$job.yaml"
       Select-String -Path "$job.yaml" -Pattern '--copy-note-blobs', "value: $container`$" | ForEach-Object Line
   } else { 'STOP: set $job and $container first.' }
   ```

   Expected: two lines, one with `--copy-note-blobs` and one with
   `value: <the container>`. **If one is missing, stop:** the file is wrong, or for
   the other environment.

2. Start it:

   ```powershell
   # TEST or PROD: uses $job
   $execution = az containerapp job start -n $job -g <rg> --yaml "$job.yaml" --query name -o tsv
   ```

3. Repeat the first command until it says `Succeeded` or `Failed`. Then read the
   log:

   ```powershell
   # TEST or PROD, read-only: uses $job
   az containerapp job execution show -n $job -g <rg> --job-execution-name $execution --query properties.status -o tsv
   az containerapp job logs show -n $job -g <rg> --container $job --execution $execution --tail 300
   ```

4. Delete the file: `Remove-Item "$job.yaml"`

Expected: `Succeeded`, and a last line like
`Note blob copy: copied=1234 skipped=0 failed=0`.

- `failed` above 0: the job ends as `Failed`. Read the log, and run it again.
- `skipped`: the target exists already, or the log says
  `Skipping {Blob}: set {SetId} is missing` (a file without a set).
- The job is stopped after 30 minutes. Run it again; it continues where it was.

Count the files:

```powershell
# TEST or PROD, read-only: uses $container
$org = '08a9fb01-84fc-4e10-a95c-d352a9ff7a6f'
$guid = '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}'
$names = @(Get-Blobs $container | ForEach-Object name)
$old = [Collections.Generic.HashSet[string]]::new([string[]]@($names -match "^$guid/$guid\.pdf$"))
$new = [Collections.Generic.HashSet[string]]::new([string[]]@($names -match "^$org/$guid/$guid\.pdf$"))
$missing = @($old | Where-Object { -not $new.Contains("$org/$_") })
$onlyNew = @($new | Where-Object { -not $old.Contains($_.Substring($org.Length + 1)) })
"${container}: old=$($old.Count) new=$($new.Count) missing=$($missing.Count) onlyNew=$($onlyNew.Count)"
```

Expected: `missing` is 0, or equals the number of `set ... is missing` lines in the
log. `onlyNew` is 0, because the new version writes to both paths.

## 7. Rollback

**All commands in this section are for production.** The rehearsal has its own, in
R13.

**Before P11:** roll back the database and the app (7B, which includes 7A).
**After P11:** fix and release again. Restore only if data is being damaged, since
it deletes everything added since P4.

| Failed at | Production is now | Do |
|-----------|-------------------|----|
| P1-P4 | Unchanged | Lift the freeze |
| P5 | Unchanged | Fix the release |
| P6, before any migration (Q1 is empty) | Unchanged | Steps 2 and 3 in 7B, then lift the freeze |
| P6, halfway or finished | Old version, new schema | Fix and re-run, or 7B |
| P7 | Old version, new schema | Re-run, or 7B |
| P8, P10 | New version | 7B |
| P9 | New version, no near-match search | Fix. No rollback. |
| P12 | New version, files read from the old path | Run again. No rollback. |
| P13 | New version | Remove the role row |

**Can we roll back only the app?** Only as a short emergency measure. People can
read, but can't create sets, parts, categories, projects or some musicians (see
section 1). It also has no organization filter: **if a second organization exists,
everyone sees its data.** So don't create other organizations until you are sure
that you won't roll back.

Don't use the migrations' `Down` methods. They have not been tested on real data.

### 7A. [PROD] App back to v0.3.7

Use the image from P2. CPU and memory go back to what v0.3.7 had:

```powershell
# PROD
az containerapp update -n sheetmusic-api -g <rg> --image <image from P2> --cpu 0.5 --memory 1.0Gi
```

Then restart, so that no connections to the renamed database are left. Do this even
if the old version was running all the time:

```powershell
# PROD: restart
$revision = az containerapp show -n sheetmusic-api -g <rg> --query properties.latestRevisionName -o tsv
az containerapp revision restart -n sheetmusic-api -g <rg> --revision $revision
```

Check that `GET <api-prod>/alive` returns 200, the image is the one from P2 (first
block there), and login works.

**Not v0.3.8** (O3), and don't re-run its workflow.

### 7B. [PROD] Database back to before the migration

**Do the steps in order.** A migration job that is still running, or trying again,
connects by database name. After the swap, it would migrate the only backup.

1. Tell people that the application is unavailable.

2. Stop the deployment. If the run is already finished, the command gives an
   error. Go on only if the message says that the run is already completed. For any
   other error, stop and fix it.

   ```powershell
   # PROD
   gh run cancel <run-id from P5>
   ```

3. Find what is still running. Cancelling the workflow doesn't stop jobs or
   deployments in Azure:

   ```powershell
   # PROD, read-only
   gh run list --workflow deploy.yml --event release --limit 1
   az containerapp job execution list -n sheetmusic-api-migrate -g <rg> --query "[?properties.status!='Succeeded' && properties.status!='Failed' && properties.status!='Stopped'].{name:name, status:properties.status}" -o table
   az deployment group list -g <rg> --query "[?properties.provisioningState=='Running' || properties.provisioningState=='Accepted'].name" -o tsv
   ```

   Stop every job execution in the list. A migration that is stopped halfway is
   undone by the database:

   ```powershell
   # PROD
   az containerapp job stop -n sheetmusic-api-migrate -g <rg> --job-execution-name <execution>
   ```

   Wait for the deployments to finish, since one of them could put the new version
   back. Repeat the first block. **Continue only when the run is `completed` and
   both lists are empty.**

4. Swap the names. Keep the migrated database:

   ```powershell
   # PROD
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext --new-name SheetMusicContext-failed514
   ```

   If this fails, nothing has changed. Try again, or stop here.

   ```powershell
   # PROD
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext-pre514 --new-name SheetMusicContext
   ```

   **If this one fails, production has no database.** Put the migrated one back at
   once, and restart the app (second block in 7A). Find the cause before you try
   again:

   ```powershell
   # PROD: only if the second rename failed
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext-failed514 --new-name SheetMusicContext
   ```

5. Do 7A, both commands.

6. Set these, and run the query command in section 5. Q1 must have no rows, and Q0
   must match P3. Then log in, and open a set and a PDF:

   ```powershell
   # PROD, read-only
   $step = '7B'; $db = 'SheetMusicContext'; $queries = 'q0', 'q1'
   ```

   If Q1 has rows, a job has migrated the backup. Keep the freeze, and ask
   Baadsvik. The way back is then a point-in-time restore from before P5
   (section 2).

7. **The backup is now the production database, so there is no backup left.** Make
   a new one at once:

   ```powershell
   # PROD
   az sql db copy -g <rg> -s <sql-server> -n SheetMusicContext --dest-name SheetMusicContext-rollback514
   az sql db show -g <rg> -s <sql-server> -n SheetMusicContext-rollback514 --query status -o tsv
   ```

   **Don't re-run the release workflow.** It would migrate again. Do 7E first.

8. Lift the freeze.

`sheetmusic-api-audit-purge` may now fail every night, because the old schema has no
`AuditEvents`. That is harmless: it only deletes audit events and never migrates.

**Lost:** everything saved after P4, including new users, password changes and
sessions. Those users must log in again. If this happens after P11, get a list from
`SheetMusicContext-failed514` of what must be entered again.

### 7C. [PROD] Files

Usually nothing to do. The new version also writes to the old path, and the copy job
never deletes. If a file was deleted after go-live and the database was restored,
copy that file from `sheet-music-pre514`.

### 7D. [PROD] Search index

Nothing to do. The old version ignores the new field. It deletes and rebuilds the
whole index when someone edits a part. See the search runbook.

### 7E. [PROD] Before the next attempt

1. **Free the database name.** Otherwise, the first rename in a new rollback fails:

   ```powershell
   # PROD
   az sql db rename -g <rg> -s <sql-server> -n SheetMusicContext-failed514 --new-name SheetMusicContext-failed514-1
   ```

2. **Use a new container for the file backup.** In P4, replace `sheet-music-pre514`
   with `sheet-music-pre514-2`, or old and new files are mixed.

3. **Delete outdated note files**, if P12 had run or files were uploaded in the new
   version. The old version only changes files at the old path. If a file was
   replaced while the old version ran, **the new version would show the outdated
   copy**, and the copy job doesn't correct it: it only logs
   `already exists with different content (newer upload?); left untouched`. This was
   confirmed in a local test.

   Do this while the old version is running. Set `$container = 'sheet-music'`, and
   run the count block at the end of section 6. **Stop if `onlyNew` is not 0:** those
   files have no other copy.

   List what would be deleted. The command only takes `.pdf` files under the
   organization. Logos are `.png`, `.jpg` or `.webp`, so they stay:

   ```powershell
   # PROD, read-only: only a list, because of --dry-run
   azcopy remove "$blob/sheet-music/08a9fb01-84fc-4e10-a95c-d352a9ff7a6f" --recursive --include-pattern "*.pdf" --exclude-path "logo" --dry-run
   ```

   The reviewer checks the list:

   - The number of lines that start with `DRYRUN` equals `new` in the count.
   - Every line ends with
     `/sheet-music/08a9fb01-84fc-4e10-a95c-d352a9ff7a6f/{setId}/{partId}.pdf`.
   - No line contains `/logo/`.

   After the reviewer's go:

   ```powershell
   # PROD: DELETES FILES. The same command, without --dry-run.
   azcopy remove "$blob/sheet-music/08a9fb01-84fc-4e10-a95c-d352a9ff7a6f" --recursive --include-pattern "*.pdf" --exclude-path "logo"
   ```

   Run the count block again. `new` must be 0, and `old` the same as before.

4. Run the rollout again from P1. P4 makes a new `SheetMusicContext-pre514`, and P12
   copies the files again.

## 8. After go-live

### [PROD, read-only] Monitoring

Check these every day in the first week, then weekly until #515. Log Analytics, for
production:

```kusto
// PROD, read-only
ContainerAppConsoleLogs_CL
| where TimeGenerated > ago(1d) and ContainerAppName_s == "sheetmusic-api"
| where Log_s has_any ("Note blob served from legacy path", "but no Membership rows",
    "with no Membership mapping", "Failed to update the part index",
    "Unhandled error occured", "Failed to write", "Failed to record a refused request")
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
| `Failed to write {Outcome} audit event {Action}`, `Failed to record a refused request` | The audit log lacks an event. The request itself was handled. | Investigate |

A user who has some memberships but lacks one gets **no** log line. Only Q3 finds
those.

Also watch memory and restarts for `sheetmusic-api`. The container is smaller than
before.

## 9. Logs

### Times from the rehearsal

Use these to plan the window. Don't guess.

| What | Start | End | Duration |
|------|-------|-----|----------|
| Restore the database (R2) | | | |
| Copy the database (R4) | | | |
| Copy the blobs (R5) | | | |
| Migration job (R8) | | | |
| Verification Q0-Q7 (R9) | | | |
| Index rebuild (R10) | | | |
| Note file copy (R11) | | | |
| Smoke tests (R12) | | | |
| Database rollback (R13, step 3) | | | |
| App rollback (R13, step 4) | | | |

### File counts (R5)

R14 deletes files, and needs these numbers.

| Container | Files | Bytes |
|-----------|-------|-------|
| `sheet-music-test-original` | | |

### Run log

No names, e-mail addresses or user ids here, since the repository is public.

| Step | Environment | Commit | Start (UTC) | End (UTC) | Result | Done by role |
|------|-------------|--------|-------------|-----------|--------|--------------|
| R0-R14 | Test | | | | | |
| Go for production from Marsalis, after the rehearsal | Production | | | | | |
| P1 Freeze | Production | | | | | |
| P2 Current state (keep the image name internal) | Production | | | | | |
| P3 Prechecks | Production | | | | | |
| P4 Backup | Production | | | | | |
| P5 Go from Marsalis, merge #616 | Production | | | | | |
| P6 Migration | Production | | | | | |
| P7 New version | Production | | | | | |
| P8 Verify the data | Production | | | | | |
| P9 Index rebuild | Production | | | | | |
| P10 Smoke tests | Production | | | | | |
| P11 Go from Marsalis, freeze lifted | Production | | | | | |
| P12 Note file copy | Production | | | | | |
| P13 Go from Marsalis, PlatformAdmin | Production | | | | | |

## Appendix A. [PROD] SBB Ung

Do this after P11. The band exists already. An SBB Admin does it on
`<api-prod>`, with the band id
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

## Appendix B. [PROD] Before #515

#515 comes one release later. Until then, keep:

- Rows in `AspNetUserRoles`
- Files at `{setId}/{partId}.pdf`
- The role fallback, the blob fallback and the writing to both paths
- `SheetMusicContext-pre514` and `sheet-music-pre514`

#515 can start when:

- [ ] P12 is done, with `missing` = 0 or explained
- [ ] Neither fallback line has been logged for a period the reviewer accepts, and logging has worked throughout
- [ ] No user has old roles without memberships. Save as `q515.sql`, set `$step = '515'; $db = 'SheetMusicContext'; $queries = 'q515'`, and run the query command in section 5. Expected: 0

  ```sql
  SELECT DB_NAME(), SYSUTCDATETIME();
  SELECT COUNT(DISTINCT ur.UserId) AS users_on_role_fallback
  FROM dbo.AspNetUserRoles ur
  JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
  WHERE r.NormalizedName <> N'PLATFORMADMIN'
    AND NOT EXISTS (SELECT 1 FROM dbo.Memberships m WHERE m.UserId = ur.UserId);
  ```

After #515, going back to a version before 1.0.0 is no longer possible without
copying the files back.

# Duplicate cleanup before the per-organization unique indexes (#494)

This runbook finds and resolves data that would make the #495 migration fail.
#495 adds these unique indexes:

| Key | Table | Columns | Notes |
|-----|-------|---------|-------|
| K1 | `SheetMusicSets` | `(OrganizationId, ArchiveNumber)` | `ArchiveNumber` is `int NOT NULL` |
| K2 | `MusicParts` | `(OrganizationId, Name)` | `Name` is `nvarchar(max) NOT NULL` today |
| K3 | `Categories` | `(OrganizationId, Name)` | `Name` is `nvarchar(max) NULL` today |
| K4 | `Musicians` | `(BandId, ApplicationUserId)` | replaces the unique filtered index `IX_Musicians_ApplicationUserId` |

No business column has a unique index today (except K4's predecessor), so
duplicates are possible. All existing rows belong to one organization and one
band, so the per-organization keys are effectively global. (On a migrated
database #492 backfills `OrganizationId`/`BandId` to SBB; production does not
have these columns yet.)

- Queries: [`scripts/data-quality/494-find-duplicate-unique-keys.sql`](../../scripts/data-quality/494-find-duplicate-unique-keys.sql) (read-only).
- Referenced from: #495 (migration) and the production runbook #514.
  #495 must not be deployed until step 4 below reports zero for all keys.

### Schema baseline

Production deploys only from GitHub releases. The latest release, v0.3.8, ends
at migration `20260821081759_AddAlwaysDisplayToMusicPart`. These later
migrations are **not** applied in production yet:

| Migration | Adds |
|-----------|------|
| `20261221093907_AddOrganizationBandMembership` (#519) | `Organizations`, `Bands`, `Memberships` tables |
| `20261221094308_AddIsScoreToMusicPart` (#520) | `MusicParts.IsScore` |
| `20261221100102_AddTenantOwnershipColumns` (#523) | `OrganizationId` on `SheetMusicSets`/`MusicParts`/`Categories`, `BandId` on `Musicians`/`Projects` |

The detection script and the cleanup templates below only use columns that
exist at v0.3.8, so they run on the production schema as it is today and on a
fully migrated schema. The tenant columns are read only through a
`COL_LENGTH` check plus `sp_executesql` (Section 0.4). Both schemas were
verified with seeded duplicates.

> **Never run anything in this document against production without review.**
> The detection script is read-only. The cleanup templates are written for a
> copy first, default to `ROLLBACK`, and must be reviewed by a second person
> before they are switched to `COMMIT` on production.

## 1. Make a copy of production

Pick one, depending on access:

- **Azure SQL database copy** (preferred, same collation and engine):
  ```sql
  -- run in the master database of the target server
  CREATE DATABASE [sheetmusic-copy-494] AS COPY OF [<server>].[<prod-db>];
  ```
  or Azure portal → SQL database → *Copy*. Delete the copy when #495 is done.
- **BACPAC**: export the production database, import into a local SQL Server or
  LocalDB. Keep the source collation (the import does this by default).

The copy contains personal data (users, musicians). Keep it on an approved
machine/subscription and delete it afterwards.

## 2. Run the detection script

```powershell
sqlcmd -S <server> -d sheetmusic-copy-494 -G -W -s "|" -f 65001 `
  -i scripts/data-quality/494-find-duplicate-unique-keys.sql `
  -o 494-results.txt
```

(`-G` = Microsoft Entra authentication; use `-E` for LocalDB/Windows auth.)
Azure Data Studio / SSMS work as well; run the whole file.

What the sections mean:

| Section | Content | Paste into GitHub? |
|---------|---------|--------------------|
| 0 | Database/column collation, existing unique indexes, latest migration, "one tenant" check | Yes |
| 1.1 | Blocking duplicates per key (groups, rows, rows to resolve) | **Yes** - this is the issue comment |
| 1.2 | NULL/empty/padded values, longest name, archive numbers ≤ 0 | Yes |
| 1.3 | Near-duplicates (accent/leading-space variants) - informational, not blocking | Yes |
| 2.x | Row ids, key values and reference counts per duplicate group | **No** - internal working list |

### How duplicates are defined

The script groups on the raw column, so it uses the **column collation**, which
is exactly what the unique index will enforce. Expected collation is
`SQL_Latin1_General_CP1_CI_AS` (Section 0 prints the real one):

- case differences collide (`Kornett 1` = `kornett 1`);
- trailing spaces are ignored (`Kornett 1` = `Kornett 1  `);
- leading spaces and accents do **not** collide (`Kornett 1` ≠ ` Kornett 1`,
  `Euphonium` ≠ `Euphónium`) - these show up in 1.3 as near-duplicates;
- `NULL` names (K3) and `NULL` `ApplicationUserId` (K4) never collide, because
  EF Core adds `WHERE <column> IS NOT NULL` to unique indexes on nullable
  columns. Empty strings `''` do collide.

These rules were verified on LocalDB with `SQL_Latin1_General_CP1_CI_AS`: the
script's counts matched exactly the rows that made `CREATE UNIQUE INDEX` fail,
and after removing them the indexes were created.

## 3. Resolve each duplicate group

General rules:

- Work through Section 2 group by group (`dup_group`). Always address rows by
  **Guid id**. Archive numbers and names are ambiguous while duplicates exist
  (`GetSet`/`GetMusicPart` resolve a number/name to the *first* match).
- Prefer the API over SQL when blobs are involved. Part PDFs are stored at
  `{SetId}/{MusicPartId}.pdf`, so changing `SheetMusicParts.SetId` or
  `SheetMusicParts.MusicPartId` in SQL **orphans the PDF**. The API endpoints
  named below move or delete the blob together with the row.
- The librarian (Noteansvarlig) decides which row is "right" for K1 and K2.
  Record decisions (group, kept id, removed id) in an internal list, not in the
  GitHub issue.
- Re-run the detection script after each key is done.

### K1 - `SheetMusicSets` with the same `ArchiveNumber`

Compare the sets in a group (title, composer, arranger, `part_files`,
`project_links`). The archive number is printed on the physical folders, so
check the physical archive before changing anything.

**Case A - different pieces, same number** (typing error or the
`MAX(ArchiveNumber) + 1` race in `AddSet`/`CreateSetFromPdf`):
keep the number on the set whose physical folder carries it; give the other
set a new number chosen by the librarian (or the next free number). Use the API:
`PUT sheetmusic/sets/{setGuid}` with the new `archiveNumber` (this endpoint does
not check for duplicates itself, so verify the new number is free first).

**Case B - the same piece registered twice:** choose the survivor (most
`part_files`, then most `project_links`). Then:

1. For each part the loser has and the survivor lacks, download the PDF
   (`GET sheetmusic/sets/{loserGuid}/parts/{partGuid}/pdf`) and upload it to the
   survivor (`POST sheetmusic/sets/{survivorGuid}/parts/{partGuid}/content`).
   If both have the part, the librarian picks the better PDF.
2. Move category and project links with the SQL template below.
3. Delete the loser with `DELETE sheetmusic/sets/{loserGuid}` (deletes its
   remaining rows and its blob folder).

```sql
-- K1 case B: move links from @loser to @survivor. REVIEW BEFORE RUNNING.
SET XACT_ABORT ON;
DECLARE @survivor uniqueidentifier = '<survivor set id>';
DECLARE @loser    uniqueidentifier = '<loser set id>';
BEGIN TRANSACTION;

-- Categories: drop links the survivor already has, move the rest.
DELETE l FROM dbo.SheetMusicCategories l
WHERE l.SheetMusicSetId = @loser
  AND EXISTS (SELECT 1 FROM dbo.SheetMusicCategories s
              WHERE s.SheetMusicSetId = @survivor AND s.CategoryId = l.CategoryId);
UPDATE dbo.SheetMusicCategories SET SheetMusicSetId = @survivor WHERE SheetMusicSetId = @loser;

-- Projects: same pattern.
DELETE l FROM dbo.ProjectSheetMusicSets l
WHERE l.SheetMusicSetId = @loser
  AND EXISTS (SELECT 1 FROM dbo.ProjectSheetMusicSets s
              WHERE s.SheetMusicSetId = @survivor AND s.ProjectId = l.ProjectId);
UPDATE dbo.ProjectSheetMusicSets SET SheetMusicSetId = @survivor WHERE SheetMusicSetId = @loser;

-- Do NOT touch SheetMusicParts here (blobs) - use the API steps above.
SELECT (SELECT COUNT(*) FROM dbo.SheetMusicCategories WHERE SheetMusicSetId = @loser) AS loser_category_links,
       (SELECT COUNT(*) FROM dbo.ProjectSheetMusicSets WHERE SheetMusicSetId = @loser) AS loser_project_links; -- expect 0, 0

ROLLBACK TRANSACTION;  -- change to COMMIT only after review
```

### K2 - `MusicParts` with the same `Name`

Under a case-insensitive collation these are the same instrument part. Choose
the survivor: most `part_files`, then most `musician_links`/`aliases`.
(`IsScore` is not a tie-breaker: production does not have it yet, and its
backfill sets it from `Name = 'Partitur'`, so all rows in a group share it.)
Then for each loser:

1. For each set using the loser (`SELECT SetId FROM dbo.SheetMusicParts WHERE MusicPartId = @loser`):
   `PUT sheetmusic/sets/{setGuid}/parts/{loserGuid}` with
   `{ "partIdentifier": "<survivorGuid>" }`. `ChangePartOnSet` copies the blob
   to the new path, updates the row and deletes the old blob. If it returns
   "part already added", the set has a PDF for both parts: the librarian picks
   one; delete the other with `DELETE sheetmusic/sets/{setGuid}/parts/{partGuid}`
   (and re-run the `PUT` if the loser's PDF was the one kept).
2. Move musician assignments and aliases with the SQL template below.
3. Delete the loser with `DELETE parts/{loserGuid}`. `DeletePart` refuses to
   delete a part that is still in use, which is a useful final check.
4. Ask Hardenberger whether the search index needs a re-index for the affected
   sets.

```sql
-- K2: move musician assignments and aliases from @loser to @survivor. REVIEW BEFORE RUNNING.
SET XACT_ABORT ON;
DECLARE @survivor uniqueidentifier = '<survivor part id>';
DECLARE @loser    uniqueidentifier = '<loser part id>';
BEGIN TRANSACTION;

IF EXISTS (SELECT 1 FROM dbo.SheetMusicParts WHERE MusicPartId = @loser)
    THROW 50001, 'Loser still has part files - move them with the API first (blobs).', 1;

DELETE l FROM dbo.MusicianMusicPart l
WHERE l.MusicPartId = @loser
  AND EXISTS (SELECT 1 FROM dbo.MusicianMusicPart s
              WHERE s.MusicPartId = @survivor AND s.MusicianId = l.MusicianId);
UPDATE dbo.MusicianMusicPart SET MusicPartId = @survivor WHERE MusicPartId = @loser;

-- Aliases: keep the loser's aliases on the survivor (lookup is case-insensitive).
DELETE l FROM dbo.MusicPartAliases l
WHERE l.MusicPartId = @loser
  AND EXISTS (SELECT 1 FROM dbo.MusicPartAliases s
              WHERE s.MusicPartId = @survivor AND LOWER(s.Alias) = LOWER(l.Alias));
UPDATE dbo.MusicPartAliases SET MusicPartId = @survivor WHERE MusicPartId = @loser;

SELECT (SELECT COUNT(*) FROM dbo.MusicianMusicPart WHERE MusicPartId = @loser) AS loser_musician_links,
       (SELECT COUNT(*) FROM dbo.MusicPartAliases  WHERE MusicPartId = @loser) AS loser_aliases; -- expect 0, 0

ROLLBACK TRANSACTION;  -- change to COMMIT only after review; then DELETE parts/{loserGuid} via the API
```

Near-duplicates from 1.3 (e.g. `Euphonium` / `Euphónium`) do not block #495.
Merge them the same way if the librarian agrees, or add the variant as an
alias (`POST parts/{survivorGuid}/aliases`) after merging.

### K3 - `Categories` with the same `Name`

No blobs are involved, so SQL is fine. Survivor: `Inactive = 0` first, then most
`set_links`. Empty or whitespace-only names (`''`, `' '`) collide with each
other: delete them if `set_links = 0`, otherwise give them a real name.
`NULL` names do not block the index and can be left alone.

```sql
-- K3: merge @loser into @survivor. REVIEW BEFORE RUNNING.
SET XACT_ABORT ON;
DECLARE @survivor uniqueidentifier = '<survivor category id>';
DECLARE @loser    uniqueidentifier = '<loser category id>';
BEGIN TRANSACTION;

DELETE l FROM dbo.SheetMusicCategories l
WHERE l.CategoryId = @loser
  AND EXISTS (SELECT 1 FROM dbo.SheetMusicCategories s
              WHERE s.CategoryId = @survivor AND s.SheetMusicSetId = l.SheetMusicSetId);
UPDATE dbo.SheetMusicCategories SET CategoryId = @survivor WHERE CategoryId = @loser;

DELETE FROM dbo.Categories WHERE Id = @loser;
IF @@ROWCOUNT <> 1 THROW 50002, 'Expected to delete exactly one category.', 1;

ROLLBACK TRANSACTION;  -- change to COMMIT only after review
```

Note: moved `SheetMusicCategories` rows keep their `Source`/`ModelVersion`
values. If both rows existed, the survivor's row is kept and the loser's link
is dropped.

### K4 - `Musicians` with the same `ApplicationUserId`

Expected result: **0**. Today `IX_Musicians_ApplicationUserId` is a unique
filtered index, so the database cannot contain such duplicates (Section 0.3
confirms the index exists on the copy). If the count is not zero, the index is
missing in that environment: keep the musician with most `part_links`, move
`MusicianMusicPart` rows to it with the same pattern as K3 (on `MusicianId`),
then delete the other row. Do not paste any K4 detail into GitHub.

## 4. Verify and report

1. Re-run the detection script on the copy. Section 1.1 must show
   `duplicate_groups = 0` for K1-K4. If the copy already has the #492 tenant
   columns, Section 0.4 must also show `null_owner_rows = 0`; on the
   unmigrated production schema 0.4 only prints that the columns are absent.
2. Post a comment on #494 with Section 0 and Section 1 output only (counts and
   metadata, no names, no ids), plus a short line per key: "N groups resolved
   by renumber/merge/delete".
3. On production, during the #514 maintenance window: re-run the detection
   script, apply only the reviewed scripts/API steps for groups found on the
   copy, re-run the detection script, then deploy #495. New duplicates can
   appear between the copy and the window (the app does not prevent all of
   them, see below), so the pre-#495 re-run is mandatory.

If the copy already reports zero for every key, record "no cleanup needed" on
#494 and in #514 and skip step 3.

## 5. Notes for #495

- `MusicParts.Name` and `Categories.Name` are `nvarchar(max)`, which cannot be
  an index key column. #495 must give them a max length (e.g. `HasMaxLength(200)`).
  Section 1.2 `max_len_chars` shows the longest current value; `ALTER COLUMN`
  fails if any value is longer than the new length.
- Keep the automatic `IS NOT NULL` filter on the new unique indexes for
  `Categories.Name` and `Musicians.ApplicationUserId` (do not use
  `HasFilter(null)` as was done for `Memberships`). Musicians without a user
  account (`ApplicationUserId IS NULL`) are expected and would otherwise collide.
- The app does not fully prevent new duplicates before #495 ships:
  `UpdateSetMetadata` changes `ArchiveNumber` without a duplicate check,
  `UpdatePart` renames without a duplicate check, and `AddSet`/`CreateSetFromPdf`
  compute `MAX(ArchiveNumber) + 1` without a lock. After #495 the database
  rejects these with a unique-key violation, which the API should turn into a
  409 instead of a 500.

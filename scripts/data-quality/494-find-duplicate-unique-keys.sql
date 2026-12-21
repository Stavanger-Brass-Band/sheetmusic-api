/*
================================================================================
 #494 - Find duplicates that would block the unique indexes added in #495
================================================================================

 READ-ONLY. This script contains SELECT statements only (plus one read-only
 sp_executesql for columns that may not exist yet). It never writes data and
 creates no tables, not even temp tables.

 Run it against a COPY of production (e.g. an Azure SQL database copy or a
 restored .bacpac), never against production itself. See
 docs/runbooks/494-duplicate-cleanup.md for how to run it and what to do with
 the results.

 Schema compatibility
 --------------------
 Production is NOT yet migrated past v0.3.8 (latest migration there:
 20260821081759_AddAlwaysDisplayToMusicPart). The script therefore only
 references columns that exist at that migration, so SQL Server can compile
 the whole batch. Columns added later are touched only through COL_LENGTH
 checks plus sp_executesql (Section 0.4):
   20261221093907_AddOrganizationBandMembership  Organizations/Bands/Memberships tables
   20261221094308_AddIsScoreToMusicPart          MusicParts.IsScore (not used)
   20261221100102_AddTenantOwnershipColumns      OrganizationId / BandId (0.4 only)
 Verified on both the v0.3.8 schema and the fully migrated schema.

 Keys checked (target indexes from #495):
   K1  SheetMusicSets (OrganizationId, ArchiveNumber)   ArchiveNumber int NOT NULL
   K2  MusicParts     (OrganizationId, Name)            Name nvarchar(max) NOT NULL
   K3  Categories     (OrganizationId, Name)            Name nvarchar(max) NULL
   K4  Musicians      (BandId, ApplicationUserId)       ApplicationUserId uniqueidentifier NULL

 Why we group by the business column ALONE
 -----------------------------------------
 All existing data belongs to one organization / one band (backfilled to the
 SBB tenant by #492, migration AddTenantOwnershipColumns). Grouping by the
 business column alone is therefore a SUPERSET of grouping by
 (OrganizationId, column): every per-organization duplicate is also a global
 duplicate. It also works whether or not the #492 migration has been applied to
 the copy you run this on. Section 0.4 verifies the "one tenant" assumption; if
 it reports more than one distinct OrganizationId/BandId, switch to the
 tenant-aware variants (see "ADAPTING ONCE OrganizationId EXISTS" at the end).

 Collation semantics (important for K2/K3)
 -----------------------------------------
 The model sets no explicit collation, so the Name columns inherit the database
 default (expected SQL_Latin1_General_CP1_CI_AS on Azure SQL; Section 0 prints
 the real value). A unique index compares keys with the COLUMN collation, so
 duplicates are found with GROUP BY / PARTITION BY on the raw column, which uses
 exactly the same collation. With a *_CI_AS collation that means:
   - 'Kornett 1' and 'kornett 1' ARE duplicates      (case-insensitive)
   - 'Kornett 1' and 'Kornett 1  ' ARE duplicates    (trailing spaces ignored)
   - ' Kornett 1' and 'Kornett 1' are NOT duplicates (leading spaces count)
   - 'Euphonium' and 'Euphónium' are NOT duplicates  (accent-sensitive)
 Do NOT use COLLATE ..._BIN2 or LOWER() for the blocking check - that would
 under- or over-report compared with what the index will enforce.

 NULL semantics
 --------------
 EF Core (SQL Server provider) automatically adds a filter
 "WHERE <nullable column> IS NOT NULL" to unique indexes on nullable columns
 (unless HasFilter(null) is used). So for K3 rows with Name IS NULL and for K4
 rows with ApplicationUserId IS NULL are NOT duplicates of each other, and are
 excluded below. They are counted separately so #495 can confirm the filter is
 kept. Empty strings ('') are NOT NULL and DO collide.

 Personal data
 -------------
 Sections 0 and 1 return metadata and counts only and are safe to paste into
 the issue. Section 2 (DETAIL) returns row ids and key values. K1-K3 key values
 are archive numbers, part names and category names (not personal data), but
 treat the detail output as internal anyway. K4 detail returns only GUIDs (no
 names or e-mails); do NOT paste it into GitHub.
================================================================================
*/

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

/* =============================================================================
   SECTION 0 - ENVIRONMENT / PRECONDITIONS (safe to paste)
   ========================================================================== */

-- 0.1 Database, default collation and latest applied EF migration.
SELECT
    DB_NAME()                                                    AS database_name,
    CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation')) AS database_collation,
    (SELECT TOP (1) MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId DESC) AS latest_migration;

-- 0.2 Type, nullability and collation of every key column. The unique index
--     honors THIS collation (column level), not necessarily the database one.
SELECT
    t.name AS table_name,
    c.name AS column_name,
    ty.name AS data_type,
    CASE WHEN c.max_length = -1 THEN 'max'
         WHEN ty.name IN (N'nvarchar', N'nchar') THEN CONVERT(varchar(10), c.max_length / 2)
         ELSE CONVERT(varchar(10), c.max_length) END AS max_length,
    c.is_nullable,
    c.collation_name
FROM sys.columns c
JOIN sys.tables  t  ON t.object_id = c.object_id
JOIN sys.types   ty ON ty.user_type_id = c.user_type_id
WHERE SCHEMA_NAME(t.schema_id) = N'dbo'
  AND (   (t.name = N'SheetMusicSets' AND c.name IN (N'ArchiveNumber', N'OrganizationId'))
       OR (t.name = N'MusicParts'     AND c.name IN (N'Name', N'OrganizationId'))
       OR (t.name = N'Categories'     AND c.name IN (N'Name', N'OrganizationId'))
       OR (t.name = N'Musicians'      AND c.name IN (N'ApplicationUserId', N'BandId')))
ORDER BY t.name, c.name;

-- 0.3 Existing unique indexes on the four tables. Expected today:
--     IX_Musicians_ApplicationUserId, unique, filter "([ApplicationUserId] IS NOT NULL)".
SELECT
    OBJECT_NAME(i.object_id) AS table_name,
    i.name                   AS index_name,
    i.is_unique,
    i.has_filter,
    i.filter_definition
FROM sys.indexes i
WHERE i.object_id IN (OBJECT_ID(N'dbo.SheetMusicSets'), OBJECT_ID(N'dbo.MusicParts'),
                      OBJECT_ID(N'dbo.Categories'), OBJECT_ID(N'dbo.Musicians'))
  AND i.is_unique = 1
  AND i.is_primary_key = 0;

-- 0.4 "One tenant" check. Only runs if the #492 columns exist on this copy.
--     Expected after #492: distinct_owners = 1 and null_owner_rows = 0 for every table.
IF COL_LENGTH(N'dbo.SheetMusicSets', N'OrganizationId') IS NOT NULL
   AND COL_LENGTH(N'dbo.MusicParts', N'OrganizationId') IS NOT NULL
   AND COL_LENGTH(N'dbo.Categories', N'OrganizationId') IS NOT NULL
   AND COL_LENGTH(N'dbo.Musicians', N'BandId') IS NOT NULL
BEGIN
    EXEC sys.sp_executesql N'
        SELECT N''SheetMusicSets.OrganizationId'' AS owner_column, COUNT(DISTINCT OrganizationId) AS distinct_owners,
               ISNULL(SUM(CASE WHEN OrganizationId IS NULL THEN 1 ELSE 0 END), 0) AS null_owner_rows, COUNT(*) AS total_rows
        FROM dbo.SheetMusicSets
        UNION ALL
        SELECT N''MusicParts.OrganizationId'', COUNT(DISTINCT OrganizationId),
               ISNULL(SUM(CASE WHEN OrganizationId IS NULL THEN 1 ELSE 0 END), 0), COUNT(*)
        FROM dbo.MusicParts
        UNION ALL
        SELECT N''Categories.OrganizationId'', COUNT(DISTINCT OrganizationId),
               ISNULL(SUM(CASE WHEN OrganizationId IS NULL THEN 1 ELSE 0 END), 0), COUNT(*)
        FROM dbo.Categories
        UNION ALL
        SELECT N''Musicians.BandId'', COUNT(DISTINCT BandId),
               ISNULL(SUM(CASE WHEN BandId IS NULL THEN 1 ELSE 0 END), 0), COUNT(*)
        FROM dbo.Musicians;';
END
ELSE
BEGIN
    SELECT N'Tenant columns from #492 are not present on this copy; all rows are implicitly one organization/band.' AS owner_check;
END;

/* =============================================================================
   SECTION 1 - SUMMARY (counts only, safe to paste into the issue)
     duplicate_groups          number of key values that occur more than once
     rows_in_duplicate_groups  total rows sharing such a key value
     rows_to_resolve           rows that must be merged/renamed/deleted
                               (= rows_in_duplicate_groups - duplicate_groups)
   ========================================================================== */

-- 1.1 Blocking duplicates per key. All four rows must show 0 before #495 runs.
WITH
k1 AS (SELECT COUNT(*) AS cnt FROM dbo.SheetMusicSets GROUP BY ArchiveNumber HAVING COUNT(*) > 1),
k2 AS (SELECT COUNT(*) AS cnt FROM dbo.MusicParts GROUP BY Name HAVING COUNT(*) > 1),
k3 AS (SELECT COUNT(*) AS cnt FROM dbo.Categories WHERE Name IS NOT NULL GROUP BY Name HAVING COUNT(*) > 1),
k4 AS (SELECT COUNT(*) AS cnt FROM dbo.Musicians WHERE ApplicationUserId IS NOT NULL GROUP BY ApplicationUserId HAVING COUNT(*) > 1)
SELECT N'K1 SheetMusicSets (OrganizationId, ArchiveNumber)' AS unique_key,
       COUNT(*) AS duplicate_groups,
       ISNULL(SUM(cnt), 0) AS rows_in_duplicate_groups,
       ISNULL(SUM(cnt), 0) - COUNT(*) AS rows_to_resolve,
       (SELECT COUNT(*) FROM dbo.SheetMusicSets) AS total_rows
FROM k1
UNION ALL
SELECT N'K2 MusicParts (OrganizationId, Name)',
       COUNT(*), ISNULL(SUM(cnt), 0), ISNULL(SUM(cnt), 0) - COUNT(*),
       (SELECT COUNT(*) FROM dbo.MusicParts)
FROM k2
UNION ALL
SELECT N'K3 Categories (OrganizationId, Name) where Name IS NOT NULL',
       COUNT(*), ISNULL(SUM(cnt), 0), ISNULL(SUM(cnt), 0) - COUNT(*),
       (SELECT COUNT(*) FROM dbo.Categories)
FROM k3
UNION ALL
SELECT N'K4 Musicians (BandId, ApplicationUserId) where ApplicationUserId IS NOT NULL',
       COUNT(*), ISNULL(SUM(cnt), 0), ISNULL(SUM(cnt), 0) - COUNT(*),
       (SELECT COUNT(*) FROM dbo.Musicians)
FROM k4;

-- 1.2 Supporting facts for #495 (counts only, safe to paste).
--     null_key_rows    excluded from the unique index by EF's automatic IS NOT NULL filter.
--     empty_key_rows   '' or only spaces; these DO collide with each other.
--     padded_key_rows  leading or trailing spaces (trailing-only padding already collides).
--     max_len_chars    longest value. Name is nvarchar(max) today and must get a max length
--                      in #495 to be indexable (nonclustered index key limit is 1700 bytes,
--                      OrganizationId takes 16). ALTER COLUMN fails if any value is longer
--                      than the chosen length.
--     nonpositive_rows ArchiveNumber <= 0 (e.g. a default 0 that was never set).
SELECT N'MusicParts.Name' AS key_column,
       SUM(CASE WHEN Name IS NULL THEN 1 ELSE 0 END)                                         AS null_key_rows,
       SUM(CASE WHEN Name IS NOT NULL AND LEN(Name) = 0 THEN 1 ELSE 0 END)                   AS empty_key_rows,
       SUM(CASE WHEN Name LIKE N' %' OR DATALENGTH(Name) > 2 * LEN(Name) THEN 1 ELSE 0 END)  AS padded_key_rows,
       MAX(LEN(Name))                                                                        AS max_len_chars,
       SUM(CASE WHEN LEN(Name) > 100 THEN 1 ELSE 0 END)                                      AS longer_than_100,
       CAST(NULL AS int)                                                                     AS nonpositive_rows
FROM dbo.MusicParts
UNION ALL
SELECT N'Categories.Name',
       SUM(CASE WHEN Name IS NULL THEN 1 ELSE 0 END),
       SUM(CASE WHEN Name IS NOT NULL AND LEN(Name) = 0 THEN 1 ELSE 0 END),
       SUM(CASE WHEN Name LIKE N' %' OR DATALENGTH(Name) > 2 * LEN(Name) THEN 1 ELSE 0 END),
       MAX(LEN(Name)),
       SUM(CASE WHEN LEN(Name) > 100 THEN 1 ELSE 0 END),
       NULL
FROM dbo.Categories
UNION ALL
SELECT N'Musicians.ApplicationUserId',
       SUM(CASE WHEN ApplicationUserId IS NULL THEN 1 ELSE 0 END),
       NULL, NULL, NULL, NULL, NULL
FROM dbo.Musicians
UNION ALL
SELECT N'SheetMusicSets.ArchiveNumber',
       NULL, NULL, NULL, NULL, NULL,
       SUM(CASE WHEN ArchiveNumber <= 0 THEN 1 ELSE 0 END)
FROM dbo.SheetMusicSets;

-- 1.3 INFORMATIONAL near-duplicates (counts only). These do NOT block the index but
--     are probably the same thing entered twice: equal after removing leading spaces
--     and ignoring accents, while not already equal under the column collation.
SELECT N'MusicParts.Name' AS key_column, COUNT(*) AS near_duplicate_groups, ISNULL(SUM(cnt), 0) AS rows_in_groups
FROM (SELECT COUNT(*) AS cnt FROM dbo.MusicParts
      GROUP BY LTRIM(Name) COLLATE Latin1_General_CI_AI
      HAVING COUNT(DISTINCT Name) > 1) AS g
UNION ALL
SELECT N'Categories.Name', COUNT(*), ISNULL(SUM(cnt), 0)
FROM (SELECT COUNT(*) AS cnt FROM dbo.Categories WHERE Name IS NOT NULL
      GROUP BY LTRIM(Name) COLLATE Latin1_General_CI_AI
      HAVING COUNT(DISTINCT Name) > 1) AS g;

/* =============================================================================
   SECTION 2 - DETAIL (ids + key values; internal use, do NOT paste K4 output)
   dup_group numbers the groups per key; rows of one group are resolved together.
   Reference counts help pick the surviving row (see the cleanup runbook).
   ========================================================================== */

-- 2.1 K1 SheetMusicSets: duplicate ArchiveNumber.
WITH d AS (
    SELECT s.Id, s.ArchiveNumber,
           COUNT(*) OVER (PARTITION BY s.ArchiveNumber) AS group_size
    FROM dbo.SheetMusicSets s
)
SELECT DENSE_RANK() OVER (ORDER BY d.ArchiveNumber) AS dup_group,
       d.ArchiveNumber,
       d.Id AS sheet_music_set_id,
       (SELECT COUNT(*) FROM dbo.SheetMusicParts p        WHERE p.SetId = d.Id)            AS part_files,
       (SELECT COUNT(*) FROM dbo.SheetMusicCategories c   WHERE c.SheetMusicSetId = d.Id)  AS category_links,
       (SELECT COUNT(*) FROM dbo.ProjectSheetMusicSets ps WHERE ps.SheetMusicSetId = d.Id) AS project_links
FROM d
WHERE d.group_size > 1
ORDER BY d.ArchiveNumber, d.Id;

-- 2.2 K2 MusicParts: duplicate Name under the column collation.
--     name_as_stored is bracketed so case and trailing-space differences are visible.
--     IsScore (#520) is deliberately not shown: it does not exist before that migration,
--     and its backfill sets it from Name = 'Partitur', so all rows of a group share it.
WITH d AS (
    SELECT m.Id, m.Name, m.SortOrder,
           COUNT(*) OVER (PARTITION BY m.Name) AS group_size,
           MIN(m.Name) OVER (PARTITION BY m.Name) AS group_key
    FROM dbo.MusicParts m
)
SELECT DENSE_RANK() OVER (ORDER BY d.group_key) AS dup_group,
       d.Id AS music_part_id,
       N'[' + d.Name + N']' AS name_as_stored,
       d.SortOrder,
       (SELECT COUNT(*) FROM dbo.SheetMusicParts p    WHERE p.MusicPartId = d.Id)  AS part_files,
       (SELECT COUNT(*) FROM dbo.MusicianMusicPart mm WHERE mm.MusicPartId = d.Id) AS musician_links,
       (SELECT COUNT(*) FROM dbo.MusicPartAliases a   WHERE a.MusicPartId = d.Id)  AS aliases
FROM d
WHERE d.group_size > 1
ORDER BY dup_group, d.Id;

-- 2.3 K3 Categories: duplicate non-NULL Name under the column collation.
WITH d AS (
    SELECT c.Id, c.Name, c.Inactive,
           COUNT(*) OVER (PARTITION BY c.Name) AS group_size,
           MIN(c.Name) OVER (PARTITION BY c.Name) AS group_key
    FROM dbo.Categories c
    WHERE c.Name IS NOT NULL
)
SELECT DENSE_RANK() OVER (ORDER BY d.group_key) AS dup_group,
       d.Id AS category_id,
       N'[' + d.Name + N']' AS name_as_stored,
       d.Inactive,
       (SELECT COUNT(*) FROM dbo.SheetMusicCategories sc WHERE sc.CategoryId = d.Id) AS set_links
FROM d
WHERE d.group_size > 1
ORDER BY dup_group, d.Id;

-- 2.4 K4 Musicians: duplicate ApplicationUserId (GUIDs only, no names).
--     Expected to return no rows while IX_Musicians_ApplicationUserId (unique, filtered) exists.
WITH d AS (
    SELECT mu.Id, mu.ApplicationUserId,
           COUNT(*) OVER (PARTITION BY mu.ApplicationUserId) AS group_size
    FROM dbo.Musicians mu
    WHERE mu.ApplicationUserId IS NOT NULL
)
SELECT DENSE_RANK() OVER (ORDER BY d.ApplicationUserId) AS dup_group,
       d.ApplicationUserId,
       d.Id AS musician_id,
       (SELECT COUNT(*) FROM dbo.MusicianMusicPart mm WHERE mm.MusicianId = d.Id) AS part_links
FROM d
WHERE d.group_size > 1
ORDER BY dup_group, d.Id;

/*
================================================================================
 ADAPTING ONCE OrganizationId EXISTS AND MORE THAN ONE TENANT HAS DATA
================================================================================
 Today (single tenant) the queries above are exact. As soon as a second
 organization/band owns rows, put the owner column in front of the business
 column in every GROUP BY / PARTITION BY / DENSE_RANK ORDER BY, and keep the
 same NULL filters:

   K1  GROUP BY OrganizationId, ArchiveNumber
       COUNT(*) OVER (PARTITION BY s.OrganizationId, s.ArchiveNumber)
       DENSE_RANK() OVER (ORDER BY d.OrganizationId, d.ArchiveNumber)
   K2  GROUP BY OrganizationId, Name            (PARTITION BY m.OrganizationId, m.Name)
   K3  WHERE Name IS NOT NULL
       GROUP BY OrganizationId, Name            (PARTITION BY c.OrganizationId, c.Name)
   K4  WHERE ApplicationUserId IS NOT NULL
       GROUP BY BandId, ApplicationUserId       (PARTITION BY mu.BandId, mu.ApplicationUserId)

 Rows with a NULL owner cannot get the NOT NULL constraint from #495 at all, so
 Section 0.4 must report null_owner_rows = 0 before #495 runs.
================================================================================
*/

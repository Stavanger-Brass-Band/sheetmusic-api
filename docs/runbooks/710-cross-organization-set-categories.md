# Set categories linked across organizations (#710)

Before #710, assigning a category to a set did not check that both belonged to the same organization, so a
caller with access to two organizations could link them. This runbook finds rows created before that.

Run it in **each environment**, after the #710 fix is deployed (otherwise new rows can appear). If the
environment has not run migration `20261221100102_AddTenantOwnershipColumns`, the `OrganizationId` columns
don't exist and there is nothing to check.

> The queries are read-only. Repair goes through the API, never through SQL.

## 1. Count and list

The link table is `SheetMusicCategories`; `Categories` holds the categories themselves.

```sql
-- Count. 0 means nothing to repair.
SELECT COUNT(*) AS cross_organization_links,
       COUNT(DISTINCT sc.SheetMusicSetId) AS affected_sets
FROM dbo.SheetMusicCategories sc
JOIN dbo.SheetMusicSets s ON s.Id = sc.SheetMusicSetId
JOIN dbo.Categories c ON c.Id = sc.CategoryId
WHERE s.OrganizationId <> c.OrganizationId;

-- List (internal working list: don't paste into GitHub).
SELECT sc.Id AS link_id, sc.SheetMusicSetId AS set_id, s.ArchiveNumber, s.Title,
       s.OrganizationId AS set_organization_id,
       sc.CategoryId AS wrong_category_id, c.Name AS category_name,
       c.OrganizationId AS category_organization_id,
       own.Id AS same_named_category_id  -- NULL: none in the set's organization
FROM dbo.SheetMusicCategories sc
JOIN dbo.SheetMusicSets s ON s.Id = sc.SheetMusicSetId
JOIN dbo.Categories c ON c.Id = sc.CategoryId
LEFT JOIN dbo.Categories own ON own.OrganizationId = s.OrganizationId AND own.Name = c.Name
WHERE s.OrganizationId <> c.OrganizationId
ORDER BY s.OrganizationId, s.ArchiveNumber, c.Name;
```

Post only the counts per environment on #710.

## 2. Repair

The API only shows a link to a user who can reach **both** organizations, and changing it requires
Noteansvarlig or Admin in the **set's** organization. Both organizations must be active.

For each row, address set and category by **id** (a name resolves to the set's organization's category first):

1. `DELETE sheetmusic/sets/{set_id}/categories/{wrong_category_id}`.
2. If the set should keep the category, assign one of its organization's own with
   `POST sheetmusic/sets/{set_id}/categories` and `{ "categoryIdentifier": "<category id>" }`, creating it first
   (`POST categories`) if needed.

Re-run the count; it must be 0.

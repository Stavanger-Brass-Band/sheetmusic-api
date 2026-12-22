# Set parts linked across organizations (#677)

Before #677, adding a part to a set searched every organization of the caller, so
a set in organization A could be linked to a part owned by organization B. The
code now only uses parts from the set's organization. This runbook counts and
repairs rows created before that.

Run it in **each environment**, after the #677 fix is deployed (otherwise new
rows can appear). If the environment has not run migration
`20261221100102_AddTenantOwnershipColumns`, the `OrganizationId` columns don't
exist and there is nothing to check.

> The queries are read-only. Repair goes through the API, never through SQL:
> part PDFs are stored under the part id, so changing
> `SheetMusicParts.MusicPartId` in SQL orphans the file.
> Have the repair reviewed before running it against production.

## 1. Count and list

```sql
-- Count. 0 means nothing to repair.
SELECT COUNT(*) AS cross_organization_links,
       COUNT(DISTINCT sp.SetId) AS affected_sets
FROM dbo.SheetMusicParts sp
JOIN dbo.SheetMusicSets s ON s.Id = sp.SetId
JOIN dbo.MusicParts p ON p.Id = sp.MusicPartId
WHERE s.OrganizationId <> p.OrganizationId;

-- List (internal working list: don't paste into GitHub).
SELECT sp.Id AS link_id, sp.SetId, s.ArchiveNumber, s.Title,
       s.OrganizationId AS set_organization_id,
       sp.MusicPartId AS wrong_part_id, p.Name AS part_name,
       p.OrganizationId AS part_organization_id,
       sp.Source, sp.SuggestedAt,
       own.Id AS same_named_part_id,  -- NULL: none in the set's organization
       CASE WHEN EXISTS (SELECT 1 FROM dbo.SheetMusicParts x
                         WHERE x.SetId = sp.SetId AND x.MusicPartId = own.Id)
            THEN 1 ELSE 0 END AS same_named_part_already_on_set
FROM dbo.SheetMusicParts sp
JOIN dbo.SheetMusicSets s ON s.Id = sp.SetId
JOIN dbo.MusicParts p ON p.Id = sp.MusicPartId
LEFT JOIN dbo.MusicParts own ON own.OrganizationId = s.OrganizationId AND own.Name = p.Name
WHERE s.OrganizationId <> p.OrganizationId
ORDER BY s.OrganizationId, s.ArchiveNumber, p.Name;
```

Post only the counts per environment on #677.

## 2. Repair

### Files

A part PDF is stored at `{set organization id}/{SetId}/{MusicPartId}.pdf`, and
also at the legacy path `{SetId}/{MusicPartId}.pdf` (dual-write, #510). The
organization in the path is the **set's**, so the files of a wrong link are with
the set, under the other organization's part id.

`PUT sheetmusic/sets/{setId}/parts/{wrongPartId}` copies the file to the
replacement part's id (both paths), updates the row, then deletes the old files.
If that last step fails, the change still succeeds, the old files are left behind
and `Could not delete old blob content` is logged.

### Access

The API only shows a link to a user who can reach **both** organizations, and
changing it requires Noteansvarlig or Admin in the **set's** organization.
Both organizations must be active.

If no suitable account exists, an Admin of the part's organization can
temporarily add one with `POST users/memberships` (grants `Musikant` in a band),
and remove it afterwards with `DELETE users/{id}/roles/Musikant?bandId={bandId}`.
Use an account that already has memberships (not one listed by
`GET users/without-memberships`).

### Per row

Address set and part by **id**. A part name now resolves in the set's
organization only, so it will not find the wrong link.

First ask the set's librarian whether the PDF really is that part.

Don't delete the wrong part (`DELETE parts/{id}`) before its link is repaired:
the database cascades to `SheetMusicParts`, and someone who can't see the other
organization's set is not stopped by the "part in use" check. The row would go
and the PDF would be left behind.

1. **No same-named part** (`same_named_part_id` is NULL): create it in the set's
   organization (`POST parts`), or pick another of its parts. If your account is
   in more than one organization, `POST parts` returns 400 without `X-Band-Id`:
   send the id of a band in the set's organization.
2. **Replacement not on the set:**
   `PUT sheetmusic/sets/{setId}/parts/{wrongPartId}` (`x-api-version: 2.0`) with
   `{ "partIdentifier": "<replacement part id>" }`.
3. **Replacement already on the set** (the `PUT` returns 409): the set has a PDF
   for each. Download both, keep the copies, and let the librarian choose.
   `DELETE sheetmusic/sets/{setId}/parts/{partId}` removes a link **and its
   PDF**:
   - keep the replacement's PDF: delete `{wrongPartId}`;
   - keep the wrong link's PDF: delete `{replacementPartId}`, then do step 2.
4. **The `PUT` returns 404 "Part file was not found":** there is no file to move.
   `DELETE` the wrong link and upload the PDF again.

Re-run the count; it must be 0.

## 3. Aliases saved on the other organization's part

AI matching saves the uploaded or detected name as an alias on the matched part,
so it may have done that on the other organization's part. **These cannot be
reliably identified:** `MusicPartAliases` records neither who or what created an
alias, nor when, nor for which set.

The only lead is an AI-matched wrong link. List the aliases of those parts
**before** repairing (the repair removes the link):

```sql
SELECT DISTINCT a.Id AS alias_id, a.MusicPartId, p.Name AS part_name,
       p.OrganizationId, a.Alias, a.Enabled
FROM dbo.SheetMusicParts sp
JOIN dbo.SheetMusicSets s ON s.Id = sp.SetId
JOIN dbo.MusicParts p ON p.Id = sp.MusicPartId
JOIN dbo.MusicPartAliases a ON a.MusicPartId = p.Id
WHERE s.OrganizationId <> p.OrganizationId AND sp.Source = 'Ai'
ORDER BY p.Name, a.Alias;
```

These are candidates only; some may be entered by hand. The list also misses
aliases whose link was never saved, or was later changed or removed. Let the
librarian of the part's organization review them and remove wrong ones with
`DELETE parts/{partId}/aliases/{alias}`. An alias left there no longer affects
sets in other organizations.

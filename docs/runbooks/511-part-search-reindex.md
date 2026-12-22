# Part search index: rollout and rebuild (#511, #653)

Referenced from the production runbook #514.

The `partindex` (prefixed by `Search:IndexPrefix` when set, so `test-partindex` on Test) is shared by all
organizations in an environment. Each document carries an `organizationId`, and every part search filters on the
caller's organizations. Changes to parts and aliases update the affected documents. `POST /parts/index` rebuilds one
organization at a time: it adds missing fields to the index, uploads the organization's indexable parts and removes
its other documents. It never deletes the index.

An index from before #511 has no `organizationId` field. Until the first rebuild adds it, the search service rejects
the filter, so near-match part search (`GET /parts/index`) **fails with HTTP 500**. Uploads are not affected: they
match part names against the database, and then with AI. Once the field exists, documents without a value are
**never returned**, so near-match search finds nothing for an organization until it is rebuilt. Since #596, an exact
part name or enabled alias is looked up in the database first and does not depend on the index.

## Steps (per environment, test before prod)

1. Deploy the release.
2. Add the `organizationId` field to the existing index and fill it: for **every** organization with parts, an `Admin`
   of that organization calls `POST /parts/index` (expects `204 No Content`). An admin of several organizations sends
   `X-Band-Id` with one of the organization's bands. Do **not** delete the index.

   The first call adds the field to the existing index; no manual schema change is needed. If it fails, check the API
   log, and that the API's identity has both *Search Service Contributor* (index definition) and *Search Index Data
   Contributor* (documents and queries) on the search service.

   Only an organization's own Admin can rebuild it; platform admins can't do it for others. That leaves these cases:
   - **No active Admin:** a platform admin appoints one (`POST /organizations/{id}/admins`) or reactivates an inactive
     one (`PUT /organizations/{id}/admins/{userId}/activate`) first.
   - **Inactive organization:** it can't be rebuilt, because its Admins have no access. If it is activated later, its
     Admin must run the rebuild then.
   - **Admin of several organizations:** `X-Band-Id` must be an active band, so they can't rebuild an organization
     without one.

   Don't edit, delete or make parts indexable while a rebuild runs: it can remove or restore their documents. If that
   happens, run the rebuild again.

   Until the field exists, updates of single parts are rejected by the search service. The change to the part is
   still saved, the failure is logged (`Failed to update the part index`), and the rebuild picks it up.
3. Verify each organization:
   - In the Azure portal (Search explorer), run a search with `$filter=organizationId eq '<organization id>'` and
     `$count=true`. The count must equal the number of parts with `indexable: true` in `GET /parts` for that
     organization.
   - As its Admin, call `GET /parts/index?searchTerm=<misspelled part name>`. It must return 200 with a similar part,
     but not necessarily the one you had in mind: on Test, `Euphonim` returns `1. Euphonium`, not `Euphonium`. Misspell
     only the last word, since the other words must match. An exact name or alias would not test the index.
4. Add an indexable part and, after a few seconds, search for it with a misspelled name. It must be found without a
   rebuild. Delete the part afterwards.

`$filter=organizationId eq null` can still count documents after all organizations are rebuilt. They belong to parts
deleted before the rollout, are never returned by a search, and can be deleted in the portal or left alone.

A new environment has no index, so near-match search fails with HTTP 500 until `POST /parts/index` has been called
once. Updates of single parts don't create it. A new organization in an existing environment needs no rebuild.

## Repairing the index

If an index update failed (see the log message above) or the database was changed manually, call `POST /parts/index`
for the affected organization. A part that was removed directly in the database, or whose removal failed, is removed
by the same call.

## Rollback

No index action is needed to roll back, since earlier releases ignore the extra field. But releases before #653 delete
and recreate the whole index, for all organizations, whenever a part is edited or `POST /parts/index` is called.
Releases before #511 also recreate it **without** `organizationId`.

After deploying this release again, repeat steps 2-4 for every organization.

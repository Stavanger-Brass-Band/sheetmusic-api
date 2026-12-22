# Part search index: rollout and rebuild (#511, #653)

Referenced from the production runbook #514.

The `partindex` (prefixed by `Search:IndexPrefix` when set, so `test-partindex` on Test) is shared by all
organizations in an environment. Each document carries an `organizationId`, and every part search filters on the
caller's organizations. Changes to parts and aliases update the affected documents. `POST /parts/index` rebuilds one
organization at a time: it adds missing fields to the index, uploads the organization's indexable parts and removes
its other documents. It never deletes the index.

An index from before #511 has no `organizationId` field. Until the first rebuild adds it, the search service rejects
the filter, so near-match part search (and auto-matching of uploaded parts that relies on it) **fails with HTTP 500**.
Once the field exists, documents without a value are **never returned**, so near-match search finds nothing for an
organization until it is rebuilt. Since #596, an exact part name or enabled alias is looked up in the database first
and does not depend on the index.

## Steps (per environment, test before prod)

1. Deploy the release.
2. Add the `organizationId` field to the existing index and fill it: for **every** organization with parts, an `Admin`
   of that organization calls `POST /parts/index` (expects `204 No Content`). An admin of several organizations sends
   `X-Band-Id` with one of the organization's bands. Do **not** delete the index.

   The first call adds the field to the existing index; no manual schema change is needed. If it fails, check the API
   log, and that the API's identity has the *Search Service Contributor* role on the search service.

   Don't edit, delete or make parts indexable while a rebuild runs: it can remove or restore their documents. If that
   happens, run the rebuild again.

   Until the field exists, updates of single parts are rejected by the search service. The change to the part is
   still saved, the failure is logged (`Failed to update the part index`), and the rebuild picks it up.
3. Verify in the Azure portal (Search explorer) that `$filter=organizationId ne null` returns documents for each
   organization, and that `GET /parts/index?searchTerm=<misspelled known part>` returns the part. Misspell the last
   word (for example `Euphonim`): an exact name or alias would not test the index.
4. Add an indexable part and, after a few seconds, search for it with a misspelled name. It must be found without a
   rebuild. Delete the part afterwards.

`$filter=organizationId eq null` can still count documents after all organizations are rebuilt. They belong to parts
deleted before the rollout, are never returned by a search, and can be deleted in the portal or left alone.

A new environment has no index: call `POST /parts/index` once, as updates of single parts don't create it.

## Repairing the index

If an index update failed (see the log message above) or the database was changed manually, call `POST /parts/index`
for the affected organization. A part that was removed directly in the database, or whose removal failed, is removed
by the same call.

## Rollback

The index keeps the same fields, so no index action is needed. The previous release rebuilds by deleting and
recreating the whole index, for all organizations.

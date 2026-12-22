# Part search reindex after adding `organizationId` (#511)

Referenced from the production runbook #514.

The `partindex` (prefixed by `Search:IndexPrefix` when set) is shared by all organizations in an
environment. #511 adds a filterable `organizationId` field, and every part search now filters on
the caller's organizations. Documents indexed before #511 have no `organizationId` and are therefore
**never returned** by the index until it is rebuilt, so near-match part search (and auto-matching of
uploaded parts that relies on it) finds nothing between deploy and reindex. Since #596, an exact part
name or enabled alias is looked up in the database first and does not depend on the index.

## Steps (per environment, test before prod)

1. Deploy the release containing #511.
2. As an administrator, call `POST /parts/index` (expects `204 No Content`). The rebuild deletes the
   index, recreates it with the new schema and uploads every indexable part of every organization
   with its `organizationId`.
3. Verify in the Azure portal (Search explorer) with `$filter=organizationId eq null` that the
   count is `0`, and that `GET /parts/index?searchTerm=<misspelled known part>` returns the part.
   Misspell the last word (for example `Euphonim`): an exact name or alias would not test the index.

## Rollback

The previous release ignores the extra field, so no index action is needed on rollback; rebuilding
with the previous release simply drops the field again.

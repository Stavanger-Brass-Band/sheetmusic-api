# Cross-organization isolation suite (#499)

Checks every endpoint of the API against data in another organization. It runs as a normal part of `dotnet test`
(in-memory database, no Docker needed):

```
dotnet test src/SheetMusic.Api.Test --filter FullyQualifiedName~CrossOrganization
```

The catalog's callers each belong to one organization. A user in both sees both catalogs, so anything that links two
resources must also check that they share an organization; `DualOrganizationSetPartTests` covers that for set parts (#677).

## The world (`CrossOrganizationFixture`)

| | Org A | Org B | Ghost |
|---|---|---|---|
| Organization | SBB (seeded) | new | never seeded |
| Bands | SBB, SBB Ung | one band | - |
| Users (memberships only) | Admin, Noteansvarlig, Arkivleser (org level); Musikant and Prosjektleder per band | same | - |
| Data | sets, part with alias, category, set-part/set-category links, project with set, musician, search document | same | random ids/names |

Every name contains the organization's `Label`, and `OrganizationWorld.Markers` lists its ids and names. A response
"leaks" when it contains one of the other organization's markers that the caller didn't send itself.

## Case kinds (`IsolationCatalog`)

| Kind | What the test asserts, for every user in both directions (A→B and B→A) |
|---|---|
| `ForeignIdCase` | The request built with the *other* organization's ids returns the same status as with the Ghost's ids (no existence oracle), never 2xx, exactly **404** for an organization Admin (403 is only accepted when the endpoint is off-limits to that Admin for any id), and no leaked markers. Afterwards the other organization's rows are unchanged. Use it for GET/PUT/DELETE by id, POST to a child of a foreign parent, file downloads (with the caller's own download token) and searches for a foreign name. |
| `ListCase` | 200 or 403, no markers of the other organization; with `OwnMarker` the Admin must see its own row (so an empty list can't pass). |
| `CreateCase` | Org A's Admin creates something with org B's name: 2xx (names are unique per organization), no leak, org B untouched. |
| `CustomCase` | A delegate for anything else (e.g. the per-organization part-index rebuild). |
| `ExemptCase` | Endpoint with no organization data (anonymous auth endpoints, health, OpenAPI/Scalar). Needs a reason. |

## The guard: a new endpoint without a case fails the suite

`EndpointInventory.Discover` reads every `RouteEndpoint` from the app's `EndpointDataSource` and turns it into a key
`"METHOD route-template"` (e.g. `GET sheetmusic/sets/{identifier}`, `ANY alive` when no method is set).
`EveryEndpoint_ShouldHaveAnIsolationCase` fails when:

- a discovered key has no entry in `IsolationCatalog.Cases` (**uncovered**: the message names the key), or
- a catalog key matches no endpoint (**stale**: a route was renamed or removed).

`EndpointAddedWithoutIsolationCase_ShouldFailTheGuard` proves the mechanism: it starts the app with one extra
endpoint (`GET isolation-guard/unlisted/{id}`, mapped by a startup filter) and asserts that the guard reports exactly
that key as uncovered.

## Adding a new endpoint

1. Run the suite; the guard prints the key, e.g. `POST sheetmusic/sets/{identifier}/notes`.
2. Add at least one case to `IsolationCatalog.Cases` with that exact key, in the section for its controller:
   ```csharp
   new ForeignIdCase("POST sheetmusic/sets/{identifier}/notes", "other organization's set",
       c => Json(HttpMethod.Post, $"sheetmusic/sets/{c.Target.SetId}/notes", new { Text = "x" })),
   ```
   `c.Caller` is the caller's organization, `c.Target` the other one (or the Ghost). Use `Get`, `Send`, `Json` or
   `Multipart` to build the request; the API version header is added for you (`WithApiVersion`).
   Add one case per way a foreign id can enter the request (route, body, query).
3. If the endpoint needs data the fixture doesn't have, add it to `OrganizationWorld` and seed it for both
   organizations in `CrossOrganizationFixture`, and add its ids/names to `Markers`.
4. Only use `ExemptCase` for endpoints that can't touch organization data, and write down why.

If a case reveals a real leak, don't weaken the assertion: fix the endpoint, or (only to keep CI green) skip that case
with a reason referencing the issue that tracks the fix.

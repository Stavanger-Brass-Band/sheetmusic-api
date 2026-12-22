# Sheet Music API

A REST API for managing Stavanger Brass Band's sheet music archive — projects, sheet music sets, parts (PDFs), categories, and musicians/users. Built with ASP.NET Core, EF Core / SQL Server, Azure Blob Storage and Azure AI Search.

## Tech stack

- **ASP.NET Core 10** (minimal hosting, controllers) with CQRS via [MediatR](https://github.com/jbogard/MediatR)
- **EF Core** on SQL Server for persistence, **ASP.NET Core Identity** for auth
- **Azure Blob Storage** for PDF part files, **Azure AI Search** for full-text part search
- **FluentValidation** for request validation
- **Asp.Versioning** for API versioning, **Scalar** + `Microsoft.AspNetCore.OpenApi` for interactive API docs
- **.NET Aspire** for local orchestration (SQL Server + Azurite containers)
- **xUnit** + **FluentAssertions** for integration testing

## Project structure

```
src/
├── SheetMusic.Api/              # The API itself (see below)
├── SheetMusic.Api.Test/         # xUnit integration tests, mirrors the domain layout
├── SheetMusic.AppHost/          # .NET Aspire orchestration for local development
└── SheetMusic.ServiceDefaults/  # Shared Aspire service defaults (telemetry, health checks, resilience)
```

`SheetMusic.Api` is organized by **domain** rather than by artifact type:

```
SheetMusic.Api/
├── Projects/    # Project, ProjectSheetMusicSet
├── Sets/        # SheetMusicSet, SheetMusicPart, Category
├── Parts/       # MusicPart, MusicPartAlias, part search index
├── Users/       # ApplicationUser, RefreshToken, Musician, Authorization/
└── Shared/      # Cross-cutting infrastructure: Database, Errors, BlobStorage, Search, Email, OData, Configuration
```

Each domain owns its own controller, `Commands/`, `Queries/`, `RequestModels/`, `ViewModels/`, `Entities/` and `Errors/`. See [.github/instructions/copilot-instructions.md](.github/instructions/copilot-instructions.md) for the full set of conventions used across the codebase.

## Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or another Aspire-compatible container runtime) — used to run SQL Server and the Azurite storage emulator locally
- The [Aspire CLI](https://learn.microsoft.com/dotnet/aspire/cli/overview) (`dotnet tool install -g Aspire.Cli` or `dotnet workload install aspire`), optional but recommended

## Running locally

The [SheetMusic.AppHost](src/SheetMusic.AppHost) project spins up SQL Server and an Azurite blob storage emulator in containers and wires up the API against them.

```powershell
cd src
aspire run
# or: dotnet run --project SheetMusic.AppHost
```

The Aspire dashboard shows the running resources and their logs. EF Core migrations and development data seeding run automatically on startup (see [DatabaseSeeder.cs](src/SheetMusic.Api/Database/DatabaseSeeder.cs)).

### Configuration & secrets

Some settings aren't safe to commit and must be supplied via [user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) on the `SheetMusic.AppHost` project (or as environment variables), for example:

| Key | AppHost parameter | Purpose |
|---|---|---|
| `Resend:ApiKey` | `resend-api-key` | Transactional email (password reset, etc.) via [Resend](https://resend.com/). Leave unset locally to fall back to a no-op sender that logs instead of sending. |
| `Email:FromAddress`, `Email:FrontendBaseUrl` | `email-from-address`, `email-frontend-base-url` | Email sender address and link target for the member frontend |
| `Search:IndexPrefix` | `search-index-prefix` | Optional prefix (e.g. `test`, `prod`) so multiple environments can share one Azure AI Search service without one environment's documents ending up in another's index. Unset preserves the historical unprefixed index name. |
| `Jwt:SigningKey` | `jwt-signing-key` | Symmetric key used to sign JWT access tokens. No committed fallback and no local-dev default - a missing value fails startup (AppHost) or app startup (API). Every environment, including local dev, must set its own value via user secrets. |

Set any of these via `dotnet user-secrets set Parameters:<parameter-name> <value>` from `src/SheetMusic.AppHost`. `jwt-signing-key` in particular must be set before running `aspire run` locally for the first time.

See [ConfigKeys.cs](src/SheetMusic.Api/Configuration/ConfigKeys.cs) for the full list of configuration keys, including rate limiting overrides.

CORS allowed origins for the `AllowMember` policy come from the `Cors:AllowedOrigins` array; the defaults in [appsettings.json](src/SheetMusic.Api/appsettings.json) cover the test and prod frontends plus local dev ports. To add a domain, extend that array or override per environment (e.g. `Cors__AllowedOrigins__8=https://new.example.com`). Outside Development, an empty list fails startup.

### Six Labors (ImageSharp) license key

[SixLabors.ImageSharp](https://sixlabors.com/products/imagesharp/) (profile picture processing) validates a license key at build time. Debug builds only warn without one, but **Release builds (including `aspire deploy`/container publishing) fail**. Never commit the key.

- **Locally:** set a user environment variable `SixLaborsLicenseKey` (e.g. `[Environment]::SetEnvironmentVariable('SixLaborsLicenseKey', '<key>', 'User')`, then restart your shell/IDE), or place the key in a `sixlabors.lic` file in `src/SheetMusic.Api/` (it's gitignored).
- **CI:** the workflows read the key from the `SIXLABORS_LICENSE_KEY` repository secret (`gh secret set SIXLABORS_LICENSE_KEY`) and pass it to the build as the `SixLaborsLicenseKey` environment variable.

### API documentation

Once running, browse to **`/scalar`** for the interactive API reference (powered by [Scalar](https://scalar.com/)), or fetch the raw OpenAPI document at `/openapi/{version}.json` (e.g. `/openapi/2.0.json`). Two API versions are currently supported: `1.0` (deprecated) and `2.0`.

Authenticate via `POST /token` (username/password, `Content-Type: application/x-www-form-urlencoded`) to get a bearer token — Scalar's Authentication panel has the OAuth2 password flow preselected so you can try this out interactively without leaving the docs.

## Running tests

```powershell
cd src
dotnet test
```

Integration tests spin up the real API in-process (via `WebApplicationFactory<Program>`) against an EF Core InMemory database, with fakes for blob storage, email and the search index. See [SheetMusicWebAppFactory.cs](src/SheetMusic.Api.Test/Infrastructure/SheetMusicWebAppFactory.cs).

## Database migrations

Migrations live under [Shared/Database/Migrations](src/SheetMusic.Api/Migrations). To add one after changing an entity:

```powershell
cd src/SheetMusic.Api
dotnet ef migrations add <Name>
```

Migrations are applied automatically at startup (unless the `SkipMigrations` configuration flag is set, as it is for the test host).

## Setting up a new organization

All calls use API version 2.0.

1. A platform admin (`PlatformAdmin` role) creates the organization with `POST /organizations`.
2. The platform admin appoints its first Admin with `POST /organizations/{id}/admins`. This only works while the organization has no active Admin who has set a password (otherwise 409).
   - An existing, active account (`{"email": "…"}` or `{"userId": "…"}`) is appointed immediately.
   - For a new person, send `{"email": "…", "name": "…"}`. An account without a password is created, made Admin, and e-mailed a link to set the password. The link works for 1 hour; after that the person can request a new one with "forgot password".
   - Until the person has set a password, call it again with the same address to resend the invitation, or with another address to replace them (for example after a typo). The replaced person loses the Admin membership, and links already sent to them stop working.
   - The request succeeds even if the e-mail can't be sent (see the API log), so resend if the invitation doesn't arrive.
3. That Admin creates bands (`POST /organizations/{id}/bands`), adds existing accounts (`POST /users/memberships`) and assigns roles (`PUT /users/{userId}/roles`). New users can register into a band that has self-registration enabled and are then activated by the Admin.

If all of an organization's Admins are inactive, a platform admin can recover it by appointing another Admin (step 2) or by reactivating one of them with `PUT /organizations/{id}/admins/{userId}/activate`. Reactivation is account-wide: the user also regains access in other organizations. An invited Admin who hasn't set a password doesn't block either way; they lose the Admin membership, and links already sent to them stop working. Both actions are logged.

The `PlatformAdmin` role by itself gives no access to any organization's sheet music.

Permanently deleting a user (`DELETE /users/{id}?hardDelete=true`) also deletes the user's musician records and part assignments in all organizations. The parts themselves are kept.

An organization's last Admin can't have the role removed or be hard-deleted (409) while the organization has bands, sets, parts, categories or other members. Deactivating (or soft deleting) that Admin is allowed; the membership remains, and the organization can be recovered as described above.

## Removing broken part files (#637)

Part files stored before uploads were validated can be empty or not a PDF, and block uploading the real file. A platform admin cleans them up, across all organizations (API version 2.0):

1. `GET /sheetmusic/invalid-part-files?limit=50` (1–200, otherwise 400) reads one page of part files. Repeat with `after={nextCursor}` until `nextCursor` is null. It returns `checked`, `nextCursor` and four lists:
   - `invalid`: empty, or no `%PDF-` in the first 1024 bytes. Only these can be removed.
   - `unreadable`: has a PDF header but can't be parsed (for example password-protected or junk before the header). Reported only.
   - `missing`: no stored file. Reported only.
   - `failed`: storage couldn't read the file, so nothing is known about it. Call again later.
2. `DELETE /sheetmusic/invalid-part-files/{id}` (the item's `id`) checks the file again and removes the part and its file. Both the organization path and the legacy path are checked. It returns 409 if either holds a valid or unreadable PDF, or there is no file, and 424 if storage can't be read. Nothing is removed in those cases. After a removal the real file can be uploaded.

The responses include set titles and part names, but never file content.

## Note PDF blob layout and copy job (#510)

Note PDFs are written to `{organizationId}/{setId}/{musicPartId}.pdf` in the `BlobStorage:ContainerName` container (default `sheet-music`). Files uploaded before #510 live at the legacy path `{setId}/{musicPartId}.pdf`. Until the legacy files are removed (#515):

- **Reads** try the organization path first and fall back to the legacy path; every fallback hit is logged as a warning (`Note blob served from legacy path …`). A steady stream of these after the copy job has run means something was missed.
- **Writes** go to both paths (dual-write): every upload or part change writes the organization path and the legacy path, so the previous release can still read it. #515 removes the dual-write together with the fallback.
- **Deletes** remove both paths (part and whole-set deletes).
- Sets whose `OrganizationId` is still null keep using the legacy path only.
- Profile pictures (`profile-pictures/{userId}/…`) are unaffected.

Copy existing files to the new layout with the copy job, run from the same image/configuration as the API (it needs the `SheetMusicContext` connection string and the `blobs` storage connection):

```powershell
dotnet SheetMusic.Api.dll --copy-note-blobs
# or, from source: dotnet run --project src/SheetMusic.Api -- --copy-note-blobs
```

It lists every legacy `{setId}/{partId}.pdf` blob, looks up the set's organization, and copies the blob to the organization path. Each copy is verified by downloading the target again and comparing its size and MD5 with the source. Output ends with a summary line, e.g.:

```
Note blob copy: copied=1234 skipped=3 failed=0
```

- **copied** — copied and verified.
- **skipped** — target already exists (never overwritten; it may hold a newer upload — a warning is logged if size/MD5 differ), the set is missing/has no organization, or the source was deleted while it was being copied (the new copy is removed again so no orphan is left).
- **failed** — download, upload or verification failed (a copy that fails verification is removed). Details are in the log; the exit code is `1` when anything failed.

The job is idempotent and safe to re-run until `failed=0`; legacy files are never deleted by it (cleanup is #515).

### Rollback

Rolling back to the release before #510 is safe while this release is live. That release reads only the legacy path, and because this release dual-writes, every PDF uploaded or re-assigned after the deploy also exists at the legacy path. Files copied by the copy job are still at the legacy path too, since the job never deletes them. No reverse copy is needed. This guarantee ends with #515, which removes the dual-write and the legacy files; once #515 is deployed, going back to a release before #510 would require a reverse copy.

## Contributing

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/) — releases and the [changelog](CHANGELOG.md) are generated automatically by [release-please](https://github.com/googleapis/release-please) based on them.


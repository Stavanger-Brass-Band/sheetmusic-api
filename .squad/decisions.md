# Squad Decisions

## Active Decisions

### 2026-12-21: Tenant seed ids and Membership conventions (#491)

#### Fixed tenant seed ids and Membership conventions (#491)

- **By:** Baadsvik (Data Engineer) · 2026-12-21
- Seeded ids are constants in `SheetMusic.Api.Database.TenantSeed` and literals in migration `AddOrganizationBandMembership`. Never change them; #492/#493 must use them.
  - Organization "Stavanger Brass Band" (slug `sbb`): `08a9fb01-84fc-4e10-a95c-d352a9ff7a6f`
  - Band "SBB": `fab2a057-9d8e-4cd6-9f06-f57e999d8f4b`
  - Band "SBB Ung": `682fc5b7-dd9c-4c35-8ad7-b2b46d387e77`
- `Membership.Role` is a string (nvarchar(256), same as `AspNetRoles.Name`) using the `Roles` constants, so #493 can copy role names unchanged.
- Unique index `(UserId, OrganizationId, BandId, Role)` uses `HasFilter(null)` so NULL BandId org roles cannot be duplicated.
- Delete behavior: Organization->Band cascade, Organization->Membership cascade, User->Membership cascade, Band->Membership restrict (avoids multiple cascade paths; deleting a band requires removing its memberships first).
- Seed rows use `InsertData` in the migration (not `HasData`), so later edits via organization endpoints (#505) don't fight the model snapshot.
- Migrations should now be generated with dotnet-ef 11 (matches EF 11 runtime; the generator reformats the snapshot and prefixes migration class names with the timestamp).

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction

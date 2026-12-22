# Changelog

## [1.0.0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.8...v1.0.0) (2026-12-22)


### ⚠ BREAKING CHANGES

* clients must adapt to multi-tenancy:
    * access is limited by membership, and ids belonging to another organization return 404
    * roles are assigned per band or organization, and new users require a band
    * users who reach bands in several organizations must send X-Band-Id when creating projects or assigning parts
    * anonymous registration only works for bands that opt in, and requires name and email
    * changing or resetting a password signs the user out of all sessions

### Features

* add endpoints for organization profile, logo and creation ([#559](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/559)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* add endpoints for the bands of an organization ([#557](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/557)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* add global query filters for organizations and bands ([#555](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/555)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* add Organization, Band and Membership entities with SBB seed ([#519](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/519)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* add tenant columns, backfill them to SBB and add per-organization unique indexes ([#523](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/523), [#535](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/535)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* add v2 contracts for parts, projects and categories ([#573](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/573)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* build the parts zip in a temporary file instead of memory ([#574](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/574)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* configure CORS allowed origins ([#521](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/521)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* copy AspNetUserRoles into Membership rows ([#530](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/530)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* delete empty organizations and bands, and deactivate or activate organizations ([#598](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/598)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* enforce per-organization rules in commands ([#579](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/579)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* filter the search index by organizationId ([#567](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/567)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* include the organization name in the Norwegian password e-mail ([#524](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/524)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* let an organization Admin add an existing account, including one without memberships ([#578](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/578), [#583](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/583)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* let platform admins manage users without memberships and appoint an organization's first Admin ([#584](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/584), [#603](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/603)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* load memberships into a scoped tenant context ([#531](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/531)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* look up an organization profile anonymously for the login page ([#569](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/569)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* make catalog access and identifier lookups tenant-aware ([#552](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/552), [#553](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/553)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* make musician membership per band ([#572](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/572)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* multi-tenancy with organizations and bands ([#490](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/490)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* prefix note blob paths with organizationId and add a copy job ([#526](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/526)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* read role claims and role fields from Membership ([#575](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/575)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* recover and protect the last Admin of an organization ([#606](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/606), [#607](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/607)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* replace static role policies with resource-based authorization ([#554](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/554)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* replace the hardcoded Partitur name with an IsScore flag ([#520](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/520)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return exact name or alias matches from part search ([#620](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/620)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return memberships from GET /users/me ([#556](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/556)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return the new set from POST /sheetmusic/sets ([#622](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/622)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* scope role and user-management endpoints to the caller's organizations ([#558](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/558), [#565](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/565)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* support the X-Band-Id header to narrow list endpoints ([#566](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/566), [#604](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/604)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* update the part search index per part and per organization ([#678](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/678)) ([beacf8a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/beacf8a085690603c915b019eadfd926383a9788))


### Bug Fixes

* **audit:** keep organization activity out of the platform audit log ([#715](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/715)) ([83e90fc](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/83e90fc8d257691044cd507b911f7b6bb16f3128))
* change the archive number or title of a set without a server error ([#550](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/550)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* correct the OpenAPI documents, including the X-Band-Id header ([#615](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/615), [#617](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/617), [#618](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/618)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* delete database rows before blobs, and make old blob cleanup best-effort ([#539](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/539), [#547](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/547), [#548](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/548)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* delete musician records when permanently deleting a user ([#693](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/693)) ([7ec4074](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/7ec40743963ecb177497ac221fcfb00fef2940d1))
* delete sets with categories and users with former musician records without a server error ([#648](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/648), [#652](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/652)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* document success and error responses in OpenAPI ([#593](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/593)) ([#614](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/614)) ([ab8591b](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/ab8591b486b6c531585d8b68b90ed8492176527a))
* harden forwarded header handling ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* limit user names to 200 characters ([#657](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/657)) ([4e0937e](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/4e0937e1816bd4297a306e9bde9798c7ad31d7f3))
* list and remove stored empty and non-PDF part files ([#666](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/666)) ([2d72566](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/2d725663a59ec1e043cbd6d1b8f65fa64c974a05))
* only add parts from the set's own organization to a set ([#680](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/680)) ([df0b16a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/df0b16a2bef56817cebe703377b7ae6ec368f85d))
* re-check account action authorization inside the write transaction ([#665](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/665)) ([5ffb7cc](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/5ffb7ccb685072c1691edc68b7cad7d70a878846))
* re-check profile picture authorization inside the write transaction ([#673](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/673)) ([c85be5e](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/c85be5ee937ebd26bb039272720b8de90b037880))
* re-check user update authorization inside the write transaction ([#669](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/669)) ([7709ad8](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/7709ad80c66d7caf1d0de480c349e93a21d65a1a))
* refuse to delete a part with links hidden by the tenant filter ([#681](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/681)) ([6680b59](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6680b59c1df7151d41d8a5d53e79a838e4efca8c))
* reject blank name or email when updating a user ([#658](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/658)) ([442256f](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/442256f8216e6d6c1eb068e273ac93db85a9e125))
* reject empty and non-PDF part uploads ([#638](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/638)) ([6f7ae3d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6f7ae3d3222e0bb4c5b8697237f3dea7a74ea140))
* report a committed hard delete as success when retried ([#675](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/675)) ([0c9f67a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0c9f67a13d17631846ce7d74f6a34013ec9e6f72))
* require name and email on user registration ([#649](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/649)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* restrict anonymous registration to bands that opt in ([#576](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/576)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return 400 or 413 instead of failing on invalid input and uploads ([#619](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/619), [#621](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/621), [#623](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/623), [#630](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/630), [#639](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/639), [#642](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/642), [#644](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/644), [#654](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/654), [#656](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/656), [#659](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/659)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return 404, 424 or a server error for missing files, storage failures and failed searches ([#542](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/542), [#605](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/605), [#643](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/643)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* return 409 or 400 instead of 500 for conflicting names, aliases, user ids and per-organization keys ([#546](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/546), [#551](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/551), [#641](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/641)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* revoke refresh tokens when a password is changed or reset ([#674](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/674)) ([29f0648](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/29f064845ef914e01e0f9efc5e62bb5f0bb5cac3))
* revoke refresh tokens when a user is deactivated or soft-deleted ([#676](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/676)) ([438e770](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/438e77028e63efc0a9611017a41b8abbcc61bbf6))
* scope musician lookups by band when assigning parts and deleting users ([#540](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/540)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* store nothing when a set zip is rejected ([#661](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/661)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))
* update dependencies with known vulnerabilities ([#522](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/522), [#577](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/577), [#588](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/588)) ([efcca74](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efcca74272c90b30a76aab127996333b3368f513))

## [0.3.6](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.5...v0.3.6) (2026-08-24)


### Features

* **users:** add authenticated musician roster ([#409](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/409)) ([ee56bf6](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/ee56bf63f89b251f7566216728fb03703afd9b99))

## [0.3.5](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.4...v0.3.5) (2026-08-21)


### Features

* **parts:** add always-display visibility ([#408](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/408)) ([efb60fa](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/efb60fa4f7c19e2b5b3274088521d267070d7e2d))


### Bug Fixes

* **apphost:** remove SQL role provisioning workaround ([#395](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/395)) ([3f84442](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/3f84442c5bd5b329d6fb1660fddc980a9fae57c5))

## [0.3.4](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.3...v0.3.4) (2026-08-19)


### Features

* **users:** add profile picture API ([#380](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/380)) ([03093da](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/03093da8306f7291161deccc561c4237e3237f5e))
* **users:** track last login time ([#379](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/379)) ([6970651](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6970651fba8b0d101419ed5895336d7432faf1e4))


### Bug Fixes

* **sets:** always show Partitur ([#392](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/392)) ([fc34a19](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/fc34a19f529934c8f69aaa8169bce64264f9c3cf))

## [0.3.3](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.2...v0.3.3) (2026-08-17)


### Features

* expand set projects in v2 ([#356](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/356)) ([#357](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/357)) ([0da6a01](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0da6a015b48bbe0d4b12d42d763276a57d570109))
* host sheet music agent in API ([#333](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/333)) ([f98b439](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/f98b439ae3770293af1ae646c69af8d80d5c52c9))
* import sheet music sets from PDF ([#343](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/343)) ([54a63f8](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/54a63f86595eee7ef8f2faa16ac5d37f1de5e7e4))
* **sets:** change part assignment ([#368](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/368)) ([75afe24](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/75afe24a57c0a342623cf5e8dd1ad64cf9a5eaf3))


### Bug Fixes

* keep untitled sets last when sorting by title ([#367](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/367)) ([0d0a972](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0d0a972ed0414397f33f223bbeb6f4690d04caed))
* make ACA liveness probe available in production ([#341](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/341)) ([32adf06](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/32adf06adf0ad343b22e5e4f9e1bb7aac02c4670))
* pass document intelligence parameter to deploy ([#355](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/355)) ([522e55d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/522e55da9caef2731829514482e2c90c537a8c1d))
* propagate upload cancellation to blob storage ([#334](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/334)) ([e6967f7](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/e6967f7e7f31104de7b81d74e95030b6f6e339b3))
* **storage:** isolate test blob containers ([#345](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/345)) ([5721b89](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/5721b896f23af9a69d49e0730fe3a6e9e3fc507f))

## [0.3.1](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.3.0...v0.3.1) (2026-08-06)


### Bug Fixes

* **deploy:** avoid sql role script module conflict ([#328](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/328)) ([75d4090](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/75d40901546f3be3f4943cde4da349a36f15b1f1))
* **deploy:** reconcile existing sql role users ([#330](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/330)) ([4e5a406](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/4e5a4068874147dc9a87c30554d193a44919ed51))

## [0.3.0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.6...v0.3.0) (2026-08-05)


### ⚠ BREAKING CHANGES

* **users:** remove legacy v1 user handling ([#285](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/285))

### Features

* **ai:** complete metadata enrichment agent ([#308](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/308)) ([ae028ac](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/ae028ac35a238d17ca5e1ff042e466a3c7dbf656))
* **auth:** enforce music catalog access scopes ([#317](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/317)) ([f7df166](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/f7df16614cbb227b0f62d95643e7629f273ce654))
* **foundry:** add project for model deployments ([#310](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/310)) ([0d7567b](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0d7567bec957737b37ab443464a2adb1f164abbc))
* **foundry:** wire agents to project resource ([#312](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/312)) ([8c6e2d0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/8c6e2d011437453a945b8ae86e84ab1cb6812e4d))
* **parts:** add instrument group classification ([#318](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/318)) ([adaacef](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/adaaceff9a32283316b277c3ba5b05b29f5d92cc))
* **projects:** add Prosjektleder role for managing projects ([#304](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/304)) ([86f2459](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/86f2459d7a6de3c98deec22ab6d3c63a37b2613b))
* **users:** assign parts to musicians ([#323](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/323)) ([5eae072](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/5eae072582e0cd6824e778b9ee80d95a21f725c7))
* **users:** remove legacy v1 user handling ([#285](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/285)) ([6963c3a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6963c3af7ed46cfc4d6dbcec20ce991bf10ef181))


### Bug Fixes

* **auth:** seed arkivleser role ([#322](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/322)) ([834cb1d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/834cb1d2c11f75cd0d242d78700d00b3926d78d6))
* **deploy:** assign resources to ACA compute environment ([#311](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/311)) ([a0365c2](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a0365c2e6379b065662ecd9180fce18da6b2a6f9))
* **foundry:** deploy model in Sweden Central ([#309](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/309)) ([cd20ef5](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/cd20ef5352184458ff5204394c8f6eb1f7bf0521))
* **projects:** apply \ filter on GET /projects ([#306](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/306)) ([6a81f2a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6a81f2aae6e4cf149937339c40f3a37b9a1c0ce2))
* **projects:** show inactive projects to project managers ([#325](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/325)) ([b2df44d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/b2df44d7a83d0dc40d49bdb3ea14f20b43053ec0))
* **users:** include roles in user list ([#324](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/324)) ([a5b581c](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a5b581c8483ddb17d28c49cdc7b91654b8c9f474))
* **users:** persist profile updates ([#321](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/321)) ([c13696b](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/c13696b74bc417bdeb7bff3dd8ee6cfb354518ca))

## [0.2.6](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.5...v0.2.6) (2026-08-03)


### Bug Fixes

* **apphost:** switch prod SQL database to Basic tier ([#300](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/300)) ([f68382f](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/f68382f09acf9f075b332286fd4aeedc2c29ce28))

## [0.2.5](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.4...v0.2.5) (2026-08-02)


### Bug Fixes

* **cors:** allowing noter.stavanger-brassband.no to cors ([#298](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/298)) ([f1188c3](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/f1188c3ddda683144f751ecdc7aa8a0626466810))

## [0.2.4](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.3...v0.2.4) (2026-08-02)


### Bug Fixes

* **database:** retry transient SQL failures and stop prod free-limit auto-pause ([#296](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/296)) ([6ce8d14](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6ce8d143e852b1ada8a23f92dd4ff8095abb9eac))

## [0.2.3](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.2...v0.2.3) (2026-07-31)


### Bug Fixes

* **auth:** accept grant_type=password as alias for basic grant ([#281](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/281)) ([7036779](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/70367798fa6875c0ba0fb6e7ab9e3815f9c6a72b))
* **auth:** assume basic grant_type when omitted ([#280](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/280)) ([3e252b9](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/3e252b9a74ad35414e07c9ca85b56c70222973b5))
* **search:** treat rebuild-index as idempotent when the index does not yet exist ([#282](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/282)) ([8911948](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/8911948b5f1290b88c862ab33669b6abb65d3729))
* **sets:** validate title on set creation and persist recording url ([#284](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/284)) ([b0ca2a7](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/b0ca2a713c0648880bf27693402a54f0f8ad0792))
* **users:** detach connected musician before hard-deleting a user ([#277](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/277)) ([aa05c4d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/aa05c4d97dea66f5847254390c5fdec2acb9cbac))

## [0.2.2](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.1...v0.2.2) (2026-07-29)


### Bug Fixes

* **cors:** declare a single CORS policy and enforce it correctly ([#274](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/274)) ([a9536f5](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a9536f53acabb4a2f721ecadaa99c91ca09c92bc))
* **odata:** apply $orderby, $skip and $top on GET /projects and /parts ([#272](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/272)) ([d55ab08](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/d55ab08fb24720b67773305ce2919fc585df4083))
* **parts:** return 409 conflict instead of 500 when deleting a part in use ([#270](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/270)) ([4f9e089](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/4f9e08999b73e167da8bb04bedd9d84f3b21e520))

## [0.2.1](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.2.0...v0.2.1) (2026-07-29)


### Bug Fixes

* **deploy:** use prod environment name to match federated identity credential ([#266](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/266)) ([09c7a1d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/09c7a1d89c4a4eb3070b6ce42c7b6088aa7a5fab))

## [0.2.0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/compare/v0.1.0...v0.2.0) (2026-07-29)


### ⚠ BREAKING CHANGES

* **users:** introduce Noteansvarlig role for three-tier authorization ([#258](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/258))
* **docs:** migrate API documentation from Swashbuckle to Scalar ([#232](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/232))
* **projects:** support reordering sets via POST sets endpoint ([#207](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/207))

### Features

* **auth:** issue and rotate refresh tokens on login ([#257](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/257)) ([48f8988](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/48f8988e391cdb53f30e205450f5274b3688e867))
* **categories:** add category management and set categorization ([#200](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/200)) ([0f018f8](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0f018f87ccf2319c7399cea2d396e3e4de57d678))
* **deploy:** provision Search, ACR, and shared test/prod ACA environment via Aspire ([#259](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/259)) ([8f54bd7](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/8f54bd7790726811ed74d44bde1f95217179ecc8))
* **docs:** migrate API documentation from Swashbuckle to Scalar ([#232](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/232)) ([b2171e1](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/b2171e11640b8f848a8c82a4c82f8d2868309e40))
* implement phase 0 infrastructure prerequisites for cost-reduction migration ([#252](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/252)) ([87bfb47](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/87bfb4721857408e6e8e3b96de9020c8ea2a7d42))
* migrate to ASP.NET Core Identity framework (non-breaking) ([#122](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/122)) ([3a1f9e3](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/3a1f9e31088b2d6bc70563198f93b30b0462a87c))
* password reset email flow via Resend ([#157](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/157)) ([e32698a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/e32698a76580466fa7d47d7454d0f065ea31ed6c))
* **projects:** add comments field to project creation endpoint ([#189](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/189)) ([0ad8ee6](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0ad8ee6cc2b2c161ec2c33c51c5efd0cbeaf84fe))
* **projects:** support reordering sets via POST sets endpoint ([#207](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/207)) ([c33fd06](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/c33fd068a3de6babbc4c27a718fa3b6fc925edea))
* **projects:** support sorting sets within a project ([#202](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/202)) ([c2f476f](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/c2f476fe5215eb746941e9928e77d2772a08f507))
* rate limit forgot-password and login endpoints ([#170](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/170)) ([004bdbf](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/004bdbfaf1bd4631d5bf58e2eb7b22b496e8a89b))
* **users:** admin endpoints for user handling ([#173](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/173)) ([a52ea7d](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a52ea7d0768ab793aa006a6014b3e768a5fa647a))
* **users:** introduce Noteansvarlig role for three-tier authorization ([#258](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/258)) ([0da4c2a](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0da4c2afe72c07bcf4980f8edce543abe89cfe0d))
* **users:** report actionable password requirement errors and expose the policy ([#255](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/255)) ([6ad9ce8](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/6ad9ce828d3dcde410a2ec90ea2acbdc7c1ab98c))


### Bug Fixes

* apply $orderby to GET /sheetmusic/sets ([#169](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/169)) ([8e6251f](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/8e6251f212af56bafcc37372d1a8107f21f9da5a))
* **blob-storage:** avoid disposing shared BlobServiceClient registration in data protection setup ([#254](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/254)) ([70116e5](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/70116e5510d53939c1bb4b1acc2921974eeecd81))
* **deploy:** pin Azure.Identity to a version supporting AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential ([#264](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/264)) ([3d86b1e](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/3d86b1e700f4fabd2c6be169c7cb9e9b8524114b))
* **deploy:** pin migration job/API connection name to SheetMusicContext ([#262](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/262)) ([358501c](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/358501c8b745e8366f56a83280cbde9383e2f321))
* **deploy:** re-provision migration container app jobs before starting them ([#263](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/263)) ([a00b015](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a00b0157f0b8adac65becd5433628c74e91135ae))
* **deploy:** use vars instead of secrets for Azure identity in login step ([#260](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/260)) ([770c8a0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/770c8a07777899d14f4489781d02c9ca0de7b0a5))
* enforce account lockout after repeated failed login attempts ([#171](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/171)) ([9b08ceb](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/9b08ceb59d95279cd3ec1d5ccbeda594a081c3e5))
* **odata:** document $orderby correctly in Swagger and reject JSON clauses ([#219](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/219)) ([a290ae0](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/a290ae0bac547d22e476e4d1cfe9a4864ff46fb2))
* **parts:** support $expand=aliases on GET /parts ([#231](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/231)) ([59332ff](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/59332ff354f060331d9bb10d210fd745897c698a))
* remove Newtonsoft.Json and revert incompatible Microsoft.OpenApi bump ([#222](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/222)) ([b0a4210](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/b0a4210d5ebfb1f48a92b9676f7cf9b2bb7cdca1))
* resolve v1 auth 401s for legacy musicians unlinked to ApplicationUser ([#176](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/176)) ([62f5375](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/62f537579c8a32bb190f73cf414c901c32bdb807))
* **sets:** return 400 instead of bare 500 for invalid OData query params ([#206](https://github.com/Stavanger-Brass-Band/sheetmusic-api/issues/206)) ([0d6342f](https://github.com/Stavanger-Brass-Band/sheetmusic-api/commit/0d6342fe1d90357c53159082ecb2751307d96e50))

## 0.1.0 (2026-05-20)

- Initial release

# Project 1 — CEMS traceability and acceptance evidence

The complete SRS matrix (UC-001–UC-008, AC-001–AC-013, NFR families) is in [`/RTM.md`](../RTM.md). This file holds the status legend, the Lesson 9 records, and the evidence context the matrix refers to. Lesson 1–8 records keep their original dates in `docs/traceability.md` and `docs/lesson-0N-traceability.md`.

## Requirement status legend

- PLANNED: requirement-related implementation is scheduled.
- DEFERRED: requirement-related work has an explicit approved deferral.
- PARTIAL: only part of the required scope is complete or supported by observed results.
- IMPLEMENTED—UNVERIFIED: implementation exists; the relevant observed check is outstanding.
- VERIFIED FOR LESSON SLICE: a bounded behavior has been observed successfully.
- VERIFIED (LOCAL) / VERIFIED (DEPLOYED): the full requirement is observed locally / also on the Azure URL.
- FAILED: an executed check did not meet its expected result.

Pending procedures are listed in the verification/evidence field; their observed results are entered after execution.

## Inherited records (Lessons 1–8)

| Lesson | Cumulative automated result | Record |
| --- | --- | --- |
| 1–2 | 7/7 passed (2026-11-28) | `docs/traceability.md` |
| 3 | 23/23 passed (2026-11-28) | `docs/lesson-03-traceability.md` |
| 4 | 32/32 passed (2026-11-28) | `docs/lesson-04-traceability.md` |
| 5 | 45/45 passed (2026-11-28) | `docs/lesson-05-traceability.md` |
| 6 | 75/75 passed (2026-11-29) | `docs/lesson-06-traceability.md` |
| 7 | 92/92 passed (2026-11-29) | `docs/lesson-07-traceability.md` |
| 8 | 119/119 passed (2026-11-29) | `docs/lesson-08-traceability.md` |

## Lesson 9 requirement and acceptance records

| Requirement / Reference | Implementation / Artifact | Verification / Evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| AC-010 | `tests/CampusEvents.Tests/` — 119 retained cases + 18 new Lesson 9 cases in `Lesson09HttpTests.cs` | 2026-11-29, developer's Windows machine: `dotnet test` → TRX `l9.trx`: **137 discovered, 137 passed, 0 failed, 0 skipped**. The slowest case is the rate-limit recovery test (≈7.3 s, real 3-second window). | VERIFIED (LOCAL + CI) | GitHub Actions *CEMS CI* run #1 (id 46324273521), triggered by PR #1 `lesson-09` → `main` on 2026-11-29: **Success** in 11 min 40 s on `windows-2025` with LocalDB (restore, Release build, all tests, publish). PR merge commit `33736e983eb18ef4b8775ea637882b3f2797b631`; Release ZIP SHA-256 `0D7653FF45C40464EC379B2972BA0E2A3742FD8AFDBA1C947DA7D9F9853A28EF`; 2 artifacts (TRX results and Release ZIP). One annotation: a Node.js 20 deprecation warning for `actions/upload-artifact@v4` (informational, no failure). |
| NFR-SEC-005, AC-009, SRS §11 | `HomeController.Error` sets 500; generic `Views/Shared/Error.cshtml` (heading, `role="alert"` message, "Return to Events", optional Reference); `UseExceptionHandler` outside Development | Automated: `UnexpectedFault_AndDirectErrorRoute_ReturnGeneric500` (test-only fault route with a fictional secret; checks 500, generic content, secret absent). Manual (2026-11-29): Production run on `http://localhost:5050` against a disposable, non-existent LocalDB database `CemsL9Err` → anonymous `/Events`, `/Events/Details/1`, `/Home/Error` = **500** "Something went wrong" with the recovery link; no exception type, SQL, database name, Windows user or connection string in the body. `/Account/Login` = 200. The server log holds the `SqlException 4060` detail. | VERIFIED (LOCAL) | The guide's temporary `throw` in `HomeController.Index` was replaced by the database-outage fault and the test-only fault controller, so no source edit had to be undone. Known behavior: a request that carries a still-valid auth cookie during a database outage gets a 500 with an **empty** body, because Identity's security-stamp check fails again while the error page re-executes. No information leaks. Recorded in `Production-Readiness.md`. |
| NFR-SEC-001–003, BR-AUT-001–004 | Authorization audit of all controllers: `[Authorize(Roles=Organizer)]` on management actions, `[Authorize(Roles=Administrator)]` on the three Admin controllers, owner predicate before any foreign data, `[ValidateAntiForgeryToken]` on every POST | Direct-route regression tests retained (119 inherited cases) plus Lesson 9 lock-ordering cases; the L8 browser audit of Administrator-only / Organizer-only / dual-role links and forged URLs is still valid (no authorization code changed except the lock refactor, re-tested) | VERIFIED (LOCAL) | — |
| NFR-SEC-004 | `.gitignore` (bin/obj/artifacts/publish/*.publishsettings), User Secrets, App Service settings | 2026-11-29 tracked-file review (`git ls-files`): no passwords, production connection strings, database files, roster exports or publish profiles | VERIFIED (LOCAL) | An early commit contains a LocalDB trusted connection (no credential). |
| OPS-ACCOUNT (rate limit) | Policy `account-post` (fixed window, partition = lowercase path + remote IP, 5 per 60 s by default, configurable) on POST Login and Register; 429 with `Retry-After` and a generic message | `AccountPosts_RateLimit_AllowsRefusesAndRecovers` (limit 2, window 3 s): 2 allowed, the 3rd → 429 with Retry-After and no new `AspNetUsers` row, a Login partition independent of Register, recovery after the window | VERIFIED (LOCAL) | Lockout decision in `Production-Readiness.md`. |
| OPS-HTTP-LOG | `AddHttpLogging` with RequestMethod, RequestPath, ResponseStatusCode, Duration; `CombineLogs`; `UseHttpLogging` before the exception handler | `HttpLogging_RecordsMetadataOnly_ForOk429And500`: entries for 200, 429 and 500 contain method/path/status/duration; the fictional password, antiforgery token, cookie, query value and fault detail are absent | VERIFIED (LOCAL) | Host sink/retention: see `Production-Readiness.md`. |
| OPS-DATA (security events) | Structured `Security action {Action} by {ActorId} on {TargetType}/{TargetId}: {Outcome}; trace {TraceId}` for OrganizerGrant/OrganizerRemove, AdminEventCancel and a denied RosterRead | `SecurityEvents_AreBoundedAndUseServerResolvedActor`: the actor is the server-resolved user ID; no participant email, display name or password appears | VERIFIED (LOCAL) | — |
| Application time policy (BR-EVT-002/005, BR-REG-004/006) | `ZonedTimeProvider` / `ApplicationClock`; `Cems:TimeZoneId` required in Production; approved zone **`SA Western Standard Time`** (Puerto Rico, Atlantic Standard Time, UTC−04:00, no DST) | `ZonedTimeProvider_UsesConfiguredZone_NotHostZone`, `ApplicationClock_RequiresAZoneInProduction_AndRejectsUnknownZones`, `Publish_UsesTheApplicationZone_WhenTheHostZoneDiffers` (exactly at start → refused; 1 s before → accepted) | VERIFIED (LOCAL) | Puerto Rico observes no DST, so there are no ambiguous or skipped local times. Zone approved by the developer on 2026-11-29. |
| NFR-REL-002–003, AC-005 (cross-writer coordination) | `Services/EventWriteLock.cs` shared by Register, registration Cancel, Organizer Publish/Cancel/Edit/Delete and Admin Cancel, each inside a transaction | `LifecycleWriters_ShareTheEventLock_InBothOrders` (10 cases): a separate connection holds `UPDLOCK, HOLDLOCK`; each writer is observed blocked in `sys.dm_exec_requests`, then completes correctly in both orders | VERIFIED (LOCAL) | The last-seat test `CompetingRequests_ForLastSeat_OnlyOnePersists` is retained. |
| OPS-SUPPLY | Package graph and advisory audit | 2026-11-29: `dotnet package list --vulnerable --include-transitive` → no vulnerable packages in either project (sources: nuget.org and the local SDK feed). App: Identity.EntityFrameworkCore, EF Core Design/SqlServer 10.0.13, System.Security.Cryptography.Pkcs 9.0.21. Tests: Mvc.Testing 10.0.0, TimeProvider.Testing 10.0.0, xunit 2.9.3, Test.Sdk 17.14.1, coverlet 6.0.4. Tool: dotnet-ef 10.0.13. | VERIFIED (LOCAL) | Release ZIP SHA-256 is recorded by CI in the run summary. |
| NFR-ACC-001–003, NFR-COM-002, OPS-ACCOUNT (manual) | Catalog, Details, Login, Register | 2026-11-29 ≈18:55, Development: 6 × Tab from the catalog reaches the nav links with a visible 3 px focus outline; no unlabeled input/select on the catalog; `h1` "Upcoming Campus Events". At 375 px: `/Events`, `/Events/Details/1`, `/Account/Login`, `/Account/Register` scroll width 371 px (no horizontal scroll). Manual rate limit with the fictional `nobody-l9@example.test`: POSTs 1–5 → 200 "Invalid login attempt.", POSTs 6–7 → **429** "Too many attempts. Please try again later." with `Retry-After: 60`; `GET /Events` meanwhile 200; after the window (18:57:56) → 200 again. | VERIFIED (LOCAL) | Same generic message for every email. |
| NFR-PER-001 | Public browse/Details | See [Performance](#performance) | PARTIAL | — |
| NFR-COM-001 | Standard HTML/CSS | 2026-11-29 ≈19:10: **Microsoft Edge 158.0.4370.45** (64-bit, Windows 11 26H2, build 26300) against `http://localhost:5048`: catalog search + Category filter, Details for Library Research Night (capacity 60 / current 0 / remaining 60, Register button), sign-in as `juan@example.test`, My Registrations, Logout — performed by the developer, screenshot reviewed. Second browser: built-in Chromium 156 pane (Lessons 2–9). | VERIFIED (LOCAL) | Both are Chromium-based engines, as Edge and Chrome are; Firefox not tested. |
| AC-012 | `cems-ci.yml` (Windows runner, LocalDB, Release build, tests, publish, ZIP and SHA-256); `cems-deploy-azure.yml` (CI → OIDC login → `webapps-deploy` → live `/Events` check) | Not executed yet | PARTIAL | Azure host details are in the deployment record below. |

## Performance

| Measurement context | Actual value |
| --- | --- |
| Environment and date | 2026-11-29 ≈18:56, developer laptop (Windows 10.0.26300), Development run `http://localhost:5048`, LocalDB `CampusEventsDb`, single user, warm server |
| Event / current Registration counts | Development dataset: 5 public (Published, upcoming) Events out of ≈67 total; a few current Registrations — far below the SRS 500 / 2,000 |
| Timing instrument | Built-in Chromium 156 browser pane: `fetch` + `performance.now()`, 1 warm-up + 10 timed anonymous requests each (server time + transfer, no rendering) |
| Browse `/Events` durations | Size 10: min 7 / median 8 / max 15 ms. Size 50: 7 / 9 / 10 ms. `search=a&pageSize=25`: 7 / 8 / 12 ms. All 200 |
| Details `/Events/Details/{id}` durations | `/Events/Details/1`: min 6 / median 7 / max 9 ms, 200 |
| Interpretation | Far under the ≈2 s target, but the SRS dataset (500 Events / 2,000 Registrations) was not loaded, so NFR-PER-001 stays PARTIAL. Because the query pages in SQL (NFR-PER-002), only 10–50 rows are materialized whatever the table size. |

## Deployment record

| Deployment field | Observed value |
| --- | --- |
| Host and environment | Resource group `rg-cems-oscar` (Azure for Students). Web App `cems-oscar-pr`: Windows App Service, Free F1, .NET 10, Brazil South, `ASPNETCORE_ENVIRONMENT=Production`, `Cems__TimeZoneId=SA Western Standard Time`, connection string `DefaultConnection` for `cems_runtime` set only in App Service. Azure SQL server `sql-cems-oscar` / database `cemsdb` (free offer, auto-pause), France Central; firewall limited to the Web App outbound IPs and the administrator's client IP. GitHub → Azure: OIDC through managed identity `id-cems-github` (federated credentials for `OscarGRO/campus-events`, branch `main`; *Website Contributor* on the Web App only) |
| Live URL | <https://cems-oscar-pr-faapeqc3cxcvbfeu.brazilsouth-01.azurewebsites.net> (unique default hostname assigned by App Service) |
| Application commit and Release artifact | *CEMS Azure Deploy* run #2 (id 46348938342, `workflow_dispatch` on `main`, 2026-11-30, 13m46s, success): CI job 12m1s, deploy job 1m40s including the live `/Events` check. Commit `4651aab04057238532297268b5e6a3370dfa1a2c` (merge of PR #1). Artifact `cems-release-4651aab…` 31.7 MB, artifact digest `sha256:ab6c0e417d78c0586ec9126bcc7334e7e195a518336f34e73ed9531401291316`. Run #1 (push on merge) failed at Azure login because the OIDC identity and secrets did not exist yet |
| Target schema / migration check | 2026-11-29: idempotent script (`dotnet ef migrations script --idempotent`) run by the server admin with `sqlcmd -I`; the first run without `-I` stopped with error 1934 (QUOTED_IDENTIFIER). Verified afterwards: 4 rows in `__EFMigrationsHistory`, 11 tables, 5 application indexes; `cems_runtime` created with `db_datareader` + `db_datawriter` only |
| Startup and smoke-test date | 2026-11-30: `/Events` answered 200 after deployment (workflow live check and a manual visit). 2026-12-04: live smoke test of UC-001–UC-008 completed (see next row). 2026-12-05: *CEMS Azure Deploy* run #3 (id 47467246918, push of `b93edab`) succeeded: CI 11m21s, deploy 59s including the live check |
| Actor workflows and persisted-row evidence | 2026-12-04 on the live site: UC-002 a new account registered through `/Account/Register` and signed in (row present in `AspNetUsers`); first Administrator bootstrapped by the SQL admin (roles `Organizer` and `Administrator` inserted, then a new sign-in shows Organizer Events and Administration); UC-007 Categories Academic, Sports and Social created; UC-005 three Events saved as Draft, two published; UC-001 the public list shows exactly the two Published Events and the Category filter lists the three Categories. Two Participant accounts were then registered: UC-003 both registered for the Capacity-2 Event (now full); UC-004 one also registered for a second Event, saw both in My Registrations and cancelled one; UC-006 the Organizer roster lists both Participants; UC-008 Administration → Manage Events lists all three Events with their statuses. Query-editor check as server admin: 3 users; Capacity-2 Event has exactly 2 Registration rows; the cancelled Registration row is gone; the Draft Event has none |
| Blocking issues or follow-up | Free tier cold start: after idle, the first request can time out while the app and the auto-paused database resume; a reload succeeds. Run #1 failure explained above (no code change needed) |

## Lesson 10 records

| Requirement / reference | Implementation / artifact | Verification / evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| Deployment path | Hybrid: portal provisioning + *CEMS Azure Deploy* (OIDC) | Successful deploy runs on `main`: 2026-11-30 (#2), 2026-12-05 (three runs), 2026-12-07 (`717c25d`, run 47846184460) | VERIFIED | Manual, automated (Bicep) and AI agent paths not executed; see `Operations-SOP.md` |
| CI failure gate (AC-010) | `cems-ci.yml` | 2026-12-07, PR #2 from disposable branch `ci-gate-demo` (commit `18d990f`, `SameUser_CannotRegisterTwice` assertion changed to expect 2): CI run 47960721276 failed at the test step; publish, package and Release upload were skipped; only `cems-test-results-…` was uploaded. PR closed without merging | VERIFIED | Passing run on the corrected code: the Lesson 10 PR run |
| Release integrity | `cems-ci.yml` uploads `cems-release.sha256`; `cems-deploy-azure.yml` step "Verify Release ZIP checksum" | Pending the first deploy run of the Lesson 10 commit | IMPLEMENTED—UNVERIFIED | |
| Persistence across redeploy (AC-008) | Azure SQL `cemsdb`, separate from the deployed ZIP | Events and Registrations created on 2026-12-04 (≈02:10–02:45 UTC on 12-05) were still present after four later deploys; 2026-12-07 after `717c25d`: 14 Published Events listed, Intramural Basketball shows 2 of 2 registrations, Gohan's Martial Arts Workshop present | VERIFIED | |
| Session after redeploy | App Service default Data Protection key ring | 2026-12-07: a browser-session login from 2026-12-04 was no longer valid, but it was a non-persistent cookie and the browser was restarted in between | INCONCLUSIVE | Repeat with a login made just before a deploy |
| Static asset delivery | `Program.cs`: `MapStaticAssets()` + `.WithStaticAssets()`; `UseStaticFiles()` removed (`717c25d`) | Before/after headers on the live site (see `Production-Readiness.md` §4) | VERIFIED | |

## Evidence context

Date: 2026-11-29 | Environment / dataset: Windows 10.0.26300, .NET SDK 10.0.203 (runtime 10.0.7), `net10.0`, SQL Server Express LocalDB 17.0.1000.7; Development database `CampusEventsDb` with all 4 migrations; tests on per-test GUID databases; fixed test clock 2026-04-15 12:00 in UTC−04 | Procedure: `dotnet build`, `dotnet test --logger trx`, package audit commands, Production-mode run with `--no-launch-profile` and a disposable database, built-in browser pane | Observed outcome: as recorded above | Commit / repository reference: branch `lesson-09`, commit "Lesson 09: Implemented and Verified"

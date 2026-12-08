# CEMS — Production readiness register

This register records the operating decisions that the SRS does not number. SRS statuses live in [`/RTM.md`](../RTM.md) and [`Project1-Traceability.md`](Project1-Traceability.md). Status values used here: `VERIFIED`, `NOT VERIFIED`, `INCONCLUSIVE`, `NOT APPLICABLE`, `BLOCKED—HOST NOT SPECIFIED`, `BLOCKED—POLICY UNDECIDED`.

In this course project one person — the developer (Oscar) — holds every operational role. The owner column names the role so the duties stay distinct, even though the same person fills them.

## 1. Operational control register

| Control ID | Owner (role) | Environment and artifact | Check / observation | Status | Decision or next action |
| --- | --- | --- | --- | --- | --- |
| OPS-ACCOUNT | Application maintainer | `account-post` limiter on POST Login/Register; `AccountPosts_RateLimit_AllowsRefusesAndRecovers` | Allowed → 429 with `Retry-After` → recovered; rejected create wrote no user row (2026-11-29) | VERIFIED | Budget 5 POSTs / 60 s per path + client IP (configurable). Identity lockout stays off; see §6. |
| OPS-HTTP-LOG | Application / host operator | `UseHttpLogging` with method, path, status, duration; `HttpLogging_RecordsMetadataOnly_ForOk429And500` | 200/429/500 entries recorded; password, token, cookies, query value, roster email and fault text absent (2026-11-29) | VERIFIED (local) | Production: the category inherits `Microsoft.AspNetCore: Warning` from `appsettings.json`, so it is off unless an operator enables it for diagnosis; App Service log stream is visible only to the subscription owner; filesystem logs, if enabled, auto-off after 12 h. |
| OPS-PRIV | Deployment operator / DBA | Azure SQL: server admin (Microsoft Entra / SQL admin) for migrations; contained user `cems_runtime` (`db_datareader`, `db_datawriter`) for the app | 2026-11-29: `cems_runtime` created with `db_datareader` + `db_datawriter` only. 2026-12-04: the live app, connected as `cems_runtime`, read and wrote rows (accounts, Categories, Events, Registrations). Query editor signed in as `cems_runtime`: `USER_NAME()` = `cems_runtime`, `SELECT COUNT(*) FROM Events` = 3; `CREATE TABLE PrivilegeProbe (Id int)` → "CREATE TABLE permission denied in database 'cemsdb'" | VERIFIED | Schema changes stay with the server admin only. |
| OPS-SECRETS | Host operator | App Service Application Settings (encrypted at rest, hidden in the portal); GitHub OIDC (no publish profile, no client secret) | 2026-11-29/30: connection string and settings exist only in App Service; GitHub holds only `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` (secrets) and `AZURE_WEBAPP_NAME` (variable); login through managed identity `id-cems-github`, federated to `OscarGRO/campus-events` branch `main`, *Website Contributor* on the Web App only; deploy run #2 succeeded with it. 2026-12-04 Web App → Configuration: HTTPS only = On, minimum inbound TLS 1.2 (site and SCM), SCM and FTP basic-auth publishing credentials Off, FTP state FTPS only | VERIFIED | Keep these settings; no secret in GitHub except the three OIDC identifiers. |
| OPS-DATA | Data / privacy owner | §5 data inventory; `SecurityEvents_AreBoundedAndUseServerResolvedActor` | Security events contain IDs and outcomes only (2026-11-29) | VERIFIED (local) | Retention: Registrations are kept while the course deployment exists and are deleted with the resource group after grading. Only fictional accounts are used. |
| OPS-SUPPLY | Release maintainer | NuGet audit; CI ZIP SHA-256; deploy-time checksum step | No vulnerable packages (2026-11-29). Lesson 10: CI uploads `cems-release.sha256` with the ZIP and the deploy job verifies it before deploying | VERIFIED | Repeat the audit before each release; digest recorded and verified per run. |
| OPS-TIME | Application maintainer | `Cems:TimeZoneId` = `SA Western Standard Time` | Startup throws in Production if it is missing or unknown; zone tests pass | VERIFIED (local) | Same value must be set in App Service. |
| OPS-RECOVERY | DBA / operations / security owner | `Operations-SOP.md`, `Recovery-and-Incident-Response.md`; Azure SQL automatic backups (PITR) | Tabletop recorded in `lesson-09-exercises.md` | VERIFIED (tabletop) | RPO/RTO below; a live restore rehearsal is optional and must use a separate database. |

## 2. Configuration inventory (names only — never values)

| Configuration or asset | Development source | Production owner or source | Required review |
| --- | --- | --- | --- |
| `ConnectionStrings:DefaultConnection` | User Secrets (LocalDB, trusted connection) | App Service setting `ConnectionStrings__DefaultConnection` → Azure SQL as `cems_runtime`, `Encrypt=True` | Points to `cemsdb`; least privilege; never in Git, chat or video |
| `SeedAccounts:*` | User Secrets | **Not set.** Seeding runs only in Development | Production admin is bootstrapped by SQL (SOP §Change) |
| `ASPNETCORE_ENVIRONMENT` | `launchSettings.json` (Development) | App Service setting `Production` | Exception handler + HSTS active; no seeding |
| `Cems:TimeZoneId` | Not required (host zone) | App Service setting `Cems__TimeZoneId=SA Western Standard Time` | Windows zone ID valid on Windows App Service; UTC−4, no DST |
| `RateLimiting:AccountPost:*` | Defaults 5 / 60 s | Defaults (optional override) | Shared campus NAT may share a budget |
| Identity application cookie | Defaults: `HttpOnly`, `SameSite=Lax`, secure when the request is HTTPS | Same; App Service HTTPS Only makes every request HTTPS | Sliding 14-day expiry (Identity default) |
| Data Protection key ring | `%LOCALAPPDATA%\ASP.NET\DataProtection-Keys` | App Service persists keys in `%HOME%\ASP.NET\DataProtection-Keys` (shared storage, survives restart, shared across instances) | Keys are not encrypted at rest on App Service; acceptable for the course. A production system would add a key vault for key encryption. |
| TLS, ports, SQL network | Kestrel `http://localhost:5048` | App Service TLS termination; Azure SQL firewall: "selected networks" with only the Web App outbound IPs + the developer's IP during migration | No "Allow all Azure services" shortcut |
| GitHub → Azure deployment | — | OIDC federated credential on a user-assigned identity, scoped to `main`; secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`; variable `AZURE_WEBAPP_NAME` | The identity's role assignment is limited to the Web App (check it in the Azure portal after setup) |

## 3. Privilege matrix

| Authority | CEMS responsibility | Privileges that belong elsewhere |
| --- | --- | --- |
| Application runtime SQL principal (`cems_runtime`) | SELECT/INSERT/UPDATE/DELETE needed by EF Core and Identity requests | Schema migration, `db_owner`, server admin |
| Migration / deployment SQL principal (Azure SQL server admin) | Apply the reviewed idempotent migration script during an approved release | Everyday web requests — its credential is never placed in App Service |
| Azure SQL logical-server administrator / DBA | Firewall, backups, restore, creating contained users | Being the application's connection identity |
| Identity / security authority (Azure subscription owner) | Grant the first CEMS Administrator; review role assignments | Automatic equivalence with the CEMS `Administrator` role |
| Data / privacy owner (course instructor for grading data) | Approve who sees rosters and how long data is kept | Authority from knowing a database password |

The SQL `sysadmin`/server admin is **not** the CEMS `Administrator` role, and the CEMS Administrator cannot alter the database. A CEMS Administrator can grant itself `Organizer` and so obtain the dual-role roster exception; the security event `OrganizerGrant` makes that visible, and the incident playbook covers it.

## 4. Network, TLS and host assumptions

- Static assets (2026-12-07, live site, built-in browser): with `UseStaticFiles()` in front of routing, `/css/site.css` and `/js/site.js` returned 200 with ETag, gzip (applied by the host) and no `Cache-Control`. After commit `717c25d` (assets served only by `MapStaticAssets()`): Brotli precompressed (`Content-Encoding: br`), `Cache-Control: no-cache` with ETag, and a conditional request returns 304. Razor emits `site.css?v=<content hash>` (`asp-append-version`), so the URL still changes when the file changes.

- One App Service instance (F1 cannot scale out), so the in-memory rate limiter acts as a single global budget per path and IP.
- In-process hosting on Windows App Service: the client IP and HTTPS scheme come from IIS/ANCM. CEMS does not read `X-Forwarded-For`.
- HSTS and `UseHttpsRedirection` are active in Production; App Service "HTTPS Only" is also enabled.
- Known behavior during a database outage: a request with a still-valid auth cookie gets an empty-body 500 (the security-stamp check fails again while the error page runs). An anonymous request gets the generic error page. Neither leaks details.

## 5. Data inventory

| Data or association | Used for | Ordinary authorized audience | Exposure and retention decision |
| --- | --- | --- | --- |
| `ApplicationUser.DisplayName`, `Email` | Sign-in, display, roster | Account holder; owning Organizer / dual-role on the roster | Fictional accounts only in demos and screenshots; deleted with the deployment |
| Identity roles and login state | Authorization | Server; Administrators via the role page | Role changes logged as security events (IDs only) |
| `Event.OrganizerId` | Ownership decisions | Server; management views | Not printed in logs except as a target/actor ID |
| `Registration` (user, Event, `CreatedAt`) | Capacity, My Registrations, roster | Participant (own); authorized Organizer | Current rows only; a cancelled registration is deleted (no hidden history) |
| Security events | Accountability | Subscription owner via the log stream | No names, emails, passwords, cookies or rosters |
| Azure SQL backups, evidence screenshots | Recovery, grading | Developer / instructor | Backups follow the database's Azure retention setting (confirm it on the database's Backups page); everything is removed with the resource group |

## 6. Account-security decision

`PasswordSignInAsync(..., lockoutOnFailure: false)` is kept. Abuse is limited by the HTTP budget (5 POSTs per minute per path and client IP), and the response is identical for an unknown email and a wrong password, so it does not reveal whether an account exists. Enabling lockout would let anyone lock out a classmate by guessing; MFA and email confirmation need an institutional identity system and are out of scope.

## 7. Recovery objectives

| Item | Value |
| --- | --- |
| RPO (maximum data loss) | ≈10 minutes (Azure SQL point-in-time restore granularity) |
| RTO (time to usable service) | ≈1 hour for the course deployment (restore to a new database, update the connection setting, restart) |
| Owner | Developer, acting as DBA/operator |

## 8. Release decision record

| Control | Responsible owner | Evidence / location | Decision or outstanding action |
| --- | --- | --- | --- |
| HTTP/account abuse control | Application maintainer | `Lesson09HttpTests`, §6 | Go |
| Application and SQL privileges | Deployment operator / DBA | §3, SOP Preflight | Go once `cems_runtime` is created and checked |
| Authentication sessions and key ring | Host security owner | §2 | Go (App Service persisted key ring) |
| Participant information | Data / privacy owner | §5, redaction tests | Go — fictional data only |
| Database recovery | DBA / backup operator | §7, runbook | Go — PITR available |
| Incident response | Security / operations owner | Playbook, tabletop | Go |

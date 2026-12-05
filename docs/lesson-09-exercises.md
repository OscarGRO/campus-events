# Lesson 9 — Exercise deliverables

The guide asks for the authorization-regression exercise, two more exercises, and the Administrator-compromise tabletop. Selected: **1** (regression), **2** (request budget), **3** (database privileges), **5** (tabletop).

## 1. Diagnose and repair an authorization regression

**Disposable regression (local working copy only, never committed):** in `EventsController.LoadOwnedEventForUpdateAsync`, the owner predicate was removed:

```csharp
// Regression: any Organizer could load any Event for update.
return eventItem;               // was: eventItem?.OrganizerId == organizerId ? eventItem : null;
```

**Lost boundary:** BR-AUT-002 / NFR-SEC-001. The `[Authorize(Roles = Organizer)]` role check still passes for every Organizer. Only the row-ownership predicate stops a foreign Organizer, so removing it opens `POST /Events/Edit/{id}` and `POST /Events/DeleteConfirmed/{id}` to every Organizer. The GET pages use their own owner-scoped query and still return 404. That is the trap: in the browser everything looks protected, but a hand-made POST would succeed.

**Focused tests:** `Edit_ForeignOrIneligibleEvent_DoesNotMutate` (foreign, cancelled) and `Delete_RefusesPublishedCancelledAndForeign` (published, cancelled, foreign). Both send the POST directly with a valid token and compare the stored row with a snapshot.

```cmd
dotnet test .\tests\CampusEvents.Tests\CampusEvents.Tests.csproj --filter "FullyQualifiedName~Edit_ForeignOrIneligibleEvent_DoesNotMutate|FullyQualifiedName~Delete_RefusesPublishedCancelledAndForeign"
```

| Run | Code | Result |
| --- | --- | --- |
| Red (2026-11-29 18:50) | Regression applied | 5 run: **2 failed**, 3 passed. Failed: `Edit_ForeignOrIneligibleEvent_DoesNotMutate(foreign)` and `Delete_RefusesPublishedCancelledAndForeign(foreign)`, both `Expected: NotFound, Actual: Found` — the foreign Organizer's POST was accepted (302 redirect) instead of being refused with 404. The owned-Event cases (published, cancelled) still passed, which shows the regression affected only the ownership boundary. |
| Green (2026-11-29 18:53) | Predicate restored (identical to the committed source) | 5 run: **5 passed**, 0 failed (`l9-green.trx`) |
| Cumulative | Restored | 137/137 passed (2026-11-29) |

**Repair:** restore the single predicate at the server boundary. No endpoint, view or validation changes.

**Challenge:** replacing the refusal with the generic 500 page would be wrong. SRS §11 asks for a controlled not-found or access-denied response that leaves data unchanged; a 500 tells the user nothing, hides a *known* condition among real faults, and an exception thrown after `SaveChanges` would not undo a write that had already been committed.

## 2. Choose a fair account-request budget

| Partition key | Advantage | Failure mode |
| --- | --- | --- |
| Client IP (current choice, plus path) | Works before sign-in; stops one machine flooding | Students behind one campus NAT share the budget, so a busy lab could be refused (false positive); a botnet spreads across many IPs |
| Submitted email / username | Protects one targeted account no matter where the attack comes from | Anyone can exhaust a victim's budget (a denial of service against that person); the key comes from the attacker |
| Authenticated user | Fair per person for signed-in actions | Useless for Login/Register, which happen before authentication |

**429 response:** "Too many attempts. Please try again later." with a `Retry-After` header. It is the same for every email, so it does not reveal whether an account exists. Other pages, such as `/Events` and an already signed-in session, keep working.

**Lab budget vs production:** the test uses 2 requests per 3 seconds only to keep the test fast. The configured default is 5 per minute per path and IP. A real campus would set it from traffic logs (peak sign-ins per lab IP) and might add a per-account counter. Tested in `AccountPosts_RateLimit_AllowsRefusesAndRecovers`: allowed → 429 → recovered (2026-11-29, passed).

## 3. Trace excessive database privileges

**Scenario problem:** the web app connects as `db_owner` and also runs migrations with that credential. A SQL injection or a stolen App Service setting would then allow `DROP TABLE` or the creation of new users.

| Need | Principal | Minimum rights |
| --- | --- | --- |
| Catalog, Details, Registration, Identity sign-in and sign-up, role changes, Category CRUD | `cems_runtime` (contained user) | `db_datareader` + `db_datawriter` |
| Apply EF Core migrations | Azure SQL server admin, used from the portal Query editor only during a release | DDL (`db_owner` on the database) |
| Firewall, backups, restore, creating users | Server admin / subscription owner | Server level |

**Deployment change:** CEMS never calls `Database.Migrate()` at startup. The migration script is generated with `dotnet ef migrations script --idempotent` and run by the admin (see `Operations-SOP.md`). The admin password is never stored in App Service.

**Safe check (to run after deployment, in the Query editor signed in as `cems_runtime`):**

```sql
SELECT COUNT(*) FROM Events;                         -- expected: works
CREATE TABLE PrivilegeProbe (Id int);                -- expected: CREATE TABLE permission denied
```

Then register for an Event through the live site: success proves that writes work. Result (2026-12-04): writes through `cems_runtime` work on the live site (account registration, Categories, Events created and published, Event registrations created and cancelled). Probe as `cems_runtime` in the Azure Query editor: `SELECT COUNT(*) FROM Events` returned 3; `CREATE TABLE PrivilegeProbe` failed with "CREATE TABLE permission denied in database 'cemsdb'". Least privilege confirmed.

## 5. Tabletop — compromised Administrator account

Date: 2026-11-29. Participants (one person playing every role): application operator, identity/security authority, database operator, privacy owner. Procedure: `Recovery-and-Incident-Response.md` § B.

| Time (T+) | Event / decision | Role |
| --- | --- | --- |
| 0 min | Log stream: `OrganizerGrant by A on User/A: Succeeded` — a self-grant | Operator detects |
| 2 min | Assume compromise. A second Administrator removes Organizer and Administrator from A | Security authority |
| 4 min | Server admin runs `UPDATE AspNetUsers SET SecurityStamp = NEWID() WHERE Id = 'A'` → A's session is rejected at the next security-stamp check | Database operator |
| 5 min | Export the matching log lines (IDs, trace IDs, times) to a private location; no roster copy | Operator (evidence custody) |
| 10 min | Determine which Event IDs A could read (Events not owned by A during the window); the list of affected participants goes to the privacy owner only | Security authority |
| 15 min | Privacy owner decides on notification, following institutional policy | Privacy owner |
| 20 min | Password reset through a trusted channel; the role is restored only after review | Security authority |
| Verify | A (Administrator-only again) requests `/Events/Registrations/<foreign id>` → Access Denied | Operator |

**Comparison:** a "no self-grant" rule (an Administrator cannot change its own roles) is one line of code and stops this exact path, but a compromised Administrator could still grant Organizer to a second account it controls. An independently governed workflow (a second approver, or role changes made only by the identity authority) also stops that, at the cost of slower administration. Recommended follow-up: forbid self-grants now; use two-person approval if the system goes beyond the course.

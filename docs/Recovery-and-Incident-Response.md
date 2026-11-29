# CEMS — Outage and restore runbook, and security incident playbook

Owner for every step: the developer, acting as application operator, DBA and security owner. Work with the least privilege that the step needs: read logs first, and use the SQL server admin only to run a restore or a reviewed script.

## A. Outage / restore runbook

### Symptoms this runbook covers

| Symptom | Likely cause |
| --- | --- |
| Every page shows "Something went wrong" (HTTP 500) | Database unreachable (firewall, paused free database, wrong connection setting) or a startup/configuration error |
| App does not start ("HTTP Error 500.30") | Missing `Cems__TimeZoneId` in Production (startup throws by design), bad connection-string format, failed deployment |
| 500 only on pages that use a new column/table | Migration not applied (schema older than the code) |
| Catalog empty but no error | Wrong database or restored to an old point |

### First safe checks (non-destructive, in this order)

1. Open `https://<app>.azurewebsites.net/Events` and note the time and status code.
2. Azure portal → Web App → **Overview**: state *Running*? → **Deployment Center / GitHub Actions**: which commit was last deployed, and did it succeed?
3. Web App → **Log stream** (or *Diagnose and solve problems → Application Event Logs*): look for `SqlException` (number 40615 = firewall, 4060 = database name/login, 40613 = database unavailable/paused) or `InvalidOperationException` from `ApplicationClock`.
4. Web App → **Configuration**: confirm the setting *names* exist; do not copy values anywhere.
5. SQL database → **Overview**: status *Online* or *Paused* (free-offer limit reached)? → **Networking**: are the Web App's outbound IPs still listed?
6. Query editor (read only): `SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;` and compare it with `src/CampusEvents/Migrations`.

### Fixes by cause

| Cause | Fix |
| --- | --- |
| Firewall | Add the missing outbound IP to the SQL server firewall |
| Paused free database | Wait for the monthly reset, or switch the free-offer behavior to "continue with charges" only with the budget owner's approval |
| Missing setting | Add it in Configuration; App Service restarts the app |
| Migration mismatch | Run the reviewed idempotent script (SOP Change (a)) as the server admin |
| Bad release | Redeploy the previous good commit (SOP Respond) |

### Isolated restore (lost or damaged rows)

1. Choose the recovery point (time just before the damage). Record it.
2. SQL database → **Restore** → point-in-time → **new database name** (for example `cemsdb-restore-<date>`). Never overwrite `cemsdb`.
3. In the Query editor on the restored copy, check:
   - `SELECT COUNT(*) FROM Events; SELECT COUNT(*) FROM Registrations; SELECT COUNT(*) FROM AspNetUsers;`
   - `SELECT r.Name, COUNT(*) FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId GROUP BY r.Name;`
   - No over-capacity Event: `SELECT e.Id FROM Events e JOIN Registrations g ON g.EventId = e.Id GROUP BY e.Id, e.Capacity HAVING COUNT(*) > e.Capacity;` (expect no rows)
   - Every Event has a valid Category: `SELECT COUNT(*) FROM Events e LEFT JOIN Categories c ON c.Id = e.CategoryId WHERE c.Id IS NULL;` (expect 0)
   - `SELECT MigrationId FROM __EFMigrationsHistory;` matches the deployed code.
4. Create the `cems_runtime` user in the restored database (contained users are restored with it; confirm it exists), then point `ConnectionStrings__DefaultConnection` at the restored database name and restart.
5. Smoke-test as in SOP Verify. Keep the damaged database until the incident is closed, then delete it.

The restored copy contains participant data: the same access rules apply to it as to production. A redeployment of the application binary never brings back deleted rows.

## B. Security incident playbook — Administrator self-grant and foreign roster access

**Scenario.** An Administrator account unexpectedly grants itself `Organizer` and then opens the registration roster of an Event owned by someone else (allowed by the dual-role exception, so no error is shown).

| Phase | Action | Who |
| --- | --- | --- |
| Detect | The log stream shows `Security action OrganizerGrant by <A> on User/<A>: Succeeded` (actor = target). Successful roster reads are not security events (only denials are), so the follow-up GET `/Events/Registrations/<id>` appears only if HTTP logging was enabled. For that reason, treat any self-grant as suspect on its own. | Operator |
| Contain | As another Administrator (or via SQL as server admin, if the account itself is suspect): remove `Organizer` from `<A>`; remove `Administrator` from `<A>` if compromise is likely. Force sign-out by updating the account's `SecurityStamp` (`UPDATE AspNetUsers SET SecurityStamp = NEWID() WHERE Id = '<A>'`); the existing cookie fails validation within the Identity validation interval. Reset the password through a trusted channel. | Security owner |
| Preserve | Save the relevant log lines (IDs, times, trace IDs, outcomes only). Do not copy the roster itself. Note the App Service log retention so the evidence is exported before it rolls over. | Operator |
| Investigate | Was the password reused or leaked? Which Events' rosters were opened? Were other roles granted? Check `AspNetUserRoles` for unexpected rows. | Security owner |
| Credentials and keys | If the SQL runtime password or a GitHub/Azure credential may be exposed, rotate it (new `cems_runtime` password → update the App Service setting). The OIDC setup has no long-lived deployment secret to rotate. | Host operator |
| Escalate | The disclosure decision (which participants' data was seen, whether to notify) belongs to the data/privacy owner (the instructor for this course). The developer does not invent recipients or deadlines. | Privacy owner |
| Recover | Restore the correct role assignments; confirm the account can sign in only with the new password; confirm the roster page refuses it again (Administrator-only → Access Denied). | Operator |
| Review | Consider forbidding self-grants (an Administrator cannot change its own roles) or requiring a second Administrator; record the decision. | All |

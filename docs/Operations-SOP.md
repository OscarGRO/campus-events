# CEMS — Deployment standard operating procedure (SOP)

Use this procedure for every approved change to the deployed CEMS. Target: Azure App Service (Windows, Free F1, .NET 10) and Azure SQL Database `cemsdb`, all in one resource group. Pipeline: `.github/workflows/cems-ci.yml` (quality gate and Release ZIP) and `.github/workflows/cems-deploy-azure.yml` (CI again, then OIDC deployment). Never put secret values in this file, in Git, in chat or in a video.

| Stage | Operator action | Required handoff information |
| --- | --- | --- |
| Approve | Merge the reviewed pull request into `main` only after the CI check `build-test-publish` is green. The developer is the change owner; the PR review is the approval. | PR link, release commit SHA, CI run link |
| Preflight | (1) In the Azure portal, confirm the Web App and SQL server/database names belong to this project. (2) Confirm the App Service settings exist: `ASPNETCORE_ENVIRONMENT`, `ConnectionStrings__DefaultConnection`, `Cems__TimeZoneId` (check names only). (3) If the release adds a migration: generate the script, review it, and note the current restore point (time) for point-in-time restore. | Settings checklist, migration list, restore-point time |
| Change | (a) **Schema:** from the solution root run `dotnet ef migrations script --idempotent --project src\CampusEvents --startup-project src\CampusEvents -o artifacts\cems-migrate.sql`, review it, then run it in the Azure portal Query editor signed in as the **server admin** (never as `cems_runtime`). (b) **Application:** pushing to `main` starts *CEMS Azure Deploy*; it reruns CI and deploys exactly the ZIP that CI built (`cems-release-<sha>`). | Script file (not committed), Query editor result, deploy run link, ZIP SHA-256 from the CI summary |
| Verify | The workflow's live check must get 200 from `/Events`. Then by hand: `/Events` catalog and Details; sign in as Participant, register and cancel; Organizer Manage; Administrator `/Admin`; a refused action (for example a foreign Event ID → 404). Refresh to confirm persisted rows. In the Query editor: `SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;` | Smoke-test results with time, schema version, any trace IDs |
| Respond | Startup or smoke failure: stop and do not continue mutations. A bad application version is redeployed from the previous good commit (re-run *CEMS Azure Deploy* on it with `workflow_dispatch`, or revert the commit on `main`). Bad data or a destructive migration needs a database restore (see the runbook). | Trigger, decision, preserved evidence |

## First-time setup (one time only)

1. **Subscription:** Azure for Students, state *Active*. Set a cost budget alert (for example USD 5) on the subscription.
2. **Resource group:** one group (`rg-cems-oscar` was used). Azure for Students only allows certain regions (policy), and the free SQL offer and the F1 quota may not exist in the same one: the actual deployment uses France Central for SQL and Brazil South for the Web App. The free database could not be created in Chile Central (`ProvisioningDisabled`), so a different allowed region was used instead of moving to the paid Basic tier; Basic (≈ USD 5/month from the student credit) remains a fallback if no region offers the free database. A failed SQL create can leave empty `DefaultResourceGroup-*` groups behind; they cost nothing and can be deleted.
3. **Azure SQL:** logical server with Microsoft Entra + SQL authentication, database `cemsdb` using the *free offer* (auto-pause when the monthly limit is reached). Networking: public endpoint, **selected networks**, add only the developer's current client IP.
4. **Schema:** generate the idempotent script (SOP Change (a)) and run it as the server admin with `sqlcmd -S tcp:<server>.database.windows.net,1433 -d cemsdb -U <admin> -I -i artifacts\cems-migrate.sql` (`-I` is required, otherwise error 1934 QUOTED_IDENTIFIER).
5. **Runtime user:** in the Query editor on `cemsdb`, as the server admin, create a contained user `cems_runtime` with a strong generated password, and add it to `db_datareader` and `db_datawriter` only. The password goes only into the App Service connection string.
6. **Web App:** Windows, runtime .NET 10, Free F1 (region with F1 quota; it does not have to match the SQL region). New apps get a unique default hostname `<name>-<hash>.<region>-01.azurewebsites.net`; the deploy workflow reads it from the deploy step output. Settings → Configuration: *HTTPS Only* On, minimum TLS 1.2. Application settings: `ASPNETCORE_ENVIRONMENT=Production`, `Cems__TimeZoneId=SA Western Standard Time`, and the connection string `DefaultConnection` (type SQLAzure, the `cems_runtime` login, `Encrypt=True`).
7. **SQL firewall:** add the Web App's *outbound IP addresses* (Web App → Networking) to the SQL server firewall.
8. **GitHub OIDC (manual, as actually done):** Deployment Center's "use available workflow" path offered no identity options, so the federation was set up by hand and nothing was saved in Deployment Center. (a) Create a user-assigned managed identity (`id-cems-github`). (b) Identity → Federated credentials → *GitHub Actions deploying Azure resources*: organization `OscarGRO`, repository `campus-events`, entity *Branch*, `main` (one credential with the new immutable-ID subject and one with the classic subject `repo:OscarGRO/campus-events:ref:refs/heads/main`). (c) Web App → Access control (IAM) → *Website Contributor* → the managed identity (scope: this Web App only). (d) GitHub → Settings → Secrets and variables → Actions: secrets `AZURE_CLIENT_ID` (identity client ID), `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`; variable `AZURE_WEBAPP_NAME`. (e) Actions → *CEMS Azure Deploy* → Run workflow.
9. **First Administrator:** register an account through the live site (`/Account/Register`; if the database was paused, the first attempt can fail, so check that the row exists in `AspNetUsers`), then in the Query editor (server admin) create the roles `Organizer` and `Administrator` if absent and insert the account's `AspNetUserRoles` row for `Administrator`. Sign out and in again.
10. **Record** the live URL in `README.md` and the deployment record in `Project1-Traceability.md`.

## Deployment paths (Lesson 10)

| Path | Who provisions | Who migrates | Who deploys | Status |
| --- | --- | --- | --- | --- |
| Manual (portal + `az webapp deploy` of a tested ZIP) | Operator in the portal | Server admin (`sqlcmd -I`) | Operator | NOT EXECUTED — the portal provisioning steps were done, but the application was never uploaded by hand |
| **Hybrid** (portal provisioning, GitHub Actions deploys) | Operator in the portal | Server admin, reviewed idempotent script | *CEMS Azure Deploy* (OIDC) after CI passes | **EXECUTED — the path used for this release** |
| Automated (Bicep + provisioning workflow + migration bundle) | Pipeline | Pipeline with a separate migration identity | Pipeline | NOT EXECUTED — candidate listings only; no `infrastructure/` folder in this repository |
| AI agent-assisted (Codex authors the automation) | Pipeline written by the agent | Same | Same | NOT EXECUTED |

Release integrity: CI writes `cems-release.sha256` next to `cems-release.zip` and uploads both; the deploy job recomputes the ZIP's SHA-256 and stops before signing in to Azure if the two differ. Failure gate: a failing test fails the CI job and skips publish/package/upload, so no ZIP exists for the deploy job (demonstrated 2026-12-07, see `Project1-Traceability.md`).

## After grading

Delete the resource group (this removes the Web App, the database and its backups) and remove the GitHub secrets and the federated credential. Only do this once the grade is final.

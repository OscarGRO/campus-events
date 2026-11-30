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
2. **Resource group:** one group (for example `rg-cems`) in a region that offers the free SQL offer and F1.
3. **Azure SQL:** logical server with Microsoft Entra + SQL authentication, database `cemsdb` using the *free offer* (auto-pause when the monthly limit is reached). Networking: public endpoint, **selected networks**, add only the developer's current client IP.
4. **Schema:** generate the idempotent script (SOP Change (a)) and run it as the server admin.
5. **Runtime user:** in the Query editor on `cemsdb`, as the server admin, create a contained user `cems_runtime` with a strong generated password, and add it to `db_datareader` and `db_datawriter` only. The password goes only into the App Service connection string.
6. **Web App:** Windows, runtime .NET 10, Free F1, same region. Settings → Configuration: *HTTPS Only* On, minimum TLS 1.2. Application settings: `ASPNETCORE_ENVIRONMENT=Production`, `Cems__TimeZoneId=SA Western Standard Time`, and the connection string `DefaultConnection` (type SQLAzure, the `cems_runtime` login, `Encrypt=True`).
7. **SQL firewall:** add the Web App's *outbound IP addresses* (Web App → Networking) to the SQL server firewall.
8. **Deployment Center:** source GitHub, repository `OscarGRO/campus-events`, branch `main`, authentication *user-assigned identity* (OIDC). If Azure commits its own workflow file to the repository, delete that file on GitHub and keep `cems-deploy-azure.yml`. In GitHub → Settings → Secrets and variables → Actions, confirm the secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` and add the variable `AZURE_WEBAPP_NAME`.
9. **First Administrator:** register an account through the live site, then in the Query editor (server admin) create the roles `Organizer` and `Administrator` if absent and insert the account's `AspNetUserRoles` row for `Administrator`. Sign out and in again.
10. **Record** the live URL in `README.md` and the deployment record in `Project1-Traceability.md`.

## After grading

Delete the resource group (this removes the Web App, the database and its backups) and remove the GitHub secrets and the federated credential. Only do this once the grade is final.

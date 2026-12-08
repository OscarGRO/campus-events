# Campus Events Management System (CEMS)

CEMS is a server-rendered ASP.NET Core MVC/Razor application with ASP.NET Core Identity, EF Core, SQL Server, project-owned CSS, and an xUnit test project. Course Project #1 (COMP2052), built lesson by lesson (branches `lesson-01` … `lesson-09`, released from `main`).

**Live deployment:** <https://cems-oscar-pr-faapeqc3cxcvbfeu.brazilsouth-01.azurewebsites.net> (Azure App Service; the first request after idle can take up to a minute while the free-tier app and database wake up).

## Repository layout

- `CampusEvents.slnx`: solution file
- `src/CampusEvents/`: MVC application (`Controllers/`, `Models/`, `Services/`, `ViewModels/`, `Views/`, `Data/`, `Migrations/`, `wwwroot/css/site.css`)
- `tests/CampusEvents.Tests/`: relational, controller and authenticated HTTP tests (each test gets its own SQL Server database)
- `.github/workflows/cems-ci.yml`: CI — build, test, publish and package the Release ZIP
- `.github/workflows/cems-deploy-azure.yml`: CD — reruns CI, then deploys that ZIP to Azure App Service
- [`RTM.md`](RTM.md): completed SRS requirements traceability matrix
- [`docs/Project1-Traceability.md`](docs/Project1-Traceability.md): Lesson 9 acceptance evidence; earlier lessons in `docs/traceability.md` and `docs/lesson-0N-*.md`
- [`docs/Production-Readiness.md`](docs/Production-Readiness.md), [`docs/Operations-SOP.md`](docs/Operations-SOP.md), [`docs/Recovery-and-Incident-Response.md`](docs/Recovery-and-Incident-Response.md): operations

## Prerequisites (versions actually used)

| Item | Version |
| --- | --- |
| .NET SDK | 10.0.203 (runtime 10.0.7); projects target `net10.0` |
| EF Core packages / `dotnet-ef` local tool | 10.0.13 (`.config/dotnet-tools.json`) |
| SQL Server | SQL Server Express LocalDB 17.0 (`(localdb)\MSSQLLocalDB`) on Windows |
| Browser | A current Chromium-based browser (Edge/Chrome) or Firefox |

Check with `dotnet --info`, `dotnet tool restore` then `dotnet ef --version`, and `sqllocaldb info MSSQLLocalDB`. On macOS/Linux, use an SQL Server instance instead of LocalDB and change the connection string.

## Clone, build and test

```cmd
git clone https://github.com/OscarGRO/campus-events.git
cd campus-events
dotnet restore
dotnet build
dotnet test .\tests\CampusEvents.Tests\CampusEvents.Tests.csproj
```

The tests need only LocalDB (or `CEMS_TEST_SQLSERVER` set to a SQL Server `master` connection). Each test creates and drops its own GUID-named database from the real migrations, with a fixed clock (2026-04-15 12:00, UTC−04). The current suite has 137 test cases.

## Development configuration (User Secrets)

All values below live in .NET User Secrets, never in tracked files. Run them from the solution root:

```cmd
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=CampusEventsDb;Trusted_Connection=True;MultipleActiveResultSets=true" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Administrator:Email" "admin@campus.local" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Administrator:Password" "<your password>" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Organizer:Email" "organizer@campus.local" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Organizer:Password" "<your password>" --project src\CampusEvents
```

Passwords need at least 8 characters with an uppercase letter, a lowercase letter, and a digit. Seeding (Categories, sample Events, the Organizer and the Administrator) runs only in the Development environment.

## Database and application

```cmd
dotnet tool restore
dotnet ef migrations list --project src\CampusEvents --startup-project src\CampusEvents
dotnet ef database update --project src\CampusEvents --startup-project src\CampusEvents -- --environment Development
dotnet run --project src\CampusEvents
```

Open the printed URL (`http://localhost:5048`) and select Events. Stop with Ctrl+C. For HTTPS, run `dotnet dev-certs https --trust` once, then `dotnet run --project src\CampusEvents --launch-profile https`.

Migrations: `InitialCemsCatalog`, `AddIdentityAuthentication`, `AddParticipantRegistrations`, `EnforceCategoryNameUniqueness`. Never use `EnsureCreated` or drop a database that has real data.

## Roles and features

- **Visitor:** `/Events` lists Published upcoming Events (start time, then Id), with Title/Location search, a Category filter, pages of 10/25/50, and First/Previous/Next/Last links that keep the criteria. `/Events/Details/{id}` shows capacity, current registrations and remaining places; Draft or missing IDs return 404.
- **Participant (any signed-in account):** register once for an eligible Event, see `/Registrations/Mine`, and cancel before the Event starts. Every capacity decision runs in a SQL Server transaction that locks the Event row, so the last place cannot be taken twice.
- **Organizer:** `/Events/Manage` lists owned Events only; create a Draft, edit, publish, cancel, delete an eligible Draft, and view `/Events/Registrations/{id}` for owned Events.
- **Administrator:** `/Admin` — all Events (10/25/50 pages) with cancellation that keeps the owner; grant or remove the Organizer role; Category create/rename/delete (unique ignoring case; an in-use Category cannot be deleted). An account that is both Organizer and Administrator may also read other Organizers' registration lists.

Roles are independent. Organizer and Administrator are granted only by an Administrator or by Development seeding; a role change takes effect at the next sign-in.

## Security, error handling and quality checks

- Server-side authorization and an owner check on every protected action; anti-forgery on every POST; Identity password hashing.
- Outside Development, unexpected faults show a generic "Something went wrong" page with HTTP 500 and no technical detail.
- Login and account-creation POSTs are rate-limited (default 5 per minute per path and client IP → HTTP 429 with `Retry-After`).
- HTTP logging records only method, path, status and duration. Security events (role grants/removals, Administrator cancellations, denied roster reads) record IDs and outcomes, never names, emails or passwords.
- The application clock uses `Cems:TimeZoneId`. In Production it is required: `SA Western Standard Time` (Puerto Rico, UTC−4, no daylight saving).
- After a dependency change, run `dotnet package list --vulnerable --include-transitive` for both projects.

Browser, accessibility, concurrency and performance evidence: see `RTM.md` and `docs/Project1-Traceability.md`.

## Release and deployment

**Local Release artifact (optional):**

```cmd
dotnet publish .\src\CampusEvents\CampusEvents.csproj -c Release -o .\artifacts\CampusEvents-Release
tar -cf .\artifacts\CampusEvents-Release.tar -C .\artifacts\CampusEvents-Release .
certutil -hashfile .\artifacts\CampusEvents-Release.tar SHA256
```

`artifacts/` is ignored by Git.

**CI/CD (GitHub Actions):**

- *CEMS CI* runs on every pull request to `main` and on demand ("Run workflow"). It uses a Windows runner with LocalDB: restore, Release build, all tests (TRX uploaded), publish, then a ZIP with its SHA-256 in the run summary.
- *CEMS Azure Deploy* runs on every push to `main` and on demand. It calls CI first. Only if CI passes does it sign in to Azure with OpenID Connect (no stored password), verify the ZIP's SHA-256 against the `cems-release.sha256` file CI uploaded with it, deploy exactly that ZIP, and check that `/Events` answers over HTTPS. A failing test stops CI before any Release ZIP is produced, so nothing can be deployed.

**Azure host** (Azure for Students): Windows App Service, Free F1, .NET 10, plus Azure SQL Database (free offer). App Service settings, set in the portal and never in Git:

| Setting | Value |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `Cems__TimeZoneId` | `SA Western Standard Time` |
| Connection string `DefaultConnection` (type SQLAzure) | Azure SQL connection for the limited user `cems_runtime` (`db_datareader`, `db_datawriter`) |

Azure resources (resource group `rg-cems-oscar`): Web App `cems-oscar-pr` in Brazil South, Azure SQL server `sql-cems-oscar` / database `cemsdb` in France Central (Azure for Students only allows a few regions, and the free F1 quota and free SQL offer were not available in the same one). **Azure SQL free offer, no paid tier needed:** creating the free database in Chile Central failed with `ProvisioningDisabled`; the same free offer (General Purpose serverless, 100,000 vCore-seconds/month, auto-pause when exhausted, $0) was then created successfully in France Central, so the database was not upgraded to Basic. Trade-off: the free database auto-pauses when idle, so the first request after a pause can return a generic 500 or time out for up to a minute while it resumes; a reload then works. New App Service apps get a unique default hostname (`<name>-<hash>.<region>-01.azurewebsites.net`), so the deploy workflow checks the URL returned by the deploy step instead of building one.

GitHub → Azure sign-in uses OpenID Connect through the user-assigned managed identity `id-cems-github`: two federated credentials trust only `OscarGRO/campus-events`, branch `main`, and the identity has the *Website Contributor* role on the Web App only. The repository secrets `AZURE_CLIENT_ID` (the identity's client ID), `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`, and the variable `AZURE_WEBAPP_NAME` (`cems-oscar-pr`), were created by hand under Settings → Secrets and variables → Actions. No password, publish profile or client secret is stored in GitHub.

The schema is applied by the SQL administrator with a reviewed idempotent script, never by the running application:

```cmd
dotnet ef migrations script --idempotent --project src\CampusEvents --startup-project src\CampusEvents -o artifacts\cems-migrate.sql
```

Run it with `sqlcmd ... -I -i artifacts\cems-migrate.sql` as the server admin: `-I` (QUOTED_IDENTIFIER ON) is required by the filtered indexes, otherwise SQL Server stops with error 1934. The SQL firewall allows only the Web App's outbound IPs; the administrator adds their current client IP temporarily for maintenance and removes it afterwards.

The full step-by-step procedure, smoke test and rollback are in [`docs/Operations-SOP.md`](docs/Operations-SOP.md); outages and restores are in [`docs/Recovery-and-Incident-Response.md`](docs/Recovery-and-Incident-Response.md).

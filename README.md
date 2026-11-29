# Campus Events Management System (CEMS)

Course Project #1 — server-rendered ASP.NET Core MVC application.

## Prerequisites

- .NET 10.x SDK

## Run from the solution folder

```cmd
dotnet build
dotnet test
dotnet run --project src/CampusEvents
```

If you want to use HTTPS run:

```cmd
dotnet dev-certs https --trust
```

once, from then on only this:

```cmd
dotnet run --project src/CampusEvents --launch-profile https
```

If dependency restore reports a vulnerability, inspect the package advisory. Update the affected direct dependency to a compatible patched version, then rebuild and retest.

```cmd
dotnet package update --vulnerable --project src/CampusEvents
```

Open the URL printed by the application and select Events.

## Development database setup (Windows LocalDB)

1. Confirm LocalDB: `sqllocaldb info MSSQLLocalDB`
2. Store the Development connection in User Secrets (never in tracked `appsettings` files):

```cmd
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=CampusEventsDb;Trusted_Connection=True;MultipleActiveResultSets=true" --project src\CampusEvents
```

3. Restore the EF CLI and apply the migration:

```cmd
dotnet tool restore
dotnet ef database update --project src\CampusEvents --startup-project src\CampusEvents -- --environment Development
```

On macOS/Linux, use the instructor-provided SQL Server endpoint instead of LocalDB.

The Development run seeds sample Categories, an organizer, and six Events. The automated tests create their own GUID-named SQL Server databases from the real migration (default `(localdb)\MSSQLLocalDB`, or `CEMS_TEST_SQLSERVER` pointing to `master`) and delete only those databases.

## Development accounts (Lesson 4)

Development startup seeds an Organizer (`seed-organizer-001`) and an Administrator (`seed-administrator-001`). Set their credentials in User Secrets (never in tracked files):

```cmd
dotnet user-secrets set "SeedAccounts:Administrator:Email" "admin@campus.local" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Administrator:Password" "<your password>" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Organizer:Email" "organizer@campus.local" --project src\CampusEvents
dotnet user-secrets set "SeedAccounts:Organizer:Password" "<your password>" --project src\CampusEvents
```

Passwords need at least 8 characters with an uppercase letter, a lowercase letter, and a digit.

## Current scope

- `/Events` lists Published upcoming Events from SQL Server, ordered by start time and then Id, with:
  - optional title/location search and Category filter (combined with AND);
  - pages of 10, 25, or 50 Events (default 10), First/Previous/Next/Last links that keep the current criteria, and a result range;
  - an empty-state message when nothing matches, and an HTTP 400 page for unsupported `pageSize` values.
- `/Events/Details/{id}` shows a Published or Cancelled Event with its Category, Organizer, schedule, location, and configured capacity, or a controlled HTTP 404 page.
- Account registration, login, and antiforgery-protected logout with ASP.NET Core Identity; a protected `/Participant` page; Organizer and Administrator roles.
- Organizer Event management (Lesson 5): `/Events/Manage` lists only the signed-in Organizer's Events (all statuses); `/Events/Create` saves a validated Draft owned by the current Organizer; `/Events/Edit/{id}` edits only the Organizer's own Draft Events (other IDs return 404). Owner, status, and created time are always set by the server.
- Event lifecycle (Lesson 6): from Manage, an Organizer can Publish an owned future Draft, Cancel an owned Published Event before it starts (the record is kept and its Details page shows it as cancelled), and permanently delete an owned Draft after a confirmation page. Edit now accepts owned Draft and Published Events; Cancelled Events cannot be edited. Each command is a POST with antiforgery and re-checks owner, status, and start time on the server.
- Participant registration (Lesson 7): any signed-in user can register once for a future Published Event with places left, see their own registrations at `/Registrations/Mine`, and cancel them before the Event starts. Details shows capacity, current registrations, and remaining places. Each registration is decided in a SQL Server transaction that locks the Event row, so two people cannot take the last place; Organizers cannot delete a Draft with registrations or lower a Published Event's capacity below its registrations.
- Oversight and administration (Lesson 8): an Organizer can view the current participants of an owned Event at `/Events/Registrations/{id}` (an account that is both Organizer and Administrator may also view other Organizers' Events). The Administration area (`/Admin`, Administrator only) lists every Event in pages of 10/25/50 and can cancel an eligible Published Event without changing its owner, grants or removes the Organizer role for existing accounts, and creates, renames, and deletes unused Categories (names are unique ignoring case).
- EF Core models, the `InitialCemsCatalog`, `AddIdentityAuthentication`, `AddParticipantRegistrations`, and `EnforceCategoryNameUniqueness` migrations, a Development-only seed initializer, and SQL Server-backed xUnit controller, catalog HTTP, and authentication HTTP tests, plus Organizer create/edit, lifecycle, registration, and administration tests.

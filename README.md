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

The Development run seeds sample Categories, an organizer, and five Events. The automated tests create their own GUID-named SQL Server databases from the real migration (default `(localdb)\MSSQLLocalDB`, or `CEMS_TEST_SQLSERVER` pointing to `master`) and delete only those databases.

## Current scope

- `/Events` lists Published upcoming Events from SQL Server, ordered by start time and then Id, with:
  - optional title/location search and Category filter (combined with AND);
  - pages of 10, 25, or 50 Events (default 10), First/Previous/Next/Last links that keep the current criteria, and a result range;
  - an empty-state message when nothing matches, and an HTTP 400 page for unsupported `pageSize` values.
- `/Events/Details/{id}` shows a Published Event with its Category, Organizer, schedule, location, and configured capacity, or a controlled HTTP 404 page.
- EF Core models, the `InitialCemsCatalog` migration, a Development-only seed initializer, and SQL Server-backed xUnit controller and HTTP integration tests.

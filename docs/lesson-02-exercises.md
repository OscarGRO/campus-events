# Lesson 2 — Exercise deliverables

## 1. Diagram the persistence boundary

```text
Categories                         AspNetUsers
----------                         -----------
Id (PK, int identity)              Id (PK, nvarchar(450))
Name                               DisplayName
   │ 1                                 │ 1
   │                                   │
   │ *  FK_Events_Categories_          │ *  FK_Events_AspNetUsers_
   │    CategoryId (NO ACTION)         │    OrganizerId (NO ACTION)
   ▼                                   ▼
Events
------
Id (PK, int identity)
Title, Description, Location
StartDateTime, EndDateTime   ── CK_Events_StartBeforeEnd: [StartDateTime] < [EndDateTime]
Capacity                     ── CK_Events_CapacityPositive: [Capacity] > 0
Status (int: 0 Draft, 1 Published, 2 Cancelled)
CreatedAt
CategoryId  (FK → Categories.Id)
OrganizerId (FK → AspNetUsers.Id)
```

### Request path: Published ID vs. Draft ID

```text
GET /Events/Details/{id}
  → route binds id → EventsController.Details(id)
  → compose: Events.AsNoTracking()
             .Include(Category).Include(Organizer)
             WHERE Id = @id AND Status = Published        ← public predicate
  → execute + materialize: SingleOrDefaultAsync()          ← SQL runs here

Published ID (e.g. Library Research Night)
  → one row + joined Category + Organizer → Details.cshtml → HTTP 200

Draft ID (e.g. Welcome Mixer Planning Draft)
  → predicate excludes the row → null → EventNotFound view → HTTP 404
```

**Why navigations are not columns:** `Event.Category` and `Event.Organizer` are navigation properties. The database stores only the key values `CategoryId` and `OrganizerId`; EF Core rebuilds the related objects from joined rows when the query uses `Include(...)`. Storing a whole Category inside each Event row would duplicate data and lose referential integrity.

**Challenge — FK failure vs. missing public resource:** A foreign-key failure is a *write* rejected by SQL Server (for example, inserting an Event with a nonexistent `CategoryId` throws `DbUpdateException`). A missing public resource is a *read* that matches no row under the public predicate. It is an expected condition answered with HTTP 404, not an error.

## 2. Inspect a query without broadening access

Not executed. Procedure: on a throwaway branch, add `var generatedSql = query.ToQueryString();` before `ToListAsync()` in `Index()`, inspect it under the debugger, then temporarily remove `eventItem.StartDateTime > now` and observe that the past Published event (Alumni Panel Archive) appears. Restore the predicate, confirm the catalog returns to its eligible rows, and delete the branch without committing. Public visibility is enforced by the SQL `WHERE` clause in the controller's query, not by Razor.

## 3. Extend the Development seed dataset safely

`DbInitializer` now includes **Study Skills Workshop**: Published, Academic, Learning Commons Room 110, `today.AddDays(60).AddHours(16)`, one hour, capacity 40.

**Why editing seed code does not update existing rows:** The initializer is a recipe that inserts only sample titles missing for the seed organizer. Rows already in the database keep their stored values and dates, so an existing database gains only the new Workshop row, dated from the day it is first inserted. A freshly migrated database receives all six sample Events dated from that day.

## 4. Challenge an automated result

Implemented `Database_RejectsEventWithNonPositiveCapacity`:

- **Arrange:** a fixture-owned, migrated SQL Server database with one Category and one organizer.
- **Act:** add an Event with `Capacity = 0` and call `SaveChangesAsync()`.
- **Assert:** a `DbUpdateException` is thrown, and a fresh context finds no persisted row.

Result on 2026-11-28: passed. The complementary check is schema inspection: the applied migration created `CK_Events_CapacityPositive` on `CampusEventsDb`. The fixture drops only its own `CemsL02Test_<GUID>` database. Also implemented: `Details_PublishedEvent_ReturnsEventWithCategoryAndOrganizer` (passed).

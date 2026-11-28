# CEMS SRS Traceability — Lessons 1 and 2

This working matrix records implementation evidence without replacing or modifying the approved SRS. Verification entries distinguish checks actually completed from checks that remain pending.

## Lesson 1 evidence

| SRS reference | Implementation / artifact | Verification / evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| SRS §3.1–3.2 | MVC solution, `Program.cs`, `wwwroot/css/site.css`, xUnit project, Git repository | Lesson 1 build and test success was reported by the user; the current solution build also succeeds with 0 warnings and 0 errors. | VERIFIED | Lesson 1 commit is the base of branch `lesson-02`. |
| SRS §9.2 | `GET /Events` → `EventsController.Index` → Razor → HTML | User supplied a browser capture showing `/Events` with HTTP 200 in Network. The `Content-Type` header was not captured. | IMPLEMENTED—PARTIALLY VERIFIED | Superseded by the Lesson 2 database-backed catalog; see the Lesson 2 browser evidence below. |

## Lesson 2 evidence

| Requirement / reference | Implementation / artifact | Verification / evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| UC-001 | `EventsController.Index`, `Details`; Events Razor Views | Automated catalog and Details tests passed (7/7, 2026-11-28). Browser: catalog, Details links, and controlled 404 observed (2026-11-28). | PARTIAL | Search, Category filtering, pagination, and registration availability are later work. |
| FR-SRH-001 / BR-EVT-005 | Published/upcoming predicate in `EventsController.Index`; catalog View | `Index_ReturnsPublishedUpcomingEventsInChronologicalOrder` passed against a migrated SQL Server database. Browser on a freshly migrated and seeded `CampusEventsDb` showed only Library Research Night and Career Networking Lunch; Draft, Cancelled, and past seed Events were absent. | VERIFIED | Draft, Cancelled, past, and exact-now records are excluded. |
| FR-SRH-002 | `OrderBy(StartDateTime).ThenBy(Id)` | Ordering and equal-start-time tie-break assertions passed. Browser order: Library Research Night (Dec 28, 2026 6:00 PM) before Career Networking Lunch (Jan 17, 2027 12:00 PM). | VERIFIED | Ordering is deterministic. |
| FR-SRH-003 | Published `Details` query and `Details.cshtml` | `Details_DraftOrMissing_ReturnsEventNotFoundWith404` and `Details_PublishedEvent_ReturnsEventWithCategoryAndOrganizer` passed. Browser: Details pages opened from catalog links (for example `/Events/Details/6`); `/Events/Details/999999` and Draft `/Events/Details/3` returned the Event Not Found page with HTTP 404 in the Network panel, with no stack trace or Draft data. | VERIFIED | Unknown and Draft IDs return the controlled 404 View. |
| FR-SRH-004 | `Views/Events/Details.cshtml` | Positive Details test confirms Category and Organizer are loaded. Browser: Details page shows title, description, status, Category, location, start/end, Organizer, and configured capacity. | PARTIAL | Current availability requires active-registration data, which is outside this lesson. |
| FR-SRH-008 | Published-only public Details query | Not implemented. | DEFERRED | Direct access to previously Published Cancelled Events is later behavior. |
| BR-EVT-001 / BR-EVT-003 / BR-EVT-004 | `ApplicationDbContext`; `InitialCemsCatalog` | `dotnet ef database update` applied `CK_Events_StartBeforeEnd`, `CK_Events_CapacityPositive`, and `FK_Events_Categories_CategoryId` to `CampusEventsDb` (executed DDL in EF command log). `Database_RejectsEventWithNonPositiveCapacity` passed. | VERIFIED | Start-before-end is enforced by the applied check constraint; no separate rejection test yet. |
| BR-CAT-001 | Category relational mapping | Not implemented or tested. | DEFERRED | Case-insensitive Category-name uniqueness is outside this lesson's slice. |
| BR-CAT-002 | Event–Category restricted-delete mapping | Applied DDL shows `FK_Events_Categories_CategoryId ... ON DELETE NO ACTION`. | VERIFIED | No rejected-delete test yet. |
| NFR-SEC-004–005 / NFR-ACC-002–003 / NFR-COM-002 | User Secrets configuration, controlled 404, semantic Razor, `site.css` | `DefaultConnection` is supplied by User Secrets and absent from tracked `appsettings` files. Browser: links reachable with Tab and visible focus; controlled 404 page; catalog and Details readable at narrow viewport without horizontal scrolling. | PARTIAL | A LocalDB trusted-connection string (no credentials) remains in early Git history. |
| NFR-PER-001–002 | Composed database query in `EventsController.Index` | Query filtering and ordering are in the LINQ query before `ToListAsync()`; `ToQueryString()`/command-log observation of the catalog query pending. | PARTIAL | Result count remains unbounded in this lesson. |
| AC-001 / AC-005 / AC-008–011 / AC-013 | Models, migration, queries, tests, setup, README | Build: 0 warnings, 0 errors. Tests: 7 discovered, 7 passed, 0 failed, 0 skipped. Migration applied to a fresh `CampusEventsDb`. README documents User Secrets, migration, and test setup. Browser: records persisted across an application restart with no duplicate seed rows. | PARTIAL | Query-evidence (`ToQueryString()`) and empty-catalog scenarios not executed. |

## Lesson 2 exercise: extend the Development seed dataset

| Change | Verification / evidence | Status |
| --- | --- | --- |
| `DbInitializer` adds Published **Study Skills Workshop** (Academic, Learning Commons Room 110, `today + 60 days 16:00`, 1 hour, capacity 40). `DevelopmentSeedTests` expectations updated from 5 to 6 sample Events. | `dotnet test` after the change: 7/7 passed (reported 2026-11-28). After restart on the existing database, the Workshop appeared once, third in the catalog, with Id 6; existing sample Events kept Ids 1–5 and their dates. | VERIFIED |

## Evidence context

- Verification run: 2026-11-28, Windows 10.0.26300, .NET SDK 10.0.203, target `net10.0`.
- Development database: SQL Server Express LocalDB 17.0 (`(localdb)\MSSQLLocalDB`), database `CampusEventsDb`, dropped and recreated from `20261109025617_InitialCemsCatalog` (EF Core 10.0.13) before seeding. The connection comes from .NET User Secrets.
- Automated tests: xUnit, each test on its own GUID-named LocalDB database created from the real migration and dropped afterwards. Result before the seed exercise change: 7 discovered / 7 passed / 0 failed / 0 skipped (≈14.7 s).
- Application time source: `TimeProvider.System`, host zone America/La_Paz (UTC−04:00); tests use a fixed UTC−04 clock.
- Browser observation: `/Events` at `http://localhost:5048`, 2026-11-28, Development environment.
- Manual browser checks (catalog, Details, 404 for missing and Draft IDs, keyboard/focus, narrow viewport, restart persistence, seed exercise) completed 2026-11-28 and reported by the developer.
- Not executed: `ToQueryString()`/command-log query evidence for the catalog query; empty public catalog on a separate disposable database.

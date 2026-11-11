# CEMS SRS Traceability — Lesson 2

This working matrix tracks the Lesson 2 implementation and its observed evidence. It does not replace or modify the approved SRS. Update evidence only after the corresponding check has actually been run.

| Requirement / reference | Implementation / artifact | Verification / evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| UC-001 | `EventsController.Index`, `Details`; Events Razor Views | Manual catalog and Details browser scenarios pending after v4 alignment | PARTIAL | Search, Category filtering, pagination, and registration availability are later work. |
| FR-SRH-001 / BR-EVT-005 | `EventsController.Index`; `Views/Events/Index.cshtml` | SQL Server catalog test blocked before execution because LocalDB could not start in the current environment; browser observation pending | IMPLEMENTED—UNVERIFIED | Query filters to Published Events with a future start time. |
| FR-SRH-002 | `EventsController.Index` | Ordering assertion blocked by unavailable LocalDB; visible order pending | IMPLEMENTED—UNVERIFIED | Orders by start time then unique Event ID. |
| FR-SRH-003 | `EventsController.Details`; `Views/Events/Details.cshtml` | SQL Server 404 regression test blocked by unavailable LocalDB; Published Details browser check pending | IMPLEMENTED—UNVERIFIED | Details loads Category and Organizer; unavailable public Events return HTTP 404. |
| FR-SRH-004 | `Views/Events/Details.cshtml` | Manual field inspection pending | PARTIAL | Configured capacity is shown; live availability depends on Registration data. |
| FR-SRH-008 | Published-only Details query | Direct-link Cancelled Event scenario pending | DEFERRED | Cancelled Events are not exposed by this public Details workflow. |
| BR-EVT-001 / BR-EVT-003 / BR-EVT-004 | `ApplicationDbContext`; `InitialCemsCatalog` | Migration and database constraint inspection pending | IMPLEMENTED—UNVERIFIED | Foreign keys, positive Capacity, and start-before-end checks are mapped. |
| BR-CAT-001 | Category relational mapping | Case-insensitive Category uniqueness scenario pending | DEFERRED | Not implemented in this lesson. |
| BR-CAT-002 | Event–Category restricted-delete mapping | Migration FK inspection pending | IMPLEMENTED—UNVERIFIED | Category deletes are restricted while Events reference them. |
| NFR-SEC-004–005 / NFR-ACC-002–003 / NFR-COM-002 | Configuration, 404 handling, Razor, and `wwwroot/css/site.css` | Safe-config, keyboard, error-page, and responsive browser checks pending | PARTIAL | Environment-specific observations remain to be recorded. |
| NFR-PER-001–002 | Composed query in `EventsController.Index` | `ToQueryString()` and EF command logs pending | PARTIAL | Eligibility is filtered in SQL; result count is not hard-capped in this lesson. |
| AC-001 / AC-005 / AC-008–011 / AC-013 | Models, migration, queries, tests, and setup workflow | `dotnet build CampusEvents.slnx --no-restore --disable-build-servers -m:1 -v:q` succeeded with 0 warnings/errors; `dotnet test` compiled but all 5 tests failed before database setup because LocalDB reported it could not create an automatic instance. Browser observations pending. | PARTIAL | The code compiles; SQL-backed behavior still needs verification on a machine where LocalDB can start. |

## Evidence context

- Target framework: `net10.0`.
- Development database: SQL Server Express LocalDB, `CampusEventsDb`.
- Application time source: `TimeProvider.System`; automated query tests use a fixed UTC−04 clock.
- Test databases: each SQL Server regression test owns a fresh GUID-named database created from the real migration and removes only that database.
- Verification run: 2026-11-10. Solution build succeeded with 0 warnings and 0 errors. All 5 tests compiled but could not connect to LocalDB; `sqllocaldb info MSSQLLocalDB` also failed to access LocalDB's instance registry from this environment. No test database was created, and browser checks were not repeated.

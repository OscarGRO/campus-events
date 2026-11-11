# CEMS SRS Traceability — Lesson 2

This working matrix tracks the Lesson 2 implementation and its observed evidence. It does not replace or modify the approved SRS. Update evidence only after the corresponding check has actually been run.

## Lesson 1 evidence

| SRS reference | Implementation / artifact | Verification / evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| SRS §3.1–3.2 | MVC solution, `Program.cs`, `wwwroot/css/site.css`, xUnit project, Git repository | Build succeeded with 0 warnings and 0 errors. The Lesson 1 controller-title test passed 1/1 in this session; the user reports that the full test suite passed on Windows. Manual browser and Network observations remain pending. | PARTIAL | The project is on the `lesson-01` branch. |
| SRS §9.2 | `GET /Events` → `EventsController.Index` → Razor → HTML | Route and View are implemented; current browser Network response, status, and `Content-Type` have not been recorded. | IMPLEMENTED—UNVERIFIED | Record the manual browser observation after running the app. |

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
| AC-001 / AC-005 / AC-008–011 / AC-013 | Models, migration, queries, tests, and setup workflow | `dotnet build CampusEvents.slnx --no-restore --disable-build-servers -m:1 -v:q` succeeded with 0 warnings and 0 errors. The filtered Lesson 1 controller-title test passed 1/1 in this session; the user reports that full `dotnet test` passed on Windows. Manual browser observations remain pending. | PARTIAL | This session's SQL-backed run could not start LocalDB; the user reports the full suite passed in their Windows environment. |

## Evidence context

- Target framework: `net10.0`.
- Development database: SQL Server Express LocalDB, `CampusEventsDb`.
- Application time source: `TimeProvider.System`; automated query tests use a fixed UTC−04 clock.
- Test databases: each SQL Server regression test owns a fresh GUID-named database created from the real migration and removes only that database.
- Verification run: 2026-11-10. Solution build succeeded with 0 warnings and 0 errors; the isolated Lesson 1 controller-title test passed. The user reports a successful full `dotnet test` run on Windows. This session could not access the LocalDB instance registry, so its SQL-backed tests did not run successfully here. Browser checks remain pending.
- GitHub repository: recreated as a public repository at `https://github.com/OscarGRO/campus-events`; the validated `lesson-01` branch contains the committed Lesson 1 work locally.

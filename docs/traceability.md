# CEMS SRS Traceability — Lesson 1

This working matrix records implementation evidence for the Lesson 1 vertical slice without replacing or modifying the approved SRS. Statuses distinguish checks actually completed from checks not yet recorded.

| Requirement / Reference | Implementation / Artifact | Verification / Evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| SRS §3.1‑3.2 | `Program.cs`, MVC project, `wwwroot/css/site.css` (no CSS framework), `tests/CampusEvents.Tests`, Git repository | `dotnet build` succeeded on this branch (2026-11-28); the application ran and served all pages. `dotnet test` result not recorded for this commit. | PARTIAL | MVC architecture contributes to the broader design constraints; persistence, identity, and later features are future lessons |
| SRS §9.2 | `GET /Events` → `EventsController.Index` → `Views/Events/Index.cshtml` → HTML | Browser (2026-11-28, `https://localhost:7033`): `GET /Events` → HTTP 200, `Content-Type: text/html; charset=utf-8`, rendered HTML (no Razor source) | VERIFIED | Server-rendered HTML response observed |

## Automated test inventory

| Test | Expected assertion | Result |
| --- | --- | --- |
| `EventsControllerTests.Index_ReturnsViewWithExpectedTemporaryTitle` | `ViewResult` whose model is exactly `Student Research Showcase` | Not recorded for this commit; re-run `dotnet test` |

## Manual scenarios

| Scenario | Expected result | Observed |
| --- | --- | --- |
| Root page `/` | Home content with shared header, navigation, footer | 200; "Campus Events Management System" heading; header, `nav[aria-label="Primary navigation"]`, `main`, footer present |
| Events route `/Events` | `Student Research Showcase` in the temporary preview | 200; preview shows **Student Research Showcase** / Student Center |
| HTML contract | Successful HTML response (not Razor source) | 200, `text/html; charset=utf-8`; no `@model` in the body; no script tags |
| Static CSS | `/css/site.css` loads; layout styles apply | `/css/site.css?v=…` → 200 `text/css`; template Bootstrap path → 404 (removed) |
| Shared navigation | Home → Events → Privacy → Home links work | Links resolve to `/`, `/Events`, `/Home/Privacy`; all pages 200 with the shared layout |
| Keyboard access | Links operable with Tab/Enter; visible focus | Tab reached Events with a 3px focus outline; Enter opened `/Events` |
| Narrow viewport | No horizontal scrolling; navigation stacks | 375px: no horizontal overflow; `.site-nav` switches to column layout |
| Invalid action `/Events/NoSuchAction` | Controlled 404 | HTTP 404 |
| Diagnostic trace | Log "Handling request for the CEMS Events page." | Not recorded |

## Evidence context

- Target framework: `net10.0`; Windows; .NET 10 SDK.
- Correction note (2026-11-28): this branch originally also contained Lesson 2 work (EF Core, models, migration, seed, SQL Server tests) and the template's Bootstrap/jQuery files. A follow-up commit restored the Lesson 1 scope. The earlier commits are unchanged and still hold those files; Lesson 2 work continues on `lesson-02`.

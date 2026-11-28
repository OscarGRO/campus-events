# CEMS SRS Traceability — Lesson 1

This working matrix records implementation evidence for the Lesson 1 vertical slice without replacing or modifying the approved SRS. Statuses distinguish checks actually completed from checks still pending.

| Requirement / Reference | Implementation / Artifact | Verification / Evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| SRS §3.1‑3.2 | `Program.cs`, MVC project, `wwwroot/css/site.css` (no CSS framework), `tests/CampusEvents.Tests`, Git repository | `dotnet build` / `dotnet test`: pending re-run on this commit | PARTIAL | MVC architecture contributes to the broader design constraints; persistence, identity, and later features are future lessons |
| SRS §9.2 | `GET /Events` → `EventsController.Index` → `Views/Events/Index.cshtml` → HTML | Browser Network status and `Content-Type`: pending | IMPLEMENTED—UNVERIFIED | Update to `VERIFIED` after observing the HTML response |

## Automated test inventory

| Test | Expected assertion | Result |
| --- | --- | --- |
| `EventsControllerTests.Index_ReturnsViewWithExpectedTemporaryTitle` | `ViewResult` whose model is exactly `Student Research Showcase` | Pending |

## Manual scenarios

| Scenario | Expected result | Observed |
| --- | --- | --- |
| Root page `/` | Home content with shared header, navigation, footer | Pending |
| Events route `/Events` | `Student Research Showcase` in the temporary preview | Pending |
| HTML contract | Successful HTML response (not Razor source) | Pending |
| Static CSS | `/css/site.css` loads; layout styles apply | Pending |
| Shared navigation | Home → Events → Privacy → Home links work | Pending |
| Keyboard access | Links operable with Tab/Enter; visible focus | Pending |
| Narrow viewport | No horizontal scrolling; navigation stacks | Pending |
| Invalid action `/Events/NoSuchAction` | Controlled 404 | Pending |
| Diagnostic trace | Log "Handling request for the CEMS Events page." | Pending |

## Evidence context

- Target framework: `net10.0`; Windows; .NET 10 SDK.
- Correction note (2026-11-28): this branch originally also contained Lesson 2 work (EF Core, models, migration, seed, SQL Server tests) and the template's Bootstrap/jQuery files. A follow-up commit restored the Lesson 1 scope. The earlier commits are unchanged and still hold those files; Lesson 2 work continues on `lesson-02`.

# CEMS Lesson 3 — Working Traceability Evidence

Lesson 2 evidence remains in `docs/traceability.md`. This record covers the Lesson 3 slice: search, Category filtering, pagination, and view-specific models. The approved SRS is unchanged.

Status values: `IMPLEMENTED—UNVERIFIED`, `VERIFIED FOR LESSON SLICE`, `PARTIAL`, `DEFERRED`, `FAILED`, `NOT EXECUTED`.

| Requirement / Reference | Implementation / Artifact | Verification / Evidence | Status | Notes |
| --- | --- | --- | --- | --- |
| UC-001 | `EventsController.Index` (search, Category, page, page size) and retained `Details` | Browser (2026-11-28): catalog, filters, pagination, and Details link walk passed | PARTIAL | Registration availability and Cancelled Details remain open |
| FR-SRH-001–002 | Published/upcoming base predicate; `OrderBy(StartDateTime).ThenBy(Id)` | `Index_ReturnsPublishedUpcomingEventsInChronologicalOrder` and `Index_Pagination_UsesAllowedSizesAndStablePageBoundaries` passed. Browser: Draft, Cancelled, and past seed Events absent; equal-start practice pairs ordered by Id. | VERIFIED FOR LESSON SLICE | Retained baseline; equal-start pairs exercise the Id tie-breaker |
| FR-SRH-003 | `Details` action and View (unchanged) | Both Details tests passed. Browser: `/Events/Details/1` rendered all facts (200). `/Events/Details/3` (Draft) and `/Events/Details/999999` returned Event Not Found with HTTP 404, with no Draft data or stack trace. | VERIFIED FOR LESSON SLICE | Retained behavior |
| FR-SRH-004 / FR-SRH-008 | Details scope | Availability and Cancelled direct-link behavior pending | PARTIAL | Availability calculation and previously Published Cancelled-event Details visibility remain open |
| FR-SRH-005–006 | Optional title/location and Category `Where` clauses; GET form in `Views/Events/Index.cshtml` | `Index_SearchAndCategory_ReturnsOnlyMatchingPublicEvents` passed. Browser: `Library` → Library Research Night only; `Student Center` → Career Networking Lunch only (Draft hidden); `Movie` → none (Cancelled hidden); `Library` + Career → none; `Library` + Academic → 1, with text and Category retained in the form. | VERIFIED FOR LESSON SLICE | Predicates intersect with eligibility; `||` only inside the text condition |
| FR-SRH-007 | Empty-state branch in `Index.cshtml` | `Index_NoPublicMatches_NormalizesPageAndReturnsEmptyState` passed. Browser: `search=unmatched-value`, `Movie`, and Category Social returned HTTP 200 with the no-results message and no range or page links. | VERIFIED FOR LESSON SLICE | No range text or page links for zero matches |
| FR-SRH-009 | `CountAsync()` before `Skip`/`Take`; First/Previous/Next/Last links preserve `search`, `categoryId`, `pageSize` | Page-size tests passed. Browser with 55 matches: size 10 → 6 pages (`page=6` shows 51–55, First/Previous only); size 25 → `page=2` shows 26–50 with all four links; size 50 → `page=2` shows 51–55. Form flow (search + Academic + 25 → Apply → Next → Last) kept `search`, `categoryId`, and `pageSize`; Apply sent no `page`; Apply from page 3 restarted at page 1; Clear → `/Events?pageSize=25`. | VERIFIED FOR LESSON SLICE | Allowed sizes 10/25/50; default 10 |
| SRS §11 | Page normalization in `Index` | Tests passed. Browser: `page=0`, `-3`, and `abc` → page 1; `page=abc&pageSize=25` → page 1 of 3; `page=999` → page 6 of 6; filtered `page=999` → filtered last page (51–52 of 52). | VERIFIED FOR LESSON SLICE | Missing/malformed/nonpositive → 1; above range → filtered last page; zero matches → page 1 of 0 |
| Page-size contract | `AllowedPageSizes`, `ErrorPageViewModel`, `Views/Shared/BadRequest.cshtml` | Tests passed. Browser: `pageSize=0`, `-10`, `37`, `abc`, and `1000000` → HTTP 400 Invalid Page Size page with a Return to Events link; `pageSize=10/25/50` accepted with that option selected; omitted → 10. | VERIFIED FOR LESSON SLICE | Explicit unsupported or malformed size → HTTP 400 with HTML explanation |
| NFR-PER-002 | Filters, count, order, and page bounds composed before `ToListAsync()` | Bounded-row assertions passed (≤ page size per response). SQL plan/timing not measured. | PARTIAL | No measured performance evidence yet |
| NFR-ACC-001–003 / NFR-COM-002 | Labeled controls, `<nav aria-label>`, page status, `site.css` responsive rules | Browser: Tab reaches search, Category, page size, Apply, Clear, and page links with a visible 3px focus outline. At 375px the form stacks to one column, and the catalog, Details, and 400 pages have no horizontal scrolling. `/css/site.css` returned 200. | VERIFIED FOR LESSON SLICE | Record actual accessibility and responsive observations |
| AC-001 / AC-010 | Catalog and automated checks | Full acceptance evidence: Not available | PARTIAL | Final-system acceptance remains open |

## Automated test inventory

| Class | Methods | Cases |
| --- | --- | --- |
| `EventsControllerTests` (guide) | 7 | 14 |
| `EventsControllerTests` (retained Lesson 2 extensions) | 2 | 2 |
| `EventsControllerTests` (Lesson 3 exercise) | 1 | 1 |
| `EventsHttpTests` | 1 | 3 |
| `DevelopmentSeedTests` (retained) | 1 | 3 |
| **Total** | **12** | **23** |

## Evidence context

- Environment: Windows, .NET SDK 10.0.x, `net10.0`, SQL Server Express LocalDB `(localdb)\MSSQLLocalDB`.
- Automated tests: per-test GUID-named databases created from `InitialCemsCatalog`; fixed UTC−04 clock (2026-04-15 12:00 local).
- Manual dataset: Development `CampusEventsDb` with the six Lesson 2 sample Events (3 public upcoming) plus 52 temporary "Pagination Practice Workshop" rows → 55 public matches.
- Test run (2026-11-28, LocalDB): 23 discovered / 23 passed / 0 failed / 0 skipped (reported by the developer).
- Browser run (2026-11-28, `http://localhost:5048`, Development): all scenarios above passed with the 55-match practice dataset. The 52 practice Events were then removed with the guarded exact-count cleanup; `/Events` returned to "Showing 1–3 of 3 events." Both temporary `Program.cs` blocks were removed.
- Commit: pending.

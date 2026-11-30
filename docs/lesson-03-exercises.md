# Lesson 3 — Exercise deliverables

## 1. Diagram the retrieval contract

```text
Browser GET /Events?search=Library&categoryId=1&page=2&pageSize=25
        │            │             │      │
        │   untrusted query-string values (all four)
        ▼
MVC model binding → Index(string? search, int? categoryId, int? page, int? pageSize)
        │
        ├─ pageSize present but not 10/25/50 (or malformed)? → HTTP 400 BadRequest view
        │
        ▼
IQueryable<Event> (composed, not executed)
  WHERE Status = Published AND StartDateTime > now      ← eligibility invariant, always applied
    AND (Title LIKE %term% OR Location LIKE %term%)     ← only if search supplied
    AND CategoryId = @categoryId                        ← only if categoryId supplied
        │
        ├─ CountAsync()  ── SQL #1 ──► TotalCount (all matches)
        │        └─► TotalPages = ceil(TotalCount / pageSize); normalize page (SRS §11)
        │
        └─ ORDER BY StartDateTime, Id  OFFSET (page-1)*pageSize  FETCH pageSize
                 ToListAsync() ── SQL #2 ──► Events for this page only
        
Categories ORDER BY Name ── SQL #3 ──► filter choices

EventSearchViewModel { Events, Categories, Search, CategoryId, CurrentPage,
                       PageSize, PageSizeOptions, TotalCount, TotalPages }
        ▼
Razor: form values retained · "Showing X–Y of N" · Page status
       First/Previous/Next/Last links = current search + categoryId + pageSize + new page
```

**Matching count vs. page rows:** `TotalCount` is the size of the whole filtered set and determines the number of pages; `Events` holds at most `pageSize` rows from that set.

**Why a browser-only filter is not equivalent:** hiding rows with JavaScript or CSS would still send Draft, Cancelled, past, or unmatched Events to the client, so it would not protect public eligibility. It would also transfer every row and cannot produce correct counts or bounded pages. Every query-string value can be edited by the visitor, so the server must enforce eligibility and validate input.

**Challenge — saved searches:** criteria would become persisted data, requiring a new entity (owner, criteria, created date), a migration, authorization, and re-validation of stored criteria when they are reused.

## 2. Diagnose an unstable page boundary

**Defect A — missing tie-breaker.** Removing `.ThenBy(eventItem => eventItem.Id)` leaves Events with equal `StartDateTime` in an unspecified order. SQL Server may return them in different orders on different queries. An Event can therefore appear on both page 1 and page 2, or on neither, when a pair straddles the boundary. A small dataset may look stable by chance, so this cannot be proved absent by one run.
- *Test approach:* `Index_Pagination_UsesAllowedSizesAndStablePageBoundaries` creates pairs of equal start times and asserts strictly increasing `(StartDateTime, Id)` order.
- *Correction:* `.OrderBy(e => e.StartDateTime).ThenBy(e => e.Id)`.

**Defect B — Next link drops state.** A Next link without `asp-route-categoryId` or `asp-route-pageSize` sends `/Events?search=X&page=2`. The server then applies the default page size or all Categories, so page 2 belongs to a different result set than page 1 and the visitor's filter is lost.
- *Test approach:* inspect the generated `href` in the browser's developer tools, or assert the anchor in an HTTP test.
- *Correction:* include `asp-route-search`, `asp-route-categoryId`, `asp-route-pageSize`, and `asp-route-page` on every pagination link.

Status: analysis based on the implemented code. The deliberate defects were not committed.

## 3. Add an independent regression boundary

Added `Index_OmittedPageSize_DefaultsToTenAndFirstPage`. Setup: 12 Published future Events, no `pageSize` in the query string, and no page.
- **Prediction:** `TotalCount = 12`, `TotalPages = 2`, `CurrentPage = 1`, `PageSize = 10`, 10 rows returned (the first is "Default Size Event 01"), HTTP 200.
- **Limit:** this direct controller test does not prove that MVC binding or Razor output work. A browser request to `/Events` showing the "10" option selected and "Showing 1–10" is still needed. `EventsHttpTests` covers binding for malformed values.
- **Execution status:** passed on 2026-11-28 (part of the 23/23 run).

## 4. Evaluate a pagination alternative

| Dimension | Offset (`Skip`/`Take`, used now) | Keyset / cursor |
| --- | --- | --- |
| Direct page URL (`page=4`) | Natural | Not natural; needs a cursor chain |
| First / Last links | Easy with `CountAsync()` | First easy; Last needs a reverse query |
| Deep-page query cost | Grows with the offset | Stays flat with an index on `(StartDateTime, Id)` |
| Concurrent inserts/deletes | Rows can shift, causing duplicates or gaps | Forward traversal is stable after the cursor (no snapshot) |
| URL design | Readable page numbers, shareable | Opaque cursor; must be validated and tied to the filters |
| Implementation complexity | Low | Higher (multi-key comparison, cursor lifecycle) |

**Assumptions:** a campus catalog holds hundreds to low thousands of upcoming Events. Visitors expect numbered pages, First/Last links, and shareable URLs (FR-SRH-009).

**Recommendation for CEMS today:** keep offset pagination. Data volume is small, page sizes are capped at 50, and the required UX depends on page numbers and a Last link.

**Recommendation for a large activity feed:** use keyset continuation with "Load more" or Next only. Its cost stays flat and it is stable under constant inserts.

**Counterargument:** even in CEMS, a burst of inserts while someone pages could produce a duplicate. This is acceptable for a catalog but would not be for a feed.

**Next experiment:** seed about 100,000 Events in a disposable database, capture the execution plans for `OFFSET 50000` vs. a keyset predicate, and measure latency before changing the design.

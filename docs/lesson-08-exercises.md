# Lesson 8 — Exercise deliverables

## 1. Current Registration counts in Administrator Event oversight

Changes:
- `ViewModels/AdminEventsViewModel.cs`: `Events` is now `IReadOnlyList<AdminEventRowViewModel>`. The new row model holds Id, Title, Status, Location, StartDateTime, CategoryName, OrganizerDisplayName, Capacity and CurrentRegistrationCount.
- `AdminController.Events`: after `OrderBy(StartDateTime).ThenBy(Id).Skip().Take()`, a `Select` projects each row, including `CurrentRegistrationCount = item.Registrations.Count()`. The `Include` calls are no longer needed. EF translates this to one SQL query with a correlated `COUNT(*)` subquery, so each page is a single round trip (no N+1 query per Event) and no Registration rows are loaded into memory.
- `Views/Admin/Events.cshtml`: each card adds "Capacity" and "Current registrations" and reads Category/Organizer from the row model.

**Why the count belongs in the read projection:** the count is derived from persisted Registration rows and must not be stored on `Event`, where every writer would have to keep it in sync. Projecting it per request gives the Administrator a current snapshot without copying participant names or emails into the oversight list. Those stay on the Organizer-only registrations page.

Verification: browser, as Administrator. L7 Capacity Two = 1, L7 Capacity One = 1, L7 Capacity Floor = 2, matching the Organizer's Registrations page for Event 66 (Campus Events Office + Juan). The Organizer and Juan still get Access Denied on `/Admin`. Test `Exercise_AdminEvents_ShowDerivedRegistrationCount`: 2 registrations shown on the card; a Participant gets Access Denied.

## 2. Dual-role exception and ordinary ownership denial

Test: `Exercise_DualRoleSeesAllParticipants_OrdinaryOrganizerSeesNone`. The Event belongs to Owner and has 2 registrations (Participant and Owner); Capacity is 30.

| Assertion | Requirement |
| --- | --- |
| Other (Organizer only) → 404, response contains neither participant email nor "Current Participants" | BR-AUT-002: Organizer ownership; FR-REG-009 privacy scope |
| Other granted Administrator, new session → 200 | UC-006 dual-role exception |
| `Current registrations` 2, `Remaining capacity` 28 | FR-REG-010 derived count and remaining capacity |
| Both participant emails present, exactly 2 participant cards | FR-REG-009 current participants |

Result: passed (119/119). The browser repeated this with real accounts: Juan as Organizer got 404 for Event 66; the dual-role admin got 200.

## 3. Category input boundaries and normalization

Test: `Exercise_CategoryInputBoundaries_AndTrimming` (3 cases, authenticated Administrator, real antiforgery tokens, fresh-context row check).

| Input | Expected | Observed (test and browser) |
| --- | --- | --- |
| `"   "` | 200; "The Category name field is required."; still only "Academic" | Passed. Browser: same message |
| 101 × `C` | 200; "…maximum length of 100."; no new row | Passed. Browser (101 × `X`): same message, value redisplayed |
| `"  Robotics Club  "` | Redirect to `/AdminCategories`; stored as `Robotics Club` | Passed. Browser: `"  Arts  "` stored as `Arts` |

`[Required]` rejects empty or whitespace-only input and `[StringLength(100)]` rejects long names before any query runs. The controller's `Trim()` sets the canonical stored value, and the CI collation plus unique index make "Robotics Club" and "robotics club" the same name.

## 4. Deletion does not damage referenced Events

| Request | HTTP result | Database state |
| --- | --- | --- |
| GET `/AdminCategories/Delete/{Academic}` (in use) | 200, "cannot be deleted", no delete form | Unchanged |
| POST `DeleteConfirmed/{Academic}` directly with a valid token | 302 → `/AdminCategories`, "This Category is in use and cannot be deleted." | Category kept; referencing Event field-for-field unchanged |
| GET `/AdminCategories/Delete/{unused}` | 200 with "Permanently Delete Category" | Category still present (a GET never deletes) |
| POST `DeleteConfirmed/{unused}` | 302, "…was deleted." | Category removed; the referencing Event is still unchanged |

Test: `Exercise_CategoryDeletion_PreservesReferencedEvent`, plus the browser checks with Academic, Technology and Arts & Culture.

The pre-check gives the friendly message. If an Event started using the Category between that check and the DELETE, the Restrict FK `FK_Events_Categories_CategoryId` would reject the DELETE with SQL error 547, and the handler converts that into the same refusal.

## 5. Evidence boundaries — Administrator "Cancel Event"

```text
Browser form (Admin/Events, page 2)
  │ POST /Admin/CancelEvent/66?page=2&pageSize=10 + cookie + __RequestVerificationToken
  ▼
[A] Routing ─ conventional {controller}/{action}/{id}            ← HTTP tests, browser
[B] Authentication (cookie → principal)                          ← HTTP tests, browser
[C] Authorization [Authorize(Roles = Administrator)]             ← HTTP tests (AdminRoutes_*), browser
[D] Antiforgery filter                                           ← HTTP test (MissingAntiforgeryToken), browser (400)
[E] Controller: normalize page/pageSize; load Event by Id         ← HTTP tests; a direct controller call could reach only this layer
[F] Rule: Published AND StartDateTime > TimeProvider now         ← HTTP tests (RejectsInvalidStateAndTime ×4, fixed clock), browser (real clock)
[G] SaveChanges (Status only; OrganizerId untouched)              ← relational read in fresh context (RetainsOrganizerId)
[H] Redirect + TempData message rendered in Razor                ← HTTP HTML assertions, browser (visible text, keyboard, layout)
```

Bounded claims:
- **Direct controller invocation** (not used here) would prove only E–G logic, with no proof of B–D.
- **Relational integration** proves G: the committed row is Cancelled with the same `OrganizerId`.
- **Authenticated HTTP tests** prove A–H through the real pipeline with a fixed clock, including the exact-start boundary, which a browser cannot set.
- **Manual browser checks** prove the real page: the visible form on page 2, the redirect keeping `page=2&pageSize=10`, the feedback text, and the real-time refusal for an Event that has already started. They do not prove exact time boundaries or concurrent behavior.

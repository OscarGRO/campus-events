# Lesson 5 — Exercise deliverables

## 1. Extend the management list with Location

Diff in `Views/Events/Manage.cshtml` (no controller, schema or entity change):

```diff
 						<div>
 							<dt>Category</dt>
 							<dd>@eventItem.Category.Name</dd>
 						</div>
+						<div>
+							<dt>Location</dt>
+							<dd>@eventItem.Location</dd>
+						</div>
 						<div>
 							<dt>Starts</dt>
```

- **Desktop:** each row is a two-column grid (label 5–7rem, value fills the rest), so "Location" lines up with Status/Category/Starts/Capacity.
- **Narrow (375px):** the `@media (max-width: 40rem)` rule stacks each label above its value; long locations wrap (`overflow-wrap: anywhere`). The page has no horizontal scroll (scrollWidth 375).

**Challenge:** the View only renders what the controller gives it. Showing more properties does not decide *which* Events are loaded. The owner filter `OrganizerId == organizer.Id` in `Manage` is what keeps other Organizers' Events out of the list, and only the server can enforce it.

## 2. Independent invalid-input regression (End = Start)

Test: `OrganizerEventHttpTests.Create_EndEqualsStart_RedisplaysChronologyErrorWithoutWrite`.
It signs in an SQL-backed Organizer, takes the antiforgery token from `GET /Events/Create`, sets `EndDateTime` to the exact `StartDateTime` (`2026-05-08T10:00`), and asserts:
- 200 with "End date and time must be after the start date and time.";
- Title "Robotics Workshop" and Location "Engineering Hall" retained, and the "Academic" option rebuilt;
- one Event row only (the sentinel), with all of its fields unchanged.

Contrast: the guided `time` case uses End 09:00 < Start 10:00. Both fail because the rule is `Start >= End`, so an equal instant (a zero-length Event) is rejected as well. The browser confirmed this manually: End = Start → the same message, no row.

**Challenge:** the `required` attribute stops an empty field in the browser and gives quick feedback, but a request can skip it (dev tools, scripts). `[Required]` runs on the server for every request and is the real enforcement. Both use the same rule, so the user sees the same result either way.

## 3. Ownership and protected-field tampering

Test: `OrganizerEventHttpTests.Tampering_ForeignRouteAndProtectedFields_AreIgnored`.
- Two SQL-backed accounts, both in the Organizer role (checked with `IsInRoleAsync`), each owning one Draft.
- The owner takes a valid token from his own Edit form and posts a valid-looking Edit to the **other** Organizer's route ID → **404**.
- Create with extra `OrganizerId=<other>` and `Status=Published` → 302 to `/Events/Manage`; the new row has the signed-in owner and `Draft`.
- Before/after: both existing Drafts are field-for-field identical; there are 3 rows in total.

```text
Browser (untrusted: route id, form fields, extra fields)
      │  POST /Events/Edit/{id}  + cookie + token
      ▼
[1] Antiforgery ── token invalid ──► 400
[2] Authentication + [Authorize(Roles=Organizer)] ── no role ──► Login / AccessDenied
[3] Resource query: Id == id AND OrganizerId == current user AND Status == Draft
        └─ no match (foreign / Published / Cancelled / missing) ──► 404, nothing assigned
[4] Model binding to EventInputModel only (no OrganizerId/Status/CreatedAt properties)
[5] ModelState + Category existence ── invalid ──► 200 redisplay, nothing saved
[6] Map allowlisted fields → SaveChangesAsync
```

Role membership (step 2) and ownership (step 3) are separate checks: the other account *is* an Organizer, yet it still cannot touch this Event.

**Challenge:** hiding the Edit link only affects what is easy to find. Anyone can type `/Events/Edit/19`, so the security comes entirely from the step 3 query, which runs on both GET and POST.

## 4. Evaluate the form-validation design

```text
Create POST                                 Edit POST
───────────                                 ─────────
Antiforgery (filter) → 400                  Antiforgery (filter) → 400
Organizer role (filter) → challenge/forbid  Organizer role (filter) → challenge/forbid
Bind EventInputModel (allowlist)            Load owned Draft (owner + Draft) → 404
Required / Range / chronology (ModelState)  Bind EventInputModel (allowlist)
Category exists (AnyAsync) → ModelState     Required / Range / chronology (ModelState)
  invalid → rebuild options, 200 redisplay  Category exists → ModelState
Current user → owner; Draft; CreatedAt        invalid → rebuild options, 200 redisplay
Add + SaveChanges → FK / CHECK constraints  Map editable fields → SaveChanges (FK / CHECK)
302 → Manage                                302 → Manage
```

| Concern | Where it belongs | Failure outcome |
| --- | --- | --- |
| Required fields | `[Required]` on `EventInputModel` (+ HTML `required` for feedback) | 200 redisplay, no write |
| Chronology | `IValidatableObject.Validate` | 200 redisplay, error on EndDateTime |
| Category existence | `ValidateCategoryAsync` (database lookup) | 200 redisplay, "Select an existing Category." |
| Authenticated owner | `UserManager.GetUserAsync(User)` — owner set by the server | Challenge if missing; forged fields ignored |
| Draft eligibility | Edit resource query | 404, no assignment |
| Foreign-key integrity | SQL Server FK `CategoryId` / `OrganizerId` (Restrict) | Last-resort exception; validation stops it first |
| Antiforgery | `[ValidateAntiForgeryToken]` | 400 before the action runs |

**Trade-offs:** model validation gives clear messages per field; the database constraints protect the stored data even if application code changes; authorization lives in the query, so the user can't bypass it.

**Proposed safe refactoring:** Create POST and Edit POST copy the same seven fields. Extract `private static void ApplyEditableFields(EventInputModel model, Event target)` (trimmed Title/Description/Location, Category, times, Capacity) and call it from both actions after `ModelState.IsValid`. Create still sets `OrganizerId`, `Status` and `CreatedAt` separately, so the protected fields stay outside the shared method.

Regression checklist for that change: R2 valid Create (owner/Draft/CreatedAt), R3 five invalid cases (no row), R4 foreign/Published/Cancelled (unchanged), R5 valid-then-invalid Edit (only valid values persist), the two exercise tests, and the retained catalog/auth suites — all `dotnet test`.

**Challenge:** a capacity floor for Published Events needs persisted registrations (a `Registration` table with `EventId`, `UserId`, status such as Active/Cancelled, and a created timestamp). Edit could then reject `Capacity < COUNT(active registrations for this Event)`, ideally checked in the same transaction as the update.

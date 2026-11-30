# Lesson 7 — Exercise deliverables

## 1. Eligibility regression: Cancelled Event

Test: `RegistrationServiceTests.CancelledEvent_IsUnavailable`. It seeds a future **Cancelled** Event (Capacity 2) and a user with no Registration, then calls the real `RegistrationService` on an isolated migrated database.
- Expected and observed: `RegistrationAttemptStatus.Unavailable`; a fresh context counts 0 Registrations for the Event.
- Command: `dotnet test` (whole suite); result: passed as part of 92/92 on 2026-11-29.

## 2. Exact-start boundary

The fixed clock is 2026-04-15 12:00:00 (UTC−04), and the Event start is set to exactly that instant.

| Case | Test | Prediction | Before → after |
| --- | --- | --- | --- |
| Register at start | `RegistrationServiceTests.ExactStart_RegistrationIsUnavailable` | `Unavailable` (guard `StartDateTime <= now`) | 0 → 0 Registrations |
| Cancel at start | `OrganizerEventHttpTests.Cancel_AtExactStart_IsRefusedAndRowRemains` | Redirect to `/Registrations/Mine` with "A Registration can be cancelled only before the Event begins." | 1 → 1 (same row Id still present) |

Both commands use the same strict rule: the action is allowed only while `StartDateTime > now`. At the exact start the Event has begun, so registration is closed and a cancellation can no longer release a place. Both tests passed.

## 3. Shared capacity invariant (Capacity 20, 19 Registrations; Participant registers while the Organizer edits Capacity to 19)

Invariant: `COUNT(current Registrations for E) ≤ E.Capacity`.

**Protected — Register acquires the Event lock first**
```text
Register: BEGIN TRAN → SELECT Event WITH (UPDLOCK, HOLDLOCK) → Published & future ✓ → not duplicate ✓
          → count 19 < 20 ✓ → INSERT → COMMIT (lock released)          count 20, Capacity 20
Edit:     BEGIN TRAN → SELECT Event … (waits) ………… acquires lock → count 20 → 19 < 20 ✗
          → ModelState error → ROLLBACK                                count 20, Capacity 20 ✓
```

**Protected — Edit acquires the Event lock first**
```text
Edit:     BEGIN TRAN → lock Event → count 19 → 19 ≥ 19 ✓ → UPDATE Capacity = 19 → COMMIT
Register: BEGIN TRAN → lock Event (waits) … acquires → count 19 ≥ 19 → Full → ROLLBACK
                                                                       count 19, Capacity 19 ✓
```

**Unprotected (no shared lock): the violation**
```text
Register: count 19 (<20) ─────────────── INSERT → COMMIT
Edit:          count 19 (≥19) → UPDATE Capacity = 19 → COMMIT
Result:   count 20, Capacity 19  ✗  (each request was "correct" for the state it read)
```

Each request is correct on its own. The problem is that both decide from a stale count. With the shared Event-row lock, each decision is made under the lock and recounts the persisted Registrations, so either ordering ends in a valid state. The automated tests `RegisterAndCapacityEdit_OrderedWritesPreserveInvariant` (both orders) and `RegisterAndCapacityEdit_CompetingPostsPreserveInvariant` (released together with a gate, no sleeps) confirm this. The manual check with two accounts on Event 66 (2 registrations; Edit to 1 refused) shows the same floor.

## 4. Relational constraint responsibilities

| Invariant | Enforcing layer | Deliberate invalid scenario | Proof of rejection |
| --- | --- | --- | --- |
| One current Registration per User/Event | Unique index `IX_Registrations_UserId_EventId` (+ friendly service duplicate check) | Insert a second row for the same pair directly through EF | `Database_EnforcesRegistrationConstraints`: `DbUpdateException`; still 1 row. HTTP: second Register → "You are already registered" |
| A Registration must reference an existing Event | FK `FK_Registrations_Events_EventId` | Insert a Registration with `EventId = int.MaxValue` | Same test: `DbUpdateException`; no row added |
| Count ≤ Capacity | Locked count-and-insert transaction in `RegistrationService` (+ Edit floor) | Two users race for the last seat; Edit below count | `CompetingRequests_ForLastSeat_OnlyOnePersists` (1 Success, 1 Full, count 1); `PublishedCapacity_BelowCurrentCount_IsRejected` |
| Do not delete an Event with current Registrations | Application guard in `DeleteConfirmed` + FK `Restrict` as the last line | Remove the Event directly through EF while a Registration exists | Same test: `DbUpdateException`; Event still exists. HTTP: `DraftDelete_WithRegistration_IsRefused` |

The negative assertions in `Database_EnforcesRegistrationConstraints` were written for this exercise and run only on disposable test databases.

Capacity is the one invariant the database cannot enforce with a simple constraint, because it compares a count of many rows with a column in another table. That is why it relies on the transaction and lock protocol, which every writer that affects it must follow.

## 5. Migration and repository boundary review

- **Migration:** creates only `Registrations` with its two Restrict FKs, the `EventId` index and the unique pair index. `Down()` drops only that table. The snapshot gains 54 lines and loses none. Earlier migrations are untouched.
- **Changed application code:**
  - `EventsController`: `Details` now returns the view model; `Edit` POST and `DeleteConfirmed` run in a transaction with `LoadOwnedEventForUpdateAsync`. `Index`, `Manage`, `Create`, Edit GET, `Publish`, `Cancel` and `Delete` GET are unchanged.
  - New `RegistrationsController`, `RegistrationService`, `Registration`, `EventDetailsViewModel`.
  - Navigation properties added to `ApplicationUser` and `Event`; `DbSet` and mapping added to `ApplicationDbContext`; one scoped service registration in `Program.cs`. The Identity configuration and middleware order are unchanged.
- **Views:** `Details` (rewritten for the view model), `Index` (alert region only; search, Category and 10/25/50 paging untouched), `Mine` (new), Participant area, the one nav link in `_Layout`, and `site.css` (registration list + spacing).
- **Tests:** new `RegistrationServiceTests.cs`; additions to `EventsControllerTests.cs` and `OrganizerEventHttpTests.cs`, reusing `IsolatedSqlServerDatabase`, `FixedClock()` and the existing helpers. One retained assertion was updated to the new view model.
- **Hygiene:** there are no secrets or connection strings in tracked files (User Secrets only), and no `bin`/`obj` or database files. Run `git diff --check` before committing. The commit hash is recorded in GitHub after the push.

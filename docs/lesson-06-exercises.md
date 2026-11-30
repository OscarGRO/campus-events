# Lesson 6 — Exercise deliverables

## 1. Transition table from evidence

Every command first requires an authenticated Organizer (role attribute) and an Event that belongs to that user (`Id == id && OrganizerId == current user`); otherwise the result is **404** and nothing is assigned.

| Starting status | Publish | Cancel | Delete (GET + POST) | Edit |
| --- | --- | --- | --- | --- |
| Draft, start > now | → **Published** | Refused: "Only a Published Event can be cancelled." | GET shows confirmation; POST **removes the row** (+ zero current Registrations — Lesson 7) | Allowed; stays Draft |
| Draft, start ≤ now | Refused: "…only before its start date and time." | Refused (not Published) | Allowed (no time guard on deletion) | Allowed |
| Published, start > now | Refused: "Only a Draft Event can be published." | → **Cancelled** | GET 404; POST refused "Only a Draft Event can be permanently deleted." | Allowed; stays Published (+ Capacity ≥ current Registrations — Lesson 7) |
| Published, start ≤ now | Refused (not Draft) | Refused: "…cancelled only before it starts." | GET 404; POST refused | Allowed |
| Cancelled (terminal) | Refused (not Draft) | Refused (not Published) | GET 404; POST refused | GET/POST refused: "A Cancelled Event can no longer be edited." |

Refusal categories:
- **Not found (404):** unknown or foreign ID. The Organizer gets no information about Events outside their own list.
- **Wrong state (redirect + alert):** owned Event, but the command is not legal from its current status, for example Publish on Published, Cancel on Draft, Delete on Published/Cancelled, or Edit on Cancelled.
- **Wrong time (redirect + alert):** owned Event in the right state, but the start is not strictly in the future.
- **Registration-dependent (pending):** Draft deletion needs zero current Registrations, and a Published Capacity reduction needs Capacity ≥ current Registrations (BR-EVT-008/009).

Evidence for one permitted and one rejected transition (browser, 2026-11-29):
- Permitted: POST `/Events/Publish/60` (future Draft) → 302 to Manage with "Success: L6 Lifecycle Forum was published."; Manage then shows Published.
- Rejected: POST `/Events/Cancel/5` (Published, started 2026-11-18) → Manage with "Not completed: A Published Event can be cancelled only before it starts."; the row is still Published with the same values.

## 2. Boundary-time rule

Test: `OrganizerEventHttpTests.Lifecycle_StartBoundary_IsStrictlyFuture(action, offsetSeconds, accepted)`. It has six independently discoverable cases, run against the fixed clock 2026-04-15 12:00:00 (UTC−04):

| Command | Start offset | Expected | Assertions |
| --- | --- | --- | --- |
| Publish | −1 s | Refused | Status stays Draft; start/title unchanged; error notice |
| Publish | 0 s (exactly now) | Refused | Same |
| Publish | +1 s | Published | Status Published; success notice |
| Cancel | −1 s | Refused | Status stays Published; error notice |
| Cancel | 0 s | Refused | Same |
| Cancel | +1 s | Cancelled | Status Cancelled; success notice |

`SetStartAsync` moves `EndDateTime` to start + 2 h, so the Event always stays valid. The guard is `StartDateTime <= now → refuse`, so equality is refused: "before start" and "in the future" are strict. **Challenge:** both commands use the same time comparison and the same injected clock. Only the origin status differs (Draft for Publish, Published for Cancel). Result: all 6 cases passed as part of the 75.

## 3. Forged ownership across lifecycle commands

Test: `OrganizerEventHttpTests.Lifecycle_ForgedOwnership_IsRefusedForEveryCommand` (4 cases). Organizer B signs in and gets a real token. B's request uses the ID of Organizer A's *eligible* Event (Draft for Publish/DeleteConfirmed/Edit, Published for Cancel). B also owns an eligible Event of the same kind.

| Request by Organizer B | Result | Database evidence |
| --- | --- | --- |
| POST `/Events/Publish/{A's Draft}` | 404 | A's Event field-for-field unchanged; B's Event unchanged; 2 rows |
| POST `/Events/Cancel/{A's Published}` | 404 | Same |
| POST `/Events/DeleteConfirmed/{A's Draft}` | 404 | A's row still exists, unchanged; 2 rows |
| POST `/Events/Edit/{A's Draft}` with `OrganizerId=B`, `Status=Published`, token from B's own Edit form | 404 | Same |

The antiforgery token only shows that the request came from a real CEMS page in B's session. It says nothing about which Event B may change. That decision comes from the separate ownership query, which runs before any state check or assignment.

## 4. Expected failures and feedback

Observed with the keyboard at 375px (before the change):
1. The refusal notice had the same plain styling as the success notice. The only difference was the "Success:" word on success, so a refusal looked like ordinary text.
2. On Delete, "Permanently Delete Draft" was narrower than "Keep Event", and the date above it touched the buttons. In the Manage list, link buttons were full width but the Publish/Cancel form buttons and "Delete Draft" were not.

Changes (View/CSS only; no controller or rule change):
- `Manage.cshtml`: refusals now start with **"Not completed:"**, so the outcome is clear in text, not only by color (`role="alert"` kept).
- `site.css`: success notices are green on light green and refusals dark red on light red (both well above 4.5:1 contrast). `.button-danger` is dark red on white and has no underline.
- `site.css`: `.confirmation-panel .event-meta` gets bottom spacing. Under 40rem, every Manage action and the confirmation buttons are full width and centered, so the action column is even and easy to tap.

After: "Not completed: Only a Published Event can be cancelled." shows as a red bordered notice above the list. All actions are 309px wide in the 375px view. Tab still reaches "Permanently Delete Draft" with the 3px focus outline. The persisted Events did not change (the refused Cancel on Draft 59 left it Draft). Screen-reader announcement was not tested.

## 5. Data-dependent invariants (design)

**Persisted association** (planned for Lesson 7):

```text
Registration
  Id            int, PK
  EventId       int, FK → Events.Id (Restrict)
  ParticipantId string, FK → AspNetUsers.Id
  Status        Active | Cancelled   ("current" = Active)
  RegisteredAt  datetime2
  Unique index (EventId, ParticipantId) for active registrations
```

**Count predicate:** `current(E) = COUNT(*) FROM Registrations WHERE EventId = E AND Status = Active`.

**Invariant 1 (BR-EVT-008), Draft deletion:** an owned Draft may be deleted only if `current(E) = 0`.
- Valid: Draft 31 with 0 active registrations → deleted.
- Rejected: Draft 32 with 1 active registration → "This Draft has current Registrations and cannot be deleted."; the row stays.

**Invariant 2 (BR-EVT-009), Published capacity:** an Edit of a Published Event must keep `Capacity ≥ current(E)`.
- Valid: 12 active registrations, Capacity 40 → 20.
- Rejected: 12 active registrations, Capacity 40 → 10 → validation error; Capacity stays 40.

**Consistency boundary:** the count read and the write it protects must be serialized against new registrations for the same Event. Otherwise someone could register between the check and the delete or update. These must share one transaction that locks the Event row (for example `SELECT … FROM Events WITH (UPDLOCK, ROWLOCK) WHERE Id = @id`): Register (count + insert), Delete Draft (count + delete), Published capacity Edit (count + update), and later Publish/Cancel. The rows that decide acceptance are the Event row (status, owner, capacity) and that Event's active Registration rows.

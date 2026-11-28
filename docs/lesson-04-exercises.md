# Lesson 4 — Exercise deliverables

## 1. Trace the trust boundary

```text
Browser (untrusted)                         CEMS server (trusted decisions)
───────────────────                         ───────────────────────────────
GET /Participant  (no cookie) ───────────►  Authentication: no valid ticket → anonymous principal
                                            Authorization: [Authorize] fails → CHALLENGE
                 ◄─────────────── 302 Location: /Account/Login?ReturnUrl=%2FParticipant
GET /Account/Login?ReturnUrl=… ─────────►   Renders form + antiforgery token (hidden ReturnUrl)
POST /Account/Login                          [ValidateAntiForgeryToken] ✓
  Email, Password, ReturnUrl,     ───────►   Model validation (ModelState)
  __RequestVerificationToken                 SignInManager verifies password hash (Identity)
  (all client-controlled)                    Url.IsLocalUrl(ReturnUrl)? → LocalRedirect, else /Events
                 ◄─────────────── 302 Location: /Participant  + Set-Cookie .AspNetCore.Identity.Application
GET /Participant  + cookie ─────────────►   Authentication middleware validates and decrypts the ticket → User
                                            Authorization: [Authorize] ✓ (any authenticated user)
                 ◄─────────────── 200 Participant Area
```

Client-controlled values: email, password, `ReturnUrl`, form fields, the cookie bytes, and any header. Trusted server decisions: credential verification, ticket validation, the authorization result, and role membership (read from the database at sign-in).

- **Guessed direct URL:** typing `/Participant` skips nothing. Authorization runs on every request, so without a valid ticket the result is the same challenge.
- **Forged `X-User-Id` header:** CEMS never reads it. Identity comes only from a validated, data-protected cookie ticket, so a header cannot impersonate anyone.
- A redirect is not authentication, and a cookie being present is not the same as a valid ticket. A tampered or expired cookie fails validation and the request stays anonymous.

**Challenge — Organizer-only route:** after the `[Authorize]` step, `[Authorize(Roles = "Organizer")]` checks the role claims inside the ticket. Anonymous → challenge (302 to Login). Signed in without the role → forbid (403, or a redirect to AccessDenied for MVC pages).

## 2. Diagnose a rejected account request

| Request | Prediction (layer) | Observed response (browser, 2026-11-28) | Persistence result |
| --- | --- | --- | --- |
| Missing display name | Model validation (`[Required]`) | 200; "The DisplayName field is required." beside the field; email retained | `ModelState` invalid → `CreateAsync` never called → no row |
| Mismatched confirmation | Model validation (`[Compare]`) | 200; "'ConfirmPassword' and 'Password' do not match." | No row (Identity not reached) |
| Weak password (`weakpass1`) | Identity password policy (`IdentityResult`) | 200; "Passwords must have at least one uppercase ('A'-'Z')." in the summary | `CreateAsync` failed → no row |
| Already registered email | Identity uniqueness (`RequireUniqueEmail`, unique user name) | 200; "Username '…' is already taken." and "Email '…' is already taken." | Still one account (asserted by `DuplicateRegistration_IsRejectedWithoutCreatingSecondAccount`) |

**Challenge — `IsAdministrator=true`:** model binding fills only the properties of `RegisterViewModel` (`DisplayName`, `Email`, `Password`, `ConfirmPassword`). An extra field has no matching property and is ignored. Roles are assigned only by trusted server code (`UserManager.AddToRoleAsync` in Development seeding), never from form input.

## 3. Evaluate session and redirect defenses

| Request | Response | State afterwards |
| --- | --- | --- |
| POST Login, valid, `ReturnUrl=/Participant` | 302 → `/Participant` + identity cookie | Signed in |
| POST Login, valid, `ReturnUrl=https://attacker.example/` | 302 → `/Events` (fallback) | Signed in; never left CEMS |
| POST Login without antiforgery token | 400 | Not signed in |
| POST Logout without token | 400 | Still signed in (`/Participant` → 200) |
| POST Logout with token | 302 → `/Events` | Signed out (`/Participant` → 302 to Login) |

Observed in the browser and in `AuthenticationHttpTests` (`AllowAutoRedirect = false`, so the intermediate 302 and its `Location` are visible).

**Challenge — SameSite:** SameSite stops the browser from attaching the cookie to some cross-site requests. It depends on browser support and on the request type (top-level navigations and same-site subdomains can still send it). It also does not help if an attacker controls a same-site origin. The antiforgery token proves that the form came from a page CEMS rendered, so the server check stays required.

## 4. Independently test a role transition

Test: `AuthenticationHttpTests.RoleTransition_RequiresTrustedAssignmentAndRenewedSignIn` (passed, 2026-11-28).

1. The user signs in → `/__test-only/organizer` returns **403**.
2. Trusted code creates the Organizer role and assigns it through `RoleManager`/`UserManager`.
3. The same browser with the **old ticket** still gets **403**, because the ticket was issued with the old role claims.
4. A fresh sign-in issues a new ticket that includes the role → **200**. `/Participant` stays 200 throughout.

**Challenge — combine with ownership:** `[Authorize(Roles = "Organizer")]` admits Organizers to the edit endpoint. The action then loads the Event and compares `Event.OrganizerId` with the user's Id (`UserManager.GetUserId(User)`). If they differ, it returns 403/404 (or uses a resource-based authorization handler). Role grants the operation; ownership grants it for that specific record.

## 5. Review the migration and repository boundary

- **Migration review:** `AddIdentityAuthentication` was read before `database update`. It only adds columns, tables, and indexes; nothing is dropped or re-keyed, and `Down` reverses only those additions. See `docs/lesson-04-traceability.md` for the full checklist.
- **Continuity queries (read-only, by primary key):**
  - `SELECT Id, DisplayName FROM dbo.AspNetUsers`
  - `SELECT Id, OrganizerId, Title FROM dbo.Events ORDER BY Id`
  - Category count
  - after seeding, the normalized fields, password and stamp presence, and role mappings for the `seed-*` accounts.

  Before and after: the same `seed-organizer-001` key, Events 1–6 with unchanged `OrganizerId`, and 3 Categories.
- **Staged-file checklist:**
  - Source, views, CSS, tests, the migration (`.cs`, `.Designer.cs`), the updated model snapshot, and docs are included.
  - No passwords, connection strings, or cookies appear in tracked files. Seed credentials live in User Secrets.
  - `bin/`, `obj/` (including the local logs and database snapshots used as evidence) are ignored by `.gitignore`.

**Challenge — clean vs. populated upgrade:** a clean test database runs every migration on empty tables, which proves the schema is created correctly. A populated upgrade must also keep existing rows valid: new non-null columns need defaults, existing keys and foreign keys must survive, and unique indexes must not collide with legacy data (for example, empty normalized fields). It also needs seeding to complete account metadata. That is why the Development database was compared before and after.

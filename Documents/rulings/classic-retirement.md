# Owner rulings: retiring the classic Blazor pages

The classic retirement plan is `Documents/classic-retirement-plan.md`; its first specification is
`Documents/specs/classic-B0-active-agency.md`. Format and placement: `Documents/rulings/README.md`. Rulings about the
order of the work (B0 before any record page is removed, the freeze on classic pages) are in `process.md`.

## Owner decisions (9 December, about 22:17 UTC)

Answered by: the owner
Source: #652 (classic B0a1)

- **Q1, roles per agency.** An account's roles stay per account, not per agency, until 1.3R PR 5a; a membership is
  granted only where the account's roles should hold. No code change in B0a.
- **Q2, rate limit.** No rate limit on `PUT /api/v1/auth/active-agency` for now.
- **Q3, the last review round.** #652 merged without a further review round on `b55bae4`: its round-3 fixes stay
  unreviewed.

## Owner decisions (10 December, about 00:34 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #660 (classic B0a2)

- **Q1, the pages in no agency.** The Blazor side applies `ActiveAgencyPermissions` as the API does (D10), in a
  follow-up PR, not in B0a2: `BlazorCurrentUserContext` and `PermissionAuthorizationHandler` judge a session that works
  in no agency by that rule, never by the default role set (#663).
- **Q2, #660's last round.** #660's round-3 fixes (`4524fa6`: a comment and two test changes) are accepted without a
  fourth review round.
- **Q3, leaving a page that holds the selection lock.** The navigation that leaves a page holding the selection lock
  (save or cancel on a create page) stays unchecked and the next one is checked: D19 as written, within the
  specification's residual risk ("A classic tab left on one page").

## Owner decisions (10 December, about 08:13 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #663

- **A classic page in no agency.** A session that works in no agency and whose account has a home agency (the case
  `ActiveAgencyPermissions` refuses every agency-level permission) is shown the classic layout's no-agency banner,
  reworded to say the pages are unavailable, in place of the page body (`MainLayout.razor`,
  `ActiveAgencyPermissions.HoldsNoAgencyPermission`). Not a catch in each page, and no new page policy: the pages no
  permission guards (the dashboard, the name and location pages) had answered 500 once their requests were refused.

## Owner decisions (10 December, about 09:00 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #663

- **Q1, #663's last round.** #663's two round-3 fixes (a test of the layout's gate in a circuit, one `ARCHITECTURE.md`
  sentence) are accepted without a fourth review round.
- **Q2, a core page refused in no agency.** A core page refused on a full page load to a session that works in no
  agency keeps the access-denied page's wording ("your role doesn't include this area") until C2 retires it; every
  in-app page shows the no-agency banner (`MainLayout.razor`).
- **Q3, no Denied row in a circuit.** In a circuit, navigating to a refused page in no agency writes no Denied row,
  because the hidden page body holds the recorder; full page loads are still recorded and nothing is served. Accepted
  as a residual risk until C2.

## Owner decisions (10 December, about 13:21 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #665

- **Q1, #665's last round.** `89ec1c3` (two tests added after round 3, no code change) is accepted without a fourth
  review round.
- **Q2, editors that hold only ticked boxes.** An editor that holds only ticked boxes (the case solvability editor,
  public output's held rows) is not "editing" under D17 (`Documents/specs/classic-B0-active-agency.md`), so a switch of
  agency in another tab restarts an idle tab over it. Accepted; revisited only if users report it.
- **Q3, a read during a save refused for agency-changed.** An imperative read made during a save that was refused as
  agency-changed waits behind the notice and, after Switch back, shows a generic save error; the user saves again
  (nothing is lost and nothing ran on the server). Accepted.

## Owner decisions (11 December, about 02:40 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #671

- **Q1, #671's last round.** `fe0c6fb` (test-only after round 3) is accepted without a fourth review round.
- **Q2, requests the A1a pages alone sent.** `LinkChargeToIncidentCommand`, `LinkChargeToArrestCommand`,
  `LinkChargeToCitationCommand` and `GenerateIncidentNumCommand` are kept for now, and deleted with their handlers,
  tests and `RequestRolesBaseline.tsv` rows in one cleanup PR after A2 (Opus 5.5 `xhigh`).
- **Q3, archived incidents on the React list.** The React incident list gets the "N archived hidden" note in a Sonnet
  follow-up (built in #674); the Generate-number preview stays out.
- **Q4, Ctrl/Cmd-click on the classic "+ Add Arrest" and "+ Add Citation".** It opens the React form in the same tab,
  after the incident's lock is released. Accepted.

## Owner decisions (11 December, about 03:34 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #674

- **Q1, tests of the archived note's guards.** The tests for the React incident list's archived note guards (`!deleted`
  and `!error`) go in the next Sonnet PR that touches the React incident list; no dedicated PR.

## Owner decisions (11 December, about 07:06 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #676

- **Q1, #676's last round.** `8d16fe7` (comments, and the Auditor's end-to-end test after round 3) is accepted without
  a fourth review round.
- **Q2 and Q3, a session in no agency and a Super user in the React app.** One follow-up PR: the React shell skips the
  agency reads (`/agency/settings`, `/agency/maintenance-notice`) for a session that works in no agency and shows the
  classic agency banner's message (`web/src/layout/NoAgencyBanner.tsx`), and the React home sends a holder of
  `super.jurisdictions` with no React screen to `/super/jurisdictions`, as the site's root does
  (`homeBeforeLoad`, `web/src/layout/areas.ts`). The server's 403s for those reads stay (classic B0, D10).
- **Q4, the React home's supplement queue.** Added outside #676's packet; accepted.
- **Q5, the local Super account.** `scripts/run-local-demo.sh` bootstraps a local Super account, for local runs and CI
  only; accepted.

## Owner decisions (11 December, about 13:56 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #677

- **Q1, a jurisdiction administrator with no agency active.** It is not refused: it keeps the Admin role's agency-level
  permissions in no agency (classic B0, D10, as `ARCHITECTURE.md` states) and lands on the React home under the
  no-agency banner, as the classic layout showed it. Accepted as built in #677; no server change.

## Owner decisions (11 December, about 15:48 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #679 (Q4 is carried out by #680)

- **Q1, the `/locations` redirect row.** It keeps signed-in only, as the page did (a refused React route writes no
  Denied row, as accepted earlier).
- **Q2, #679's later fixes.** Commits bd20616 and 33a0cc3 (after round 3) are accepted without a fourth round.
- **Q3, `NameAutoLinkNotice`.** It and its `NameDetails.razor` consumer are deleted in the post-A2 cleanup PR.
- **Q4, the warrant screens' case row.** The warrant screens showed a warrant's case on case.read alone; a follow-up
  (#680) requires incident.read too, matching `RecordAccess.CanReadCases`. A user without incident.read sees no
  case row and no case link, never "None".

## Owner decisions (11 December, about 18:11 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #681

- **Q1, #681's last commit.** `12abac4` (deletes `AssigneeSelect` and `OrgUnitSelect`, rewords comments, after round 3) is
  accepted without a fourth review round.
- **Q2, the `/incidents/{n}/case` redirect row.** It names its number `IncidentRecordNumber` (not `RecordNumber`), so
  `PageRefusalAuditRecorder` keeps naming the incident on a refusal; the same 11 roles are admitted.
- **Q3, approving a "Cleared by arrest" closure without arrest.read.** The React case page does not offer Approve on a
  closure asked as "Cleared by arrest" to a supervisor who cannot read arrests (the server refuses it), and the classic
  page's sentence about it is restored; accepted as parity with the removed page.

## Owner decisions (11 December, about 19:54 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #682

- **Q1, the leftovers of #681.** The ~30 unused `.case-*` and `is-absent` rules in `app.css` and the unused
  `IOrganizationService` DI registration left by #681 are deleted in a small follow-up (this PR, #684). Carried out in
  `Modules.Records.UI/wwwroot/css/app.css` (`.case-field-label` and `.case-panel-grid` stay: `CasePanel.razor` still
  uses them), `Modules.Records.UI/Program.cs` (registration removed) and `Modules.Records.UI/Services/OrganizationService.cs`
  (deleted, nothing else referenced it).
- **Q2, `autoModify`.** The `autoModify` query parameter stays on the five classic detail pages and goes with each page
  as it is removed. Carried out: no code change; each page's removal PR (`Documents/classic-retirement-plan.md`) drops it.
- **Q3, Group C's final deletion.** `ShortcutBar`/`ShortcutHint` and the unused UI-service members (arrest/citation
  `LinkToIncidentAsync`/`UnlinkFromIncidentAsync`, charge `UnlinkFrom*Async`, `GetDeletedAsync`, `SetCenterAsync`) go
  with Group C's final deletion; `GetInvolvementsByOwnerQuery` and `LinkLocationInvolvementCommand` are kept. Carried
  out: no code change; Group C's final deletion PR removes them.

## Owner decisions (12 December, about 13:16 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #690

- **Q1, the route clash.** B1a keeps `GET /users` for the manageable list; 1.3 PR 7a's read for pickers moves to `GET /users/directory`. Carried out in: `Documents/build-packets/1.3-pr7.md` (rewritten), `classic-B1a.md`.
- **Q2, demo accounts.** B1a refuses reset, deactivate and delete of the shared demo sign-in account and of demo visitors' accounts (problem code `DemoAccount`), with tests. Carried out in: `Documents/build-packets/classic-B1a.md`.
- **Q3, order.** B1a waits for 1.5 PR 6b-1: no admin-typed password over the API, per the [1.5 ruling](1.5.md). Carried out in: `Documents/build-packets/classic-B1a.md`.
- **Q4, roles on the B1b screen.** Editable checkboxes (parity) until 1.3R PR 8a makes them read-only. Carried out in: `Documents/build-packets/classic-B1b.md`, `1.3R-pr8a.md`.
- **Q5, the last administrator.** The rule is not in B1; the screen shows the server's refusal once 1.3 PR 7b adds it. Carried out in: `Documents/build-packets/classic-B1b.md`, `1.3-pr7.md`.

## Owner decisions (13 December, about 06:30 UTC)

Answered by: the owner
Source: #700

- An administrator's self-reset from user administration is refused and points to /account/set-password (built in B1a, #702).

## Owner decisions (13 December, about 09:27 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #702

- **Q1, Q2 and Q6** (admin.users reach, delete and deactivate of a user who holds more, self-delete and self-deactivate) are 1.3's: see [1.3 rulings](1.3.md).
- **Q3, a duplicate e-mail address.** The refusal of an address already in use (400 `validation` on `Email`) is accepted though it shows that the address exists: sign-in names are unique system-wide, only holders of `admin.users` see it, and the classic Users page did the same. Carried out: no code change; B1a's `UserAccountRefusals` keeps it, and the React Users screen (B1b) shows it on the field.
- **Q4, one's own authenticator app.** An administrator's reset of their own authenticator app from user administration is refused, as their own password reset is: 403 `own-authenticator-reset` with `mfaPath` (`/account/mfa`, their two-step sign-in page, which checks their second factor). Carried out in B1b: `ResetUserAuthenticatorCommand`, `UserManagementService.ResetMfaAsync`, `ApiProblems`, and the React Users screen, which offers no Reset on the administrator's own row.
- **Q5, a demo account's e-mail address.** An e-mail change of a demo account (the shared demo sign-in account and demo visitors' accounts, the set B1a's `DemoAccount` rule covers) is refused with 403 `DemoAccount` while the demo runs. Carried out in B1b: `UpdateUserAccountCommand`, which refuses any address other than the stored one (surrounding spaces aside), a change of letter case included.
- **B1a's three deviations kept.** The options query (`GetUserAdministrationOptionsQuery`) is audited `Reference`, as the page's lookups were; the list leaves out jurisdiction administrators (no home agency) for an agency administrator, since every route answers 404 for them; and the `DemoAccount` problem code stays PascalCase, as the ruling of 12 December spells it. Carried out: no code change (B1a, #702).

## Owner decisions (13 December, about 11:21 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #703

- **Delete stays in the React Users screen's Edit dialog** (with the same confirmation), not a list column, at least until 1.23
  PR 5 fixes DataTable's clipping. Carried out in: #703, as built.

## Owner decisions (13 December, about 15:34 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #707

- **Q1, the Test Data page's permission and check.** The `demo.test-data` permission and the `[DemoOnly]` request check, which
  only it used, are removed in a follow-up (classic A3b). Carried out in: 1.3 PR 7c (#708): the permission left the catalogue,
  the role defaults and the web constants; a one-time start-up step (`RetiredPermissionCleanup`) drops it from the roles an
  agency edited, writing each change row through the application; `Permissions.Retired` keeps the name out of the frozen
  legacy sets and out of an older configuration file's import; `AuthorizationBehavior` no longer reads `[DemoOnly]`.
- **Q2, the manual charge re-seed.** Losing the Test Data page's manual charge re-seed on an existing agency is accepted: the
  seeder and the nightly reset cover the demo. Carried out: no code change.


## Owner decisions (18 December, about 15:14 UTC)

Answered by: the owner
Source: the B10 thread (before its PR was opened)

- **B10, the name print's form.** The React name prints the name record as a PDF through Print report, as the incident,
  arrest and case do, rather than a browser-printed page outside the app frame. Carried out in: classic retirement B10, as
  built (`PrintNameReportCommand`, `POST /names/{id}/report`).

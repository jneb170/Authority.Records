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

## Owner decisions (11 December, about 15:48 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #679

- **Q1, the `/locations` redirect row.** It keeps signed-in only, as the page did (a refused React route writes no
  Denied row, as accepted earlier).
- **Q2, #679's later fixes.** Commits bd20616 and 33a0cc3 (after round 3) are accepted without a fourth round.
- **Q3, `NameAutoLinkNotice`.** It and its `NameDetails.razor` consumer are deleted in the post-A2 cleanup PR.
- **Q4, the warrant screens' case row.** The warrant screens showed a warrant's case on case.read alone; a follow-up
  (this PR) requires incident.read too, matching `RecordAccess.CanReadCases`. A user without incident.read sees no
  case row and no case link, never "None".

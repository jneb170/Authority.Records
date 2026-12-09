# Classic retirement PR B0b: choosing the agency in the React shell

**Spec:** [Classic B0: the active agency through the API and the React app](../specs/classic-B0-active-agency.md#decisions), D14, D16 to D18, D20, D21; test case 14
**Base:** `25a55c5` (9 December 2026)
**Risk, model, effort:** it decides how the acting agency is shown, when a switch is allowed and when an open edit is abandoned (`next-steps`: access control) → Opus 5.5 `xhigh`
**Review:** three rounds (the ship skill's "Rounds and reviewers by risk": work on the `xhigh` list); round 1 on a model other than Opus (Sonnet 5.5 `high`), at least one round on Opus 5.5 `xhigh`; the `security-review` skill before the PR is marked ready
**Size:** M
**Depends on:** classic B0a (the endpoint, `agencies` in `/auth/me`, the header the client sends, `agency-changed`)
**Collides with:** 1.23 PR 4 and PR 6 (`web/src/layout/AppFrame.tsx` and its stylesheet, the header on a phone); classic A1 (`web/src/layout/AppShell.tsx`, `web/src/layout/NotFoundScreen.tsx`); 1.3R PR 5a and 1.5 PR 3a, 3b and 7a (`web/src/layout/AppShell.tsx`); any PR that adds a `useBlocker` call under `web/src/features/`

Read the area map first: [web layout](../area-maps/web-layout.md) (the frame, the header, the review pack). Read the `frontend-conventions` skill (React Aria components, the session, problem codes, tests).

## Scope
- The header's agency block becomes a select for a user of more than one agency (D16); one agency shows its name as now, from `/auth/me`.
- A switch: confirmation, `PUT /api/v1/auth/active-agency`, clear the cache, broadcast, full load of `/app/` (D16). Never while this tab edits under a lock or has unsaved changes.
- Other tabs and late learners restart, or show the blocking notice while editing (D17). Locks are not released by a switch (D14). Nothing agency-specific in browser storage (D18).
- The not-found sentence for a user of several agencies (D20) and the `?agency=` prompt (D21).
- The server is the authority throughout: this PR adds no rule the server does not already enforce in B0a.

## Read first
- `web/src/layout/AppShell.tsx:25-100` (`SignedInShell`): the header's agency block (`frameStyles.agency`) reads the settings query today; `web/src/layout/AppFrame.module.css:147-165` (`.agency`, `.agencyName`) and the phone rule at `:276`.
- `web/src/auth/sessionEvents.ts:9-84` (`Message`, `connect`, `setUser`, `reportProblem`): **the model**; the channel gains an `agency-changed` message. `web/src/main.tsx:47-66` (`onUserChanged`, `pageshow`): the restart.
- `web/src/auth/session.ts:11-80` (`sessionQuery`, `startSession`): how a session change clears the cache; the switch does the same and keeps the antiforgery token (D13).
- `web/src/locks/lockEvents.ts:19-60` (`held`, `confirmBeforeWrite`): the locks this tab edits under. `web/src/features/cases/FilingForms.tsx:729` (`useBlocker`) and `web/src/components/NarrativesSection.tsx:1033` (`useBlocker`): the unsaved-changes guards, called directly in 24 files (`grep -rln useBlocker web/src`). Forms with typed input and **no** guard today, which D17 must not treat as idle: `web/src/features/release/ReleaseRequestScreen.tsx`, `web/src/features/release/RequestDialogs.tsx`, `web/src/features/release/PseudonymDialog.tsx`, `web/src/features/property/IncidentPropertySection.tsx`, `web/src/features/protection-orders/ConfidentialDetails.tsx` (find the rest: files with `useForm` and no `useBlocker`).
- `web/src/components/ConfirmDialog.tsx:6-52` (`ConfirmDialog`): the confirmation and the notice's base. `web/src/layout/NotFoundScreen.tsx:11-40` (`NotFoundScreen`).
- `web/src/api/download.ts:20-60` (`fetchFile`): downloads go through the client; check no plain anchor to `/api/v1` remains (`grep -rn 'href=.*api/v1' web/src`) and no bare `fetch` of `/api/v1` without the header (`grep -rn 'fetch(' web/src`; B0a covered `useRecordLock.ts`).

## Files
**Create**
- `web/src/auth/activeAgency.ts` (new): the switch (the request, the cache, the broadcast, the load), and "is this tab editing" from `lockEvents` and the unsaved guards.
- `web/src/layout/AgencySwitcher.tsx` (new) with its stylesheet: the select, the confirmation, the disabled reason; modelled on `Preferences` in `web/src/layout/AppShell.tsx` for a React Aria select.
- `web/src/layout/AgencyChangedNotice.tsx` (new): D17's blocking notice, and D21's prompt.
- `web/src/components/useUnsavedGuard.ts` (new): wraps `useBlocker` and reports the dirty state; the direct call sites move to it (mechanical, no behaviour change), and the forms with no guard today register their dirty state through it without gaining a navigation prompt (that would be a behaviour change this PR does not make); a form that cannot be covered is named in the PR.
**Change**
- `web/src/layout/AppShell.tsx:82-87` (`frameStyles.agency`): the switcher; the notice mounted once in the signed-in shell. `web/src/layout/AppFrame.module.css:147-165` (`.agency`): room for the select, and the phone layout.
- `web/src/auth/sessionEvents.ts:9-84` (`Message`, `reportProblem`): the message, and the editing case of B0a's restart. `web/src/main.tsx:47-59` (`sessionEvents.connect`): the handler.
- `web/src/layout/NotFoundScreen.tsx:20-30` (`PageHeader`): D20's sentence. The signed-in route (`web/src/routes/base.tsx`): `agency` is read once by the shell and removed from the address.
- Any link the app hands out for use elsewhere (a copy-link button, if one exists: `grep -rn clipboard web/src`): add `agency` (D21). If none exists, say so in the PR.
- Docs: the `frontend-conventions` skill (the session section: the active agency, the header, the guard hook), [web layout](../area-maps/web-layout.md) (the new files and ranges), `Documents/specs/frontend-shell.md` ("Multi-agency users": replaced), `scripts/demo-browser/a11y.js` only if a new screen state needs an entry.
- `Documents/classic-retirement-plan.md`: strike row B0; `Documents/build-packets/README.md`: classic A1 no longer waits. Delete both B0 packets' index rows as each merges.

## Owner rulings
- B0 before any record page is removed: `Documents/rulings/process.md`, 9 December, about 18:29 UTC.
- The specification's [owner questions](../specs/classic-B0-active-agency.md#owner-questions) 3 (an edit open in another tab), 4 (the `?agency=` prompt) and 6 (a two-agency demo account) are this PR's: build to the recommendations unless answered.

## Tests
- Vitest, beside the code (`web/src/layout/AppShell.test.tsx` is the model for rendering the shell with a session): the selector absent for one agency, listed for two, disabled with its reason while a lock is held or a guard is dirty; confirm then request then cache cleared then broadcast then load, in that order, and nothing cleared when the request fails; a 404 on the switch shows the message and changes nothing; the broadcast restarts an idle tab and shows the notice in an editing one, a form with no navigation prompt (the release request) included; "Switch back" sends the request for the page's agency and keeps the form; the not-found sentence only for several agencies; the `?agency=` prompt never sends the request without a click, ignores an id that is not in `agencies`, and removes the parameter. axe on the switcher, the confirmation and the notice (`web/src/components/shell.test.tsx` is the model).
- `web/src/auth/sessionEvents.test.ts`: the new message.
- The moved `useBlocker` call sites: their existing tests stay green unchanged.
- Playwright: `web/e2e/layout.spec.ts` gains "one agency: no selector". A two-agency e2e only if the demo seed has such an account (owner question 6); otherwise say in the PR that the switch itself is covered by B0a's host tests and Vitest.
- By hand on `scripts/run-local-demo.sh --fresh`, with an account put in two agencies through the classic Users page: switch in the React header, see the classic header follow on its next navigation and the reverse; open an edit in a second tab, switch in the first, and see the notice and the refused save. Attach what was seen.

## Migration
None.

## Open for the owner
- Question 3: saves refused until the user switches back (recommended), or the switch refused while any lock is held.
- Question 4: build the `?agency=` prompt (recommended), or only the not-found sentence.
- Question 6: no two-agency demo account (recommended).

# Classic retirement PR A0: the deploy check on the React app

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-a-removals-with-redirects-parity-exists), row A0; its [Attack notes](../classic-retirement-plan.md#attack-notes), findings 5, 13 and 17
**Base:** `e8af631` (9 December 2026)
**Risk, model, effort:** a script, no product code, but it decides whether a deploy is rolled back and whether the nightly reset passes; no `xhigh` rule of `next-steps` names it and no other rule covers it → Opus 5.5 `high`
**Review:** one round (size S); no reviewer below Sonnet 5.5 `medium`. It changes nothing under `deploy/` or `.github/`; if the build finds it must, the ship skill's three-round rule applies
**Size:** S
**Depends on:** nothing unmerged
**Collides with:** nothing in 1.23 (no packet names `scripts/demo-browser/check-deploy.js`). 1.8 PR 8 and 1.13 PR 5 name `scripts/demo-browser/smoke.js` and the `run-demo` skill: this PR changes one line of the skill

Read the area map first: [web layout](../area-maps/web-layout.md), "Entry points" (the crawl and `scripts/demo-browser/lib.js`).

## Scope
- No page is removed. `check-deploy.js` stops driving the classic incident **list**, so that A1 can remove it: its "incident list" step opens `/app/incidents` and waits for a seeded row; a new step opens that incident in the React app.
- **One classic step stays** (finding 5, owner question 4): the same incident on its classic page, with the Blazor error banner check. It is the only deploy-time proof that a circuit starts while classic pages still carry NIBRS and administration work. The PR that removes the page it opens repoints it at a classic page that remains; C2 deletes it.
- The check runs from `master` against whatever version is deployed (`.github/workflows/demo-reset.yml`, `.github/workflows/demo-check.yml`) and after each deploy (`.github/workflows/deploy.yml`, where a failure rolls back). Every step must pass on today's image and on the image after A1: it uses only `/app/incidents`, an incident's React screen and an incident's classic page, all of which exist on both.
- `scripts/demo-browser/review-flow.js` is deleted (finding 13): it drives the classic home and no workflow runs it. `web/e2e/incident-review.spec.ts` covers submit, withdraw, return and amending; the one step it lacks, a reviewer approving a submitted report, is added to it first.

## Read first
- `scripts/demo-browser/check-deploy.js:42-88` (`checkVisitorFlow`, `step`, `firstIncident`): the three steps today; the sign-in step already tolerates a React landing.
- `scripts/demo-browser/lib.js:30-76` (`start`, `go`, `blazorError`): the browser, the demo sign-in through the server page (kept), and how events (`pageerror`, `http5xx`) are collected. `go` waits for `load` and a fixed delay; a React page needs a wait for its content instead.
- `web/e2e/helpers.ts:48-56` (`openFreeIncident`): **the model** for finding a row of the React incident list (`[role="row"][data-href]`); `scripts/demo-browser/a11y.js:63-66` (`APP_FREE_ROW`) is the same selector in the crawl.
- `web/src/features/incidents/IncidentScreen.tsx:446-454` (`PageHeader`): the React incident's `h1` is the incident number, so the step waits for the heading and the record's number, not for the text "Incident Report".
- `web/src/features/incidents/IncidentListScreen.tsx:36-42` (`incident.delete`): the list a visitor sees; find which column shows the record number, which the classic step needs.

## Files
**Change**
- `scripts/demo-browser/check-deploy.js:1-12` (`Steps`): the header comment; `:70-81` (`incident list`): the list step on `/app/incidents`, a "React incident" step that opens the first row and waits for its heading, and the classic step on `/incidents/{recordNumber}` with the heading "Incident Report". The Blazor error banner is checked on the classic step; `pageerror` and `http5xx` events fail every step, as now. A React page that shows its error screen (the router's error component or "Page not found") fails the step.
- `web/e2e/incident-review.spec.ts:93-136` (`a reviewer returns a submitted report`): beside it, a case in which the reviewer approves a submitted report and the report opens, as `scripts/demo-browser/review-flow.js:45-49` (`Approve`) checked on the classic page.
- `.claude/skills/run-demo/SKILL.md` (the commands list): drop the `review-flow.js` line; say the review flow is `web/e2e/incident-review.spec.ts`.
- `.claude/skills/production-operations/references/runbook.md` and `Documents/aws-deployment-guide.md` (where they describe the visitor check): the steps as they now are.
- `Documents/classic-retirement-plan.md`: strike row A0.
**Delete**
- `scripts/demo-browser/review-flow.js`.

## Owner rulings
- Classic pages are frozen and removed as soon as practical; the classic home's counts, feed and map stay dropped: `Documents/rulings/process.md`, 9 December, about 17:30 UTC.

## Tests
- No test project covers the script. Run it against a local instance: `scripts/run-local-demo.sh --fresh`, then `node scripts/demo-browser/check-deploy.js`, and attach the output to the PR. Run it a second time on the same instance (a second visitor account) to show it does not depend on a fresh database.
- Show it fails when it should: stop the front-end build from being served (rename `wwwroot/app/index.html` in the work directory) and the list step fails; open a record number that does not exist and the classic step fails. Say in the PR what was tried.
- `web/e2e/incident-review.spec.ts`: the new approval case, run with the rest of the file against a `--fresh` instance (`npx playwright test incident-review --trace off`).
- `node scripts/demo-browser/smoke.js` and the crawl are unchanged by this PR.

## Migration
None.

## Open for the owner
- **Keep one classic step** (Attack notes, question 4). Recommendation: yes; the builder builds it so. If the owner says no, the classic step is deleted in this PR and the check is React only.

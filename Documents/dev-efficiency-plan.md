# Development efficiency plan: Actions minutes, tokens and time

Written 29 November 2026, after the sprint of 26–29 November ran out of GitHub Actions minutes
twice and used most of the week's Fable allowance. Revised the same day after an independent
review (section 6), and implemented by PR #412 (see Status below). Each change lists what it saves, what it
costs in coverage (most cost none), and the model and effort to build it with, following
`CLAUDE.md`'s "Suggesting next steps".

**Status (29 November, PR #412).** The owner approved the five recommended choices in section 5,
and this PR implements the plan except as noted:

- **Done:** A1, A3, A4 (2 + 2 shards), A5, A6, A7, A8; B1, B2, B3, B6, B10 in the `ship` skill; B4
  (the `ARCHITECTURE.md` index, `http-api-conventions` area notes moved to `references/areas.md`);
  C1 (the environment's setup script, saved; it runs from the next fresh session) and C2
  (`scripts/test-postgres.sh`); D2 (the crawl waits for CSS transitions before measuring).
- **Partly:** A2 folds only the PostgreSQL smoke into `a11y.yml` (one "Changes" job and one app build
  fewer); `deploy.yml`'s PR jobs stay a separate workflow, which keeps the required check names and
  `master`'s concurrency as they were. B5 moves the API area list and the model rules (now the
  `next-steps` skill) out of `CLAUDE.md`, which goes from 18 KB to 16 KB, not under 9 KB: the rest is
  conventions every session needs, and the "Sprint paused" section goes when the sprint closes.
- **Not in this PR:** D1 and D3, rated Opus `xhigh` (step 3 and step 10), for a session at that effort.
  B7–B9 are conductor practice and need no code.
- **Done later:** D1, in its own PR: the role-write guard skips only `.claude/worktrees/` (it had skipped
  every hidden folder at the root), and tests prove it still finds the product's role writes.
- **D3, later the same day:** fixed in its own PR; see D3's row in section 2.

**What changed in the brief.** The live demo no longer has to be up and current at all times:
nobody is relying on it right now. So `master` still has to build and pass its tests, but a
broken or out-of-date demo for a few hours is acceptable. Quality is not relaxed: every check
that runs on a PR today still runs before a merge, and `master` is still tested every night.

## 1. Where the cost is today

### GitHub Actions (private repository, so every job minute is billed, rounded up per job)

| | Runs per day | Billed minutes |
|---|---|---|
| 1–25 November | up to about 80 | — |
| 26 November | 1,018 | about 25,000–30,000 for 26–29 November together |
| 27 November | 1,276 | |
| 29 November (to 18:00) | 372 | |

Measured on full runs (job minutes, each rounded up):

| Event | Billed minutes | Wall clock |
|---|---|---|
| Push to a draft PR | about 35 (`deploy.yml` 27–33, PostgreSQL smoke 7, a11y's "Changes" 1) | |
| Push to a ready PR | about 60–65 | about 9½ min |
| Merge to `master` (all tests again, crawl, end-to-end, smoke, publish, deploy) | about 68 | about 15 min |
| Hourly demo check | 1 per run, about 720 a month | |

Why it grew:
- **Volume.** Many sessions pushed often, and they were told to push after every step so no
  work was lost. The busiest branches had 10–31 CI runs each.
- **Three workflows per push since 26–27 November.** `a11y.yml` and `postgres-smoke.yml`
  joined `deploy.yml`. `deploy.yml` and the smoke run in full on draft PRs (their
  `pull_request` triggers have no `types:`, so they also never run on `ready_for_review`).
- **Sharding cut the wait but raised the bill.** Seven test shards of 87–261 s each round up;
  with the build job, `deploy.yml` on a PR bills 27–33 minutes.
- **The app is built three times per push:** the Release build, a11y's "Publish demo app",
  and the PostgreSQL smoke's own build and publish (3.7 of its 6 minutes).
- **Bookkeeping jobs bill a minute each.** Three "Changes" jobs and two gate jobs bill 5 minutes
  for under one minute of work.
- **The wait is set by one chain, not the .NET shards.** a11y's publish (about 3½ min) then the
  end-to-end tests (about 5½) take about 9 minutes. The Front end job (6.7 min) and every .NET
  shard finish inside it.

### Tokens (Fable and Opus allowances)

- One Fable session used about 5 points of the weekly allowance an hour; three at once used
  about 23. Six at once had to be paused within the hour.
- Every `/ship` runs up to three fresh review agents, each in its own worktree, each told to read
  `CLAUDE.md`, `ARCHITECTURE.md` for cross-cutting work, and the matching skills, and allowed to
  build and run tests.
- What a session or reviewer reads first:

| File | Size | Rough tokens |
|---|---|---|
| `ARCHITECTURE.md` (10 `##` and 37 `###` headings) | 139 KB | 35,000 |
| `.claude/skills/http-api-conventions/SKILL.md` | 57 KB | 14,000 |
| `.claude/skills/frontend-conventions/SKILL.md` | 32 KB | 8,000 |
| `CLAUDE.md` (in every turn of every session and subagent) | 17 KB | 4,000 |
| `.claude/skills/ship/SKILL.md` | 17 KB | 4,000 |

  Prompt caching makes a repeated read cheap, but it still fills the context, which brings
  compaction (and a re-read) sooner in long sessions.
- **Merge collisions cost a second pass.** #363 and #375 shared 31 files, including the model
  snapshot, so the second had to merge master, regenerate its migration and re-run the suite.
- **Flaky checks cost a re-run** (7–30 CI minutes) plus a session's or the conductor's tokens
  to read the log. Three known flakes:
  - the PostgreSQL smoke failing on a "disposed context" error logged under a running reader;
  - the `/admin/nicknames` contrast reading in the accessibility crawl;
  - `UserRoleWriteCoverageTests` scanning `.claude/worktrees`, which breaks local runs while a
    review worktree exists (D1, since fixed).

### Time

- CI wait on a ready PR: about 9½ minutes.
- Session start: the environment's setup script installs the .NET 10 SDK and runs
  `dotnet restore`. Each session that touches `web/` or drives the demo then runs `npm ci`
  itself (in `web/` and `scripts/demo-browser/`) and works out how to start the preinstalled
  PostgreSQL 16 for the local PostgreSQL tests.

## 2. The changes

> **21 December 2026.** The repository is public now, so job minutes are not billed and only the wait counts
> (measured: a ready PR's two workflows took a median of 16 minutes, both about equally long). Integration tests then ran
> in 3 shards (4 since 23 December; 5 since 24 December, 6 since 25 December, the UI tests in 3), the end-to-end tests in 2 and the layout crawl in 2. The figures below are the 29 November ones.

### A. GitHub Actions: cost and wait

| # | Change | Billed minutes saved | Wait | Coverage |
|---|---|---|---|---|
| A1 | **Draft gating.** On a draft PR, `deploy.yml`'s build and test jobs and the PostgreSQL smoke are skipped, as a11y's already are. Add `types: [opened, synchronize, reopened, ready_for_review]` to both so marking ready starts the full run. Because `ready_for_review` keeps the head SHA, the draft run's Skipped results stay on it until the new gate jobs register (about 8 min later), and re-running the old run skips again (its payload says draft). So the `ship` skill's step 6.1 and the conductor wait for the `ready_for_review` run of **every** gated check (Build & Test, Front end, Accessibility crawl, PostgreSQL smoke), not only the crawl, and the skill's "open as draft when you need CI to verify something" changes: a draft gets no CI. | about 34 per draft push (the bulk of the sprint's usage) | — | none: everything runs once the PR is ready, and only ready PRs merge |
| A2 | **One PR workflow.** Fold the `pull_request` jobs of `deploy.yml`, `a11y.yml` and `postgres-smoke.yml` into one workflow with one "Changes" job. Required check names (Build & Test, Front end, Accessibility crawl) stay. `master` pushes keep their current concurrency (`deploy.yml` gives each its own group; a11y and the smoke coalesce), so only PR events are folded. | 2–3 per push | — | none |
| A3 | **Build the app once.** The PostgreSQL smoke starts the app a11y's publish job already built (`run-local-demo.sh --fresh --no-publish --postgres`). Simplest inside A2's one run; `download-artifact` can also read another run's artifacts with `run-id` and a token. The smoke then waits for the publish job, so it bills less but does not finish sooner. | about 3–4 per ready push | — | none |
| A4 | **Fewer shards where they don't set the wait.** UI tests 4 → 2 shards; integration 3 → 2, balanced by measured test time (today shard 2 takes 246 s against 138 s). With two integration shards they finish in about 8 minutes, inside the 9-minute critical path. | about 4 per ready push | none (about 9 min) | none |
| A4b | *Optional, for speed:* split the end-to-end tests into 2 **and** Vitest into 2 (`vitest run --shard`, with a gate job keeping the "Front end" name), and keep 3 integration shards balanced by time. | costs about 4–5 per ready push | about 9 → 8 min | none |
| A5 | **No second test run on `master` when the tree was already tested.** On a push to `master`, skip the tests (in `deploy.yml`, a11y and the smoke) only when all hold: the commit is a merge whose tree equals the PR head's (`HEAD^{tree}` = `HEAD^2^{tree}`); on that head, the latest attempt of each gated check (Build & Test, Front end, Accessibility crawl, PostgreSQL smoke) that the files changed since `HEAD^1` make needed concluded `success` (Skipped does not count); and `HEAD^1` is green: every gated check has registered and completed there as success or skipped, and nothing on it is still running (keeps #120's guard, `deploy.yml:110-111`: a check the change does not need covers files identical to that green parent's). Anything else runs the full suite as today. About 63% of recent merges qualify (19 of the last 30): "Do not chase `master`" lets a PR merge when master moved during its run, and those still run in full. | about 30 per merge on average | — | none in practice: the skipped run would test a tree that already passed, after a green parent; the nightly run (A6) tests `master` in full |
| A6 | **One nightly run instead of a deploy per merge.** A merge no longer deploys. One scheduled workflow, if `master` moved since the last successful nightly: runs the full suite, the crawl and the smoke on `master` (restoring the master-level check A5 skips), then publishes and deploys, then resets the demo, in that order in one workflow so the deploy and reset can't collide on the host's `flock`. If `master` did not move, it only resets. A manual run (`workflow_dispatch`) deploys on demand. Merges apply their migrations at the nightly deploy, as on startup today. | about 7 per merge (the deploy), for about 65 a day when `master` moved | the demo can be up to a day behind | none: `master` is tested in full every night it moved |
| A7 | **Hourly demo check off.** The nightly reset already runs the same visitor check (`demo-reset.yml:99`), so nothing is lost. | about 720 a month | — | none |
| A8 | **Saves don't need CI.** With A1, a save push to a draft costs one "Changes" minute. Sessions keep pushing after each step. | (part of A1) | — | none |

Optional, only if minutes are still short after A1–A8: run the PostgreSQL smoke only in the
nightly run, not on every ready PR (owner decision 3). The integration shards already run on
PostgreSQL; the smoke adds proof that the app starts and serves pages on it, so a startup
problem would surface the next morning instead of in the PR.

Options outside this plan, for the owner: a self-hosted runner (for example a small VM) would
carry the shard jobs for a per-minute platform fee far below hosted rates while the repository
stays private; it is one more machine to keep patched, and it runs PR code. Making the
repository public would make standard runners free; it is a security and business decision
for a law-enforcement RMS.

### B. Sessions and tokens

| # | Change | What it saves | Coverage |
|---|---|---|---|
| B1 | **Review rounds by risk, decided by the diff.** In the `ship` skill: up to 3 rounds whenever the diff touches `PermissionCatalog`, `Permissions`, `RolePermissions`, `RecordAccess`, audit (`Audit*`, `AuditBehavior`), `Identity` or sign-in, a migration, `deploy/` or `.github/`, or is on `CLAUDE.md`'s Opus `xhigh` list; up to 2 for other tier 1, M, L or XL work; 1 for S work, docs and UI polish. The author doesn't get to argue a risky diff down. A round that finds nothing ends the review, as now. | about a third of review tokens on ordinary work; more on small PRs | unchanged where the risk is |
| B2 | **Later rounds on ordinary work review the change since the last round.** For work outside B1's 3-round set, rounds 2 and 3 get the diff since the previous round's head, the files it touches, and the declined findings. Work in the 3-round set keeps fresh full-diff rounds, which exist to catch what round 1 missed. | most of rounds 2–3 on ordinary work | full-diff rounds stay where the risk is |
| B3 | **Reviewer models: alternate, and never below the work's level.** Round 1 uses a model other than the author's where one is available; later rounds alternate. 3-round work gets at least one round on Opus `xhigh` and at least one on a different model (Sonnet `high`, or Fable for the four hardest designs: 1.3, 1.6D, 3.2, 3.3). Other tier 1 and M/L/XL work: no reviewer below Sonnet `high`. Reviewers build and run tests, so they are not the read-only subagents `CLAUDE.md` lets run on a low model. | the cost of sending every round to the largest model | keeps "different blind spots" where it matters |
| B4 | **Read only the relevant part of `ARCHITECTURE.md`.** Add an index at its top of its 10 `##` sections and their 37 `###` subsections, and change briefs from "read `ARCHITECTURE.md`" to "read its sections on X and Y". Same for `http-api-conventions` (57 KB): move its reference material into `references/` files loaded on need, as `production-operations` does. | up to about 35,000 tokens per reviewer and per session that reads it | none |
| B5 | **Trim `CLAUDE.md`.** Move the API area list into `http-api-conventions`, move "Suggesting next steps" into a small skill, and remove the "Sprint paused" section when the sprint closes. Target under 9 KB. | context in every turn of every session and subagent; fewer compactions | none |
| B6 | **Local tests: affected project between rounds, full suite once before the push.** `CLAUDE.md` already says this; the `ship` skill's "re-running local checks" should say the same. The local PostgreSQL tests run between rounds only when the change touches persistence or queries. | build/test minutes and the tokens spent reading their output | none: the full suite with PostgreSQL still runs before every push that opens or readies a PR |
| B7 | **One PR per session, then end it.** A new item gets a fresh session with a brief in a repo file (as the Fable briefs were), not a long-running one. | long contexts and repeated compaction summaries | none |
| B8 | **Concurrency by budget.** Fable: 1–2 sessions. Opus: 2–3. Conductor on Opus `high`. Read-only search subagents on Haiku or Sonnet at `low`, as `CLAUDE.md` says. | keeps burn predictable | none |
| B9 | **Schedule to avoid collisions.** Before starting two items, compare the files they will touch (the model snapshot, `PermissionCatalog`, `RecordAccess`, `SettingsCatalog` and `web/openapi/v1.json` are the usual ones). Run colliding items one after the other, or have the second start from the first's merge. | the second pass a collision costs (#363 after #375) | none |
| B10 | **The conductor reads less.** Filtered `gh api --jq` output and the failing step's lines rather than whole job logs; board and PDF refreshes only when asked. | conductor tokens | none |

### C. Environment and the local loop

| # | Change | What it saves |
|---|---|---|
| C1 | **Setup script also runs `npm ci` in `web/` and `scripts/demo-browser/`** (each only if present). Changing the environment needs your approval in the prompt that appears; I test the commands first. | 1–2 minutes and a few tool calls in each session that touches the front end or drives the demo |
| C2 | **`scripts/test-postgres.sh`**: starts the preinstalled PostgreSQL 16 if it is stopped, creates a role that may create databases, and runs `dotnet test` with `AUTHORITY_TEST_POSTGRES` set, passing its arguments through. `CLAUDE.md` and the `ship` skill point to it. | every session working out the same steps |

### D. Flakes (each costs CI re-runs and tokens to diagnose)

| # | Fix |
|---|---|
| D1 | `UserRoleWriteCoverageTests` (the access-control guard for 1.3, D27 and D37) excludes only `.claude/worktrees`, with a test proving real code is still scanned. |
| D2 | The `/admin/nicknames#with-pairs` contrast reading in the crawl (`a11y.js` lines 456–458): wait for the page to settle before measuring, or fix the real contrast. |
| D3 | A context disposed under a running reader breaks another request on the shared PostgreSQL pool (about 1 in 100 tab closes; it fails the smoke because the app logs an error). **Fixed:** Blazor disposed a closing circuit's scope, and with it the records contexts of the requests still running in it, without waiting for them. The circuit now refuses new requests and waits for its running ones before Blazor disposes the scope (`CircuitRequests`, `CircuitCloseHandler`; `CircuitRequestsTests`). Closing 300 tabs during their loads had logged 12 errors (Npgsql stream and message errors as well as the disposed context); after the fix, 900 logged none. The "Take without OrderBy" warning before the error was another query: the demo visitor clean-up on the accounts context, now ordered. |

## 3. Order of work

Each line is one PR unless it says otherwise. Do them one at a time: each changes CI or the
rules sessions follow, and those are cheapest to verify one by one. The token rules come
first, so the later PRs are built under them.

| Step | What | Model, effort | Why that model |
|---|---|---|---|
| 1 | B1, B6, B10 in the `ship` skill, with B3's model rules | Opus 5.5, `high` | sets how much review every later PR gets |
| 2 | A7 (hourly demo check off) | Sonnet 5.5, `medium` | a schedule removal |
| 3 | D1 | Opus 5.5, `xhigh` | access-control guard: `CLAUDE.md` rates access control `xhigh` whatever its size |
| 4 | C1 (environment) and C2 (script) | C1: the conductor, as an environment change you approve; C2: Sonnet 5.5, `medium` | small |
| 5 | A1 and A8 (draft gating), with A4, and the `ship` skill's step 6.1 and draft wording | Opus 5.5, `high` | changes which checks run before a merge |
| 6 | A2 and A3 (one PR workflow, one build) | Opus 5.5, `high` | restructures the required checks |
| 7 | A5 and A6 (master and nightly policy), with the matching text in `CLAUDE.md`, the `ship` skill, `Documents/aws-deployment-guide.md` and the rule book ("a push to `master` deploys" changes) | Opus 5.5, `high` | changes what gates a deploy; sessions follow the rule text, so it changes in the same PR |
| 8 | B2, B4, B5 (`ARCHITECTURE.md` index, `http-api-conventions` split, `CLAUDE.md` trim) | Opus 5.5, `high` | what every session reads |
| 9 | D2 | Sonnet 5.5, `medium` | small |
| 10 | D3 | Opus 5.5, `xhigh` | PostgreSQL persistence concurrency (1.6D is on the `xhigh` list) |

B7–B9 are conductor practice and need no PR; they apply from the next run. Steps 5–7 each
need one ready-PR CI run to prove themselves, so each costs about an hour of Actions minutes
once.

## 4. Expected result

On a day like 27 November (about 330 PR pushes, mostly to drafts, and 15 merges):

| | Today | After steps 1–7 |
|---|---|---|
| Draft pushes | 300 × about 35 = 10,500 | 300 × 1 = 300 |
| Ready pushes | 30 × about 62 = 1,860 | 30 × about 52 = 1,560 |
| Merges | 15 × about 68 = 1,020 | 15 × (63% × 2 + 37% × about 40) ≈ 240 |
| Nightly run | — | about 65 |
| Demo check | 24 | 0 |
| **Total billed minutes** | **about 13,400** | **about 2,150 (about −84%)** |
| Wait on a ready PR | about 9½ min | about 9 min (about 8 with A4b) |

Rough figures from samples of runs, to be re-measured after a week by reading each run's jobs
and summing their billed minutes.

Tokens: steps 1 and 8 and B7–B9 should cut review tokens on ordinary work by roughly a third to
a half and keep long sessions from compacting as often, while work on the risky list keeps
three full-diff rounds. There is no exact meter here; compare Fable or Opus points per merged
PR before and after.

## 5. Decisions for the owner

1. **Deploy cadence (A6):** the nightly run (recommended), or keep a deploy per merge with A5
   alone.
2. **Hourly demo check (A7):** off (recommended; the nightly reset runs the same check), or
   daily.
3. **PostgreSQL smoke:** on every ready PR, built once (A3, recommended); or in the nightly run
   only.
4. **Review rounds (B1–B3):** as revised above (recommended), or keep three full rounds
   everywhere.
5. **Speed option (A4b):** skip it (recommended for cost), or pay about 4–5 minutes a ready push
   for about a minute less wait.

## 6. Independent review (29 November)

A fresh reviewer read the plan against the workflows, the `ship` skill, the rule book and job
timings. All 16 findings were checked against the repository and accepted:

| # | Finding | Change made |
|---|---|---|
| 1 | Draft pushes cost about 35, not 20; a full `deploy.yml` PR run bills 27–33 | §1 and §4 re-measured |
| 2 | A5's premise was false ("Do not chase `master`" allows merges on a moved master; 11 of the last 30 merges differ in tree), "required checks" names nothing on an unprotected `master`, and it lost #120's guard | A5 lists the checks, needs `success` on the latest attempt and a green parent; savings revised to about 30 per merge |
| 3 | A6's nightly deploy had no test gate, a scheduled run runs everything, and two crons can collide on the host lock | A6 is one nightly workflow: test, deploy, reset |
| 4 | The nightly reset already runs the visitor check | A7 recommends off |
| 5 | A stale Skipped result from the draft run sits on the same SHA after `ready_for_review` | A1 extends the skill's step 6.1 wait to every gated check and changes its draft wording |
| 6 | Splitting Vitest doesn't shorten the critical path; two integration shards become the bottleneck if the end-to-end tests are split | A4 keeps the wait; A4b is the optional speed split |
| 7 | Artifacts can cross runs; the smoke won't finish sooner | A3 reworded |
| 8 | `master` concurrency differs between the workflows | A2 folds PR events only |
| 9 | Incremental rounds drop coverage on risky work | B2 applies to ordinary work only |
| 10 | The reviewer model rules lost "different blind spots" on risky work and went below the work's level | B3 rewritten |
| 11 | The author classified its own risk | B1 decides by the paths in the diff |
| 12 | D3 is PostgreSQL work, on the `xhigh` list | step 10 on Opus `xhigh` |
| 13 | D1 is an access-control guard | step 3 on Opus `xhigh`, with a test that real code is still scanned |
| 14 | The token rules came too late | they are step 1 |
| 15 | `ARCHITECTURE.md` has 10 `##` and 37 `###` headings, not 47 sections | B4 says which levels |
| 16 | A self-hosted runner was missing | listed with the options outside the plan |

# Development efficiency plan: Actions minutes, tokens and time

Written 29 November 2026, after the sprint of 26–29 November ran out of GitHub Actions minutes
twice and used most of the week's Fable allowance. Nothing here is implemented yet. Each change
is listed with what it saves, what it costs in coverage (most cost none), and the model and
effort to build it with, following `CLAUDE.md`'s "Suggesting next steps".

**What changed in the brief.** The live demo no longer has to be up and current at all times:
nobody is relying on it right now. So `master` still has to build and pass its tests, but a
broken or out-of-date demo for a few hours is acceptable. Quality is not relaxed: every
check that runs on a PR today still runs before a merge.

## 1. Where the cost is today

### GitHub Actions (private repository, so every job minute is billed, rounded up per job)

| | Runs per day | Billed minutes |
|---|---|---|
| 1–25 November | up to about 80 | — |
| 26 November | 1,018 | about 25,000–30,000 for 26–29 November together |
| 27 November | 1,276 | |
| 29 November (to 18:00) | 372 | |

Measured on recent runs:

| Event | Billed minutes | Wall clock |
|---|---|---|
| Push to a draft PR | about 20 (`deploy.yml` 14, PostgreSQL smoke 5, a11y's "Changes" 1) | |
| Push to a ready PR | about 60 | about 9½ min |
| Merge to `master` (all tests again, crawl, end-to-end, smoke, publish, deploy) | about 60 | about 15 min |
| Hourly demo check | 1 per run, about 720 a month | |

Why it grew:
- **Volume.** Many sessions pushed often, and they were told to push after every step so no
  work was lost. The busiest branches had 10–31 CI runs each.
- **Three workflows per push since 26–27 November.** `a11y.yml` and `postgres-smoke.yml`
  joined `deploy.yml`.
- **Sharding cut the wait but raised the bill.** Seven test shards of 87–261 s bill 21 minutes
  for about 18 minutes of work; `deploy.yml` on a PR went from about 10.5 to 14 billed minutes.
- **The app is built three times per push:** the Release build, a11y's "Publish demo app",
  and the PostgreSQL smoke's own build and publish (3.7 of its 6 minutes).
- **Bookkeeping jobs bill a minute each.** Three "Changes" jobs and two gate jobs bill 5 minutes
  for under one minute of work.
- **The wait is set by two chains, not the .NET shards.** a11y's publish then the end-to-end
  tests take about 9 minutes; the Front end job takes 6.7, 4.4 of them Vitest. Every .NET shard
  finishes inside both.

### Tokens (Fable and Opus allowances)

- One Fable session used about 5 points of the weekly allowance an hour; three at once used
  about 23. Six at once had to be paused within the hour.
- Every `/ship` runs up to three fresh review agents, each in its own worktree, each told to read
  `CLAUDE.md`, `ARCHITECTURE.md` for cross-cutting work, and the matching skills, and allowed to
  build and run tests.
- What a session or reviewer reads first:

| File | Size | Rough tokens |
|---|---|---|
| `ARCHITECTURE.md` | 139 KB | 35,000 |
| `.claude/skills/http-api-conventions/SKILL.md` | 57 KB | 14,000 |
| `.claude/skills/frontend-conventions/SKILL.md` | 32 KB | 8,000 |
| `CLAUDE.md` (in every turn of every session and subagent) | 17 KB | 4,000 |
| `.claude/skills/ship/SKILL.md` | 17 KB | 4,000 |

  Prompt caching makes a repeated read cheap, but it still fills the context, which brings
  compaction (and a re-read) sooner in long sessions.
- **Merge collisions cost a second pass.** #363 and #375 shared 31 files, including the model
  snapshot, so the second had to merge master, regenerate its migration and re-run the suite.
- **Flaky checks cost a re-run** (7–20 CI minutes) plus a session's or the conductor's tokens
  to read the log. Three known flakes:
  - the PostgreSQL smoke failing on a "disposed context" error logged under a running reader;
  - the `/admin/nicknames` contrast reading in the accessibility crawl;
  - `UserRoleWriteCoverageTests` scanning `.claude/worktrees`, which breaks local runs while a
    review worktree exists.

### Time

- CI wait on a ready PR: about 9½ minutes.
- Session start: the environment's setup script installs the .NET 10 SDK and runs
  `dotnet restore`. Each session that touches `web/` or drives the demo then runs `npm ci`
  itself (twice: `web/` and `scripts/demo-browser/`) and works out how to start the
  preinstalled PostgreSQL 16 for the local PostgreSQL tests.

## 2. The changes

### A. GitHub Actions: cost and wait

| # | Change | Billed minutes saved | Wait | Coverage |
|---|---|---|---|---|
| A1 | **Draft gating.** On a draft PR, `deploy.yml`'s build and test jobs and the PostgreSQL smoke are skipped, as a11y's already are. Add `ready_for_review` to `deploy.yml`'s and the smoke's `pull_request` types so marking ready starts the full run. | about 18 per draft push (the bulk of the sprint's usage) | — | none: everything runs once the PR is ready, and the conductor only merges ready PRs |
| A2 | **One PR workflow.** Fold `deploy.yml`'s PR jobs, `a11y.yml` and `postgres-smoke.yml` into one workflow with one "Changes" job. Required check names (Build & Test, Front end, Accessibility crawl) stay. | 2–3 per push | — | none |
| A3 | **Build the app once.** The PostgreSQL smoke starts the app a11y's publish job already built (download the artifact, `run-local-demo.sh --fresh --no-publish --postgres`). Needs A2, since artifacts are per run. | about 3 per ready push | smoke about 2.5 min faster | none |
| A4 | **Shard where the wait is.** UI tests 4 → 2 shards; integration 3 → 2, balanced by measured test time, not count (today shard 2 takes 246 s against 138 s). Split Vitest in the Front end job into 2 (`vitest --shard`). Optionally end-to-end tests into 2. | about 3 net (−4 from fewer .NET shards, +1 for Vitest; the optional end-to-end split costs about 1 more) | about −2 min (−4 with the end-to-end split) | none |
| A5 | **No second test run on `master`.** On a push to `master`, if the commit is a merge whose tree equals the PR head's tree (`HEAD^{tree}` = `HEAD^2^{tree}`, true whenever the PR held master, as the conductor's rule requires) and that head's required checks passed, skip the tests and go straight to publish. Anything else (a direct push, a squash, a stale head) runs the full suite as today. | about 45 per merge (about 700 on a day of 14 merges) | deploy about 10 min sooner | none in practice: the same tree already passed; the deploy keeps its own health check, visitor check and rollback |
| A6 | **Deploy in batches.** A merge no longer deploys by itself. Deploys run nightly before the reset (only if `master` moved) and on demand (`workflow_dispatch`). | about 7 per merge except the nightly one | the demo can be up to a day behind | none (owner decision 1) |
| A7 | **Demo check daily** (or off) instead of hourly. Every deploy still runs the same visitor check. | about 700 a month | — | an outage is noticed within a day, not an hour |
| A8 | **Saves don't need CI.** With A1, a save push to a draft costs one "Changes" minute. Sessions keep pushing after each step. | (part of A1) | — | none |

Optional, only if minutes are still short after A1–A8: run the PostgreSQL smoke before each
deploy instead of on every ready PR (owner decision 3). The integration shards already run on
PostgreSQL; the smoke adds proof that the app starts and serves pages on it, so a startup
problem would surface at deploy time instead of in the PR.

Not recommended: making the repository public (free standard runners). It is a security and
business decision for a law-enforcement RMS, outside this plan.

### B. Sessions and tokens

| # | Change | What it saves | Coverage |
|---|---|---|---|
| B1 | **Review rounds by risk.** In the `ship` skill: up to 3 rounds for work on `CLAUDE.md`'s Opus `xhigh` list (access control, audit, CJIS controls, legal documents, submissions, existing data); up to 2 for other tier 1, M, L or XL work; 1 round for S work, docs and UI polish. A round that finds nothing ends the review, as now. | about a third of review tokens on ordinary work; more on small PRs | unchanged where the risk is |
| B2 | **Later rounds review the change since the last round.** Round 2 and 3 get the diff since the previous round's head, the files it touches, and the declined findings; a full-diff round runs again only if that diff is large (for example over 400 lines). | most of rounds 2–3 | same: round 1 still reads everything |
| B3 | **Reviewer model by risk, different from the author's.** Opus for work on the `xhigh` list; Sonnet `medium` for the rest. A Fable-written change gets an Opus reviewer. | reviewer tokens on ordinary work | keeps the "different blind spots" point |
| B4 | **Read only the relevant part of `ARCHITECTURE.md`.** Add a short index at its top (47 sections) and change briefs from "read `ARCHITECTURE.md`" to "read its sections on X and Y". Same for `http-api-conventions` (57 KB): split its reference material into `references/` files loaded on need, as `production-operations` does. | up to about 35,000 tokens per reviewer and per session that reads it | none |
| B5 | **Trim `CLAUDE.md`.** Move the API area list into `http-api-conventions`, move "Suggesting next steps" into a small skill (it's needed only when suggesting), and remove the "Sprint paused" section when the sprint closes. Target under 9 KB. | context in every turn of every session and subagent; fewer compactions | none |
| B6 | **Local tests: affected project between rounds, full suite once before the push.** `CLAUDE.md` already says this; the `ship` skill's "re-running local checks" should say the same. The local PostgreSQL tests run between rounds only when the change touches persistence or queries. | build/test minutes and the tokens spent reading their output | none: the full suite with PostgreSQL still runs before every push that opens or readies a PR |
| B7 | **One PR per session, then end it.** A new item gets a fresh session with a brief in a repo file (as the Fable briefs were), not a long-running one. | long contexts and repeated compaction summaries | none |
| B8 | **Concurrency by budget.** Fable: 1–2 sessions. Opus: 2–3. Conductor on Opus `high`. Read-only search subagents on Haiku or Sonnet at `low`, as `CLAUDE.md` says. | keeps burn predictable | none |
| B9 | **Schedule to avoid collisions.** Before starting two items, compare the files they will touch (the model snapshot, `PermissionCatalog`, `RecordAccess`, `SettingsCatalog`, `web/openapi/v1.json` are the usual ones). Run colliding items one after the other, or have the second start from the first's merge. | the second pass a collision costs (#363 after #375) | none |
| B10 | **The conductor reads less.** Filtered `gh api --jq` output and the failing step's lines rather than whole job logs; board and PDF refreshes only when asked. | conductor tokens | none |

### C. Environment and the local loop

| # | Change | What it saves |
|---|---|---|
| C1 | **Setup script also runs `npm ci` in `web/` and `scripts/demo-browser/`** (each only if present). Changing the environment needs your approval in the prompt that appears; I test the commands first. | 1–2 minutes and a few tool calls in each session that touches the front end or drives the demo |
| C2 | **`scripts/test-postgres.sh`**: starts the preinstalled PostgreSQL 16 if it is stopped, creates a role that may create databases, and runs `dotnet test` with `AUTHORITY_TEST_POSTGRES` set, passing its arguments through. `CLAUDE.md` and the `ship` skill point to it. | every session working out the same steps |

### D. Flakes (each costs CI re-runs and tokens to diagnose)

| # | Fix | Model, effort |
|---|---|---|
| D1 | `UserRoleWriteCoverageTests` must not scan `.claude/worktrees` (or any `.claude/` path). | Sonnet 5.5, `medium` |
| D2 | The `/admin/nicknames#with-pairs` contrast reading in the crawl (`a11y.js` lines 456–458): wait for the page to settle before measuring, or fix the real contrast. | Sonnet 5.5, `medium` |
| D3 | A context disposed under a running reader breaks another request on the shared PostgreSQL pool (about 1 in 100 tab closes; it fails the smoke because the app logs an error). | Opus 5.5, `high` |

## 3. Order of work

Each line is one PR unless it says otherwise. Do them one at a time: each changes CI, and CI
changes are cheapest to verify one by one.

| Step | What | Model, effort | Why that model |
|---|---|---|---|
| 1 | A7 (demo check daily), D1 | Sonnet 5.5, `medium` | small, no gating change |
| 2 | C1 (environment) and C2 (script) | C1: the conductor, as an environment change you approve; C2: Sonnet 5.5, `medium` | small |
| 3 | A1 and A8 (draft gating), with A4 | Opus 5.5, `high` | changes which checks run before a merge |
| 4 | A2 and A3 (one workflow, one build) | Opus 5.5, `high` | restructures the required checks |
| 5 | A5 and A6 (master and deploy policy) and the matching text in `CLAUDE.md`, the `ship` skill and `Documents/aws-deployment-guide.md` ("a push to `master` deploys" changes) | Opus 5.5, `high` | changes what gates a deploy; sessions follow the rule text, so it changes in the same PR |
| 6 | B1, B2, B3, B6 (the `ship` skill) and B4, B5 (`CLAUDE.md`, `ARCHITECTURE.md` index, `http-api-conventions` split) | Opus 5.5, `high` | sets how much review every future PR gets |
| 7 | D2 | Sonnet 5.5, `medium` | small |
| 8 | D3 | Opus 5.5, `high` | persistence concurrency |

B7–B10 are conductor practice and need no PR; they apply from the next run. Steps 3–5 each
need one ready-PR CI run to prove themselves, so each costs about an hour of Actions minutes at
today's rates, once.

## 4. Expected result

On a day like 27 November (about 330 PR pushes, mostly to drafts, and 15 merges):

| | Today | After steps 1–5 |
|---|---|---|
| Draft pushes | 300 × about 20 = 6,000 | 300 × 1 = 300 |
| Ready pushes | 30 × about 60 = 1,800 | 30 × about 50 = 1,500 |
| Merges | 15 × about 60 = 900 | 15 × about 2 + 1 nightly deploy × 7 ≈ 40 |
| Demo check | 24 | 1 |
| **Total billed minutes** | **about 8,700** | **about 1,850 (about −80%)** |
| Wait on a ready PR | about 9½ min | about 7 min (5½ with the end-to-end split) |

Rough figures from a sample of runs, to be re-measured after a week: the measuring script
reads each run's jobs and sums their billed minutes.

Tokens: steps 6 and B7–B10 should cut review tokens on ordinary work by roughly a third to a
half, and keep long sessions from compacting as often. There is no exact meter here; compare
Fable or Opus points per merged PR before and after.

## 5. Decisions for the owner

1. **Deploy cadence (A6):** nightly when `master` moved, plus on demand (recommended); or keep
   deploying on every merge, but without the second test run (A5 alone).
2. **Demo check (A7):** daily (recommended) or off.
3. **PostgreSQL smoke:** on every ready PR, built once (A3, recommended); or before each deploy
   only.
4. **Review rounds (B1):** the scale above (recommended), or keep three rounds everywhere.
5. **When to restart sessions after the plan:** steps 1–5 first, so the next run's pushes are
   already cheap.

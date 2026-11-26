# Sprint state (conductor's working file)

Kept by the conductor session on the branch `claude/brave-mendel-9hx8v7`, which holds the
current copy. The copy on `master` is only as recent as that branch's last merged PR. After a context compaction, the conductor re-reads this file and
`Documents/sprint-2026-11.md`, then lists its child sessions (`list_sessions` with
`children: true`) to refresh the Sessions table.

## Conductor's hourly check

1. Read notifications and messages from track sessions; update the tables below.
2. `list_sessions` with `children: true`. For each track: working, idle with work left
   (send it a message to continue), finished (start the track's next item in a fresh
   session, archive the old one), or stopped (resolve or log for the owner).
3. `Build & Test` on `master`: if red, tell every track to hold merges and get it fixed
   first.
4. At a checkpoint time (21:30, 03:30, 09:30, 15:30 UTC): run `deploy.yml` on `master` by
   hand, confirm the visitor check passed, add "what's new and where to click" to the
   status page.
5. Update the status page and push this file.
6. After 2026-11-28 17:30 UTC start no new items. At 23:30 begin the close-down in the
   rule book.

## Sessions

| Track | Item | Session | Branch | Model, effort | State |
|---|---|---|---|---|---|
| API | 1.25 remaining endpoints | `session_01NCKqUiCfe4SC6vUzNfAKCP` | `claude/sprint-api-125` | Opus 5.5 `xhigh` | Started 15:37 |
| Persistence | 1.6D plan and first PR | `session_01NCKqUgJXZSvrBz36RrLxPk` | `claude/sprint-postgres-16d` | Fable 5.2 `high` | Started 15:37. Rest of 1.6D goes to a new Opus 5.5 `xhigh` session |
| Indices | 1.10 property index (back end and API) | `session_01NCKqUi3ZCWTQ1zRXndHbhB` | `claude/sprint-property-110` | Opus 5.5 `high` | Started 15:37 |
| NIBRS | 1.2 NIBRS completion | `session_01NCKqUhVJEDW9Npox9xZwym` | `claude/sprint-nibrs-12` | Opus 5.5 `xhigh` | Started 15:37 |
| Front end | Theme prototypes and React shell | `session_01NCKqUfqDVUHnRQkcjwsrUY` | `claude/sprint-frontend-shell` | Opus 5.5 `high` | Started 15:37 |
| Data | 1.7 prints and export | `session_01NCKqUg183zJbNoUrByRj27` | `claude/sprint-prints-17` | Opus 5.5 `high` | Started 16:01 |
| Permissions | 1.3 remaining | `session_01NCKqUhhRUz7vUyfoB6F1LY` | `claude/sprint-permissions-13` | Opus 5.5 `xhigh` | Started 16:01 |
| Audit | 1.4 complete audit | `session_01NCKqUjwzefAS5UFxHxf5Ni` | `claude/sprint-audit-14` | Opus 5.5 `xhigh` | Started 16:01 |
| Configuration | 1.26 configuration and setup | `session_01NCKqUgv5DxgFfLwi2qpr2c` | `claude/sprint-config-126` | Opus 5.5 `high` | Started 16:01 |
| Incidents | 1.1 report approval | `session_01NCKqUhUMvywEpP6JvdPhyX` | `claude/sprint-approval-11` | Opus 5.5 `high` | Started 16:01 |

## Queue (next item per track)

| Track | Next items |
|---|---|
| Permissions | 1.3 remaining → 1.3R |
| Audit and sessions | 1.4 → 2.3 → 1.5 |
| Configuration | 1.26 (running) → 4.11. "Module switched off" is built by Permissions 1.3, so 0.1's feature switches need no item of their own |
| Persistence | 1.6D → #134 step 5 → 1.6I |
| Incidents | 1.1 → 2.6 → 2.4 → 2.2 |
| NIBRS | 1.2 → 1.15 → 1.10N → 1.21 |
| Indices | 1.10 → 1.12 → 1.9 → 1.13 → 1.14 |
| Data and records unit | 1.7 → 1.19 → 1.20 → 3.1 |
| API | 1.25 remaining (running) |
| Front end | theme prototypes and shell (running) → name search in React → new-module screens |
| QA | continuous, from the second wave |

Second wave started 16:01, after the first specification PR (#227) merged and proved a
track session can push, open a PR and merge. QA starts once the first code PRs have merged.

Screens waiting for the React shell: none yet (1.10 property will be the first).

Status page: https://claude.ai/artifact/PaSbtBoWMUUYFis4TfDSfW (source file
`sprint-board.html` in the conductor's scratchpad; if it is gone, read the artifact back).
Hourly check: scheduled task `trig_01D5NeotP29EVdjGzxYNErBC`.

## Merged PRs

| PR | Track | What it added | Where to click |
|---|---|---|---|
| #224 | (before the sprint) | Roadmap tier 0 table brought up to date | – |
| #225 | Setup | Rule book, checkpoint deploys, React go-ahead | – |

## Checkpoints

| Time (UTC) | Deployed commit | Result |
|---|---|---|

## Decisions taken on the owner's behalf

| When | Track | Decision | How to change it |
|---|---|---|---|

## For the owner

- Open from before the sprint: the PC 38.02(a) Class C row (#210); whether to deactivate the
  retired "Fraud" row in existing databases; making "Accessibility crawl" a required check;
  the flaky licence-scan test (QA track will look at it).
- Branch protection: if "require conversation resolution" is on, declined threads will
  block sprint merges.

## Conductor notes

- 15:55 Front end: spec is PR #227. It builds `GET /api/v1/agency/settings` and
  `GET /api/v1/auth/options` in the shell PR (told the API session; tell the Configuration
  session about the settings endpoint when 1.26 starts). Lock takeover over HTTP (#127)
  is the API session's. Its recommended theme is "Night shift"; three directions and
  screenshots arrive as its PR 2, to show the owner on the status page.
- When the shell PR merges: add the OpenAPI snapshot rule (regenerate
  `web/openapi/v1.json`, never hand-merge) to the rule book's merge step and tell every
  track. For the owner: make the new "Front end" CI job a required check.
- 16:00 Front end: #227 (specification) merged. Decisions: app in `web/`, served at `/app/`;
  React Aria and CSS Modules over design tokens; TanStack Router and Query; types from a
  committed `web/openapi/v1.json`. Theme prototypes are PR #229: screenshots at
  `Documents/frontend-prototypes/{night,casefile,field}-{list,form}-{desktop,phone}-{light,dark}.png`
  with a README comparing them. Put them on the status page once #229 is on `master`.
- Messages to pass on as they arrive: the settings-catalog rule (Configuration), the audit
  rule (Audit), the permission-declaration rule (Permissions), the migration-set rule
  (Persistence), the OpenAPI snapshot rule (Front end).

# Rulings about the process

Format: see [README.md](README.md).

## Owner decisions (9 December, about 14:18 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #635

- The master-skip check (`scripts/ci/master-skip.py`) may skip the Area maps job on a push to `master`: accepted.
- #635 merged with its docs-only round-2 fixes unreviewed.

## Owner decisions (9 December, about 14:30 UTC)

Answered by: the owner
Source: the conductor's question on the wrap-up file's merge conflicts

- Owner rulings are recorded per roadmap item in `Documents/rulings/`, and `Documents/core-wrapup-2026-12.md` is an
  index. Reason: every build PR appended to that one file, so open PRs kept conflicting on it and needed an extra
  merge-and-CI round.

## Owner decisions (9 December, about 14:45 UTC)

Answered by: the owner
Source: the conductor, on splitting building from review

- (a) A trial on the next three build PRs: the builder implements, self-reviews, tests and pushes a draft PR, and then a
  fresh session runs the review rounds. The first is #639 (tests for two access invariants).
- (b) Builds outside the risk table ("Rounds and reviewers by risk" in the `ship` skill) run at Opus high.

## Owner decisions (9 December, about 14:50 UTC)

Answered by: the owner
Source: the conductor

- Two Opus sessions may run at once (was one).
- Carried out in `CLAUDE.md` ("Conductor runs") and `Documents/conductor-runs.md`, which already allow two (added 9
  December, about 15:30 UTC).

## Owner decisions (9 December, about 15:30 UTC)

Answered by: the owner
Source: #639 (tests for two access invariants)

- `MediaBlotter`'s `ReadToDecide` allow-list entry is kept for now. A small follow-up (Opus 5.5 `xhigh`) is queued to print
  those values from the visible fact rows and drop the entry.
- Rule 3 of `ReadToDecideCoverageTests` (the census) is kept.

## Owner decisions (9 December, about 16:49 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #639 (tests for two access invariants), relayed by the conductor

- #639 is merged with its last commit, `59bcadf` ("Let a read go into a collection wrapper without looking named"),
  unreviewed: no further review round ran on it. Carried out in: the merge of #639.

## Owner decisions (9 December, about 17:30 UTC)

Answered by: the owner
Source: #646 (the classic retirement plan, `Documents/classic-retirement-plan.md`, "Owner questions" 1 to 6), relayed by the conductor

- Everything moves to the React app (`web/`, `/app/`) and the classic Blazor pages are removed as soon as practical
  (the owner, about 17:25 UTC); the plan's six recommendations are approved, as the bullets below. Carried out in: the
  plan, whose "Owner questions" now say "answered".
- Test Data is retired without a port: `Admin/TestDataGeneration` is deleted with no React screen. Carried out in:
  the plan's PR A3.
- The read-model rebuild becomes a small React screen, one button and its status, under the same permission, not an
  operator command. Carried out in: the plan's PR B16.
- The classic pages are frozen from now: security fixes only, as the conductor relayed it (the plan's question 3,
  which the owner approved, reads "security and data-loss fixes only"); no new field and no new panel. A queued packet
  that edits a classic page is rewritten before it starts, and an edit a removal PR needs in a page that stays (a link
  or a navigation that pointed at the removed page) is part of the removal, not a breach of the freeze. Carried out
  in: the plan's "Packets to rewrite"; `Documents/build-packets/README.md`, "Order between items".
- The classic-URL redirect map is kept indefinitely, after the last classic page is deleted too: printed record
  numbers and bookmarks outlive the pages. Carried out in: `Documents/build-packets/classic-A1.md` (the table) and the
  plan's PR C3.
- Sign-in, the second factor, sign-out, access denied, the error page, `/account/set-password` and the two PDFs stay
  server-rendered Razor Pages. Carried out in: the plan's "Stays on the server" and PR C1.
- The classic home's counts, activity feed and map stay dropped (already the decision in `web/e2e/home.spec.ts`).
  Carried out in: `Documents/build-packets/classic-A1.md` (the home requests are deleted with `Index`).

## Owner decisions (9 December, about 18:29 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #647 (the attack on the classic retirement plan, `Documents/classic-retirement-plan.md`, "Attack notes", owner questions 1 to 5), relayed by the conductor

- The choice of agency for the API and the React shell (B0) is built before any record page is removed: classic A1 and
  A2 wait for it; A0 does not. Carried out in: the plan's rows A1 and B0; `Documents/build-packets/README.md`
  ("What can start today", the classic rows' "After" column).
- A refused React route writes no audit row; the redirects keep the row for the classic addresses (the plan's "Attack
  notes", owner question 2). Carried out in: `Documents/rulings/1.4.md`; `Documents/build-packets/classic-A1.md`.
- Exceptional clearance is ported to the React close forms (B17) before `CaseDetails` is removed (owner question 3).
  Carried out in: the plan's rows A2 and B17.
- `scripts/demo-browser/check-deploy.js` keeps one classic step until the last classic page is removed (owner
  question 4). Carried out in: classic A0 (#651): the check's classic incident step, the PR that
  removes the page it opens repoints it, and C2 deletes it.
- Bookmarks of the nested create forms land on the incident, not on a new arrest or citation form (owner question 5).
  Carried out in: `Documents/build-packets/classic-A1.md` (the redirect table).

## Owner decisions (9 December, about 18:35 UTC)

Answered by: the owner
Source: the conductor, on who writes the B0 specification

- The B0 specification is written on Fable (the owner's answer), with its build packets, in one docs-only PR. Carried
  out in: `Documents/specs/classic-B0-active-agency.md`, `Documents/build-packets/classic-B0a.md` and
  `Documents/build-packets/classic-B0b.md`.

## Owner decisions (9 December, about 19:29 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #649 (the B0 specification, `Documents/specs/classic-B0-active-agency.md`, "Owner questions" 1 to 6), relayed by the conductor

- One active agency per signed-in session, for all its tabs and both interfaces, not one per browser tab (question
  1). Carried out in: the specification, D2.
- A new sign-in starts in the home agency; the agency last used is not remembered (question 2). Carried out in: the
  specification, D3.
- An edit left open in another tab when the session switches has its saves refused until the user switches back; the
  switch is not refused for a held lock (question 3). Carried out in: the specification, D14 and D17.
- B0b builds the `?agency=` prompt on a link (question 4). Carried out in: the specification, D21;
  `Documents/build-packets/classic-B0b.md`.
- A switch is recorded in both agencies, the one left and the one entered (question 5). Carried out in: the
  specification, D8.
- No demo account in two agencies; the host tests and Vitest cover the selector (question 6). Carried out in: the
  specification ("Owner questions"); no `DemoSeeder` change.

## Owner decisions (9 December, about 19:45 UTC)

Answered by: the owner
Source: the conductor, on the build/review split trial

- The build/review split trial is ended (three PRs: about $32, $27 and $45, against about $25 for a single-session PR):
  builders run their own review rounds again, by the `ship` skill's "Rounds and reviewers by risk".

## Owner decisions (11 December, about 20:02 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #683

- (a) the number generators take an injectable TimeProvider so the clock test pins a date (this PR). Carried out in: `GenerateArrestNumHandler`, `GenerateCitationNumHandler`, `CreateIncidentHandler`; `RecordNumberFormatReaderTests`.
- (b) EffectiveFrom/To boundary-day tests are added for the arrest and citation saves (this PR). Carried out in: `ChargeInEffectPageSaveTests`.

## Owner decisions (12 December, about 13:08 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #689

- **Q1, how core progress is reported.** Two numbers: all core (tiers 0, 1 and 1G) and buildable core (excluding 1G). Carried out in: `Documents/core-wrapup-2026-12.md`, "Core progress".
- **Q2, #211.** Parked (S), it stays in the denominator at 0%. Carried out in: `Documents/core-wrapup-2026-12.md`, "Core progress".
- **Q3, web-citations.** It counts as core. Carried out in: `Documents/core-wrapup-2026-12.md`, "Core progress".

## Owner decisions (12 December, about 13:38 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #692

- **Q3, stale references.** A docs follow-up fixes the stale references #692's review found. Carried out in: this PR (`1.5-pr8.md`, `1.3R-pr10.md`, `1.3R-pr5b.md`, the 1.3 specification's route table, the pointers in the rulings).

## Owner decisions (12 December, about 13:21 UTC)

Answered by: the owner
Source: owner in chat (no PR)

- **Generated files.** `web/openapi/v1.json` and the two EF model snapshots are marked `linguist-generated` without `-diff`, so reviewers still see API contract and migration snapshot changes. Carried out in: `.gitattributes`.
- **Review diff.** The review instructions leave the generated files out of the saved diff unless the review covers an API contract or a migration. Carried out in: `.claude/skills/ship/references/independent-review.md`.
- **`v1.json` conflicts** are fixed by rerunning `scripts/regen-snapshots.sh`, never by hand. Carried out in: `scripts/regen-snapshots.sh`, `CLAUDE.md` ("Key conventions").
- **ARCHITECTURE.md as a map.** It becomes a map of about 25 KB with a pointer under every moved heading and a reviewer check that nothing is lost. Carried out in: the architecture-map PR.

## Owner decisions (12 December, about 15:56 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #694 and #695

- **#694 Q1.** The 13:21 UTC ruling entry stays where it was appended.
- **#694 Q2.** `CLAUDE.md`'s "Spending context" diff line is unchanged; its new generated-files bullet points at the review reference.
- **#694 Q3.** The saved-diff pathspec keeps `.` (run at the repository root).
- **#695 Q1.** The `ARCHITECTURE.md` map is accepted at about 30 KB, with "Record restrictions" moved to `Documents/architecture/record-restrictions.md`.
- **#695 Q2.** About 88 citations of `ARCHITECTURE.md` sections in older specs and documents are left; they land on the pointers and are fixed when each spec is next built.
- **#695 Q3.** Packets that list a plain "ARCHITECTURE.md" among docs to update are left; the build-packets README says what that means.

## Owner decisions (13 December, about 06:50 UTC)

Answered by: the owner
Source: owner in chat (no PR)

- **Context cap.** (Corrected: see the entry of 14 December, about 01:45 UTC.) A builder compacts at about 300K tokens or hands over at a review-round boundary. Carried out in: `.claude/skills/ship/SKILL.md` ("Context cap"), `Documents/conductor-runs.md` ("Context hygiene" 5).
- **Security review in a sub-agent.** The builder runs `security-review` inside a sub-agent and continues in the same turn; if it still ends the turn, push first. Carried out in: `.claude/skills/ship/SKILL.md` (step 3), `Documents/conductor-runs.md` ("`lean`" 3).
- **No separate second reviewer on high-risk PRs.** Its access-, custody- or audit focus is folded into the Opus `xhigh` round's brief. Carried out in: `.claude/skills/ship/SKILL.md` ("Rounds and reviewers by risk"), `Documents/build-packets/README.md`, `Documents/conductor-runs.md` (`lean` 3).
- **No duplicate self-review.** The self code-review is skipped when three independent rounds follow. Carried out in: `.claude/skills/ship/SKILL.md` (step 3).
- **Test output summary only.** Full runs and `scripts/test-affected.py` print per-project counts and failing tests' first error lines; the log is read for a failure only. Carried out in: `.claude/skills/ship/SKILL.md` (step 2), `Documents/conductor-runs.md` ("Context hygiene" 6).

## Owner decisions (13 December, about 07:00 UTC)

Answered by: the owner
Source: #701

- **"Second reviewer" in older packets and specs.** Build packets and specifications that still name a separate "second reviewer" are read under the build-packets README rule (its focus is folded into the Opus `xhigh` round); they are not edited. Carried out in: no change (`Documents/build-packets/README.md` already says so).
- **Cost figures.** The $68 and $12 figures in the `ship` skill's "Context cap" stay. Carried out in: `.claude/skills/ship/SKILL.md`.

## Owner decisions (14 December, about 01:45 UTC)

Answered by: the owner
Source: the conductor's token-efficiency check of 13 December (in chat, no PR)

- **Builders hand over instead of compacting.** A builder cannot compact itself; past about 300K tokens it writes its state into the PR, pushes and ends its turn at a review-round boundary, and the conductor starts a fresh session from that state. (Corrected: see 23 December, below.) This corrects the 13 December (about 06:50 UTC) "Context cap" bullet, which said a builder compacts. Carried out in: `.claude/skills/ship/SKILL.md` ("Context cap"), `Documents/conductor-runs.md` ("Context hygiene" 5).
- **The daily token check runs in the conductor.** The fresh-session scheduled task could not read other sessions and sent nothing on 13 December; it is disabled and a task bound to the conductor runs the check. (Corrected: see 23 December, below.) Carried out in: `Documents/conductor-runs.md` ("Context hygiene" 8).
- **Conductor handover now** (the conductor was at about 400K). Carried out in: the conductor sessions (no file).

## Owner decisions (14 December, about 15:04 UTC)

Answered by: the owner
Source: #715

- **MVP split approved.** A usable, demonstrable RMS (the MVP) is finished first; production hardening and advanced administration wait for a production phase, their specifications, packets and rulings unchanged. The MVP order replaces the conductor's earlier Opus queue. Carried out in: `Documents/mvp-scope.md`.
- **1.14 search across indices and the first half of 1.8 attachments are in the MVP** (about 10 PRs; the MVP is about 33 to 36 PRs). The second half of 1.8 is deferred. Carried out in: `Documents/mvp-scope.md`.
  Corrected: see [1.8.md](1.8.md) (16 December): the first half of 1.8 is seven build PRs, so the MVP is about 35 to 38.
- **1.11 evidence custody waits entirely.** PRs 4 and 5a, the D25 maintenance check and the rulings recorded for them (#691, #688) wait for the production phase; the intake already built stays. Carried out in: `Documents/mvp-scope.md`.
- **Order inside the MVP:** the usability items and 1.23 layout PRs 3 and 6a first, then the near-finished items (1.9 vehicles PR 7, 1.25 HTTP API PR 14 and cleanup B, `web-citations` PRs 5, 7 and 8), then 1.14 and the first half of 1.8, then the classic record ports. The slot for 1.14 and 1.8 was the conductor's placement; the owner may move it. Carried out in: `Documents/mvp-scope.md`.

## Owner decisions (23 December, about 00:38 UTC)

Answered by: the owner
Source: the daily token-efficiency check of 22 December (in chat, no PR)

- **An Opus build hands over before its first review round.** It hands over when the build is finished, before round 1, with its state in the PR, and again past about 300K tokens at a review-round boundary. No review round, security review or test is skipped. This corrects the 14 December (about 01:45 UTC) "Builders hand over instead of compacting" bullet: builders do compact on their own, at about 384K. Carried out in: `.claude/skills/ship/SKILL.md` ("Context cap"), `Documents/conductor-runs.md` ("Context hygiene" 5).
  Corrected: see [the decision of 25 December](#owner-decision-25-december-1621-utc) (the number is now about 250K).
- **Every build brief names a short reading list** of the exact files and sections to start from. Carried out in: `Documents/conductor-runs.md` ("Context hygiene" 1).
- **The daily token check runs on Sonnet at medium effort, as a fresh-session task.** A fresh session can read the other threads, which corrects the 14 December (about 01:45 UTC) "The daily token check runs in the conductor" bullet. Carried out in: `Documents/conductor-runs.md` ("Context hygiene" 8); a scheduled task's model cannot be set in this project, so the task's prompt has each run switch itself.

## Owner decision (25 December, 16:21 UTC)

Answered by: the owner ("All as recommended", to the coordinator's post of 15:57 UTC)
Source: a token-saving suggestion (in chat, no PR)

- **A builder hands over at about 250K tokens of context, at a review-round boundary**, not 300K. This corrects the
  number in the 23 December (about 00:38 UTC) "hands over before its first review round" bullet ([above](#owner-decisions-23-december-about-0038-utc)). No review round, security
  review or test is skipped. Carried out in: `.claude/skills/ship/SKILL.md` ("Context cap"), `Documents/conductor-runs.md`
  ("Context hygiene" 5).
  Corrected: see [the decisions of 30 December](#owner-decisions-30-december-about-0323-utc) (when the check is made, and round 2).

## Owner decisions (30 December, about 03:23 UTC)

Answered by: the owner ("all as recommended", to the coordinator's post of 03:09 UTC)
Source: the daily token-efficiency check of 29 December (in chat, no PR)

- **A big build is split in two pull requests, server first and screens second.** Carried out in:
  `.claude/skills/ship/SKILL.md` (step 1), `Documents/conductor-runs.md` ("`lean`" 4, "Context hygiene" 5).
- **Round 2 of a high-risk review runs in a fresh session**, as round 3 does. Carried out in:
  `.claude/skills/ship/SKILL.md` ("Context cap"), `Documents/conductor-runs.md` ("Context hygiene" 5).
- **The context check is made after each commit too**, not only after review rounds, with the handover at about 250K
  at a clean commit. Added from the same check's findings, in the coordinator's task for this change. No review round,
  security review or test is skipped. Carried out in: the same two places.

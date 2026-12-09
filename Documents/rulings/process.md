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

## Owner decisions (9 December, about 17:30 UTC)

Answered by: the owner
Source: #646 (the classic retirement plan, `Documents/classic-retirement-plan.md`, "Owner questions" 1 to 6), relayed by the conductor

The owner's decision of about 17:25 UTC stands behind them: everything moves to the React app (`web/`, `/app/`), and the
classic Blazor pages are removed as soon as practical. The six recommendations of the plan are approved:

- **Test Data is retired without a port.** `Admin/TestDataGeneration` is deleted with no React screen (the plan's PR A3).
- **The read-model rebuild becomes a small React screen**, one button and its status, under the same permission (the
  plan's PR B16), not an operator command.
- **The classic pages are frozen from now**: security fixes only, as the conductor relayed it (the plan's question 3,
  which the owner approved, reads "security and data-loss fixes only"); no new field and no new panel. A queued packet that
  edits a classic page is rewritten before it starts (the plan's "Packets to rewrite"). An edit a removal PR needs in a
  page that stays (a link or a navigation that pointed at the removed page) is part of the removal, not a breach of
  the freeze.
- **The classic-URL redirect map is kept indefinitely**, after the last classic page is deleted too: printed record
  numbers and bookmarks outlive the pages.
- **Sign-in, the second factor, sign-out, access denied, the error page, `/account/set-password` and the two PDFs stay
  server-rendered** Razor Pages.
- **The classic home's counts, activity feed and map stay dropped** (already the decision in `web/e2e/home.spec.ts`).

Carried out in: `Documents/classic-retirement-plan.md` (its "Owner questions" now say "answered") and the build packets
`Documents/build-packets/classic-A0.md`, `classic-A1.md` and `classic-A2.md`. The questions the attack on the plan
raised are open and are in the plan's "Attack notes".

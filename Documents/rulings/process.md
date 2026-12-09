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

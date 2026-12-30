# Conductor runs: the shorthand

The owner starts a conductor run with one line, for example **"Run 3/5"**. This file says what that line
means, so no session needs it explained again. `CLAUDE.md` points here.

## Run X/Y

The conductor works through the current plan's queue (today `Documents/core-wrapup-2026-12.md`), one PR
per child session, under these rules. Owner rulings are recorded per roadmap item in `Documents/rulings/`
(`README.md` there has the format), never in the plan file; a brief tells its session which file:

1. **Sessions.** It runs at most **two Opus sessions at once**, and as many below-Opus (Sonnet)
   sessions as the queue has work for. Each item's model and effort come from the plan and the
   `next-steps` skill. **Fable** items are queued, not run.
2. **For X hours** from the start, it starts new work whenever a slot frees.
3. **From X hours** it starts nothing new. Running sessions finish their PR to green, and each is told
   to push a draft with a "Resume here" note at the top of its PR body if it can't be green by the
   hard stop.
4. **At Y hours (the hard stop):**
   - it merges what is green, never a PR whose body says `Review in progress`, whatever its checks say;
   - any session still running pushes its draft and is stopped;
   - it reports to the owner what merged, what is parked, the decisions waiting, and what's next.

   Nothing runs past Y hours without the owner's approval.
5. **Always:**
   - merge one PR at a time, only when it is green on a head holding `master` (or when the newer
     `master` commits share no files with it), and never while its body says `Review in progress`
     (the `ship` skill, "CI during the review rounds");
   - PRs waiting to merge may be stacked, in the order the conductor sets. A stacked PR merges
     only under the rules in the `ship` skill (`references/ci-and-finish.md`, "Waiting in line:
     stacked PRs"), never ahead of the PR below it; the two conditions above don't apply to it;
   - leave declined review threads for the owner;
   - no deploy unless the owner asks;
   - the Nightly run stays off.

   The "Rules for every brief" in `Documents/demo-prep-2026-12.md` apply to every child.

The hours count from when the owner gives the line, or from the end of anything they asked to finish
first, such as a deploy. A scheduled check every two hours, plus one at X and one at Y, keeps the run
going when the conductor's own session is idle.

## Modifiers

Add them after the line, separated by commas.

| Modifier | Meaning |
|---|---|
| `Opus N` | at most N Opus sessions at once, instead of 2 |
| `Sonnet only` | no Opus sessions; Opus items wait |
| `Fable ok` | Fable items may run, counted as Opus |
| `deploy at end` | at the hard stop, deploy `master` once everything is merged |
| `reset at end` | after that deploy, reset the demo data |
| `queue: …` | run these items first, for example `queue: 1.3, 1.19 PR 6` |
| `no merge` | leave green PRs for the owner to merge |
| `lean` | token-saving mode: fewer Opus sessions, no extra review rounds, the conductor watches CI (see below) |

**Examples:**
- **"Run 3/5"**: new work for 3 hours, then finish; nothing past 5 hours.
- **"Run 2/4, Opus 1, deploy at end"**: one Opus session at a time; deploy when done.
- **"Run 0/2"**: start nothing new; finish what is running within 2 hours.
- **"Run 3/5, lean"**: as "Run 3/5", with the token-saving rules below.

### `lean`: token-saving mode

The owner turned this on for the open-ended run of 6 December 2026. Quality rules don't change. Only the number of Opus sessions, the number of review rounds and who watches CI change.
1. At most two Opus sessions at once. One builds; the other alternates build and spec work. Sonnet-level items of any tier may run as freely as the queue allows, since they are cheap (the owner, 6 December 2026, 17:05 UTC). The only limit is that they must not noticeably slow the Opus work, for example by editing the same files, or by repeated migration or OpenAPI snapshot churn the Opus sessions must regenerate.
2. Effort strictly by the `next-steps` skill: `xhigh` only for its `xhigh` list (access control, audit, legal documents, NIBRS, migrations on existing data, the HTTP API and so on); `high` for screens and indexes. Sonnet for docs, test-only fixes (tests added for code that already exists, no product code changed) and test-gap follow-ups.
3. Review rounds stay as "Rounds and reviewers by risk" in the `ship` skill sets them. The conductor asks for no extra rounds. `security-review` is skipped where no access, audit or input-handling code changes. Where it runs, it runs in a sub-agent, and an access-, custody- or audit-focused second reviewer is folded into the Opus `xhigh` round, not run separately (the `ship` skill).
4. Size each work item to one PR (a big build is two: server first, screens second). Bundle small follow-ups that share an area and a risk level.
5. Briefs name the exact files and sections to read, not "read the skill".
6. Children push, mark the PR ready, send the conductor the PR number and full head SHA, then end their turn without waiting on CI. The conductor checks CI and wakes a child only when CI fails.

## Context hygiene (every run, `lean` or not)

The audit of 6 December 2026 (`Documents/context-audit-2026-12.md`) found that what a session reads is billed again on every later turn, that review rounds read the most, and that the conductor's own session cost more than the fourteen children together. These rules change no quality rule; they cut what enters a context.

1. **Briefs name files and sections.** A brief gives the exact files and the section or line range to read ("the `Rounds and reviewers by risk` table in `ship`", "`Documents/core-files-digest.md`, the `AppDbContext` table"), not "read the skill" or "read the spec". Every build brief has a short reading list of the exact files and sections to start from; the builder may open anything else it needs. For a spec, name the headings, since a spec runs to 100 to 220 KB.
2. **Reviewers are briefed from a saved diff.** A child that launches review rounds follows `references/independent-review.md` in the `ship` skill: the diff is saved once and its path goes in the brief.
3. **The conductor reads children cheaply.** Ask a child for its result as one line (PR number, full head SHA, the findings count). To look at a child's transcript use `list_events` with `kinds` and a small `limit`, never a whole page of tool results. Check CI for the one PR and head SHA you need, with the run lookup in `references/ci-and-finish.md` of the `ship` skill (step 6.1: take the real run for that head, because a draft's stale Skipped checks do not count), not by listing every run.
4. **The conductor's context is kept short.** Keep the run's state (the queue, what each child is doing, PR numbers and SHAs, decisions waiting for the owner) in a small file in the conductor's session notes or in the plan document, and compact the conversation (`/compact`) when it passes about 250,000 tokens, or, between slots, end it and start a fresh conductor session that reads that file, and move what is bound to the old one: the scheduled checks (every two hours, at X and at Y) and the session ID the children send their line to. The state file must hold everything the hard-stop report needs.
5. **Builders hand over to a fresh session.** A big build is split in two PRs, server first and screens second. An Opus build hands over when the build is finished, before review round 1; round 2, and a round 3, of a high-risk review each run in a fresh session; and any build or review session, on any model, checks its context after each commit and review round and hands over at about 250K tokens (the `ship` skill's "Context cap" has the rule, including what to do when the count reads 0). The state goes in the draft PR's description ("State (builder)"). The session sends the conductor "state written, head <full SHA>" and ends its turn; the conductor starts a fresh session on the same branch from that state. No review round, security review or test is skipped. A builder left to run does compact on its own, at about 384K, which these handovers are there to avoid. The conductor itself hands over the same way at about 250K (rule 4).
6. **Test output is a summary.** A session runs `scripts/test-affected.py`, not the whole suite (CI's run on the PR is the full run: `ship`, step 2). Its output, or any whole test project's, is filtered to per-project counts and the failing tests' first error lines; the log is read only for a failure (`ship`, step 2).
7. **No polling.** A child ends its turn instead of waiting; the conductor wakes on a scheduled check or a message, not on a loop of short checks.
8. **The daily token check is a fresh-session task.** A scheduled task (18:13 US Central) starts a new session that reads the project's threads and their context and cost (`get_session`), compares them with these rules and gives the owner at most three suggestions. It changes nothing.

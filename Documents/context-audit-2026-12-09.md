# Context audit, 9 December 2026 (build packets and area maps)

Question: did the build packets (`Documents/build-packets/`, #620, about 05:00 UTC) and the area maps with
review packs (`Documents/area-maps/`, #631 at 12:22 and #633) reduce what Opus build sessions and their
reviewers spend, and where do tokens go now? Earlier audit: `context-audit-2026-12.md` (6 December).

## 1. Method

Same measures as the earlier audit's section 1, from `get_session` (`external_metadata.usage`, `context_usage`)
for nine sessions, plus the PR's size and the review-log comment from GitHub (REST only). How to repeat it:
`scripts/session-usage.md`. Nothing from a transcript was read.

- **Reviewer cost is inside each session's figures.** Reviewer subagents run in the builder's session, so
  tokens and dollars below include self-review, security review and every review round. They cannot be split out.
- Changed lines = additions + deletions from the PR. #619 excludes its 14,080-line generated migration
  designer file (raw: +15,770). "Turns" = cache-read tokens / final context, a rough proxy, not a count.
- Rounds and findings are counted from each review log's headings and bullets (approximate: bullets were
  counted by their severity word). "Rounds" are numbered rounds only; self-review and security review are extra.
- Every session was Opus; effort `xhigh` except #627 and #630 (`high`). #634 was still open as a draft (its
  session idle after a security review, no review log yet): partial.

## 2. Per session

| PR | Area | Briefing | Changed lines | Cache read | Cache write | Output | Cost | $ per 100 lines | Final context | ~Turns | Rounds | Important / nit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| #618 | 1.4 6b | spec ranges | 1,186 | 100.1 M | 1.25 M | 328 k | $31.44 | 2.65 | 459 k | 218 | 3 | 4 / 9 |
| #619 | 1.10N 5a | spec ranges | 1,744 | 103.5 M | 1.54 M | 276 k | $31.38 | 1.80 | 466 k | 222 | 3 | 1 / 6 |
| #622 | 1.4 6b2 | spec ranges | 1,472 | 135.6 M | 1.62 M | 415 k | $41.95 | 2.85 | 555 k | 244 | 3 | 2 / 17 |
| #624 | 1.10N 5b | packet | 622 | 60.7 M | 1.05 M | 223 k | $20.16 | 3.24 | 351 k | 173 | 3 | 0 / 10 |
| #625 | 1.15 7 | packet | 1,008 | 76.6 M | 1.42 M | 282 k | $26.00 | 2.58 | 420 k | 182 | 3 | 3 / 8 (+1 design note) |
| #626 | 1.4 6c | packet | 2,388 | 122.7 M | 1.56 M | 384 k | $38.02 | 1.59 | 529 k | 232 | 3 | 1 / 17 |
| #627 | 1.10N 6 | packet | 1,445 | 37.5 M | 0.73 M | 127 k | $13.61 | 0.94 | 308 k | 122 | 2 | 0 / 6 |
| #630 | 1.10N 7 | packet, map mid-run | 1,692 | 89.5 M | 1.17 M | 247 k | $27.61 | 1.63 | 422 k | 212 | 3 | 0 / 12 |
| #634 (partial) | 1.15 4 | packet + NIBRS map | 2,610 | 72.6 M | 0.89 M | 253 k | $25.53 | 0.98 | 516 k | 141 | n/a | n/a |

Input tokens are 1.5 to 5.6 k per session (under 0.01%): negligible. Total for the nine: $255.68. Time from
start to last update: 42 to 127 minutes (spec ranges 115 to 127; packets 42 to 116).

## 3. Before and after

| Group | Sessions | Avg cost | Avg cache read | Avg output | Avg final context | $ per 100 lines |
|---|---|---|---|---|---|---|
| Spec ranges only (#618, #619, #622) | 3 | $34.92 | 113 M | 340 k | 494 k | 2.38 |
| Packet (#624, #625, #626, #627, #630) | 5 | $25.08 | 77 M | 253 k | 406 k | 1.75 |
| Of those with a map: #630, #634 (partial) | 2 | $26.57 | 81 M | 250 k | 469 k | 1.24 |

The five finished packet-era PRs cost 28% less per session and 26% less per changed line (pooled: total cost over total lines) than the three before; the mean of per-PR ratios gives 18% (2.00 against 2.43). Cache reads fell 32%, output 26%. Treat that as a direction, not a result:

- **Few samples** (3 against 4 or 5), and no control: nothing was run both ways.
- **PRs differ in size and risk.** #624 is the smallest and the most expensive per line ($3.24 per 100):
  cost correlates only weakly with size (r = 0.32 over the nine), so a fixed cost per PR may exist (a guess from a weak correlation and few samples; r = 0.50 without the partial #634). Per-line figures flatter large PRs.
- **Effort differs.** #627 (the cheapest finished PR, $13.61, two rounds) and #630 ran at `high`, the rest at
  `xhigh`. Some of the "packet" saving may be effort, not the packet.
- **Area maps are barely sampled.** Only #630 (map arrived mid-run) and #634 (partial) saw one. #634 is second cheapest per line (after #627) but is not finished and has had no review rounds. No claim about maps is safe yet.
- **Different areas.** The spec-range group is 1.4 and 1.10N; the packet group adds 1.15 and the 1.4 viewer.

## 4. The three biggest remaining costs

1. **Cache reads of a long context, every turn.** About 98% (97.8 to 98.5%) of the tokens in every session are cache reads
   (37 to 136 M each). Sessions run about 120 to 245 turns with the context growing to 308 to 555 k, and none is known to have compacted (final context is under the 784 k threshold; an earlier compaction cannot be excluded from these fields). Cost is turns times context, so a session that stays in
   one context from first read to last review round pays for the early reads on every later turn. The packets
   cut this (fewer turns, smaller final context); they did not change the shape.
2. **Review rounds that find only nits.** Eight PRs had 11 important findings and 85 nits in all; three of
   eight had no important finding in any round (#624, #627, #630), and the review logs show later rounds
   find mostly comments, docs and test gaps, though some important ones (above). Each round reads the whole diff in a fresh Opus or Sonnet
   context. Their share of each session's cost cannot be measured from these figures (see recommendation 3).
3. **Output tokens: 127 to 415 k per session.** Output is the dearest token kind. PRs here carry large docs
   and spec edits beside the code (#622 touched 40 files, ARCHITECTURE.md, a spec and skill references), and
   each review round's fixes are written again. Not separated from code in these figures: a guess, flagged.

## 5. Recommendations

1. **Split a build session at the end of the code and tests, before review (conductor rule).** The builder
   writes a short handoff (branch, PR, what to check); a fresh session runs self-review and rounds from
   the diff. Hypothesis to test, not measured: the review turns would read a much smaller context than 400 to 550 k. Run it on **Opus 5.5
   at `xhigh`** for access, audit and submission PRs, **Opus 5.5 `high`** otherwise (next-steps rules).
2. **Spend a second and third review round only where the risk table says so.** Round 1 Sonnet `high` on every
   PR; a later round (Opus `xhigh`) only for access, audit, state-submission or existing-data PRs. Caveat: in these logs important findings often first appeared in round 2 or 3 (#618, #622, #625, #626), with round 1 clean in #622, #625 and #626, so a "stop when round 1 is clean" rule would have missed them. The saving is real only for PRs outside the risk table, which these samples barely include. The owner decides the rule; the `ship` skill edit is **Sonnet 5.5 `medium`**.
3. **Measure the split properly next time.** Have the conductor read `get_session` usage at three points
   (build done, review start, end) and record them in the handoff; the numbers then separate build from
   review. Add the snapshot step to `scripts/session-usage.md`. **Sonnet 5.5 `medium`** (a note, no product code).

Owner questions: (a) accept recommendation 1 as a conductor rule? Recommended yes, trial it on the next
three PRs. (b) Hold effort at `high` for non-risk builds to test the effort effect? Recommended yes, since
#627 is the cheapest finished PR.

## 6. Review

An independent Sonnet round checks the numbers against the sources: see the PR.

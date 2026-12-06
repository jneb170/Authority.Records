# Context audit, December 2026

Asked for by the owner on 6 December 2026 ("Start the context audit"). Goal: cut the tokens our Claude Code
sessions spend, without losing any rule. Every character that enters a context is billed again on each later
turn, so the lever is what enters contexts: always-loaded text, skill bodies, file reads and review-subagent
output. Step 1 (the measurements below) was taken by the conductor over the 14 child sessions of 6 December;
steps 2 to 4 (this page) by a docs-only session. Quality rules, the risk rules and every `CLAUDE.md` convention
are unchanged.

## 1. What was measured (step 1, by the conductor)

Characters / 4 is about tokens.

| Fact | Value |
|---|---|
| Cost of the 14 children / of the conductor session alone | $505 / $704 |
| Cache-read tokens (all) | 1.66 B |
| Tool calls / tool-result characters | 3,927 / 15.6 M |
| Of those, produced by review subagents | 12.6 M (about 80%) |
| Bash share of tool output | 87% (13.6 M); Read tool used 67 times, Grep/Glob 6 times |
| Files read with `cat`/`sed` through Bash | 1,132 calls, 8.0 M chars |
| `grep`/`find`/`ls` through Bash / git | 1,299 calls, 2.9 M / 370 calls, 2.1 M |
| `git diff origin/master...HEAD` | 217 calls, 2.0 M chars (212 in review subagents; one session 60 calls, 486 K chars across 6 reviewers) |
| An Opus review round's tool output | 150 to 615 K chars, more than its parent's whole main thread (1.9 vehicles: 2.3 M subagent vs 0.08 M main) |
| Core files re-read | `AppDbContext.cs` 64 reads by 25 readers (220 K); `AgencyScopeExtensions.cs` 42 by 16 (251 K); `RecordAccess.cs` 18 by 12; `RecordRestrictionStamper.cs` 22 by 12 |
| Long specs re-read | 3.3 spec 24 times (214 K), 1.4 spec 27 (163 K), 1.3 spec 19 |
| `http-api-conventions/SKILL.md` | read 32 times (85 K chars) by 10 readers |
| Persisted tool-result files re-read | 26 reads, 1.07 M chars (about 41 K each) |
| Test and build output | small (`dotnet test` at most 12.9 K, build 37 K in all): not a target |
| Compaction | none; largest context 634 K |

Two things follow before any rule is looked at. First, **the conductor's own session cost more than the
fourteen children together** ($704 against $505, 58% of $1,209), and no session ever compacted, so a long
context was billed on every turn. Second, **review rounds, not the builders, produce most of the tool output**,
and most of it is the same material read again: the whole diff, the same four core files, the same specs.

## 2. The always-loaded layer (step 2)

What enters every session before it reads a line of code, measured on `107f6c7`:

| Layer | Before | After this PR | Loaded when |
|---|---|---|---|
| `CLAUDE.md` | 16,233 chars (about 4.1 K tokens) | 17,434 (about 4.4 K) | every session |
| The 15 skill descriptions (frontmatter) | 15,806 chars (about 4.0 K) | unchanged | every session, in the skill list |
| `AGENTS.md` | 1,437 | unchanged | Antigravity only; it includes `CLAUDE.md` |
| Total repo text in every context | about 32 K chars (8.0 K tokens) | about 33.2 K (8.3 K) | |

The 11 domain skills carry descriptions of 960 to 1,580 chars each (the `production-operations` one is the longest);
`ship`, `next-steps` and `run-demo` are 300 to 460. A description is a trigger, not a summary, so shortening
them risks a skill not loading when it should (recommendation 9, not applied).

`CLAUDE.md` duplicates other places in three spots, each shortened by this PR with nothing dropped:

- **Deployment** (2.3 K chars): nightly deploy, reset, snapshot and rollback and the visitor check are all in the
  `production-operations` runbook (`references/runbook.md`, "Reset the demo data" and the deploy section) and
  `Documents/aws-deployment-guide.md`. `CLAUDE.md` keeps the facts a session needs without reading them (a merge does
  not deploy; the nightly run; `deploy.sh` rolls back by itself) and the migration rules, and points to the runbook
  before `deploy/`, a workflow or a migration is changed.
- **Conductor runs** (an eight-line block repeating `Documents/conductor-runs.md`): one sentence now.
- **`ARCHITECTURE.md`** is 231 KB (about 58 K tokens). It already has an index and says to read only the sections the
  work needs, but its own size note said 140 KB, and the `ship` skill told every reviewer to read it "for
  cross-cutting work". Both are corrected.

`CLAUDE.md` still grew by 1.2 K chars (about 300 tokens a turn), because it gained a short "Spending context" section
(recommendation 2) and the pointer to the core files digest. That is the one place this PR adds always-loaded text,
on purpose: the waste it targets (whole-file `cat`, diff re-runs, saved tool results read back whole) happens in main
threads too, not only in reviewers.

### Skill bodies, loaded on demand

| Skill | Body before | After | Notes |
|---|---|---|---|
| `ship` | 21.2 K | 12.7 K (+ two references, read only when needed) | loaded even by a $1.9 fix |
| `http-api-conventions` | 50.9 K | 23.6 K (+ two new references) | 32 reads on 6 December |
| `frontend-conventions` | 36.1 K | 21.7 K (+ one reference) | a Sonnet session loaded it whole |
| `run-demo` | 16.8 K | unchanged | 7.5 K of it is the accounts and seeded-data table every login needs |
| `rms-data-entry` / `ncic-cjis` / `nibrs-ucr-reporting` | 12.2 K / 10.7 K / 16.2 K | unchanged | their references (up to 870 K) are already separate and are read by heading |

### What the `ship` skill tells each reviewer to read

The 21 K body of `ship` is loaded by the author, not by reviewers. The review brief (the part reviewers act on) told
each reviewer to: read `CLAUDE.md` / `AGENTS.md` (already in its context), `ARCHITECTURE.md` "for cross-cutting work"
(231 KB, no sections named), "the domain skills that match" (whole skills), and "the whole diff (`git diff
origin/master...HEAD`) **and the code around it**". Nothing said to read the diff once, to read by range, to avoid
`cat`, or what to do with a saved tool result. Every reviewer therefore re-derived the diff and re-read the same
core files. Round 2 and 3 briefs repeat the pattern. That is the cause of most of section 1's reviewer numbers.

## 3. Waste patterns and what stops each (step 3)

| Pattern | Rule that causes it | What stops it | Applied |
|---|---|---|---|
| 217 whole-diff runs, up to 10 per reviewer | `ship` brief: "read the whole diff (`git diff origin/master...HEAD`)", with no save and no "once" | The author saves the diff to a file once; the brief gives its path, head SHA and `--stat`; the reviewer reads the file, not `git diff` | Yes |
| Core files read from the top by 12 to 25 readers each | Nothing says a core file is big; the brief says "the code around it" | `Documents/core-files-digest.md`: member tables with line ranges for the four files; the brief and `CLAUDE.md` point to it | Yes |
| 8.0 M chars of `cat`/`sed` of files | No guidance on how to read; Read tool used 67 times in 3,927 calls | `CLAUDE.md` "Spending context": read by range, `grep -n` first, headings of long files; the brief tells reviewers to read about 60 lines either side of a hunk | Yes |
| 26 re-reads of persisted tool results (1.07 M chars) | No guidance | `CLAUDE.md` and the brief: `grep` or range-read a saved result, never whole | Yes |
| Long specs re-read (3.3: 24 times, 214 K) | Briefs say "read the spec" | The brief and conductor rules say: name headings, `grep -n '^#'` first; the spec's own "Progress" list is 175 lines at the top (3.3 spec) | Partly (recommendation 8) |
| `http-api-conventions` 85 K read by 10 readers | One 51 K body, loaded whole by the Skill tool | Core 23.6 K plus references read per area, headings unchanged | Yes |
| `ship` (21 K) loaded in tiny sessions | One body holds review, CI and one-time owner setup | Core 12.7 K; the review and CI/finish text are references, each with a "read when" line in the core | Yes |
| Spec and Sonnet main threads: 330 to 440 K chars through 80 to 135 Bash calls | Briefs say "read the skill" | Conductor rule: briefs name files and sections (extends `lean` rule 5 to every run) | Yes |
| Conductor session $704, no compaction | Nothing about its own context | `conductor-runs.md` "Context hygiene": state file, compact or hand over at about 250 K tokens, read children cheaply, no polling | Yes |
| `security-review` ran 6 times | `ship` step 3 requires it for the `xhigh` list | Not changed: part of the risk rules | No (owner) |
| Lighter review rounds | The owner's risk rules | Not changed. The rounds already shrink in round 2 (`git diff <round-1 head>...HEAD`); the saved-diff rule makes each round cheaper without cutting one | n/a |

## 4. Recommendations, ranked by estimated saving (step 4)

**How the estimates are made.** A character that enters a context at turn *k* of an *N*-turn session is billed again on
the remaining *N−k* turns. "Entering" is tokens added to a context (characters / 4). "Billed" multiplies that by the
turns left: about 40 for a review subagent, 60 to 100 for a build session's main thread, several hundred for a
conductor. These are estimates from the step 1 totals, not measurements: the per-session transcripts were not
re-read for this page, and the share of cost that belongs to review subagents is a guess (taken as 40 to 50% of the
children's $505). Confidence is stated on each row.

| # | Recommendation | Evidence | Entering tokens avoided, per typical session | Estimated saving | Cost | Risk of losing a rule | Status |
|---|---|---|---|---|---|---|---|
| 1 | **Keep the conductor's context short**: state in a file, compact or hand over at about 250 K tokens, read children by `kinds` and `limit`, no polling (`conductor-runs.md`, "Context hygiene") | Conductor $704 of $1,209; no compaction; largest context 634 K | Not tokens added but tokens re-billed: halving an average 300 to 400 K context | Largest single item: if cache reads are about 70% of the conductor's cost and its average context halves, about $200 to $350 a run-day (20 to 30% of the day). Confidence: medium, depends on how long the conductor ran | Docs now; the conductor must follow it and keep a state file | None (adds guidance). Operational risk: a handover loses state, so the state file must hold what the hard-stop report needs | **Applied** |
| 2 | **Reviewers read the diff once, from a saved file, and read by range** (`ship` `references/independent-review.md`; `CLAUDE.md` "Spending context") | 217 diff runs, 2.0 M chars; 8.0 M chars of `cat`/`sed`; round output 150 to 615 K chars | A typical Opus round: 20 to 30 K tokens (30 to 40% of its 75 to 150 K) | About 0.9 to 1.2 M tokens entering across the day (30% of 12.6 M chars), about 35 to 50 M billed, roughly $60 to $100 a day. Confidence: medium | Docs now; the author runs two `git` commands per round | Low: the reviewer still reads the whole diff and the code around it; the brief keeps every review question and the "never a fork", "withhold the author's reasoning" rules | **Applied** |
| 3 | **Core files digest** (`Documents/core-files-digest.md`) so readers jump to a range | 64 and 42 reads of the two biggest files (471 K chars); 18 and 22 of the other two | 5 to 15 K tokens per reviewer that touches them | Included in 2; alone about 0.1 M tokens entering a day. Confidence: low to medium | One page, line numbers drift (the page says how to find a member by name and asks the next editor to update ranges) | None | **Applied** |
| 4 | **Split `http-api-conventions`** into a 23.6 K core and references per area (locks, versions, lifecycle; contracts and OpenAPI) | 32 reads, 85 K chars, 10 readers; body 50.9 K | 6.8 K tokens per load (27.3 K chars moved) | About 0.4 M billed per session that loads it; about 4 M a day if 10 sessions do. Confidence: medium | None (headings unchanged; a "Where the rest is" index says which file and when) | Low: moved verbatim, checked line by line (no line lost except the one reworded cross-reference) | **Applied** |
| 5 | **Split `ship`** into a 12.7 K core (steps 1 to 4, the risk table, "When to stop and ask") and references for review mechanics and for CI, finish and merge | Loaded even by a $1.9 fix; 21.2 K body | 2.1 K tokens per load, more under `lean` (children never read the CI reference) | About 0.15 to 0.2 M billed per session; 2 to 3 M a day across 14 children. Confidence: medium | None | Low: the risk rules, round limit, stop-and-ask rules and the review-log rule are unchanged and in the core (the log's exact format is one pointer away, with "read it before posting") | **Applied** |
| 6 | **Split `frontend-conventions`** (forms, record locks, keyboard shortcuts to a reference) | A Sonnet session loaded all 34 K | 3.6 K tokens per load | About 0.2 M billed per session; confidence: low (one observed load) | None | Low: moved verbatim, no line lost | **Applied** |
| 7 | **Never read a saved tool result back whole** | 26 reads, 1.07 M chars | 0.2 to 0.27 M tokens across the day | About 10 to 15 M billed. Confidence: medium | None | None | **Applied** (in 2's text) |
| 8 | **Specs: read by heading, and move each spec's Progress log and review log out of the file agents re-read** | 3.3 spec 24 reads (214 K), 1.4 spec 27 (163 K), 1.3 spec 19; the 3.3 spec opens with 175 lines of Progress before the Summary | 5 to 10 K tokens per re-read once headings are used | About 0.1 to 0.2 M tokens entering a day with heading reads alone (applied); the file move would add a similar amount. Confidence: low | The move: edit about 7 specs of 100 to 220 KB and every pointer to them; needs a careful session | Medium for the move (specs are the plan of record; a restarted session "picks up from the first unchecked line"), none for heading reads | Heading reads **applied**; the move is **left for the owner** |
| 9 | **Shorten the 15 skill descriptions** (15.8 K chars; the 11 domain ones average 1.2 K) | Always loaded, every turn of every session including the conductor | About 1.8 K tokens if the 11 domain ones go to about 500 chars | About 100 to 180 K billed per session, 1 to 3 M across a day (1 to 2% of cache reads). Confidence: low | A careful rewrite per skill, testing that each still triggers (the `evals/` folders exist for four) | **Medium**: a description is the trigger; a shorter one can stop a skill loading when "read before writing any validator" matters | **Left for the owner** |
| 10 | **Trim `CLAUDE.md` further** (the five per-project `dotnet test` lines, the CI paragraph, the demo paragraph) | 17.4 K chars always loaded | 0.5 to 1 K tokens | About 40 to 80 K billed per session. Confidence: medium | A careful edit; the build and test commands must stay | Low to medium: the CI paragraph holds rules (draft PRs get no build or test; PostgreSQL tests skip without `AUTHORITY_TEST_POSTGRES`) | **Left for the owner** (the build and test commands are to stay as they are) |
| 11 | **Skip `security-review` where no access, audit or input-handling code changes** | Ran 6 times | n/a (unmeasured) | Unknown; each run reads the working tree | A rule change | It sits in the owner's risk rules (`ship` step 3 and the `xhigh` list) | **Left for the owner**; `lean` rule 3 already allows the skip |
| 12 | **Move `run-demo`'s "Accounts and seeded data" (7.5 K) to a reference** | One session loads the whole skill to log in | 1.9 K tokens, but most demo sessions need the table | Low | Small | Low | **Not recommended** (the table is what the skill is for) |

Total of the applied items 2 to 7: roughly 1.2 to 1.6 M tokens entering across the day, about 55 to 75 M billed (3 to
5% of the 1.66 B), plus item 1, which is the large one. The honest reading of the data is that
most of the money is in the conductor's long context and in how reviewers read; the skill and `CLAUDE.md` trimming is
real but small, and each trim risks a rule more than the reading rules do.

### Owner decisions on the open items (6 December)

- Items 8 (move): spec Progress and review logs move out of the specs later, queued as a Sonnet PR.
- Items 9 and 10: skill descriptions and `CLAUDE.md` are not trimmed further.
- Item 11: the security-review scope is unchanged.

## 5. What this PR changes

Docs only; no code, workflow, test or risk rule.

- `CLAUDE.md`: Deployment tightened (details point to the runbook); Conductor runs to one sentence; a short
  "Spending context" section; pointers to the core files digest and to `ARCHITECTURE.md`'s index.
- `.claude/skills/ship/`: `SKILL.md` is the core (steps 1 to 4, the risk table, the round limit, "When to stop and
  ask", and pointers); the review mechanics and the review-log format moved to `references/independent-review.md`,
  and the fix loop, finish, merge and one-time GitHub setup moved to `references/ci-and-finish.md`. The review brief
  now has the saved diff, by-range reads, named sections, the core files digest and the "keep your context small"
  rule.
- `.claude/skills/http-api-conventions/`, `.claude/skills/frontend-conventions/`: sections moved to references with
  headings unchanged, and a "Where the rest is" index in each core.
- `Documents/core-files-digest.md`: new.
- `Documents/conductor-runs.md`: "Context hygiene".
- `ARCHITECTURE.md`: the size note (140 KB to 230 KB).

## 6. How the next audit can check this

Repeat step 1's measurements on the next run and compare: `git diff` calls per reviewer (target: one or none), Bash `cat`/`sed`
of files over 300 lines, Reads of persisted tool results, the conductor's largest context, and the conductor's share
of the day's cost.

## 7. Review of this change

One fresh Opus round (effort high) compared the old and new text for a lost, weakened or unreachable rule. It found
every old line still present, word for word, apart from the ones meant to change, and eight points, all taken: the
fallback comment footer is now in the `ship` core; the API pointers say "before adding any route" so the rules every
route follows (server-side checks, paging, enums, files) are not skipped; the reviewer brief reads by range first
but still allows a whole file when a finding depends on it; the diff is saved once per round, from that round's
head; the Deployment facts about the reset and the nightly comparison are back in `CLAUDE.md`, with a wider "read
the runbook" pointer; and the conductor rules say how to check CI without trusting a draft's stale Skipped checks and
to move the scheduled checks and the children's reply address on a handover.

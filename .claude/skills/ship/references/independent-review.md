# Independent review: launch, brief, results, review log

Read this file when you are about to launch a review round, handle what one returned, or post the
review log. The table that decides how many rounds run, and which model and effort each takes
("Rounds and reviewers by risk"), stays in `SKILL.md`.

The step 3 self-review is done by the same agent that wrote the change, with all of its
reasoning in view. So every `/ship` also gets a review from fresh agents that see only
the code.

**Launch** the first round locally right after committing (before pushing), with a fresh
subagent:

- a fresh agent (`general-purpose` in Claude Code, or `research` subagent in Antigravity),
  **never a fork**: a fork inherits this conversation and with it the author's view that
  the change is right;
- in Claude Code, `isolation: "worktree"` and in the background; in Antigravity,
  `Workspace: "inherit"` (read-only `research` subagent);
- in Claude Code, tell it that it may build and run tests in its worktree to check a
  finding (Antigravity's `research` subagent is read-only and reviews by reading);
- pick the reviewer's model and effort by the rules under "Rounds and reviewers by risk"
  in `SKILL.md`.

**Save the diff once per round, for every reviewer of that round.** Before launching, write the diff to a file outside the
repository and name it in the brief, so a reviewer reads it instead of running `git diff` itself
(the December 2026 audit counted 217 whole-diff runs, 212 of them in reviewers, up to ten per
reviewer):

```bash
d=${TMPDIR:-/tmp}/review-$(git rev-parse --short HEAD).diff    # or your scratchpad directory
git diff origin/master...HEAD -- . ':!web/openapi/v1.json' ':!**/*ModelSnapshot.cs' > "$d"; git diff --stat origin/master...HEAD | tail -n 40
```

The saved diff leaves out the generated files (`web/openapi/v1.json` and the EF `*ModelSnapshot.cs` files): they are
large, a tool wrote them, and the code that produced them is in the rest of the diff. **Include them** (drop the two
`:!` pathspecs) when the review covers an API contract change (a route, a parameter or a contract in `ApiContracts.cs`)
or a migration, because there the generated file is what a reviewer checks. The `--stat` still lists them.

Every round saves its own file from its own head: for three-round work (every round reads the whole diff) it is again `origin/master...HEAD`; for a later round of ordinary work, save `git diff <previous round's head>...HEAD` the same way, with the same `:!` pathspecs.
Put the path, the head SHA it was taken at and the `--stat` summary in the brief. The file holds
nothing but the diff, so it does not tell the reviewer what the author believes. A reviewer that
cannot open the file runs `git diff` once and saves the result itself.

**Brief** it as a reviewer that has never seen the work:

- give the branch, the base (`origin/master`), the local head commit SHA (and PR number if
  one is already open), and the user's request as they gave it;
- point it at `CLAUDE.md` / `AGENTS.md` (a Claude Code subagent already has it in context, and the brief says so; in Antigravity name the file), and name
  the sections to read, not whole files: the architecture files the diff touches (`ARCHITECTURE.md`'s
  index at the top says which), the domain skills in `.claude/skills/` that match the change
  (their headings, not their references wholesale), and `Documents/core-files-digest.md` when
  the diff touches `AppDbContext`, `AgencyScopeExtensions`, `RecordAccess` or
  `RecordRestrictionStamper`;
- ask it to read the whole diff, once, from the saved file (a later round of ordinary work: the
  diff since the previous round's head, see "Rounds and reviewers by risk"), and then the code
  around it, **by range first**: for each hunk, the file's lines from about 60 above to 60 below
  (Read with `offset` and `limit`, or `sed -n 'A,Bp'`) and `grep -n` for a member's callers or
  definition instead of reading a file to find it. Then whatever more the question needs, up to
  a whole file when a finding depends on it (a handler or page the diff changes in several
  places, a small file), but as a second step, not the first. A long specification is read by heading (`grep -n '^#'`, then the
  sections the diff cites), never whole. It looks for:
  - correctness bugs and missed cases;
  - broken `CLAUDE.md` rules;
  - tests that are missing, or that would pass even if the change were wrong;
  - a screen offering what the server refuses, or hiding what it allows;
  - docs and comments the change made untrue;
- tell it how to keep its own context small: no `cat` of a file it can read by range, a filter
  or `| head` on any command that can print a lot, and a tool result the harness saved to a
  file is searched (`grep`) or read by range, never read back whole;
- tell it to run `scripts/test-affected.py` or single tests, never the whole suite (CI does that);
- instruct it not to commit, push, or post on GitHub;
- ask for findings as a list, each with:
  - file and line in the head commit;
  - what fails, and the inputs or state that make it fail;
  - severity (`important` or `nit`) and confidence;
  - an empty list if nothing holds up.

**Area maps.** When the diff touches NIBRS or state submission, audit, permissions, record
visibility or restrictions, roles or assignments, evidence or property custody, locations and
GIS, deploying and hosting (`deploy/`, `infra/`, the workflows, the `Dockerfile`, health, start-up, file storage, Data Protection), or the React app's shared parts (`web/src/theme`, `components`, `layout`, `locks`, the crawl under
`scripts/demo-browser`), name the matching map in the brief (`Documents/area-maps/nibrs-reporting.md`,
`audit-access.md`, `evidence-property-custody.md`, `roles-assignments.md`, `locations-gis.md`, `deploy-infra.md`, `web-layout.md`,
all in `Documents/area-maps/`) and ask the
reviewer to read its "Review pack" section with the saved diff, before the code around the hunks.
The pack lists the area's invariants, each with the code or test that enforces it: the reviewer
checks the diff against every item it touches and reports each one it breaks or leaves without
its test. The map's tables give a member's file and line range, so the reviewer reads that range
instead of exploring; the ranges were checked at the commit named at the top of the map, so
`grep -n` a member that has moved. The pack is a floor, not the whole review: the list above
still applies.

Do **not** pass on the self-review's findings, the reasons the author believes the change
is correct, or the Testing section. Those are exactly what the reviewer should judge
without.

**When it returns**:

1. Check each finding yourself against the code, reproducing it where that is cheap.
   Judge each on its merits: a reviewer can be wrong about this repo's conventions
   (transient `AppDbContext`, the HTTP API as thin endpoints over the same MediatR requests, configuration over hard-coded rules).
2. For each finding either:
   - fix it locally, re-run the affected build and tests, and record it for the review log
     (round, severity, file and line, what failed, and the fixing commit); or
   - decline it with a clear rationale (cite `CLAUDE.md` or the code), and record that too.
3. Batch the round's fixes into one local commit before launching the next round (or, if
   reviewing an already-open PR, push once the local review rounds are done and resolve
   any fixed GitHub threads while leaving declined threads open for the user).

**Each round is a new, fresh agent**, launched and briefed as above against the new
head commit. Its brief adds one thing: the findings declined in earlier rounds, each
with the reply that declined it. That way it does not raise them again unless it
thinks the reply is wrong. Do not pass on the findings that were fixed, or how they
were fixed; checking the new code is its job.

## Review log and declined findings

Right after opening the PR (or after pushing new review rounds to an already-open PR),
post the **review log** as one PR comment, body starting with
`"Independent review log (agent)"`. It lists every round that ran, in order, and under
each round every finding, one line each, with:

- severity (`important` or `nit`);
- file and line in the commit that round reviewed;
- what failed, in a sentence;
- the resolution: **fixed** with the short SHA of the commit that fixed it, or
  **declined** with the reason in a sentence.

A round with no findings says so. A round whose agent failed or returned nothing usable
says so. "All findings fixed" alone is not a log. Comments start no CI run, so this
costs no build. Because the repo merges with merge commits, the SHAs stay valid on
`master`.

If any findings were **declined** during local review, also post them as one PR review
(`event: "COMMENT"`, body starting with `"Independent review (agent)"`) on the pushed
head commit: attach each on-diff finding as an **inline comment** on its line in the
diff (with the rationale for declining in the comment or as a reply on that thread),
list any off-diff declined findings in the review body, and **leave every declined
thread unresolved** for the user to read and resolve.

# Build packets: one per remaining core PR

A build packet is the short brief a build session reads **instead of** exploring the specification, the
skills and the code from scratch. There is one per remaining PR of the core items (roadmap tiers 0, 1 and
1G, `Documents/rms-feature-roadmap.md`). The specification stays the authority: a packet links the
sections and decision numbers a PR implements and does not copy them. Where a packet and its
specification disagree, the specification wins, and the packet is corrected in the same PR.

## How a build session uses one

1. Read the packet for the PR you were given, whole. It is short.
2. Read the specification sections it links (by heading, not the whole file), then the code under
   "Read first", by the ranges given.
3. Build what "Files" lists. `/ship` (`.claude/skills/ship/SKILL.md`) still applies in full; the packet's
   "Review" line says how many rounds its risk asks for.
4. In the same PR: tick the specification's Progress line, and delete the packet (its work is done; the
   index line below goes with it).

**Line ranges drift.** Every range was checked against the commit named on the packet's `Base` line.
Each range is followed by the member it holds; if the file changed since, `grep -n '<member>' <file>`
and read about 60 lines from there. A packet for a later PR of an item names files an earlier PR creates
as "(by <item> PR <n>)": those have no ranges until that PR merges.

## Packet format

File name: `<item>-pr<N>.md` (for example `1.15-pr4.md`, `1.11-pr3a.md`). Under about 120 lines.

```markdown
# <item> PR <N>: <the Progress line's title>

**Spec:** [<spec title>](../specs/<file>.md), Progress line "PR <N>: …"
**Base:** `<short sha>` (<date>)
**Risk, model, effort:** <which `next-steps` rule matches and why> → <model> `<effort>`
**Review:** <rounds per the ship skill's "Rounds and reviewers by risk">; <reviewer models>; `security-review` if on the `xhigh` list
**Size:** <S, M or L, estimated>
**Depends on:** <PRs that must be on `master` first>
**Collides with:** <packets or running work that change the same shared files, and which files>

## Scope
<three to six lines; links to the specification's sections and decision numbers>

## Read first
- `path/File.cs:120-180` (`MemberName`): why. Name the closest existing model for the new code.

## Files
**Create**
- `path/NewFile.cs` (new): what it holds, modelled on `path/Existing.cs`
**Change**
- `path/File.cs:40-75` (`Member`): what changes

## Owner rulings
- <ruling, with its source: the specification's owner-decision section or the wrap-up's dated section>

## Tests
- <test project>: `path/NewTests.cs` (new), modelled on `path/ExistingTests.cs`; the cases to cover

## Migration
<None, or: one, which set (records or accounts), expand-only or not, what the runbook's "Migrations" rules ask of it>

## Split
<only for a large PR, or one mixing risky and routine work: the smaller PRs proposed, each with its model and effort>
```

Rules the format carries (a checker enforced them when the packets were written):

- A path is written from the repository root, in backticks. A file the PR creates is followed by
  `(new)`; one an earlier unmerged PR creates by `(by <item> PR <n>)`. Every other path exists at `Base`.
- A line range (`path:from-to`) is given only for code, never for a Markdown file (link its heading
  instead), and is followed by brackets naming, in backticks, at least one member found inside the range.
- Links to a specification go to a heading (`../specs/<file>.md#<heading>`), never to line numbers.
- Model families and efforts are named as the specifications name them; no model identifiers.

<!-- INDEX -->

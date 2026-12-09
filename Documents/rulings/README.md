# Owner rulings, one file per roadmap item

From 9 December 2026 the owner's rulings are recorded here, one file per roadmap item (`1.15.md`, `1.10N.md`,
`1.3R.md`, ...) and `process.md` for rulings about the process itself (the conductor, CI, tests, docs). The
reason: every build PR used to append to `Documents/core-wrapup-2026-12.md`, so open PRs kept conflicting on that
one file and needed an extra merge-and-CI round. Two PRs about different items now touch different files.

## Where a ruling goes

- **New rulings go only in these files**, never in `Documents/core-wrapup-2026-12.md` (now an index, with its
  earlier sections kept as history).
- A ruling about one roadmap item goes in that item's file, named by its number as the roadmap writes it
  (`1.3R.md`, `1.12.md`). A ruling that spans items goes in the file of the item whose code it changes, with a
  one-line pointer in the other.
- A ruling about how the work is done (conductor runs, CI, tests, review, documentation) goes in `process.md`.
- An item's specification keeps its existing "Owner decisions" text and gains one line pointing at its rulings
  file. Do not move or rewrite the earlier text.
- A file is created by the first ruling that needs it: the PR that records an item's first ruling creates `<item>.md`
  and **never edits the wrap-up index**. The index already lists every core item, the 1G items and the classic
  retirement, with a link to a file that may not exist yet.

## Entry format

Newest entry last. Each entry is:

```markdown
## Owner decisions (D Month, about HH:MM UTC)

Answered by: the owner | no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #NNN (the PR the question came from)

- <one bullet per ruling, with where it was carried out: a spec section, a packet, a file>
```

A ruling that corrects an earlier one says so in its own bullet and links the entry it corrects; the earlier entry
gets a one-line "Corrected: see ..." pointer, and its text is otherwise left as written.

## Files

See the index at the top of `Documents/core-wrapup-2026-12.md`.

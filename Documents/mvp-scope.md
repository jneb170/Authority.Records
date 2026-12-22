# MVP scope: a mostly working RMS first, production later

**Status: approved by the owner (14 December 2026), with 1.14 and the first half of 1.8 in and 1.11 fully deferred;
see "Owner decisions" below and `Documents/rulings/process.md`.** Nothing here changes a specification, a packet or a
ruling. It changes only the order the conductor works in and adds a second progress figure.

## Why

Core (tiers 0, 1 and 1G of `Documents/rms-feature-roadmap.md`) stood at about 42% of its weight on 13 December, with
about 120 build PRs still in packets. Most of what is left is production hardening (CJIS controls, hosting, legal
record duties) and advanced administration, not the everyday records workflow, which is built. Finishing all of it
before the product feels complete would take weeks of the one Opus slot.

The aim of this scope is **a usable, demonstrable RMS in days, not weeks**: an officer can write and submit a report,
a supervisor can review and approve it, records staff can find people, places, vehicles and property, NIBRS goes out,
and arrests, citations and cases work, all in one (React) user interface.

**What it is not:** ready for a live agency's data. Session hardening, sealing and expunction, retention and the
production hosting are deferred, so the MVP is a demo and evaluation system, not a CJIS system.

## Already built (stays as is)

1.1 report approval, 1.2 NIBRS, 1.3 permissions, 1.4 audit, 1.6D PostgreSQL, 1.7, 1.10, 1.15, 1.16, 1.18, 1.19 records
release, 1.21, 1.26 agency settings, 1.27, 1.28; and the parts of 1.5, 1.11, 1.20 and 1.3R built so far.

## In the MVP: finish now

| Item | What is left | PRs (about) | Model |
|---|---|---|---|
| 1.3R PR 3a-2 | role commands (in flight on 13 December) | 1 | Opus xhigh |
| 1.9 vehicles | PR 7 | 1 | per packet |
| 1.25 HTTP API | PR 14 (split in its packet), cleanup B | 2 to 3 | Opus xhigh |
| React citations (`web-citations`) | PR 5, 7, 8 | 3 | per packet |
| Usability backlog, top items (`Documents/backlog-react-usability.md`) | 1 address search, 2 name search, 4 date-time field, 5 unidentified person, 7 warn on drafts, 9 height parser, 10 default state, the quick wins | 5 to 7 | Opus high or Sonnet, by item |
| 1.23 layout, two parts only | PR 3 (fields) and PR 6a (sticky save and mode bar, with the "Viewing / Modify" state) | 2 | Opus high |
| Classic retirement, record work only | B3 relationships (then A4), B4 incident details gaps, B5 picklists and charges (with 1.25 PR 14), B6 citation print, B8 names, B9 name merge, B10 name print, B11 arrest details | 9 | per plan row |
| **Total** | | **about 23 to 26** | |

**Also in (owner, 14 December):** 1.14 search across indices (6 PRs) and the first half of
1.8 attachments (about 4 PRs: upload, view and link on a record). With both, about 33 to 36 PRs.
Since then: 1.14's MVP part is five build PRs (`Documents/rulings/1.14.md`, 15 December), and 1.8's first half is
seven (PRs 2, 8a, 3, 4a, 4b, 5 and 6, 8a a small deploy-script change; on incidents, arrests, citations and cases,
for images and PDFs; `Documents/rulings/1.8.md`, 16 December), so about 35 to 38 PRs.

## Deferred to the production phase

Specs, packets and recorded rulings stay exactly as they are; these items simply wait.

| Item | PRs left | Why it can wait for a demo |
|---|---|---|
| 1.3R role editor (after 3a-2) | 11 | the default roles, the Users screen and 1.3's separation of duties cover a demo; agencies tailoring roles is a go-live need |
| 1.5 sessions and passwords (remainder) | 7 | CJIS hardening (re-authentication, lockout policy, session limits) |
| 1.6 production readiness | 12 | backups, encryption, monitoring for live data |
| 1.6I AWS platform | 7 | built last of all core items, whether or not a pilot agency has signed (owner, 22 December 2026, `Documents/rulings/1.6I.md`; it said "only when a pilot agency signs"); in tier 1G since then; the owner steps come first |
| 1.11 evidence custody (remainder) | 9 | intake and the basics built so far stay; PRs 4 and 5a, dispositions, audits and transfers wait (owner, 14 December) |
| 1.20 sealing and expunction (remainder) | 9 | a legal duty for live records |
| 1.20R retention | 8 | a legal duty for live records |
| 1.12 location index | 10 | the address search fix in the usability list covers the demo need |
| 1.13 organisation index | 6 | businesses and organisations as a master index |
| 1.17 field interviews | 10 | a new module; its stop data slice (six of the ten, after one citation PR) is post-MVP item 4, `Documents/build-packets/1.17-attack-notes.md` |
| 1.23 layout (the rest) | 6 | tablets and phones in the field |
| 1.8 attachments (second half) | 7 | PRs 2b, 3b, 4c, 6b, 7a, 7b, 8b: other file kinds, the orphan sweeper, files on names, locations, property and vehicles, clearing, prints, the filing packet, the release notice, seeded demo files; the first half (upload, view, link on reports and cases) is in the MVP |
| Classic retirement, admin pages | B2 (needs 1.3R), B7, B12 to B16, C2, C3 | admin and Super pages keep working on the classic UI until the production phase |
| 1G | gated | outside parties |
| **Total** | **about 100** (about 103 since 1.8's second half became 7, about 104 since 1.17 became 10), plus the classic admin ports | |

Fable spec attacks on 1.14, 1.17 and 1.8 stay on hold; 1.14's runs when it comes within two Opus slots, if 1.14 is in. (Since run: 1.14's on 15 December, #738; 1.8's on 16 December, `Documents/build-packets/1.8-attack-notes.md`; 1.17's stop data part on 20 December, `Documents/build-packets/1.17-attack-notes.md`.)

## Progress figures

The "Core progress" table in `Documents/core-wrapup-2026-12.md` keeps the full figure (about 42% on 13 December) and
gains an **MVP figure** over the roadmap items in the MVP (the built items above, 0.1, 1.9, 1.25 and `web-citations`;
weight 62): about **96%** today, or about **85%** with 1.14 and 1.8 in (weight 70). The usability items and classic
ports are not roadmap items, so they are reported as a count ("n of about 16 done"), not in the percentage.

## Risks

- **Nothing in the MVP may be used with live agency data.** The demo already runs only seeded data; that stays.
- Deferred security work is not dropped: every recorded ruling about 1.3R, 1.5, 1.11 and 1.20 still binds its builder.
- Classic admin pages stay longer, so the two-UI state lasts longer for administrators.
- Packets for deferred items will go stale; each gets a line-range refresh (and its Fable attack) when it comes back.

## Owner decisions

1. Approve this split (MVP now, the rest as a production phase)?
2. Are 1.14 search across indices and the first half of 1.8 attachments in the MVP?
3. Does 1.11 evidence custody stay fully deferred, or should its next one or two PRs (4, 5a) finish what intake started?
4. Order inside the MVP: the conductor proposes usability items and the 1.23 parts first (they change what every
   screen feels like), then the near-finished items, then the classic record ports.

**Answered 14 December, about 15:04 UTC** (`Documents/rulings/process.md`):

1. Approved.
2. Yes, both are in the MVP.
3. 1.11 stays fully deferred; PRs 4 and 5a wait.
4. As proposed: the usability items and 1.23 PRs 3 and 6a, then 1.9 PR 7, 1.25 PR 14 and cleanup B, `web-citations`
   5, 7 and 8, then 1.14 and the first half of 1.8, then the classic record ports (B3, then A4, B4, B5, B6, B8 to
   B11).

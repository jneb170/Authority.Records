# Finishing the core (tier 1) features: plan and queue (4 December 2026)

The owner set the demo date aside on 4 December. The aim now is to finish the tier 1 features in
`Documents/rms-feature-roadmap.md`. The conductor (`session_01NCKqUhRkRHSNfCwNso6U4M`) runs it.

**How it runs**
- **Sessions:** at most two Opus sessions at once. Sonnet sessions run as many as are needed. No
  Fable sessions: Fable items are queued here for later.
- **One PR per session.** The brief is the next unticked line of the item's spec Progress list, and
  its model and effort follow `.claude/skills/next-steps/SKILL.md`.
- **The rules for every brief** in `Documents/demo-prep-2026-12.md` still apply:
  - push first, then mark ready separately;
  - the conductor merges, one PR at a time;
  - whichever of two PRs merges second regenerates the OpenAPI and Postgres model snapshots, and
    never hand-merges them.
- **Deploys:** the Nightly run stays off. The conductor deploys and resets the demo only when the
  owner asks.

## Running (4 December, 04:36 UTC)

| Item | PR | Model |
|---|---|---|
| 1.28 | Reports PR 8: the React builder | Opus 5.5, `high` |
| 1.21 | Reports PR 9: outside the agency (blotter, public statistics) | Opus 5.5, `xhigh` |
| docs | Spec Progress lists brought up to date (two sessions, below) | Sonnet 5.5, `medium` |

## The Opus queue, in order

Started as an Opus slot frees. Each brief is "the next unticked line of the spec's Progress list".

1. **1.4 PR 4c:** prints, exports, refusals before MediatR, settings and arrests audited. `xhigh`.
2. **1.9 PR 4:** vehicles on reports (`VehicleInvolvement`). `high`. Then PR 5 (API), PR 6 (React)
   and PR 7 (the citation's vehicle, with a backfill, `xhigh`).
3. **1.6D PR 7:** retire the SQL Server provider. The gate, a checkpoint deploy and a reset on
   PostgreSQL, has passed many times since 29 November. `xhigh`. Then PR 8 (close out).
4. **web-citations PR 3b, then 4, then 5:** defendant and snapshot, the rest of the form, charges and
   incidents. `high`, one after another in the same folder. Then PR 7 (issue and delete) and PR 8
   (narratives, print, export), `xhigh` because a citation is a legal document.
5. **web-incidents PR 6:** NIBRS segments on the React incident. `xhigh`. Check what
   `OffensesSection.tsx` already holds first.
6. **1.1:**
   - the React review queue (PR 5b's remainder) and the case page's supplement review (PR 6b),
     both `high`;
   - PR 7, arrest review, `high`;
   - PR 8, reopen on request, `xhigh` if it adds a permission.
7. **1.19 PR 4, 5 and 6:** the records release API, React screens, and pseudonyms in internal prints
   (closes 1.27). `xhigh`.
8. **1.3:** PR 4b's second part, 4c, 5 (scopes), 6 (default roles) and 7 (separation of duties).
   `xhigh`.
9. **1.4 PR 5 and 6:** integrity, retention and alerting; then audit search. `xhigh`. 3.3 PR 9
   waits for PR 5.
10. **3.3 (1.20):** PR 3 to PR 12. `xhigh`.
11. **1.25:** the remaining slices (13, 14), deleting `UpdateArrestDetailsCommand`, and record
    versions becoming required. `xhigh`. Ask the conductor first about overlap with 1.26.
12. **1.21 PR 10:** React screens for the blotter and public statistics, and the documents. After
    PR 9.
13. **Specifications for the tier 1 items with none** (one spec PR each, attacked by a fresh agent):
    - at `xhigh`: 1.3R, 1.5, 1.10N, 1.11, 1.15, 1.6I, 1.6;
    - at `high`: 1.8, 1.12, 1.13, 1.14, 1.17, 1.22, 1.23, 1.24.

## Owner decisions (4 December, 12:00 UTC)

**Public outputs (#487; spec 1.21 Review "PR 9", item 11):**
- **Differencing.** Public area and monthly tables are issued only for periods whose blotters have all closed. A table is never issued for a period still being blottered, so subtracting blotters from it reveals nothing new.
- **Charge names.** The blotter prints a neutral label in place of a charge's catalog description for the offense categories that can reveal family violence or a child (the categories D39 withholds). The label is a per-agency setting with a default.
- **Corrections.** A correction that can be worked out because every other figure is unchanged is accepted as a known limit, and the spec says so.

**Kept as built:** a refused visit to the Logs page is a visible View row, not a hidden AuditRead row (#489).

**Resolved:** the declined review threads on #487, #488, #489 and #490.

**Queued (below):** the public-output fixes, the officer and investigator filter endpoint (#488), and the vehicle-role data step (#490).

## Queued fixes, taken before the next item of the Opus queue

- **Q1, public outputs (Opus 5.5, `xhigh`).** Build the three rulings above in the 1.21 back end, with tests:
  - closed periods only;
  - the neutral charge label, as a setting;
  - the corrections limit written into the spec.

  Then reports PR 10 (the React screens) builds on them.
- **Q2, the builder's officer and investigator filters (Opus 5.5, `xhigh`).** An endpoint that lists the officers and investigators a `reports.officer` holder may filter on, scoped as the rest of 1.21 is, plus the builder's filter on it (spec 1.21 Review "PR 8", item 4). A charge lookup by id, so a saved charge filter shows its name, may go in the same PR.
- **Q3, retired vehicle roles (Opus 5.5, `xhigh`, data step).** A one-time data step that switches off the Stolen and Recovered vehicle-role picklist items that existing agencies hold. They are only switched off, never deleted. The step is idempotent and audited, following `RestrictedJuvenileGrant` (#490).

## Fable, queued for later

- **3.2 legacy import, slice 1** (draft #411, its first slice). 3.2 PR 3 onward (Opus `xhigh`) waits
  for it. After #491 retired SQL Server, #411's migrations must be regenerated once it takes master.

## Sonnet briefs

- **SP1:** bring the Progress lists of `Documents/specs/1.1-report-approval.md`, the 1.3, 1.4,
  1.9, 1.10, 1.18 and 1.19 specs up to date with what has merged. Tick only what the merge log and the
  code show; quote the PR. Spec files only.
- **SP2:** the same for the 1.25 spec (`1.25-http-api-remaining.md`), the 1.2 spec and the `web-*`
  specs. It also owns `Documents/rms-feature-roadmap.md`'s tier 1 table: correct each stale status
  line, and close 1.7 and 1.26 (their "Report" lines).

Both leave `Documents/specs/1.21-reports.md` alone (reports PRs 8 and 9 tick it), and both change no
code.

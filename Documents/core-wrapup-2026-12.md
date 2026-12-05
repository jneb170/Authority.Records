# Finishing the core (tier 1) features: plan and queue (4 December 2026, brought up to date 5 December)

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
- **Conductor runs** are started with the owner's one-line "Run X/Y" shorthand (for example "Run 3/5"):
  new work for X hours, nothing past Y hours. `Documents/conductor-runs.md` has the rules and the modifiers.
- **Deploys:** the Nightly run stays off. The conductor deploys and resets the demo only when the
  owner asks.

## Where it stands (5 December)

From the merge log (#486 to #509, merged 4 and 5 December) and the Progress lists of the specs on `master`.
Nothing from the 4 December "Running" table is still running: reports PR 8 (#488), reports PR 9 (#487) and
the two spec-progress sessions (#484, #485) all merged.

**Queue items done**

| Queue item (4 December) | Status | PRs |
|---|---|---|
| 1. 1.4 PR 4c: prints, exports, refusals, settings, arrests | done | #489 |
| 2. 1.9 PR 4: vehicles on reports | PR 4 done; PR 5 to 7 left | #490 |
| 3. 1.6D PR 7: retire SQL Server | PR 7 done; PR 8 left | #491 |
| 4. web-citations PR 3b | PR 3b done; PR 4, 5, 7, 8 left | #492 |
| 5. web-incidents PR 6: NIBRS segments on the React incident | done; the arrestees, the Texas panels and recording the state's acceptance or deletion stay on the classic page, "a later slice" | #497 (on #494, 1.2 PR 6c) |
| 6. 1.1 | PR 6b (case page supplement review), PR 7 (arrest review, off by default) and PR 8 (reopen on request) done; the spec's Report line is still unticked (see "Owner decisions waiting") | #499, #501, #502 |
| 7. 1.19 PR 4, 5, 6 | done; the spec's Report line is still unticked, and 1.27 is not closed (see below) | #500, #503, #508 |
| 8. 1.3 PR 4b second part, 4c | 4b second part and 4c first part done; 4c second part left | #505, #509 |
| Q1: the 4 December rulings on public outputs | done | #495 |
| Q2: the builder's officer and investigator filters, charge names by id | done | #496 |
| Q3: switch off the retired Stolen and Recovered vehicle roles | done | #498 |

**Also merged since 4 December morning**, not on the queue: the sign-in page's overview (#486), 1.21's
issued file download audited by the output asked for (#506), a test fix for the `traceId` flake (#507),
the owner's decisions and Q1 to Q3 added to this plan (#493), and the "Run X/Y" shorthand (#504).

**Not started** (nothing for it on `master`): queue items 9 to 13 of the 4 December list, and the Fable
item. Their next lines are in the queue below.

**Unchanged:** the Nightly run is off. Whether `master` has been deployed since the owner's deploys
of 4 December is unclear from the merge log.

## Owner decisions (4 December, 12:00 UTC)

**Public outputs (#487; spec 1.21 Review "PR 9", item 11):**
- **Differencing.** Public area and monthly tables are issued only for periods whose blotters have all closed. A table is never issued for a period still being blottered, so subtracting blotters from it reveals nothing new.
- **Charge names.** The blotter prints a neutral label in place of a charge's catalog description for the offense categories that can reveal family violence or a child (the categories D39 withholds). The label is a per-agency setting with a default.
- **Corrections.** A correction that can be worked out because every other figure is unchanged is accepted as a known limit, and the spec says so.

**Kept as built:** a refused visit to the Logs page is a visible View row, not a hidden AuditRead row (#489).

**Resolved:** the declined review threads on #487, #488, #489 and #490.

**Queued (below):** the public-output fixes, the officer and investigator filter endpoint (#488), and the vehicle-role data step (#490).

## Owner decisions waiting (from the PR notes of #495 to #509)

**Policy, from the notes of the PRs that built it:**
- **#508 (1.19 PR 6): 1.27 is not closed.** Its "Done when" also needs the internal screens, the name
  print page, the citation form and the filing packet substituted. The filing packet still carries the
  victim's true name, date of birth, licence, address and phone to the prosecutor; D26 lists it under
  1.27. Decide: does the prosecutor's copy stay as it is, or is it substituted too? Also a known limit:
  where someone else on the record shares the victim's surname (a family-violence suspect), the surname
  alone stays in free text.
- **#509 (1.3 PR 4c first part): who lifts Internal.** With the default roles nobody can lift Internal
  or set an Internal record's access list: it needs `record.restrict` (Supervisor) and
  `restricted.internal` (Command), and Command changes nothing by rule. Add a role that holds both
  (internal affairs) in PR 6, or let the person who applied Internal lift it?
- **#509: a data step for edited roles.** An agency that edited its Command or Supervisor role gets
  neither new permission, and its administrator cannot give them (D37). Should a data step add them, as
  `RestrictedJuvenileGrant` did?
- **#509: two defaults moved from the interim.** `restricted.internal` is held by Command (the interim
  default said nobody; the coverage tests need some role to hold it). `record.restrict` is held by
  Supervisor only (the interim said Admin and Supervisor; review showed it can widen who sees a record).
- **#505 (1.3 PR 4b second part): a timing probe.** On a "not found" answer the refused row is written
  before the answer returns, so a hidden restricted record of the agency refuses a few milliseconds more
  slowly than a number that does not exist. Repeated probes could tell them apart, though each writes a
  Warning row naming the prober. Writing the refused row off the response path would close it; the
  security review scored it 6/10, below its bar. It is recorded in the spec.
- **#502 (1.1 PR 8): is 1.1 done?** Every other line of its Progress list is ticked. The roadmap row and
  the 4 December queue still listed "a dedicated React review queue screen" as remaining, and the spec has
  no line for it (PR 5b counts the home page's queues). Either the home page's queues are enough and the
  Report line is ticked, or a line for the screen is added.
- **#501 (1.1 PR 7), not built, for the owner:** no amendment record with a reason for arrests; the
  Blazor arrest page has no review controls (React only), so with review on its Open answers the server's
  refusal; the arrest list shows no review mark; the arrest print does not mark an open arrest awaiting
  re-approval; no "returned to me" arrest list on home.
- **#499 (1.1 PR 6b), declined:** the reason Return is withheld (`cannotReturnReason`, for an author under
  self-approval) is shown neither on the React case page nor on the Blazor page or the incident review
  slot; adding it would change all three.
- **#503 (1.19 PR 5):** the demo Supervisor role holds `release.prepare` as well as `release.issue`, so a
  visitor can prepare as well as issue. The seed writes an explicit list on that role, so it no longer
  follows later changes to the default list. The records-release module is on for the demo.
- **#498 (Q3):** an agency's renamed Stolen or Recovered item stays on and stays refused; say if renamed
  items should be switched off too. Nothing stops an agency from switching a retired role back on, adding
  one by hand or re-importing an older configuration file; the server refuses the role wherever it is
  used. Refusing it on the picklist writes would be a separate change.
- **#496 (Q2):** should a sharee who holds `reports.officer` but not `reports.build` see officers' names in
  a shared report shown in words? Today they read "2 more values". Also still open from #480: whether
  audit readers without `reports.officer` should see a shared report's officer filter values masked.
- **#495 (public outputs rulings), spec "Still open, for the owner":**
  - ruling 1 does not remove item 11's residue: a closed period's blotters subtracted from its area table
    still give, by area and category, the records the blotter left out, dropped or reduced without a
    place; and whether "closed" should mean issued;
  - the neutral label's categories leave about 90 Texas descriptions that name family violence, a
    protective order or a child;
  - a demographic table's total withheld on a first issue can be read in another table of the same year
    (not a correction, so ruling 3 does not cover it);
  - the FBI's incident-level NIBRS release can be matched against full blotter rows;
  - the refusal discloses values read to decide (an unseen draft exists, the day a dropped report left
    Draft, a clearance link); it needs sign-off as D37's exception did.
- **#506 (1.21 file download audit):** a missing stored file answers not found, as 1.19's copy file does.
  3.3's "file no longer held" state for `Sent` stores will make it an application state; decide then, for
  both downloads. A successful issue's row names the prepared output but does not count it.

**Note:** #495 changes blotter fingerprints, so a blotter prepared before that deploy and not yet
issued is refused at issue and must be prepared again.

## The Opus queue, in order (5 December)

Started as an Opus slot frees (at most two at once). Each brief is "the next unticked line of the spec's
Progress list"; model and effort follow `.claude/skills/next-steps/SKILL.md`.

1. **1.3 PR 4c second part, then 5, 6 and 7** (`Documents/specs/1.3-permissions-remaining.md`). `xhigh`.
   - 4c second part: the unit's default restriction, juvenile-only names (D15), the protection-order mask,
     grants audited, releasing a lock its holder no longer qualifies for, the surfaces still untested, and
     the audit viewer stamping the record on each row (#509's known limits).
   - PR 5: scopes. PR 6: default roles (decide "who lifts Internal" first). PR 7: separation of duties
     and user roles, then the final report.
2. **1.4 PR 5** (integrity, retention and alerting), **then PR 6** (audit search, `/api/v1/audit`, the
   Blazor viewer). `xhigh`. 3.3 PR 9 waits for PR 5.
3. **3.3 (1.20):** PR 3 (candidates, and the register over HTTP) is the next line; PR 3 to PR 12 follow.
   `xhigh`. PR 6 needs 1.3 PR 4b, which is on `master`; PR 9 waits for 1.4 PR 5.
4. **1.25:** the next unticked lines are PR 8 (the deleted-arrests list, which has no route yet), PR 13
   (the relationship graph and the home page's counts and map; 13a is done) and PR 14 (administration no
   other track owns), then deleting `UpdateArrestDetailsCommand` and making record versions required.
   `xhigh`. Ask the conductor first about overlap with 1.26 (PR 14's own note says so).
5. **1.9 PR 5** (the HTTP API), **PR 6** (the React screens), both `high`; **PR 7** (the citation's
   vehicle, with a backfill), `xhigh`. Model and effort as the spec gives them.
6. **1.6D PR 8** (close out: remove the account import and the SQLite handling in `deploy.sh`, finish the
   documents, mark 1.6D done). `xhigh`. After the same gate as PR 7.
7. **web-citations PR 4, then PR 5** (`high`, one after another in the same folder); **then PR 7**
   (issue and delete) and **PR 8** (narratives, print, export), `xhigh` because a citation is a legal
   document.
8. **Reports PR 10:** React screens for the blotter and public statistics, and the documents. It builds on
   PR 9, Q1 and Q2, which are all merged. The spec line names no model and effort: unclear; the
   `next-steps` skill decides (PR 9 and Q1 were `xhigh`, a public release).
9. **Specifications for the tier 1 items with none** (one spec PR each, attacked by a fresh agent), as
   on 4 December and unchanged by anything merged since:
   - at `xhigh`: 1.3R, 1.5, 1.10N, 1.11, 1.15, 1.6I, 1.6;
   - at `high`: 1.8, 1.12, 1.13, 1.14, 1.17, 1.22, 1.23, 1.24.

Also open, with no queue line of their own: **1.1 and 1.19 Report lines** (1.1 waits on the owner's answer
above; 1.19 is unclear: PR 6 is done but 1.27 is not closed), and **1.2** (its PR 6c is merged, #494; what
else its Progress list holds is unclear from this review, so check it before briefing).

## Fable, queued for later

- **3.2 legacy import, slice 1** (draft #411, its first slice). 3.2 PR 3 onward (Opus `xhigh`) waits
  for it. After #491 retired SQL Server, #411's migrations must be regenerated once it takes master.
  Still queued.

## Sonnet briefs: done

SP1 (#484: the 1.1, 1.3, 1.4, 1.9, 1.10 and 1.18 Progress lists) and SP2 (#485: the 1.25, 1.2 and `web-*`
specs, and the roadmap's tier 1 status lines) merged on 4 December. Q1 to Q3 (the section "Queued fixes"
of the 4 December plan) are done: #495, #496, #498.

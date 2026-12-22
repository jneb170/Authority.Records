# Finishing the core (tier 1) features: plan and queue (4 December 2026, brought up to date 6 December)

> **Index of owner rulings.** From 9 December 2026 (about 14:30 UTC) rulings are recorded per roadmap item in
> `Documents/rulings/`, not in this file: new rulings go there, and every section below is kept as history.
> Format and naming: [Documents/rulings/README.md](rulings/README.md).
>
> Every item has a line, whether or not its file exists yet (a file is created by the first ruling that needs it; a link to a
> missing file is expected).
>
> - [1.1.md](rulings/1.1.md): supervisor report review and approval
> - [1.2.md](rulings/1.2.md): NIBRS completion
> - [1.3.md](rulings/1.3.md): permissions model
> - [1.3R.md](rulings/1.3R.md): role editor and unit setup
> - [1.4.md](rulings/1.4.md): complete audit
> - [1.5.md](rulings/1.5.md): session and password hardening
> - [1.6.md](rulings/1.6.md): production readiness
> - [1.6D.md](rulings/1.6D.md): PostgreSQL for production and the demo
> - [1.6I.md](rulings/1.6I.md): AWS platform as code (the hosting decision, D3)
> - [1.7.md](rulings/1.7.md): report prints and general data export
> - [1.8.md](rulings/1.8.md): attachments on any record
> - [1.9.md](rulings/1.9.md): vehicle index
> - [1.10N.md](rulings/1.10N.md): NIBRS property segment
> - [1.11.md](rulings/1.11.md): property and evidence custody
> - [1.12.md](rulings/1.12.md): location index
> - [1.13.md](rulings/1.13.md): organization index
> - [1.14.md](rulings/1.14.md): search across all indices
> - [1.15.md](rulings/1.15.md): Texas NIBRS submission file and tracking
> - [1.16.md](rulings/1.16.md): warrants
> - [1.17.md](rulings/1.17.md): field interviews and field contacts
> - [1.18.md](rulings/1.18.md): protection orders
> - [1.19.md](rulings/1.19.md): records release and redaction
> - [1.20.md](rulings/1.20.md): sealing, nondisclosure and expunction
> - [1.20R.md](rulings/1.20R.md): records retention and scheduled destruction
> - [1.21.md](rulings/1.21.md): standard reports and statistics
> - [1.22.md](rulings/1.22.md): booking record
> - [1.23.md](rulings/1.23.md): field-usable layout on tablets and phones
> - [1.24.md](rulings/1.24.md): administrative modules
> - [1.25.md](rulings/1.25.md): authenticated HTTP API
> - [1.26.md](rulings/1.26.md): agency configuration and setup
> - [1.27.md](rulings/1.27.md): victim pseudonyms on internal records
> - [1.28.md](rulings/1.28.md): custom report builder
> - [1G.0.md](rulings/1G.0.md): the interface engine (and 1G.7, jail booking)
> - [1G.1.md](rulings/1G.1.md): NCIC, TCIC and TLETS
> - [1G.2.md](rulings/1G.2.md): CAD interface
> - [1G.3.md](rulings/1G.3.md): Texas NIBRS certification
> - [1G.4.md](rulings/1G.4.md): criminal history reporting to DPS
> - [1G.5.md](rulings/1G.5.md): crash reports through TxDOT CRIS
> - [1G.6.md](rulings/1G.6.md): electronic filing with the prosecutor
> - [3.11.md](rulings/3.11.md): customization layers (tier 3, so not in the core figures below)
> - [classic-retirement.md](rulings/classic-retirement.md): retiring the classic Blazor pages
> - [process.md](rulings/process.md): the conductor, CI, tests, review and documentation

## Core progress (as of 22 December 2026, `ddc1ff3d`)

**Weighted core progress: about 54%** (all of tiers 0, 1 and 1G; 54.3%, weight 168). Without 1G about 77% (77.0%, weight 112).

**1.6I's move is not progress.** On 22 December the owner moved 1.6I (weight 4, nothing built) from tier 1 to tier 1G
(`rulings/1.6I.md`). The same work counted before the move is 54.3% and 74.3% (weights 168 and 116): the figure without
1G rises 2.7 points because an unbuilt item left its base, and the figure for all core does not move.

**Recount.** The running figures reported after each merge had reached 55.4% and 75.1% at this commit. Counted again from
the specifications' Progress lines they are 54.3% and 74.3%: the running figures added a sixth of 1.13 for
each of its seven PRs, and rounded most steps up. Figures after this one start from the recount.

On 19 December the figures were 46.9% and 63.1% (weights 156 and 116), and on 12 December the range was 37 to 55%; the
assumptions that move them are listed below.

**Method.** Core is tiers 0, 1 and 1G of the roadmap. Each item has a **size weight** (S=1, M=2, L=4, XL=8; the sizes are
the roadmap's, doubling because an L carries about twice an M's build PRs in practice) and a **fraction built**: build PRs
merged over build PRs in total, where total = built + the packets still in `Documents/build-packets/` (a packet file
stays until its PR merges; the spec PR, owner steps and reports are not counted). An item the roadmap marks done or
built is 100%; an item with no spec and no packets is 0%. Weighted % = sum(weight x fraction) / sum(weight).
Out of the denominator: **1.22** (held until a pilot agency commits) and **1.24** (skipped). Excluded as not core:
classic-page retirement and tiers 2 and up.

| Item | Size | Wt | Built/total | Done |
|---|---|---|---|---|
| 0.x #134 step 5 / #211 (parked) | S, S | 1, 1 | 4/5 steps; 0/1 | 80%; 0% |
| 0.1 always-on demo | M | 2 | 5/7 scope bullets | 71% |
| 1.1, 1.4, 1.6D, 1.7, 1.18 | M | 2 each | done | 100% |
| 1.2, 1.3, 1.10, 1.15, 1.16, 1.19, 1.21, 1.26, 1.27, 1.28 | L | 4 each | done (1.3 since PR 7) | 100% |
| 1.9 vehicles | L | 4 | 7/7 | 100% |
| 1.25 HTTP API | L | 4 | built | 100% |
| React citations (`web-citations`) | M | 2 | 8/8 | 100% |
| 1.5 session and passwords | M | 2 | 4/11 | 36% |
| 1.20 sealing and expunction | L | 4 | 3.75/12 (PR 4 without 4d) | 31% |
| 1.11 evidence custody | XL | 8 | 9.5/13 (half of PR 5a) | 73% |
| 1.3R roles and units | L | 4 | 3/14 | 21% |
| 1.6 production readiness | L | 4 | 2/12 | 17% |
| 1.8 attachments | L | 4 | 11/14 (Progress lines) | 79% |
| 1.12 location index | L | 4 | 0/10 | 0% |
| 1.13 organization index | L | 4 | built | 100% |
| 1.14 search across indices | L | 4 | 8/8 | 100% |
| 1.17 field interviews | L | 4 | 6/10 (Progress lines) | 60% |
| 1.20R retention | L | 4 | 0/8 | 0% |
| 1.23 field-usable layout | M | 2 | 5/9 | 56% |
| 1G.1, 1G.3, 1G.4, 1G.5 | XL | 8 each | not built (gated) | 0% |
| 1G.2, 1G.6 | L | 4 each | not built (gated) | 0% |
| 1G.0 interface engine (added on 21 December) | XL | 8 | 8/13 | 62% |
| 1G.7 jail booking (added on 21 December) | L | 4 | not built (gated) | 0% |
| 1.6I AWS platform (in tier 1G since 22 December; built last) | L | 4 | 0/7 | 0% |
| **Total** | | 168 | | **54.3%** (77.0% without 1G, weight 112) |

**New base from 21 December.** The owner added 1G.0 and 1G.7 to tier 1G on 20 December (`rulings/1G.0.md`), so the
all-core weight is 168, not 156 (the weights are the attack's question 8, taken as recommended unless the owner says
otherwise). A figure on the old base is multiplied by 156 / 168: the 19 December 46.9% is about 43.5% on the new base.
**From 22 December** the weight without 1G is 112, not 116 (1.6I's move): an older figure without 1G is multiplied by
116 / 112. A 1G.0 PR is 8 / 13 / 168 = +0.37 of a point; 1G.7 stays at 0% until a
jail system accepts its messages, as the other gated items do. Use 168 in the update rule below.

**Update rule (one minute per merge).** When a build PR merges: add 1 to that item's "built" (the packet is deleted
in the same PR, so `ls Documents/build-packets/<item>-pr*.md` gives the remaining count; total stays the same unless a
PR is split or added). Raise the total by `weight x 1 / total` (that item's weight over its total, as percent of 168,
and of 112 without 1G) and change the date and the figure. For example a 1.11 PR: 8 / 13 / 168 = +0.37 point; a 1.12 PR: 4 / 10 / 168 = +0.24.
When an item finishes it becomes 100%; when a split or new PR changes a total, redo that row. Recount the packet
files against the table every ten merges or so.

**Assumptions that move the figure most.**
- 1G (56 of 168 weight, of which only 1G.0 has anything built): the largest swing. Leaving 1G out gives about 77%.
- Size weights (these two figures are the 12 December ones, not recomputed): S/M/L/XL = 1/2/3/5 gives 43%; weighting by PR count instead of size gives 37%.
- A built PR is one unit whatever its size: an early 1.11 PR (picklists) counts the same as a late one (disposition).
  Packets are not equal; 1.11 PR 3b was larger than most. This tends to overstate early progress by a few points.
- Splits: 1.3R, 1.5, 1.11 and 1.23 are counted by packet, not by the spec's own item count; 1.5 and 1.23 are M but carry 11 and 9 PRs.
  1.8 is counted by its specification's Progress lines, because a part-built packet (PR 2, PR 3, PR 4) stays until its second half merges.
- `web-citations` is not a roadmap ID (a React screens item the conductor tracks).
- Not counted as progress: owner steps (1.6, 1.6I), the AWS bill report, and anything with no spec yet.

The owner set the demo date aside on 4 December. The aim now is to finish the tier 1 features in
`Documents/rms-feature-roadmap.md`. The conductor (`session_01NCKqUhRkRHSNfCwNso6U4M`) runs it.

**How it runs**
- **Sessions:** at most three Opus sessions at once, on the owner's word of 6 December (it was two
  until then; `Documents/conductor-runs.md` still says two). Sonnet sessions run as many as are needed.
  No Fable sessions: Fable items are queued here for later.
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

## Where it stands (6 December)

From the merge log (#512 to #518, merged 5 and 6 December) and the Progress lists of the specs on `master`.
Open on GitHub: #519 (draft, 1.3 PR 5 second part) and #411 (draft, legacy import slice 1). Whether other
sessions are running without a PR yet is unclear from GitHub; the conductor's brief of 6 December says
1.4 PR 5b and web-citations PR 4 are in work.

| Item | Done | PRs |
|---|---|---|
| 1.3 PR 4c, in four parts | first part (restrictions applied by a person, access lists, audit-viewer redaction); second part (lock release, grants audited, protection-order mask, the remaining surfaces); third part (a unit's default restriction, the record stamped on each audit row); fourth part (juvenile-only names hidden from the name index, D15) | #509, #512, #513, #516 |
| 1.3 PR 5, first part | role grants carry a scope; reads narrowed by it. PR 5 is now three parts; the second is in draft | #518 (draft #519) |
| 1.4 PR 5a | row MACs, hash chains with heads in the accounts database, epochs and the verifier. PR 5 is now split into 5a to 5e | #517 |
| 1.9 PR 5 | the vehicle index over HTTP (`/api/v1/vehicles`, `/api/v1/incidents/{id}/vehicles`) | #515 |
| 3.3 PR 3 | court order candidates, set-asides, and the register over HTTP. PR 3b (the person's other records that cannot be scope lines) is a new unticked line | #514 |

**Also merged:** #511, the 5 December update of this plan. Nothing beyond #511 and #512 to #518 had merged as of
this review.

**Unchanged:** the Nightly run is off. Whether `master` has been deployed since 4 December is unclear
from the merge log.

## Where it stands (5 December)

From the merge log (#486 to #509, merged 4 and 5 December) and the Progress lists of the specs on `master`.
Nothing from the 4 December "Running" table is still running: reports PR 8 (#488), reports PR 9 (#487) and
the two spec-progress sessions (#484, #485) all merged.

**Queue items done**

| Queue item (4 December) | Status | PRs |
|---|---|---|
| 1. 1.4 PR 4c: prints, exports, refusals, settings, arrests | done | #489 |
| 2. 1.9 PR 4: vehicles on reports | PR 4 done; PR 5 to 7 left | #490 |
| 3. 1.6D PR 7: retire SQL Server | PR 7 done; PR 8 done later (1.6D closed) | #491, #591 |
| 4. web-citations PR 3b | PR 3b done; PR 4, 5, 7, 8 left | #492 |
| 5. web-incidents PR 6: NIBRS segments on the React incident | done; the arrestees, the Texas panels and recording the state's acceptance or deletion stay on the classic page, "a later slice" | #497 (on #494, 1.2 PR 6c) |
| 6. 1.1 | PR 6b (case page supplement review), PR 7 (arrest review, off by default) and PR 8 (reopen on request) done; the spec's Report line is still unticked (see "Owner decisions waiting") | #499, #501, #502 |
| 7. 1.19 PR 4, 5, 6 | done; the spec's Report line is ticked with 1.27 PR 3 (#579), which closes 1.27 | #500, #503, #508 |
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

## Owner decisions (6 December, about 15:05 UTC)

The owner accepted all the conductor's recommendations.

- **Who lifts Internal, and who sets or clears a unit's Internal default (#509, #513):** whoever applied it, plus anyone holding both `record.restrict` and `restricted.internal`. Ruled at 15:36 UTC: PR 6 adds an Internal Affairs default role holding both `record.restrict` and `restricted.internal`. This replaces "Command gets both"; Command keeps `restricted.internal` and gets no `record.restrict`. Done in 1.3 PR 6.
- **Edited roles (#509):** a data step grants the new permissions to agencies' edited Command and Supervisor roles, in 1.3 PR 6. Done (`EditedRoleDefaultsGrant`).
- **Role defaults (#509):** `record.restrict` for Supervisor only, `restricted.internal` for Command. Kept.
- **Stray contributor grants (#512, #513):** cleared in the next 1.3 PR, as a start-up data step through the application's context (runbook migration rule 7). Done in 1.3 PR 6 (`StrayContributorGrantCleanup`).
- **`OrganizationScope` back to `AgencyWide` (#518):** needs `admin.roles` as well, in 1.3 PR 5 third part.
- **A restricted case's unit (ruled at 15:41 UTC):** a restricted case stays covered by its incident's unit for now. Coverage by the case's assigned unit is a queued 1.3 follow-up, bundled with decision 6c (the juvenile duplicate checks: warrant and order checks on a new name that look past D15).
- **Juvenile-only names (#516):** (a) orders and warrants show their people alike: kept. (b) "Not found" telling that a name is hidden: accepted. (c) Warrant and order checks on a new name look past D15: queued as a follow-up.
- **Restricted-record timing probe (#505):** fix later by writing the refusal row after the response. Done: the 1.4 spec's Progress list, "Follow-up: the restricted-record timing probe".
- **3.3 (#514):** Q9 (candidates audited as a View of the order): kept. Q10 (a confirmer may confirm a deleted record): kept. Q11 (no default role can finish an order reaching another person's sensitive or internal record): settled in 1.3 PR 6 by giving the records role what it needs. Done: the records supervisor role holds the court-order permissions with `restricted.sensitive` and `restricted.internal`. `OtherPersonsRecordNote`: kept.
- **Vehicles (#515):** (a) and (c), another agency's removed plate confirmed by a refused reason and a different 422: fix with one generic refusal. (d) `/vehicles/{id}/reports` answering `[]` for an unreadable type: answer "withheld". (b) name ids without `name.read`: kept. (a), (c) and (d) are queued as one follow-up.
- **Audit (#517):** a replaced records database counts as an epoch: kept. The first-start legacy step at about 1 ms a row: batched before a real agency's data is loaded, in 1.4 PR 5d. One known break stops `VerificationPassed` until 5e: accepted. Someone holding both databases can hide changes: accepted until 1.6I.
- **1.27 (#508):** keep the true name on the citation and in the prosecutor packet; internal screens and the name print use pseudonyms. Queued.
- **1.1 is done (#502):** the home-page queues suffice. The Report line of its spec is ticked.
- **Arrest amendments (#501):** require a reason, as incident amendments do; no Blazor controls (React only). Done (#576).
- **A returned report's reason (#499):** shown to its author. Done with the arrest amendments (#576).
- **Refused Change commands (#500):** name their record in the audit row. Done (#583).
- **Retired vehicle roles (#498):** renamed or re-activated ones are left as they are unless an agency asks.
- **NIBRS DE 7 (#497):** defaults to Completed. Done (decision 17). **Officer names (#496):** shown to a sharee. Done (decision 17). **Records release (#503):** on for the demo, with Supervisors preparing and issuing: fine, and already so.
- **Deploy:** master, with no demo reset, once #519 merges.

## Owner decisions (6 December, about 15:10 UTC)

The owner accepted the conductor's recommendations on the five public-output points (#495) and on the review-thread digest.

**Public outputs (#495; spec 1.21, "Owner's rulings (6 December 2026)"):**
- **Differencing.** The area table leaves out every record the blotter would not place, and is labelled as counting incidents shown by place. The offense totals still come from the offenses table, which matches the NIBRS submission. "Closed" keeps meaning the blotter's day has ended.
- **Charge names.** The blotter prints every charge by its NIBRS offense name instead of the catalog description, as a per-agency setting with that as the default. The neutral label stays for the labelled categories. 370 (pornography) joins the sensitive list by default, so its rows print no place.
- **A total across tables.** Shared totals are suppressed together across a year's tables.
- **Incident-level NIBRS data.** Accepted as a known limit, stated in the agency's release documentation and in the spec.
- **What the refusal discloses.** Signed off, with one change: for a record the preparer cannot open, the refusal says only that a record in the period is not finished yet. It does not say what kind of record, or that one left Draft today.

**Review-thread digest:**
- The docs or nit threads are resolved as declined; the conductor has done this.
- An Opus `high` session triages the 22 correctness and 14 test-gap threads on #492 to #518: it fixes the cheap, real ones in one PR and resolves the rest with a one-line reason. Queued.
- The security or privacy and the legal or policy threads are resolved as the PRs that address them merge.

**Findings added to queued work:**
- **#509:** a record's access list must not override Sealed. A hard requirement of 3.3 PR 7 (seal to the custodian).
- **#508:** a shared surname in free text, plus written-out dates of birth and address variants, go into the 1.27 pseudonym follow-up.
- **#514:** the D12 juvenile warning skipped when an Obliterate or Retain note is present is fixed in 3.3 PR 3b.

**Kept:** #512's fail-closed protection-order save.

## Owner decisions (6 December, 17:00 UTC)

The owner answered "All as recommended" on the open questions of specs 1.5 and 1.4 and web-citations.

- **1.5** (`Documents/specs/1.5-session-and-password-hardening.md`, "Owner decisions"): unlock keeps the session id and the 12-hour limit counts from sign-in; the session ends at the absolute limit, with warnings at 15 and 5 minutes; signing in acknowledges the logon notice, with a Checkbox mode for a CSA that asks.
- **1.5, passwords:** IA-5 f is read as an annual change (default and maximum 365 days); the Pwned Passwords range API is off by default; the minimum length defaults to 12.
- **1.5, sessions:** a privileged change needs a sign-in within 15 minutes by default (0 allowed); demo visitors see the idle lock and unlock with "Continue"; in-car terminals are not exempt. Ask Texas DPS about the terminated-session, privileged-window and in-car points.
- **1.5, rollout and size:** PR 2's deploy signs everyone out once, and rolling back past PR 5 needs the snapshot. 1.5 is re-sized from S to M in the roadmap.
- **1.4:** failed sign-ins keep the user-name token, not a count (PR 5b). PR 6's identifier lookup is rate-limited and every lookup is audited, with the limit a per-agency setting with a strict default.
- **web-citations:** the violation flags show to every agency as neutral driving facts; each state's printed form chooses which boxes to print. A follow-up adds a description slot (`aria-describedby`) to the shared `CheckboxField`.
- **Sonnet items (17:05 UTC):** they may run as freely as the queue allows, whatever their tier, as long as they do not noticeably slow the Opus work (`Documents/conductor-runs.md`, `lean` rule 1).

## Owner decisions (6 December, evidence custody)

The owner answered "All as recommended" on the ten open questions of spec 1.11 (`Documents/specs/1.11-evidence-custody.md`, "Owner decisions"): keeping an item and disposing of one need a second person; both the case officer and the prosecutor sign off by default, and a destruction needs a witness; loosening an evidence control waits 30 days; the demo Supervisor also gets `evidence.custody`; the Records role is custodian until 1.3 PR 6; an expunction order deals with the physical evidence first and overrides a statutory floor only where it expressly directs it (ask the agency's legal adviser before 3.3 PR 4); a stolen item goes back to its owner with the prosecutor's sign-off, and in Texas a court order where ownership is contested or it came from a pawnshop; labels are 4 × 2 in, Code 128. 1.11 is re-sized from L to XL (13 build PRs). The roadmap and the dependency plan state XL; the schedule's unit numbers in the dependency plan are not recomputed.

## Owner decisions (6 December, 19:27 UTC)

The owner answered "As recommended" (13:27 CST) on the open questions of #542 (1.4 PR 5c) and #530 (1.3 PR 5 third part).

- **1.4 PR 5c (#542)** (`Documents/specs/1.4-complete-audit.md`, "Owner decisions"):
  - an agency's edited Admin role gets `audit.manage` through an `EditedRoleGrant`-style data step, in a follow-up PR after
    5c, of its own (never with another 1.4 PR; Opus 5.5 `xhigh`);
  - PR 5d wires `AuditRecordReferenceReads` into `AuditBehavior` (or a small PR right after 5d);
  - the shared `records:` chain's Integrity rows stay as built (shown to every agency's audit managers in the jurisdiction),
    and PR 5e decides whether agency readers get only a status;
  - PR 6 adds an "Audit settings" section to the integrity panel, and `GET` and `PUT /api/v1/audit/settings` over the same
    requests.
- **1.3 PR 5 third part (#530):**
  - Officer, Investigator, and an agency's edited Supervisor, Admin and Records roles cannot move records until 1.3 PR 6's
    data step grants `records.route`. Accepted: it fails closed. Done: 1.3 PR 6's `EditedRoleDefaultsGrant` gives it to edited
    Supervisor, Admin and Records roles that hold `records.write` (Officer and Investigator: see the 1.3 spec, "As built (PR 6)").
  - `records.read` and `records.export` stay agency-wide only.

## Owner decisions (6 December, 20:30 UTC)

The owner answered "All as recommended" on the seven open questions of spec 1.10N (`Documents/specs/1.10N-nibrs-property-segment.md`, "Owner decisions"), and on two points of the core wrap-up.

- **1.10N:** re-sized from M to L (seven build PRs; the schedule's unit numbers are not recomputed). All-attempted property offenses with nothing recorded report None without asking, and Unknown is an override. Unfounded offenses (DE 7 U) count as completed for the property rules until DPS says otherwise.
- **1.10N, drugs and DPS:** past three drug types, the two reported first come from the `NibrsDrugPriority` agency setting (default by state; Texas ranks P third for fentanyl) plus the clerk's per-incident choice. The DPS readings (T2 blank on a drug-only Segment 8, T-847 read as T-825, X for three drug types in four entries) are built as read, and DPS is asked together with the unfounded question before 1G.3. The projection version stays 1, with a pinned test proving unchanged bytes. For descriptions whose value the FBI fixes, the FBI value is reported with a warning.
- **1.10N PR 2b (#606), 8 December:** both as recommended. Two drug types in four entries report two drug entries plus X, like three types in four entries, and DPS is asked to confirm it with the other 1.10N questions before 1G.3; the two entries reported first are written in code order.
- **1.10N PR 3 (#607), 8 December:** all four as recommended. The re-check gets its React work-queue button in 1.10N PR 7 and is API-only until then (the deploy notes say to run it); an agency-wide re-check stays in one outbox delivery until it moves to a queue with a worker before 1.15 sends files in bulk (added to 1.15's plan); it reaches what the caller's work queue reaches, run by an admin or records supervisor after a deploy; the fingerprint and acceptance recording need `property.read` when the report draws on property items.
- **1.10N PR 4a (#611), 8 December:** all three as recommended (relayed by the conductor). 4a merged, and 4d (the demo data) lands before the next deploy, which only the owner starts while the Nightly workflow is off; the five readings (a blank DE 7, 382 with no 35A whatever DE 7, a recovered 38 against the stolen vehicles, 072 with no lookup, one finding per blank value) stay as built and go to DPS with the other 1.10N questions; the round-3 fixes merged without another review.
- **1.10N PR 4b (#613) and PR 4c (#614), 8 December (about 17:45 CST):** all as recommended (relayed by the conductor). Error 392 follows the FBI's exception text (at least one offense not 35A), with the spec's row and D10 worded to it; the warnings left out as noise stay left out (1304 to 1306 on a description 390 rejects, 1314 beside Seized or Recovered property, 1318 on 88 Pending Inventory); RMS-019 stays counted past the linked records' restrictions (D12), its message giving no count; both PRs' round-3 fixes stand without another review.
- **1.10N PR 4d (#615), 9 December (about 01:00 UTC, 19:00 CST on 8 December):** all as recommended (relayed by the conductor). The roadmap's done test is built as a small PR (4e) before PR 5; a demo database that is not reset keeps 074 on the burglary and the shoplifting until its next reset, which, with the Nightly workflow off, is the owner's next deploy and demo reset; #615's fixes after the round limit (the `PseudonymRecordTextTests` fix for its random record number among them) stand without another review.
- **2.2 (#543):** the open-locks time stays "Last active" (no first-taken column). The remaining record types (locations, narratives, property, vehicles, protection orders, warrants) follow in a Sonnet follow-up PR.
- **2.6 (#545):** approval is not a checklist item (the review panel owns it). The incident `ReadinessPanel` moved onto the shared `ReadinessChecklist` in a follow-up.

## Owner decisions (6 December, 15:45 CST): 1.21 Q2 (#544)

The owner answered "As recommended" on the four questions #544 raised (spec 1.21, "Q2's questions, answered"):
- **Arrest tables:** confirmed. They treat the year's apprehension total as known (the arrests table prints it), and a
  line that would give a figure back prints every figure as "withheld".
- **The blotter in force:** confirmed. For a day whose blotter was issued, the last issued blotter decides whether the
  area table counts an incident.
- **370 and stored lists:** no data step. An agency with a stored `PublicSensitiveOffensesExtra` keeps it; the release
  documentation tells it to add 370 itself.
- **Small lines in public statistics:** a follow-up (below), before reports PR 10. Done (#561).

## Queued from the 6 December decisions

- **1.4 PR 5c follow-up:** `audit.manage` for each edited Admin role, through an owner-approved data step (above). Opus 5.5
  `xhigh`, a PR of its own. Done: a one-time start-up step, `EditedAdminAuditManageGrant` (the spec's Progress list).

- **1.3 PR 5 third part:** `admin.roles` for changing `OrganizationScope` back to `AgencyWide`.
- **1.3 PR 6 (default roles):** the Internal lift rule, an Internal Affairs default role holding both `record.restrict` and `restricted.internal` (Command keeps only `restricted.internal`), the data step for edited Command and Supervisor roles, and the records role holding what court orders need (3.3 Q11). Done (the 1.3 spec's Progress list, "As built (PR 6)").
- **Next 1.3 PR:** the start-up data step clearing the stray contributor grants (it did not fit 1.3 PR 5's third part). Done, in 1.3 PR 6.
- **1.3 follow-up, with decision 6c (#516):** a restricted case covered by its assigned unit as well as its incident's (the ruling of 15:41 UTC), bundled with the warrant and order checks on a new name that look past D15. Done: the 1.3 spec's Progress list and "As built (follow-up: a case's assigned unit and decision 6c)", with the owner's two rulings on #572's questions (7 December, about 12:15 UTC).
- **3.3 PR 3b:** the D12 juvenile warning is no longer skipped when an Obliterate or Retain note is present (#514). Done: the line's adviser's instruction has a field of its own (the 3.3 spec's Progress list, PR 3b).
- **3.3 PR 7:** a record's access list must not override Sealed (#509, a hard requirement).
- **1.4 PR 5d:** batch the first-start legacy step before a real agency's data is loaded.
- **Follow-ups, Opus `xhigh`:**
  - warrant and order checks on a new name look past D15 (#516): done, with the 1.3 follow-up above;
  - ~~the restricted-record timing probe: write the refusal row after the response (#505).~~ Done: the "not found" row
    saves a pending check and the refused row is written after the answer, from a durable queue (the 1.4 spec's Progress
    list);
  - vehicles (#515): one generic refusal for another agency's removed plate (a, c), and "withheld" from `/vehicles/{id}/reports` for an unreadable type (d);
  - 1.27: the true name stays on the citation and in the prosecutor packet, internal screens and the name print use pseudonyms (#508);
  - ~~refused Change commands name their record in the audit row (#500);~~ Done (#583).
  - ~~1.4: the audit viewer resolves `ReleaseCopy` and `VictimPseudonym` rows written before #583 (no incident in their payload) to their incident when the log is read, as it does a filing's; no migration (decided 7 December, about 18:30 UTC).~~ Done: the viewers work out a copy's and a pseudonym's incident when the log is read, for the withholding and the text search (the 1.4 spec's Progress list);
  - 1.27 pseudonyms also cover a shared surname in free text, written-out dates of birth and address variants (#508);
  - ~~1.27: give the saves that carry no version (NIBRS victim and offender segments; a vehicle's, property's or person's entry on a report) the incident's version through the API contracts and both front ends, so a form loaded while a pseudonym was in force is refused after its withdrawal (#579; decided 7 December, about 15:30 UTC), Opus `xhigh`, queued;~~ Done: the 1.19 spec's Progress list, "1.27 follow-up".
  - ~~1.21: small lines in public statistics, before reports PR 10 (#544): a line whose total is under the minimum is checked
    as a reader would check it, and the reader model covers one who replays the suppression's choices.~~ Done (#561).
- **Follow-ups, Opus `high`:** an Opus `high` session triages the 22 correctness and 14 test-gap review threads on #492 to #518 (cheap, real ones fixed in one PR, the rest resolved with a one-line reason); ~~arrest amendments with a reason, React only (#501), and a returned report's reason shown to its author (#499).~~ Done (#576).
- **Follow-ups, unrated:** ~~NIBRS DE 7 defaults to Completed (#497); a sharee sees officer names (#496).~~ Done together
  (decision 17), Opus 5.5 `xhigh`:
  - DE 7: a new offense on the React card starts as Completed, from a default the server's code lists carry
    (`NibrsCodeList.Default`), as the classic page already did. No save fills it in and no record changes (spec 1.2's
    Progress list).
  - Officer names: `GET /reports/officers` and `/reports/investigators` take `keys`, a saved filter's values; with them
    they name only those values and need no `reports.build`, so a sharee holding `reports.officer` and the list's source
    reads sees the names in a report shown in words. Every other rule stands (spec 1.21's Progress list and Review "Q2").
  - Records release for the demo (#503): already so on `master`, nothing changed. The Records release module is on for
    the demo agency (`DemoModules.WithoutScreens` is empty and no `Demo:DisabledModules` is set), and the seed gives
    the demo's Supervisor role `release.prepare` and `release.issue` (`DemoRelease.SupervisorGains`), which
    `DemoReleaseTests` checks.

## Owner decisions (6 December, #549)

- 1.9 follow-up (#549): a reason repeating another agency's removed plate is taken like any number the vehicle never had, not refused, since any refusal would confirm the plate; the cost (the number may appear in the jurisdiction-wide audit trail) is accepted.

## Owner decisions (6 December, 22:20 UTC)

- **1.15 (NIBRS submission, spec questions 1 to 8):** all as recommended. `nibrs.submit` is agency-wide only and held by Records only; `NibrsHoldReportsWithErrors` defaults to Yes; the manual channel only, with a DPS web service left to 1G.3; the open file readings are built as read and DPS is asked in one message with 1.10N's and 1.2's questions before 1G.3; Segments 8 and 9 follow the incident's action, and a change to a standalone Segment 9 is held until DPS says how; `NibrsSubmissionDueDay` defaults to the 15th (a target, not a deadline; confirm with DPS); 1.15 stays size L (seven build PRs); accepted reports of the current and previous year are re-evaluated live at each preparation. Recorded in the spec's "Owner decisions (6 December 2026)".

## Owner decisions (7 December, about 02:30 UTC)

The owner answered "All as recommended" on 7 December (about 20:30 CST on 6 December). Recorded in each spec's "Owner decisions (7 December 2026)".

- **1.27 (#558's questions, in the 1.19 spec):** the true name stays on the arrest's and protection order's own screens and the name's own page and search; the incident's lists show the pseudonym. Screens substitute for every basis, family violence included. Only `records.pseudonym` sees the true name. Screens keep the incident's and a property's location (prints withhold it). The name print withholds a protected victim from everyone and says "Name withheld" to a non-holder. No extra review round on #558's round-3 fixes.
- **1.3R (questions 1 to 11):** all as recommended; re-sized from M to L.
- **1.14 (questions 1 to 8):** all as recommended; re-sized from M to L. Question 1: protected pseudonym victims are left out of a non-holder's box, Names search and list; the name's own page keeps the true name (1.27 ruling).
- **#512 review thread (4813186278):** lock releases when sight is lost (narratives, reassigned cases, ended tasks and assignments, lost `restricted.*` permissions, lapsed locks) stay undone: a known limit (availability only), to revisit with 1.20. Noted in the 1.3 spec's known limits.
- **Declined, accepted as declined:** #557's declined nits and #553's finding 23. Dependabot #540 merged.

## Owner decisions (7 December, about 03:40 UTC)

The owner answered "All as recommended" on 7 December (about 21:40 CST on 6 December).

- **A. 1.8 (questions 1 to 14, `Documents/specs/1.8-attachments.md`):** all as recommended; re-sized from M to L. The partly declined finding 18 (no separate pre-check request before reading an upload's body) is accepted.
- **B. 1.21 (`Documents/specs/1.21-reports.md`):** a follow-up is approved before reports PR 10, Opus `xhigh`: when the next-smallest complement fails the replaying-reader check, try a larger complement (one that stays at or above the minimum), and withhold the whole line only if that also fails; the check covers the second choice too. Queued after #561's small-lines follow-up. Built by #571, which found that a larger complement can only print where the first choice fails for more than one value of each "fewer than" figure (#561's example [176, 254, 1, 5] stays withheld whole); its PR notes carry an owner question.

## Owner decisions (7 December, about 12:15 UTC)

The owner answered "All as recommended" on 7 December (about 06:15 CST).

- **A. 1.27 (#569's questions, `Documents/specs/1.19-records-release.md`, "Owner decisions"):** audit rows tied to an incident with a pseudonym in force are withheld from readers without `records.pseudonym` and left out of the audit text search (1.27 PR 3, Opus `xhigh`); vehicle and location index pages keep the true name on person links; PR 3 also bumps the record's version when a pseudonym is withdrawn and adds a protected victim's date of birth to the release copy's mandatory spans.
- **B. 1.21 (#571):** kept as built; the ruled next-smallest complement is not replaced by "the first figure at or above the larger bound".
- **C. 1.17 (questions 1 to 12, `Documents/specs/1.17-field-interviews.md`):** all as recommended; the partly declined attack findings 13 and 18 accepted; re-sized from M to L.
- **D. #576 (arrest amendments, `Documents/specs/1.1-report-approval.md`):** amendment reasons are not screened for victim pseudonyms here (left to the 1.27 free-text follow-up); the Blazor arrest page's Modify showing the server's refusal on an approved arrest is accepted.
- **E. 1.5 (#574's question, PR 7b):** enrolling an authenticator does not count as re-authentication for the privileged-function window, or resetting an authenticator asks for the password first; PR 7b decides which and builds it.
- **#572's questions:** a case's assigned unit covers the case, not its incident; a unit-only supervisor may not assign the case or its tasks to themselves, fixed in #572 itself. Done in #572: recorded in the 1.3 spec's Progress list and "As built (follow-up: a case's assigned unit and decision 6c)".
- **#573:** findings 13 and 18 accepted.

## Owner decisions (7 December, about 13:05 UTC)

The owner answered "All as recommended" on 7 December (about 07:05 CST).

- **A. 1.12 (questions 1 to 9, `Documents/specs/1.12-location-index.md`):** all as recommended; re-sized from M to L; the roadmap's sentence about beat or district read scope now says it is built on request only.
- **B. #572's optional question (1.3, `Documents/specs/1.3-permissions-remaining.md`):** a unit-only supervisor whom a colleague assigns a task sees the incident through that grant and may then name themselves while it lasts; kept as built, no further refusal.

## Owner decisions (7 December, about 15:30 UTC)

The owner answered "All as recommended" on 7 December (about 09:30 CST) on #579's (1.27 PR 3's) two questions, recorded in `Documents/specs/1.19-records-release.md` ("Owner decisions (7 December 2026, about 15:30 UTC)"): saves that carry no version (NIBRS victim and offender segments; a vehicle's, property's or person's entry on a report) stay unrefused after a pseudonym withdrawal until the queued follow-up gives them the incident's version; release copies withhold dates of birth for every protected person, kept.

## Owner decisions (7 December, about 18:30 UTC)

The owner answered "All as recommended" on 7 December (12:30 CST) on #583's questions and #582's question 1, recorded in `Documents/specs/1.4-complete-audit.md` ("Owner decisions (6 December 2026)", last entry): a refused release request's log names the incidents the request named and neither row names the requester, and a refused change writes no `RestrictedRecordRefused` row and keeps its timing (any change is decided with #505), kept; #582's known limits are accepted (the deferred decision reads the restriction, grants and access lists when the drain runs, normally 2 to 8 s after the attempt, and a check is lost with its "not found" row if the audit store refuses that row). Queued, and since done (the 1.4 spec's Progress list): the audit viewer resolves `ReleaseCopy` and `VictimPseudonym` rows written before #583 to their incident when the log is read, Opus `xhigh`.

## Owner decisions (7 December, about 19:00 UTC)

The owner answered "All as recommended" on 7 December (13:00 CST) on #584's (decision 17's) two questions, recorded in `Documents/specs/1.21-reports.md` and `Documents/specs/1.2-nibrs-completion.md` (Progress lists): the officer and investigator name lookup's keys stay untied to a saved report (a reader with `reports.officer` and `citation.read` but not `reports.build` can learn a badge-only officer's label on a citation they may open, as "Citations by officer" already shows), and "Add from charges" still adds offenses with DE 7 blank, the Completed default applying only where the officer sees the field. Both kept as built.

## Owner decisions (7 December, about 19:40 UTC)

The owner answered "As recommended" on 7 December (13:40 CST) on #588's question, recorded in `Documents/specs/1.19-records-release.md` ("Owner decisions (7 December 2026, about 19:40 UTC)"): the versionless-save check reads the incident's version when the save is read, not in the save's own write, so a pseudonym withdrawal committed in that same instant is not caught; accepted as a known limit, as the same gap is for a child write beside a submission for review (roadmap 1.1).

## Owner decisions (7 December, about 20:10 UTC)

The owner answered "All as recommended" on 7 December (14:10 CST) on the nine open questions of spec 1.13 (`Documents/specs/1.13-organization-index.md`, "Owner decisions (7 December 2026)"): organizations stay in the name index; gangs are left out of 1.13 and a roadmap item 4.12, "Gang intelligence under CCP ch. 67 and 28 CFR Part 23", is added, built only if an agency asks; organization type and contact role labels are fixed; the unused organization picklists are retired; existing business names stay "type not recorded"; contacts are due for review after 12 months; religious, nonprofit, school and unclassified organizations allow building contacts only. 1.13 is re-sized from M to L.

## Owner decisions (7 December, about 23:20 UTC)

The owner answered "All as recommended" on 7 December (17:20 CST). **A.** 3.3 open questions 12 and 13 (#593, `Documents/specs/3.3-sealing-and-expunction.md`): a sealed warrant is counted for a court-order clerk without `warrant.confidential`, and the records of a switched-off module are counted for everyone and hold the order until the module is on again; both kept as built. **B.** #594's questions (`Documents/specs/1.9-vehicle-index.md`, "Owner decisions"): the incident page's Vehicles card mount accepted; the property item for a stolen or recovered vehicle stays agency-kept; a recovery on a second report makes a second item; no extra review round. Queued: **B(3)**, a way to pick an existing property item for a vehicle recovery, once 1.10N's recovery handling needs the original item.

## Owner decisions (8 December, about 04:10 UTC)

The owner answered "All as recommended" on 8 December (22:10 CST on 7 December). **A.** #596 (1.4 PR 5d,
`Documents/specs/1.4-complete-audit.md`, "Owner decisions"): one more independent Opus `xhigh` review of its last commit
(76e1df59) before merge; D6 kept, with 1.17's disposal residue met through 1.20's tombstones, not audit retention (noted in
`Documents/specs/1.17-field-interviews.md`); in PR 5e, acknowledging a chain break with a reason lets retention remove the
entries after it once past the cutoff. **B.** #597 (1.3 PR 6, `Documents/specs/1.3-permissions-remaining.md`, "As built
(PR 6)"): `records.route` for edited Supervisor, Admin and Records roles only, the records supervisor reading of 3.3 Q11,
no `record.restrict` for RecordsSupervisor, and narrower defaults only in a new agency, all kept. Queued as one 1.3
follow-up (Opus `xhigh`): B(5), an arrest or citation on another officer's incident in a new agency (Investigator gets
`arrest.write` and `citation.write` at `assigned`), with flow tests, and B(6), Internal affairs also gets
`restricted.sensitive`. Done (the 1.3 spec's Progress list, "As built (follow-up: an arrest on another officer's report)").
A(3) is queued under 1.4 PR 5e.

## Owner decisions (8 December, about 11:10 UTC)

The owner answered "All as recommended" on 8 December (05:10 CST), recorded in each spec's own owner-decisions text: #596's one more Opus `xhigh` review of commit 9b0b11a9 before merge (1.4); #599's demo Supervisor holding `reports.public` and the restricted permissions, and named in `PublicOutputPreparerRoles`, with no re-issue recovery screen queued (1.21); #600's read-only rule for linking and unlinking, and what a link brings (1.3); #602's error 081 None list omitting 23H, asked of DPS (1.10N); #603's `nibrs.submit` held by Records and the records supervisor (1.15); #604's reserved storage location codes (queued under 1.11 PR 7a), Admin's `evidence.intake` and `evidence.audit`, the Investigations supervisor's `evidence.read` and `evidence.intake`, and location names kept in audit criteria as declined (1.11).

## Owner decisions (8 December, about 20:30 UTC)

The owner answered "All as recommended" on 8 December (14:30 CST), recorded in `Documents/specs/1.4-complete-audit.md`, "Owner decisions", on #609's questions (1.4 PR 5e, merged): no further independent review round on its round-3 fixes (commit 646ca5e); a jurisdiction's change-log (`records:{jurisdiction}`) Integrity rows stay visible in the Logs page to that jurisdiction's audit managers, as PR 5c built them, while the new status shows the shared logs to agencies only as healthy or not and gives `audit.read`-only readers (Command) no break or acknowledgement detail; and nothing can acknowledge an alert until PR 6 adds the panel and `/api/v1/audit`, so alerts and breaks stay open, and retention held at breaks, until then (accepted; PR 6 stays next on the 1.4 track).

The owner answered "All as recommended" on 9 December (about 03:00 UTC, 21:00 CST on 8 December), recorded in `Documents/specs/1.4-complete-audit.md`, "Owner decisions", on #617's questions (1.4 PR 6a, merged): the alerts list is the status's `alerts`, with no separate `GET /audit/alerts`, and PR 6c's banner reads `/audit/status`; a verification and a settings change are commands, whose audit row failing is logged while the call still answers, and only the two reads and the acknowledgement answer 503 (a later one-line `AuditRequestRules` change could refuse `POST /verifications` as a read is); and round 3's fixes on #617 merged without another review.

## Owner decisions (9 December, about 04:45 UTC)

The owner answered "All as recommended" on 9 December (about 04:45 UTC, 22:45 CST on 8 December), recorded in `Documents/specs/1.4-complete-audit.md`, "Owner decisions", on #618's questions (1.4 PR 6b, merged): PR 6b2 (the identifier lookup and the free-text rule) comes next, before PR 6c; the four nits declined in review are accepted as declined; the round-3 spec wording gets no further review; and the Blazor Logs page's changes in #618 are accepted.

## Owner decisions (9 December, about 05:00 UTC)

The owner answered "All as recommended" on 9 December (about 05:01 UTC), recorded in `Documents/specs/1.25-http-api-remaining.md` ("Owner decisions"): 1.25 PR 13 strikes the home page's counts and map (the React home dropped them on 29 November); 1.25 cleanup A (delete `UpdateArrestDetailsCommand`) runs on Sonnet 5.5 `medium`.

The owner answered "All as recommended" on 9 December (about 04:55 UTC), recorded in `Documents/specs/1.10N-nibrs-property-segment.md` ("Owner decisions"), on #619's question (1.10N PR 5a, merged): past three seized drugs, Segment 8's overflow is written in code order, as D7 writes Segment 3's two, so reordering the agency's drug list around an incident's chosen drugs no longer marks an accepted Texas report changed (built in 1.10N PR 5b, #624); and #619 merged with its round-3 nit fixes not reviewed again (accepted).

## Owner decisions (9 December, about 07:15 UTC)

No reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec, recorded in `Documents/specs/1.4-complete-audit.md` ("Owner decisions") by 1.4 PR 6c, on #622's (1.4 PR 6b2's) questions: (1) a refused lookup (past the limit or failing validation) keeps its token, as refusals keep their criteria; (2) the hourly lookup count stays in process memory for the single host, made durable before a second host; (3) the lookup needs no date range, added in a follow-up only if a lookup proves slow; (4) the setting's minimum stays 0 (lookup off); (5) #622 merged with its round-3 docs/help-text fixes unreviewed.

## Owner decisions (9 December, about 08:30 UTC)

No reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec, recorded in `Documents/specs/1.10N-nibrs-property-segment.md` ("Owner decisions"), on #624's questions (1.10N PR 5b, merged): T-825, T-842 and T-843 stay in segment Property, so a reader without `property.read` sees them reduced; T-825 is raised only where Segment 8 carries an entry of the pair, so a pair wholly in Segment 3 is error 306's alone; and #624 merged with its round-3 docs-only fixes unreviewed.

## Owner decisions (9 December, about 09:30 UTC)

No reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec, recorded in `Documents/specs/1.15-nibrs-submission.md` ("Owner decisions") and, for the DPS question, `Documents/specs/1.10N-nibrs-property-segment.md`, on #625's questions (1.15 PR 7, merged): a Texas 35A answered None listing X among drugs not seized stays held by T-841 (valid for the FBI, never sendable to DPS), asked of DPS with 1.10N open questions 3 and 5 before 1G.3; the D2 hold stays (property recovered after month M waits for a later file, else error 305), its cost added to the DPS question on D2 (open question 4); #625 merged with its round-3 test and documentation fixes unreviewed; and 1.15 PR 4 checks D20's "no recovery with a DE 17 in M" against already-accepted reports from their stored projection.

## Owner decisions (9 December, about 11:25 UTC)

The owner answered "All as recommended" on 9 December (about 05:25 CST, 11:25 UTC), recorded in `Documents/specs/1.4-complete-audit.md` ("Owner decisions") by 1.10N PR 7, on #626's (1.4 PR 6c's) questions: (1) the alert banner reads audit status once per circuit, then at most every 5 minutes, a failed read retried after a minute, each read a D18 audit-read row; (2) no Verify now on `/super/logs` (a later small PR if wanted); (3) #626 merged with its round-3 UI fixes unreviewed; (4) the entry detail does not list `AuditEntrySubjects`, no follow-up unless asked; (5) the two declined round-3 nits (the settings not read again after a save; a not-found matched by its text) are accepted.

## Owner decisions (9 December, about 11:35 UTC)

The owner answered "Yes" on 9 December (about 11:35 UTC, 05:35 CST) in the session that built #621 (test time and false failures), taking its four questions as recommended: (1) "run the full suite once before pushing" stays, since `scripts/test-affected.py` selects by name; (2) `scripts/ci/test_test_affected.py` is added to the Python tests `deploy.yml` runs, as a follow-up on Sonnet 5.5 `medium` (done: the existing scripts/ci test step in the Build job); (3) the single 503 `audit-unavailable` in `PostgresQuerySweepTests` (an audit write past its fixed timeout on a loaded runner, `master`, 30 November) is left unless it recurs, and then the timeout becomes a host option (Opus 5.5 `xhigh`); (4) the about 40 single random record numbers left in the integration tests move to the harness's counter in a test-only follow-up on Sonnet 5.5 `medium`. Whether #621 merges with its two review rounds' fixes (02328a4, aaba8be) not reviewed again was not one of the four questions and is not ruled here.

- Done: follow-up (4), the `Random.Shared` and incident-scope GUID record numbers in the integration tests moved to a counter (#629); the GUID-derived arrest, citation and warrant numbers in `Reports`, `CourtOrderRegister` and a few other files were left.

## Owner decisions (9 December, about 12:00 UTC)

The owner answered "All as recommended" on 9 December (about 12:00 UTC, 06:00 CST), recorded in `Documents/specs/1.10N-nibrs-property-segment.md` ("Owner decisions") by 1.10N PR 7, on #627's (1.10N PR 6's) questions: (1) "fixed by the FBI" reaches React through an additive, read-only `ValueFixed` on `IncidentNibrsPropertyDescriptionDto`, built in 1.10N PR 7; (2) the declined nit (a child panel's own save does not mark the section busy, as in the Segment 9 panel) is accepted as declined.

## Owner decisions (9 December, about 12:40 UTC)

On #631 (no reply in 15 minutes, taken as recommended under the owner's standing rule of 9 December): the two area maps (`Documents/area-maps/`) are accepted at about 16 KB each; a docs PR refreshes `Documents/core-files-digest.md`, fixes the 1.3R spec's `PermissionCatalog.Requires` sentence and adds `scripts/check-area-maps.py` to CI; a test-only Opus `xhigh` PR is queued for the two untested invariants (a failed restriction stamp fails the save; no `ReadToDecide` value reaches a DTO, page or file); `CLAUDE.md` is unchanged (the packets index and the review reference point at the maps).

## Owner decisions (9 December, about 13:55 UTC)

On #633 (no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 December):

- The area maps at about 16 KB each are accepted.
- A Sonnet test-only PR lists the places that write role rows outside `AgencyRoleWriter`.
- The last-administrator rule is built in 1.3 PR 7, then 1.3R PR 5b.
- A `Location` factory is added in 1.12 PR 2. **Corrected: it goes first, in a small PR of its own; see [rulings/1.12.md](rulings/1.12.md).**
- The browser Google geocoder, using the jurisdiction's own key, is kept per 1.12 D29 as a known exception to "configurable, with defaults".
- 1.12 PR 10 is one migration with no schema change (the spec line is corrected when it is built). **Corrected: PR 10 adds `LegacyCoordinatesText`; see [rulings/1.12.md](rulings/1.12.md).**
- 1.11 PR 3a writes the custody digest (D21).
- No bulk refresh of the build packets.
- This docs PR is built: it corrects the packet shared-files table, names the five maps in the review brief, and runs the area-map check on map-only PRs.
- 1.3R PR 7 declares `AssignmentEndingNoticeDays`.

On #632 (the area-map checker): its known gaps (what it does not check) are accepted, and #632 merged with its round-2 fixes unreviewed.

## Owner decisions waiting (from the PR notes of #506; the rest were decided on 6 December)

- **#506 (1.21 file download audit):** a missing stored file answers not found, as 1.19's copy file does.
  3.3's "file no longer held" state for `Sent` stores will make it an application state; decide then, for
  both downloads. A successful issue's row names the prepared output but does not count it.

**Note:** #495 changes blotter fingerprints, so a blotter prepared before that deploy and not yet
issued is refused at issue and must be prepared again.

## The Opus queue, in order (6 December)

Started as an Opus slot frees (at most three at once, from 6 December). Each brief is "the next unticked line of the spec's
Progress list"; model and effort follow `.claude/skills/next-steps/SKILL.md`.

1. **1.3: PR 5 second part (draft #519), PR 5 third part, PR 6, PR 7**
   (`Documents/specs/1.3-permissions-remaining.md`). `xhigh`.
   - PR 5 second part: scopes on restricted access. Third part: scopes on commands.
   - PR 6: default roles ("who lifts Internal" is decided: see 6 December). Done. Queued after it: one follow-up
     (Opus `xhigh`), B(5) and B(6) of 8 December. Done. PR 7: separation of duties and user roles,
     then the final report.
2. **1.4: PR 5b (in work, per the conductor), 5c, 5d, 5e (with A(3) of 8 December), then PR 6** (audit search, `/api/v1/audit`, the Blazor viewer).
   `xhigh`. 3.3 PR 9 waits for 1.4 PR 5; whether 5a (#517), which builds the content digests, is enough
   for it is unclear.
3. **3.3 (1.20): PR 4 onward** (PR 3b done). PR 4 to PR 12 follow. `xhigh`. PR 9 waits for 1.4 PR 5.
4. **1.25:** the next unticked lines are PR 8 (the deleted-arrests list, which has no route yet), PR 13
   (the relationship graph and the home page's counts and map; 13a is done) and PR 14 (administration no
   other track owns), then deleting `UpdateArrestDetailsCommand` and making record versions required.
   `xhigh`. Ask the conductor first about overlap with 1.26 (PR 14's own note says so).
5. **1.9: PR 6, then PR 7.** PR 6 (the React screens) `high`; PR 7 (the citation's vehicle, with a
   backfill) `xhigh`. Model and effort as the spec gives them.
6. **1.6D PR 8** (close out: remove the account import and the SQLite handling in `deploy.sh`, finish the
   documents, mark 1.6D done). `xhigh`. After the same gate as PR 7. Done: #591.
7. **web-citations: PR 4 (in work, per the conductor), 5, 7, 8.** PR 4 and PR 5 are `high`, one after another in the same
   folder; PR 7 (issue and delete) and PR 8 (narratives, print, export) are `xhigh` because a citation
   is a legal document.
8. **Reports Q2: the owner's rulings of 6 December on public outputs** (`Documents/specs/1.21-reports.md`). Opus `xhigh`, a
   public release. Before reports PR 10.
9. **Reports PR 10:** React screens for the blotter and public statistics, and the documents. It builds on
   PR 9, Q1 and Q2, which are all merged. The spec line names no model and effort: unclear; the
   `next-steps` skill decides (PR 9 and Q1 were `xhigh`, a public release).
10. **1.5 PR 2 is unblocked** by the owner's answers of 6 December, 17:00 UTC (server-side sessions and the absolute limit; Opus `xhigh`).
11. **Specifications for the tier 1 items with none** (one spec PR each, attacked by a fresh agent), as
   on 4 December and unchanged by anything merged since:
   - at `xhigh`: 1.3R, 1.5, 1.10N, 1.11, 1.15, 1.6I, 1.6;
   - at `high`: 1.8, 1.12, 1.13, 1.14, 1.17, 1.22, 1.23, 1.24.

Also open, with no queue line of their own: **1.1 and 1.19 Report lines** (1.1 is done, decided 6 December; 1.19's is ticked by #579, which closes 1.27), and **1.2** (its PR 6c is merged, #494; what
else its Progress list holds is unclear from this review, so check it before briefing).

## Fable, queued for later

- **3.2 legacy import, slice 1** (draft #411, its first slice). 3.2 PR 3 onward (Opus `xhigh`) waits
  for it. After #491 retired SQL Server, #411's migrations must be regenerated once it takes master.
  Still queued.

## Sonnet briefs: done

SP1 (#484: the 1.1, 1.3, 1.4, 1.9, 1.10 and 1.18 Progress lists) and SP2 (#485: the 1.25, 1.2 and `web-*`
specs, and the roadmap's tier 1 status lines) merged on 4 December. Q1 to Q3 (the section "Queued fixes"
of the 4 December plan) are done: #495, #496, #498.

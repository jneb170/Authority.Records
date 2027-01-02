# Authority.Records feature roadmap

Status: written 2026-11-23 against `master` at `9c71e2f`, with open PRs
[#181](https://github.com/jneb170/Authority.Records/pull/181) (NIBRS offense, victim and
offender segments) and [#183](https://github.com/jneb170/Authority.Records/pull/183)
(persons on incidents) treated as in flight. Since then #180, #181 and #183 have merged.
Re-check the code before starting any item; the project moves quickly.

For which items depend on which, which can be built in parallel, and the build order, see
`Documents/rms-feature-dependencies.md`.

This is a prioritized list of features, not a detailed specification. Each item says why
it matters, what it covers, how big it is, and when it is done. Before building an item,
write its full specification with `Documents/feature-template.md` and build it to
`Documents/records-module-blueprint.md`. Items already planned in more detail elsewhere
point there instead of repeating it.

## Contents

- [How items are scored and grouped](#how-items-are-scored-and-grouped)
- [Configurable, with defaults](#configurable-with-defaults)
- [Always demo-ready](#always-demo-ready)
- [Market context](#market-context)
- [Summary table](#summary-table)
- [Tier 0: Open defects that undermine the baseline](#tier-0-open-defects-that-undermine-the-baseline)
- [Tier 1: Standard features every RMS is expected to have](#tier-1-standard-features-every-rms-is-expected-to-have)
- [Tier 1G: Standard, but gated by an outside party](#tier-1g-standard-but-gated-by-an-outside-party)
- [Tier 2: Easy wins](#tier-2-easy-wins)
- [Tier 3: Marketability multipliers](#tier-3-marketability-multipliers)
- [Tier 4: Worthwhile middle ground](#tier-4-worthwhile-middle-ground)
- [Tier 5: Low value, low effort](#tier-5-low-value-low-effort)
- [Tier 6: Hard and not high value](#tier-6-hard-and-not-high-value)
- [Decisions to make now](#decisions-to-make-now)
- [Deliberately not building](#deliberately-not-building)
- [Suggested release sequence](#suggested-release-sequence)
- [Sources](#sources)

## How items are scored and grouped

**Effort**, for one developer working with Claude Code at the pace this repository has
kept so far:

| Size | Meaning |
|---|---|
| S | One small PR. A few days at most. No new aggregate |
| M | One or two PRs. A new entity or a substantial change to one aggregate |
| L | A new module (aggregate, read model, pages, tests) or a cross-cutting change, several PRs |
| XL | Months, or depends on certification, a partner or hardware outside our control |

**Value** is scored 1 to 5 from an agency buyer's point of view: 5 decides whether a
product is shortlisted or wins, 3 is a clear benefit an evaluator would notice, 1 is
nice to have.

**Depends on** lines match the matrix in `Documents/rms-feature-dependencies.md` and use
its three kinds of dependency: "builds on" items must exist before this one can be built;
"before go-live" items must be done before an agency puts real records in this feature;
"later stage with" items add a stage to this one later, and neither waits for the other.

**Tiers:**

| Tier | Rule |
|---|---|
| 0 | Open defects that an evaluator would hit while testing baseline features, plus 0.1, keeping the public demo working. Added category |
| 1 | Standard: in the LEITSC or IJIS/IACP functional specifications, required by law for a Texas agency, or asked for in nearly every current RFP. Ordered by dependency and how visible the gap is |
| 1G | Standard, but cannot be finished without certification, a vendor partner or a state agency. Added category |
| 2 | Not standard, effort S, value 3 or more |
| 3 | Not standard, value 5 or high 4: changes how the product is positioned. Any effort |
| 4 | Not standard, effort L or less, value 3 or 4, and not in tier 2 |
| 5 | Not standard, effort L or less, value 1 or 2 |
| 6 | Effort XL and value 3 or less |
| D | Architecture decisions that shape many items. Added category |
| X | Things we choose not to build, with the reason. Added category |

## Configurable, with defaults

Every police agency is organised differently and works differently: a five-officer
department and a 300-officer department with an internal affairs division need the same
product to behave differently. So this is a rule for every item in this roadmap, not a
feature of its own:

- **Anything that varies between agencies is configuration, not code.** That includes
  roles and permissions, which modules each role can use, units and divisions, approval
  routing, numbering formats, picklists and code tables, required fields, deadlines and
  reminders, print layouts, narrative templates, retention periods and notifications.
- **Every setting ships with a recommended default** that a typical small or mid-sized
  Texas agency could use unchanged. A new agency is set up from the defaults in one step
  (1.26) and can go live on them, then change anything later.
- **Defaults stay visible.** Settings pages show which values are the default and which
  the agency changed, and any setting can be reset to its default.
- **Changes are controlled.** Changing configuration needs a permission, and every change
  is audited with who, when, the old value and the new value.
- **Configuration is portable.** An agency's configuration can be exported and imported,
  so a test setup can be copied to production and a vendor can prepare a starter
  configuration for an agency.
- **The law is the floor.** Configuration can make the system stricter than the law
  requires, never looser. Fixed in code: access to restricted records is always audited;
  statutory restrictions on juvenile, sealed and expunged records always apply; codes sent
  to the state or FBI (NIBRS, NCIC) keep their official values, though an agency can add
  its own local codes mapped to them; and CJIS Security Policy controls such as MFA stay on.
  Where the law sets a range, such as a session timeout, the setting accepts values inside
  it.
- **The state is configuration too.** Texas is the first state and the default, but every agency
  sets the state it works under (`AgencyState`). A feature built for one state's forms, code lists
  or statutes (the Texas Uniform Traffic Citation, the DPS offense code list, the CCP art. 2A.209
  filing statement) is switched on by that setting, and any value that differs between states
  (the age of adult criminal responsibility, the disclosure law cited) is a setting whose default
  comes from the state. Logic is baked in for a state only where it can't conflict with another
  state's. Still Texas-shaped and to be generalised: the offense level and degree picklist
  (`OffenseLevel`: Class A/B/C misdemeanors, state jail felony), which needs a per-state
  classification before a non-Texas agency can enter charges with the right levels.
- **Prefer a few settings with named modes over many on-off switches.** Each setting is a
  branch that needs tests for every value, so add one only where agencies really differ.
  Agency-defined custom fields (4.11) are the far end of this and need the most care.

**What exists today.** `AgencyConfiguration` holds per-agency key and value settings with
code defaults and validators: numbering formats, time zone, lock timeouts, and the case
management modes and thresholds. Picklists are editable per agency, and there are hotkey
and location settings pages. Missing: a catalog that declares each setting once with its
type and default, a default-versus-changed view, reset, a new-agency setup, export and
import, and roles an agency can create (it can already change what each default role holds).

**Where configuration lands in the roadmap.** 1.3 makes roles data and adds module
access; 1.3R lets an agency edit roles; 1.26 adds the settings catalog, setup and
export. Every other item declares its settings and defaults when it is specified, in the
"Configuration and defaults" section of `Documents/feature-template.md`. The main ones:

| Item | What the agency configures | Proposed default |
|---|---|---|
| 1.1 Report approval | Which report types need approval; who approves (by unit or role); whether one supervisor may approve their own report | Every incident report needs approval by a supervisor of the author's unit; no self-approval |
| 1.3, 1.3R Permissions | Roles, their permissions and scopes, module access, units, which roles see each restricted category | The default roles listed under 1.3 |
| 1.7 Prints | Headers, logo, which sections print, export formats | Agency name header; all sections |
| 1.11 Evidence | Categories, storage locations, retention and disposition rules, approvals | A starter list of categories and locations; disposition needs a second approver |
| 1.15 NIBRS submission | Submission schedule; local offense codes mapped to NIBRS | Monthly |
| 1.16 Warrants | Warrant types; validation reminder period | Annual validation, matching the NCIC cycle |
| 1.19 Records release | Response templates, redaction categories, deadline reminders | Reminders before the Public Information Act's 10 business days |
| 1.20 Sealing | Who processes orders; whether a second person must confirm | Records supervisor, confirmed by a second person |
| 2.4 Narrative templates | Templates by offense | A starter set for common offenses |
| 2.6 Completeness checklist | Checklist items by report type | The NIBRS mandatory elements |
| 4.4 Notifications | How many days a notification is kept (built); which events notify, and how (not yet a setting) | 30 days; in-app only |

The proposed defaults are a starting point to check with a pilot agency, not settled
policy.

## Always demo-ready

Visitors may open the public demo at any time, with no warning and nobody watching. So what
the demo runs must work and look presentable, even while the product is incomplete. (Since
29 November 2026 nobody relies on it being current at every moment, so it deploys nightly
rather than on every merge; see `Documents/dev-efficiency-plan.md`.)
This is a second rule for every item:

- **`master` is always demo-ready.** The demo deploys `master` nightly when it moved (or on demand).
  Unfinished features merge switched off for the demo agency (the "module switched off"
  setting from 1.3; until then, an `AgencyConfiguration` setting) and are switched on when
  presentable.
- **Migrations must keep the seeded demo data working**, and the nightly reset (0.1)
  restores it.
- **A broken deploy rolls itself back**, and an alert reaches the owner (0.1).
- **The demo never holds real records.** It is fictional data on its own host, and never
  a tenant in staging or production.

**Environments.** Three, each with one job:

| Environment | Always on | Where | Rough cost | Purpose |
|---|---|---|---|---|
| Public demo | Yes | Lightsail, as today, with a PostgreSQL container after 1.6D | About $12 a month | What visitors see. Fictional data only |
| AWS development | No, built and destroyed as needed | A commercial AWS region, using the development setting of 1.6I | Under $10 a month when destroyed between sessions; $35 to $50 if left on | Testing the real architecture: the deploy pipeline, S3, secrets, migrations as a deploy step, the load balancer |
| Staging and production | From when a pilot agency is near | AWS GovCloud, using the production setting of 1.6I | A few hundred dollars a month, paid for by the pilot | Real agencies |

The costs are estimates; check them with the AWS pricing calculator and set an AWS Budget
alert before building anything. Most development needs no AWS at all: PostgreSQL runs
locally and in CI, and file storage has a disk version for local work and tests.

## Market context

Short version of the market research behind this roadmap (sources at the end):

- **Officer time is the main buying criterion.** Officers should not have to type the same
  information twice.
- **Security and certification are screening criteria.** RFPs ask for CJIS-compliant cloud
  hosting, state NIBRS certification, mobile field reporting, full APIs and data export.
- **Implementations fail on data migration and broken promises.** Bloomington, Illinois,
  Houston and New Orleans are recent examples.
- **Areas to hold up against other records systems:** entering data once, AI narrative drafting with
  officer review, universal search across NCIC, DMV and RMS, in-app CJIS audit logs,
  report expungement and redaction, and evidence ecosystems.
- **Gaps nobody has fully closed:** agency-owned, portable data; migration tooling;
  entering data once from CAD through to court; AI drafts that can be traced back to
  their sources and defended in court; one release-and-redaction workflow across
  reports and video; and expunction that reaches every copy.

## Summary table

| ID | Feature | Tier | Effort | Value | Status |
|---|---|---|---|---|---|
| 0.x | Open defects: #134, #211 | 0 | S each | 4 | Two open: one step left on #134, #211 parked |
| 0.1 | Always-on public demo: automatic rollback, uptime alerts, nightly reset, feature switches, landing page | 0 | M | 4 | In progress: health endpoint, automatic rollback, the visitor check after each deploy and reset, and the nightly reset done |
| 1.1 | Supervisor report review and approval | 1 | M | 5 | In progress: incident review built end to end (domain, API, Blazor and React incident screens), amendments after approval enforced, supplement review on the Blazor and React case pages, arrest review (off by default) on the React arrest screen, an approved arrest report amended only with a reason (#501); reopen on request (an author asks, a holder of `incident.reopen` decides) on the React incident screen; a dedicated React review queue screen (the home page lists reports awaiting review, returned to me and requests to reopen) remains (`Documents/specs/1.1-report-approval.md`) |
| 1.2 | NIBRS completion: clearance, arrestee, Group B, Texas segments, resubmission | 1 | L | 5 | Built (`Documents/specs/1.2-nibrs-completion.md`, PRs 1 to 9): clearance, arrestees and Group B, the Texas addendum, report status and resubmission, the HTTP API, the classic pages and the React work queue; the drug seizure segment waits for 1.10N |
| 1.3 | Permissions model: units, assignments, module access, scoped permissions, record restrictions, default roles | 1 | L | 5 | Built: permission catalogue, default roles editable per agency, modules per agency, the agency structure (its screens 1.3R PR 2's), deleted-record and juvenile restrictions, Sensitive and Internal applied by a person with access lists, a unit's default restriction, audit-viewer redaction with each row stamped with its record, juvenile-only names hidden from the index, scopes on reads, restricted access and commands, the thirteen default roles with existing agencies kept on their access (PR 6), the follow-up letting a second officer or the case's investigator make the arrest or citation on another officer's report, and the access reads over the API (PR 7a: the agency's user directory, the permission catalogue, a permission's holders and a user's effective access; PR 7b: a user's roles through one request with the last-administrator rule, user administration within the agencies where the caller holds admin.users, and Super's reset of an agency's role; 7b-2: a role taken away and a reactivation held to what the caller holds, and a demo account's roles kept while the demo runs; 7c: the separation-of-duties catalogue with the `user-admin-restricted` mode, Off, Warn or Enforce, on every role and user save, and the agency's own permission pairs). Built: every PR of `Documents/specs/1.3-permissions-remaining.md` (its final report in "As built (PR 7c)"); the screens are 1.3R's |
| 1.3R | Role editor and unit setup: agencies change the default roles or create their own | 1 | L | 4 | In progress (`Documents/specs/1.3R-role-editor-and-units.md`, thirteen build PRs; re-sized to L and its questions decided on 7 December 2026): default roles editable today; the structure screens built (PR 2: units and shifts #642; personnel, a person's unit assignments and modules #709); roles as data built (PR 3a: the model and resolution #710; create, copy, rename, retire and reinstate over the API #714); restricted access opened by the structure confirmed (PR 4a, #921); a plain-words preview of a role, and permissions a release adds to a default shown and accepted, over the API (PR 4b); the roles screens built, the classic Roles page gone (PR 6); custom roles named by settings, holding cases and carried by the configuration file (PR 3b); one answer to which roles somebody holds in an agency, asked by every check (PR 5a); roles given in one agency for dates, with the last administrator kept on every day ahead and read-only access for whoever reviews accounts (PR 5b); each person marked as agency or non-agency personnel (PR 5c); the person screen, where both are set, with who holds each role and what somebody may do (PR 7); the record restrictions screens (PR 10); a new agency's roles renamed or left out and its units entered while it is set up (PR 9); left: standing roles moved into dated ones (PRs 8a and 8b) |
| 1.4 | Complete audit: views, searches, prints, exports, sign-ins | 1 | M | 5 | Done: changes, every MediatR request (views, searches, lists, prints, exports, refusals), refusals before MediatR (page and endpoint policies), sign-ins and account changes audited; tamper evidence built (row MACs, hash chains, the verifier); identifiers in criteria and account rows kept only as keyed tokens; `audit.manage` and the audit settings built (audit-read and integrity rows shown to audit managers only; given once to Admin roles agencies edited before it); retention and alerting built (alerts on a failed write, the sealer behind, a break, a lost key and the verifier overdue, acknowledged with a reason); audit search over `/api/v1/audit` and the Logs pages' viewer (integrity panel, alert banner, entry detail) built (`Documents/specs/1.4-complete-audit.md`) |
| 1.5 | Session and password hardening | 1 | M | 4 | Partial |
| 1.6D | PostgreSQL for production and the demo, replacing SQLite and SQL Server | 1 | M | 5 | Done: the demo runs PostgreSQL since the cutover (PR 6), with its accounts carried over; SQL Server retired (PR 7); the account import and the deploy script's SQLite handling removed (PR 8) (`Documents/specs/1.6D-postgresql.md`) |
| 1.6 | Production readiness for real criminal justice information, and the CJIS evidence package | 1 | L | 5 | Demo hosting |
| 1.7 | Report prints and general data export | 1 | M | 4 | Done: output log, permissions, settings, CSV exports, record prints, HTTP API, screens (spec `Documents/specs/1.7-prints-and-export.md`) |
| 1.8 | Attachments on any record | 1 | L | 4 | Built: the first half, PRs 2, 8a, 3, 4a, 4b, 5 and 6 (the file store and the file checks, the demo reset setting attachments aside, the attachment record with its settings and catalogs, the requests that add, list, edit, remove and restore files on reports and cases, with their visibility and audit, the content view and download with the stored file's hash checked first and a report's files withheld under a victim pseudonym, and their routes under `/api/v1` with the streamed multipart upload, and the React attachments section on the incident, arrest, citation and case screens), and of the second half PR 8b (the demo's seeded files on two reports and a case), PR 7a (the files' index on the incident, arrest and case prints, and the release workbench's notice that the incident's files are never in a copy), PR 4c (files on names, locations, property items and vehicles, each agency's own, a protected victim's name's files withheld, a report's or case's file cleared of protected names by a holder, and files moved by name merges), PR 6b (the section on the name, location, property and vehicle screens, and the Clear action), PR 2b (Word and Excel documents, plain text and sound recordings, off until an agency takes them, each read for macros, embedded files and outside content), PR 3b (a daily sweep that sets aside, and never deletes, files no record names) and PR 7b (the report's and the case's files, the narratives and files of the report's arrests and citations, the files of its property and the arrests' booking photos, disclosed to the prosecutor: listed in the filing packet with their hashes, and downloaded with it as one ZIP) are built (`Documents/specs/1.8-attachments.md`; re-sized to L by the owner on 7 December 2026; re-split on 16 December into a first half of seven build PRs in the MVP, files on reports and cases, and a second half of seven) |
| 1.9 | Vehicle index | 1 | L | 5 | Built: vehicle record, plates, matching and search, owners and status history, vehicles on reports, the HTTP API, the React screens and the citation link with its indexer (`Documents/specs/1.9-vehicle-index.md`) |
| 1.10 | Property index, with the NIBRS property segment | 1 | L | 5 | Built: item index, property on reports, owner links, the HTTP API and the React screens; the NIBRS property segment (1.10N) specified and built (`Documents/specs/1.10N-nibrs-property-segment.md`: the Property Segments derived from the report's property, the FBI property rules, resubmission and Texas Segment 8's drug seizure, in seven build PRs; 1.10N is sized L) (PRs 2a and 2b: the segments' derivation with the drug entries, the offense's property answer and drugs not seized, the drug order setting and the incident's choice, and the projection; PR 3: the property loaded, accepted reports marked on property and setting changes with the re-check command, and the HTTP API; PRs 4a and 4b: the FBI property errors and warnings; PR 4c: the RMS checks RMS-012 to RMS-020; PR 4d: the demo's property passes them; PR 4e: the roadmap's done test, a burglary, a robbery, a drug seizure and a vehicle theft with no finding; PR 5a: Texas Segment 8's drug seizure data and drug overflow; PR 5b: its Texas DPS edits T-825, T-842 and T-843; PR 6: the property panel, the offenses' answers, the drug choice and the Texas drug seizure panel on the classic incident page; PR 7: the same on the React incident, without Texas, and the work queue's re-check button) (`Documents/specs/1.10-property-index.md`) |
| 1.11 | Property and evidence custody | 1 | XL | 5 | Built, all 19 PRs (permissions, module, settings, picklists, storage locations; the evidence item and its chain, domain and persistence, its triggers and custody digest; intake and custody acts over the API; visibility, report guards and the demo's evidence; the first React screens: list, item, My evidence, scan station, "Take into evidence" on the Property card; inventories and audits of a storage location, digital evidence references on incidents, barcode labels and hand-off receipts, the chain of custody for court checked against the audit trail, the disposition record, the discrepancy report and the list's CSV, holds, retention rules with the state's legal minimums, and the request to dispose of evidence with its sign-offs and approval, carrying it out, Texas's rules for it and the return to the owner, over the API; the property room's screens: storage locations, counts, prints, corrections and digital evidence; the holds and dispositions screens); `Documents/specs/1.11-evidence-custody.md` |
| 1.12 | Location index upgrade: intersections, coordinates, beats, premises | 1 | L | 4 | Partly built (`Documents/specs/1.12-location-index.md`, ten build PRs; re-sized from M to L by the owner on 7 December 2026). Built: PR 2 (location kinds with intersections, several place names, unit type, county and premise type; the form is PR 8a's) and PR 3 (numeric coordinates with a source, which the maps read, and the legacy text read in the background) and PR 4a (stored match keys; the list and the search box by any place name, either street of an intersection, a block range and a distance) and PR 4b (duplicate detection on create and on a changed address, on the location screens since PR 8a, and for the license scan) and PR 5a (a per-agency geofile of dated boundary versions, loaded from GeoJSON or address ranges) and PR 5b (which beat, district and other area each location is in, by each agency's own geofile) and PR 6a (each report's own areas, by the boundaries of the day it happened) and PR 6b (the standard reports, the public blotter and statistics and the Locations list by those areas) and PR 7 (each agency's hazard notes on a place, a person's verification of a location and the queue of locations to review) and PR 8 (the location screens: the form by kind, the point as numbers with where it came from, the index searched as a place is typed, on reports too, hazard notes, areas, Verify, the list's filters and the review queue) and PR 9 (the screens that load, look at and put in force an agency's beats and districts; the reports' filter by them; the beat on a report's header) and PR 10 (the older coordinate text out of the model and the API: a point is two numbers, and text nobody could read is kept apart). Left: dropping its two columns (PR 11), after a deploy that carries PR 10 |
| 1.13 | Organization index | 1 | L | 3 | Built: PR 2 (the fixed organization type and closed date, their own save, the Names list by type and "type not recorded" with a suggestion, `OrganizationRequiredFields`, the retired `OrganizationType` and `OrganizationInvolvementRole` picklists switched off at start-up) and PR 3a (dated aliases with legal and trade names, the prior name kept on a rename, the always-on premises address type, four organization identifier types with the person-or-organization rule, the Names search by an organization's identifier, the new defaults added to existing agencies at start-up) and PR 3b (matching: the organization form of a name, the same name or employer number at the same premises a strong match on create and on every edit that gives them, a chain's other places moderate, identifiers saved with a create, the keys of existing organizations rewritten once after start, then a full duplicate scan) and PR 4 (contacts by fixed role with review and the reading agency's review months, the organization's people through the name index's filter with each source screened by its person, the person's organizations on their profile, organizations at a location with their key holders and emergency contacts, contacts in name merges) and PR 5a (the React screens to create and classify: "Organization" on every names screen, a new organization's type first with its premises and identifiers and the agency's required fields, its type and closed date on its profile, the Names list's organization type filters and suggestion column, the classify screen and the "Organizations" menu entry) and PR 5b (the React profile: names over time with their dates and the prior-name prompt on a rename, premises, the organization's people with contacts added, corrected, reviewed and removed, a person's organizations, the location's "Organizations here") and PR 6 (organizations as NIBRS victims: a business, financial institution, government, religious or other victim linked to an organization, the relink tool and name type changes kept to the right kind, the React victim form's organization picker with the suggested victim type, the demo's business victims linked) (`Documents/specs/1.13-organization-index.md`, six build PRs; re-sized from M to L by the owner on 7 December 2026): organizations stay in the name index with a fixed type (no gang type, no membership), closed date, dated legal, trade and prior names, premises, business identifiers, dated and reviewed contacts, matching at the premises, a review list for existing business names, organizations at a location for 1.12, organizations as NIBRS victims |
| 1.14 | Search across all indices | 1 | L | 4 | Built (`Documents/specs/1.14-search-across-indices.md`): PR 2 (the PostgreSQL search indexes), PR 3a (the query, the term reader, the report, location, vehicle and property groups) and 3b (the person and organization groups, one name matcher shared with the Names search and list, and the 1.27 pseudonym rule on every name lookup with the withheld audit term) and 4 (`POST /api/v1/search`, two searches at once for a user) and 5 (the React screen at `/app/search`, sent only when the user asks, and the command palette's "Search all records") and 6 (organizations from 1.13's organization index: found by the organization name, so "Walgreen Co." finds "Walgreens", with their type and closed date, closed after open, and a type filter) |
| 1.15 | Texas NIBRS submission file and submission tracking | 1 | L | 5 | In progress: the flat-file writer (PR 2, with Level 3 and Segment 8's drug part in PR 7), the submission with its permission and settings (PR 3), the month's preparation in the background (PR 4a), the commands to prepare and discard with the submission queries (PR 4b), the agency-wide re-check's queue and worker (PR 5a), the download, sent, withdrawn and outcomes by hand (PR 5b), the response reader with loading, removal and accepting the rest (PR 5c), the submission routes over HTTP (PR 6a) and the views' last submission, the queue's submission kinds and the demo's first submission (PR 6b) and the React submissions screens (PR 8a, #670) built; the queue's kinds and the incident's last-submission block (PR 8b; the classic panel's line was not built) (`Documents/specs/1.15-nibrs-submission.md`: a month's file in the FBI layout with DPS Segments 8 and 9, replacements and deletes, reports held back with their reasons, every file and response kept, the state's errors shown on the record and acceptance recorded from the response, in seven build PRs) |
| 1.16 | Warrants (local file) | 1 | L | 4 | Built (`Documents/specs/1.16-warrants.md`): record, history, HTTP API, React screens, and where an officer meets the person (the name profile's section, the name list's marker, the arrest form's warning and service, the classic pages' line) |
| 1.17 | Field interviews and field contacts | 1 | L | 3 | Built (`Documents/specs/1.17-field-interviews.md`, ten build PRs since its amendments of 20 December 2026, the stop data slice first; the record, its module, permissions and settings (PR 2), its restrictions (PR 3) and entry, review, links and name merges (PR 4a) and the view, the list, the review queue and the contacts on reports (PR 4b) and Texas stop data with "record stop data" from a citation or an arrest (PR 5) and the screens for all of these (PR 8a) are built: the stop data slice is done; the search, the index sections and the export (PR 4c), the search box's find by number (PR 9), retention and holds (PR 6a), the disposal of expired contacts (PR 6b) and their screens (PR 8b) are built too; re-sized from M to L by the owner on 7 December 2026): the contact record, Texas stop data on motor vehicle stops, juvenile and restriction rules, retention with de-identifying disposal |
| 1.18 | Protection orders | 1 | M | 3 | Built (`Documents/specs/1.18-protection-orders.md`): order, parties, history, HTTP API and the React screens (#367) |
| 1.19 | Records release and redaction (Public Information Act) | 1 | L | 5 | Built (`Documents/specs/1.19-records-release.md`): request log, calendar, pseudonyms, release copies decided and issued, the HTTP API and the React screens, with demo data, and pseudonyms on the internal prints and exports |
| 1.20 | Sealing, nondisclosure and expunction | 1 | L | 5 | Specified; the order register, its candidate search and its HTTP API are built, the list of copies that left and the return package (PR 4a), the executor that removes whole records for good (PR 4b), which nothing can start yet (PR 11), the check that removes them again after a restored backup (PR 4c), the evidence of a record that is removed or that a person is taken out of (PR 4d), the review of the texts that stay (PR 5a), taking one person out of a report that stays (PR 5b), emptying what the audit trail says of what went (PR 9), putting a mistaken identity right (PR 8a: deciding who is taken off an arrest, who takes their place and whose each detail is; PR 8b: carrying it out), and orders of nondisclosure: what their mark does to who reads a record and to every output for the public (PR 6a), and carrying one out and lifting it (PR 6b), and the custodian of records, who alone may open a sealed record (PR 7a), and what evidence staff see of an item from a sealed report: its tag, its shelf and "legal hold", what the audit log says of a search, a list or an export that held a sealed record, what name merges still told of one, and what a report, its case, a vehicle and the outputs that left tell beside one (all before PR 7b), and the register's side of an order to seal: who confirms it, what of a sealed record it shows and to whom, and what closes with a report (PR 7b-1a), and carrying an order to seal out, which a custodian of records alone does (PR 7b-1b), and lifting an order that sealed, the check that seals again after a restored backup and the custodian's look at the texts beside a seal (PR 7b-2), and a record that an order to destroy lets the agency keep closed, with the later order that destroys it (PR 7b-3 and 7b-4), and how an order ends: its letters to the court, the certificate, and the register forgetting the person of an order that took records away (PR 10a), also where a later order takes the records of an earlier one or a restored backup brings such an order back, with the tests that look for the person everywhere (PR 10b), and an earlier order forgetting a person whom a later one took out of its records, while it goes on restricting or sealing them (PR 10c), and an order that lets a person it names inspect sealed records, with the copy it prints: whole for a criminal justice agency, and for anybody else without what the law keeps from them (PR 7c), and the last places where a count, a list, a refusal, a vehicle's status or an evidence paper still told of a sealed record or of a protected victim (PR 10d); nothing can start an order, a lift or that look before PR 11 |
| 1.20R | Records retention and scheduled destruction: a schedule per agency with the state's floors, holds, a review queue, a batch approved by a second person, a destruction log | 1 | L | 4 | In progress: the schedule, the Texas periods it can't go under, and a record's standing on it (PRs 2 and 3 of `Documents/specs/1.20R-records-retention.md`, eight build PRs); no holds, queue or destruction yet |
| 1.21 | Standard reports and statistics | 1 | L | 4 | Built (`Documents/specs/1.21-reports.md`, with 1.28): the permissions, module, `Report` audit kind and settings, the fact projections and their worker, the measure catalog, the internal standard reports with drill-down, daily activity and the analytics tiles and map over HTTP, their prints and CSV files through 1.7, the React screens for them, the media blotter and public statistics over HTTP with the owner's rulings of 4 and 6 December on them, and their React screens (PR 10: prepare, decide held rows, issue by a second person, the issued outputs with their files and corrections), with demo data, and the classic home page's counts, recent activity and activity map |
| 1.22 | Booking record | 1 | L | 3 | Not built |
| 1.23 | Field-usable layout on tablets and phones | 1 | L | 4 | Specified (`Documents/specs/1.23-field-usable-layout.md`); PRs 2 (the layout checks), 3 (sizes that follow the device: 44 px controls and 16 px field text on touch screens), 4 (the navigation a modal drawer on phones and upright tablets; every dialog fits the screen, keeps its buttons in view and is a sheet on a phone) and 6 (the save bar: a Viewing/Editing mode bar stuck to the bottom of every editor; and a Sections menu on it, with the command palette, to jump between a report's sections, on incidents first) and 8 (names, locations, property and vehicles on a phone and a tablet) built |
| 1.24 | Administrative modules: personnel, equipment, fleet, permits, civil process | 1 | L each | 2 | Not built |
| 1.25 | Authenticated HTTP API over the MediatR requests | 1 | L | 4 | Built: sign-in, incidents with their lifecycle and report review, narratives, arrests, citations, cases, names, locations, property (1.10), protection orders (1.18), warrants (1.16), lock takeover, record versions, lookups, map settings, user names, the user's own recent work, reports and the analytics page (1.21), records release and victim pseudonyms (1.19), charge, picklist and nickname administration and the read-model rebuild, the search across indices (1.14); record versions required on every save |
| 1.26 | Agency configuration and setup: settings catalog with defaults, new-agency setup, export and import | 1 | L | 5 | Done: settings catalog, settings over HTTP, export and import, new-agency setup and its React wizard, print logo (`Documents/specs/1.26-agency-configuration.md`) |
| 1.27 | Victim pseudonyms on internal records (CCP ch. 58): a statutory duty met on release copies, the internal prints and exports, the internal screens and the audit log | 1 | L | 5 | Done: pseudonyms substituted in release copies (1.19 PR 3), the internal prints and exports (1.19 PR 6) and the internal screens for users without `records.pseudonym` (holders see the true name, audited; 1.27 PR 1 and PR 2), with the incident's description wherever it is listed, vehicles on reports, the release workbench and a correction of text naming a victim; the audit log withholds the text of rows tied to such an incident from non-holders and does not search it, and withholds from them the text of the rows about name records, every name's alike (the follow-up of 22 December 2026), a withdrawal moves the versions of the report and its narratives, and a release copy withholds a protected person's dates of birth (1.27 PR 3); the NIBRS victim and offender segments and the person, vehicle and property entries carry the incident's version, so a form of one loaded before a withdrawal is refused too (the 1.27 follow-up); the owner's rulings keep the true name on an arrest's and a protection order's own screens, a name's own page, and a vehicle's and a location's own pages; the search box, the Names search and list (with its export and pickers) leave a protected victim out for non-holders, and show a holder the true name, audited, with the typed name kept only as its token (1.14 PR 3b) |
| 1.28 | Custom report builder: allow-listed fields, filters, grouping, saved and shared reports, print and CSV | 1 | L | 5 | Built (`Documents/specs/1.21-reports.md`, with 1.21): the back end (PR 7), its PDF and CSV files (PR 7b), the React builder with saved reports, sharing and code groups (PR 8), and its officer and investigator filters with saved charges named (Q2) |
| 1.29 | History on index records: every past value of a person, organization, vehicle, property item and location, with when it was true, how sure that is and where it came from; imported history in the same place | 1 | L | 5 | Specified (`Documents/specs/1.29-index-history.md`, nine build PRs and a part of 3.2's); PRs 2a-1 to 2a-4, 2b-1 and 2b-2a, the store for people and organizations, their merges, the internal reader, what a court order asks about past values, the protection of a victim's earlier names, a person's height, weight and colors by report and what a name shows after a court order, built; nothing is shown yet. PRs 2a to 4 (the saving part) come before 1.20 PR 11 |
| 1G.0 | Interface engine: the shared layer every interface uses (connections, message store, keys, release decision, ledger) | 1G | XL | 5 | In progress (`Documents/specs/1G.0-interface-engine.md`, 30 build PRs, eighteen of them this item's own): PR 1 built (the module and its permissions, the connection and its history, the connector registry, the loopback connector, the settings, the live-traffic switch, the connection routes); PR 2 built (the field key ring and protector, the message store, the inbound worker, the content cleaner); PR 4 built (mapping: the CSV, JSON and XML readers, mapping versions and the fixed list of changes, the crosswalk store and its unmatched list, the sample and its preview, the mapping test bench); PR 5a built (calls for service, item 4.6); PR 5b built (suggestions: the review queue, accept, reject and undo as the reviewer); PR 6 built (the screens: Interfaces home, the connector catalog, a connection with its set-up steps, agreement and history); PR 7 built (the screens that match fields and codes and test a mapping with a sample); PR 8 built (the screens: the review queue with its keys and menu count, the calls, a report started beside its call, dispatch on a report, the file import); PR 9 built (the message monitor grouped by cause, a message in full, "process again", the counts by day and the in-app alert); PR 10 built (the demo: the simulated dispatch system, a seeded connection and calls waiting for review; item 4.6); PR 3 built (keys for the systems that call us: made, replaced and revoked by the agency, their sign-in on routes of their own with `ping`, limits, audit, the 90-day rule; server and API); PR 11 built (a system hands in calls for service over HTTPS and asks what became of them, the key page; item 1G.2's vendor-free part), which completes the first release; PR 12a built (the release decision: the Texas release table by kind of destination, which fails closed, the arrest-for-booking message, the ledger of what was held back, "what would be sent"); PR 12b-1 built (an arrest is sent by the agency's rule, without anyone approving it, held back where the law or the agency restricts it, tried again when it fails; server and API, against the loopback only); PR 12b-2 built (whether each system answers, with one alert for one that does not and one try per wait; counts of what waits and failed; "send again" for a record, the failures of a cause or a period; what was sent kept encrypted, opened under its own permission and removed with the record); PR 13a built (records are sent over HTTPS, signed, to an address the platform operator approved; the signing secret, "check the connection", and a simulated jail; nothing real while the live-traffic switch is off; item 1G.7); PR 13b built (what the jail says back, its booking number and the custody status, shown on the arrest beside the jail's name; a cancel message when an arrest it was sent is voided before booking; item 1G.7); PR 5c built (an agency option, off by default: a call dispatch marks "report needed" gets its draft report by itself, in the name of the first officer dispatch lists; the officer still finishes it and a supervisor still approves it); PR 5d built (a connection's own choice, off by default: what it brings is accepted by itself where that is clean, a draft report or dispatch's correction of one, and the rest waits for a person); PR 14a built (the page that says what a connection is sent, tried on past arrests before it goes live; and on the arrest and its review, where it is sent and what it still lacks); PR 14b built (the page that shows what was sent and what was held back, with its print, one record or a period sent again, and which records failed or wait); PR 15a built (the simulated jail in the demo: a rule, an arrest that is sent and booked, and one held back until its date of birth is known); PR 15b built (the test bench in full: two versions compared and an earlier one brought back, a version tried on recent messages, and what was sent checked against what is due); PR 16 built (the monthly reports to the state, in the monitor and among what was sent); PR 22 built (accepting incoming data automatically by kind: a rule per kind of incoming data on each connection, in place of PR 5d's checkbox and of the agency's setting for drafts, `Documents/specs/1G.0-automatic-acceptance.md`); next PR 17 (the prosecutor filing message) and PR 23 (the trial, the limits that stop a connection, batches) |
| 1G.1 | NCIC, TCIC and TLETS queries | 1G | XL | 5 | Started (`Documents/specs/1G.1-state-and-national-lookups.md`): asking is built on the server (1G.0 PR 18a, first part), with no screen and nothing to ask yet; the lookup log (its second part), keeping (18b) and the screens with a simulated state switch (19) are next; criminal history lookups, entry and clearing, and an adapter for a real switch are later |
| 1G.2 | CAD interface | 1G | L per vendor | 5 | In progress: our own call-for-service contract over HTTPS is built (1G.0 PR 11), for any dispatch system that can send it; a vendor's own format waits for the vendor's document |
| 1G.3 | Texas NIBRS certification with DPS | 1G | XL | 5 | In progress: the monthly submissions show in the interface monitor and in "What was sent" (1G.0 PR 16); certification itself waits for DPS |
| 1G.4 | Criminal history reporting to DPS (TRN, fingerprints) | 1G | XL | 4 | Not built |
| 1G.5 | Crash reports through TxDOT CRIS | 1G | XL | 3 | Not built |
| 1G.6 | Electronic filing with the prosecutor | 1G | L per county | 4 | Packet export exists |
| 1G.7 | Jail booking interface: the arrest sent for booking, the booking number back | 1G | L per jail system | 4 | In progress (1G.0, against a simulated jail): PR 13a built (the arrest sent over HTTPS to any jail system that takes our published message, [the contract](interface-contracts/signed-https.md)); PR 13b built (the booking number and the custody status that come back, and the message that a voided arrest is cancelled); a jail system's own format waits for its vendor's document |
| 1.6I | AWS platform as code, with development and production settings, deployed to development | 1G | L | 5 | Specified, nothing built; built last of all core items (owner, 22 December 2026) |
| 2.1 | Driver's licence barcode scan to prefill | 2 | S | 4 | Built in the React app: a scan fills the new-name form (#202, then the React new-name page), and on a new citation finds the defendant in the name index before a new name is offered |
| 2.2 | "My work" queue | 2 | S | 4 | Built: the React home lists the user's drafts, the reports returned to them and the records they last created or changed, kept after a colleague's later change (`GET /api/v1/me/recent-work`), beside the review queues and the case counts, and their own open locks (`GET /api/v1/me/locks`: incidents, arrests, citations, names, locations, narratives, property, vehicles, protection orders and warrants, each with when the lock was last renewed and when it lapses, a link to the record where it has a React screen (not narratives or vehicles yet) and Release through the record's own release route, which checks ownership; every lockable type is listed) |
| 2.3 | Per-record access log ("who viewed this") | 2 | S | 4 | Unblocked: the 1.4 audit records the records each request touched (`AuditEntrySubjects`); no per-record tab yet |
| 2.4 | Narrative templates by offense | 2 | S | 3 | Built: agency templates (name, optional NIBRS offense codes, plain text), managed on the React Narrative templates screen with `admin.picklists`, offered by the picker on a new narrative of the incident report and inserted without replacing typed text; three examples in the demo seed. A region's, a role's and a person's own are offered beside them since 3.11 PR 13a, and have their screens since PR 13b |
| 2.5 | Command palette and jump-to-record | 2 | S | 3 | Built in the React app: Ctrl+K (Cmd+K on a Mac) or the header's "Go to" box opens a palette that jumps to any screen the sidebar shows, or opens an incident, arrest, citation or protection order by a typed number (the by-number routes; no endpoint of its own). Names and other types have no by-number route yet; no name search in the palette |
| 2.6 | Completeness checklist before submit | 2 | S | 4 | Incidents: a readiness list (`GET /readiness`) on the classic page and in the React editor, where each missing item links to its field. Arrests: `GET /api/v1/arrests/{id}/readiness` (`GetArrestReadinessQuery`, `arrest.read`, audited as a view of the arrest) lists what the close policy and the save already require (linked name, an arrest time not in the future, an arrest type where the agency's picklist requires one, finality where the jurisdiction requires it to close), as links to their fields on the React arrest screen; whether approval is needed stays with the review panel. Citations: the issue checklist (`GET /citations/{id}/issue-check`) already listed what issuing needs; each item now links to its field on the React citation screen. The NIBRS findings and missing persons or offenses are not part of this; other record types not yet |
| 2.7 | Possible-duplicate warning on incident create | 2 | S | 3 | Built on the pages: same CFS number on create; same CFS number, or same location within `IncidentDuplicateWindowMinutes` (default 60), while the draft is edited. In the HTTP API as `POST /api/v1/incidents/possible-duplicates` |
| 2.8 | Hot-spot layer on the activity map | 2 | S | 3 | Built on the React analytics map: a "Heat map (hot spots)" toggle draws grid squares, aggregated on the server (`GET /api/v1/analytics/hot-spots`, audited as a Report that names no record), counting the reportable incidents the reader may open (owner ruling, 6 December 2026: incidents only by default; arrests and citations are opt-in toggles, `includeArrests` and `includeCitations`, because police-initiated activity shows where police were, and the screen and the result carry that caveat whenever either is on), each square shaded by its count and listed beside the map, its records listed when it is chosen (from the activity map's own audited read; 27 December 2026); the square size (`HotSpotCellMeters`, 250 m), window (`HotSpotWindowDays`, 28) and the fewest records a square may show (`HotSpotMinimumCount`, 5, never below 3) are agency settings, and a square whose records, of whatever kinds, are below the minimum is left out, so counting arrests or citations too only adds (owner, 27 December 2026). The classic Blazor home map has no heat layer |
| 2.9 | Maintenance banner and release notes | 2 | S | 3 | Built: an administrator schedules a notice with two settings (`MaintenanceNoticeMessage`, `MaintenanceNoticeAtUtc`, area Notices, `admin.config`); `GET /api/v1/agency/maintenance-notice` (`config.read`) serves it until its time, and the React shell and the classic pages show it as a banner, dismissible for the session. After an update the React app opens a "What's new" panel once per user and version, from `web/public/release-notes.json` (newest first; the newest `version` is the version, remembered in the browser). Per agency by the owner's ruling of 6 December 2026: the notice for every agency at once is roadmap 1.6 PR 5's (built): Super sets it, and it shows beside the agency's own. A browser with no saved version records the newest silently, so the panel first opens at the release after the one it first saw |
| 3.1 | Data portability guarantee | 3 | M | 5 | Not built |
| 3.2 | Legacy import toolkit with reconciliation | 3 | L | 5 | Specified (`Documents/specs/3.2-legacy-import.md`); nothing built |
| 3.3 | Expunction that reaches every copy, with a compliance certificate | 3 | M | 5 | Needs 1.20; shared copies need 4.10 |
| 3.4 | Release and redaction workbench with Texas exemption library | 3 | L | 5 | Needs 1.19 |
| 3.5 | AI form filling from the officer's words, with provenance and disclosure | 3 | L | 5 | Not built; planned (`Documents/ai-features-plan.md`) |
| 3.6 | AI review assistant for officers and supervisors | 3 | L | 4 | Not built; planned (`Documents/ai-features-plan.md`) |
| 3.7 | Texas compliance pack: racial profiling, OAG and custodial death reports | 3 | M | 5 | Stop data is captured on stop contacts (1.17 PR 5, screens PR 8a) and not yet reported; OAG reports need 4.2 |
| 3.8 | Prosecutor portal | 3 | L | 4 | Filing packet exists |
| 3.9 | Turnkey hosted tier for small agencies | 3 | L | 5 | Needs 1.6 |
| 3.10 | Offline field reporting | 3 | XL | 4 | Partly done: record numbers (`Documents/specs/3.10-record-numbers.md`); the offline work itself specified (`Documents/specs/3.10-offline-mode.md`), its trial (PR 4) built, not yet tried on a real device |
| 3.11 | Customization layers: one catalog of settings held by the product, the state, the region, the agency, a role and a user | 3 | XL | 4 | Specified (`Documents/specs/3.11-customization-layers.md`, nineteen build PRs); PRs 1 to 8 built (layers in the catalog, the rule reader, "Set by", the reads of a setting's value on that reader, the exceptions on a closed list, the region's table, and the region's own values and locks with their permission, over the API and on the Region settings screen, and in setup, export and import; each user's theme and density kept on the server for a device where they chose nothing), the region's old columns out of use (PR 4b-1) and, with the old table of people's shortcuts, deleted once their copies are checked (PR 4b-2), and My settings, where a person sets their theme, density and shortcuts, with a region's lock reaching the shortcuts (PR 9a), and the role layer (PR 10: a role's own values, the order of the roles, and the agency's and a role's locks, over the API and on the shortcuts page), with its screens (PR 11: Settings by role, and the starting screen by person, role and agency, where a sign-in lands), and a region's picklists, copied into each agency's own and locked where the region says so (PR 12), and narrative templates of a region, a role and a person beside the agency's, over the API and in the writer's list (PR 13a), with their screens and the clearing of a departed person's (PR 13b), and each person's own list columns and starting filters in My settings (PR 9b), and a Super user's page that clears the templates of a jurisdiction administrator who has left (PR 13c); PR 14, state packs, waits for a second state. The citation close rule waits until citations can be closed |
| 4.1 | Crime analysis: comparisons, hot spots, repeat locations | 4 | L | 4 | Not built |
| 4.2 | Use-of-force and pursuit reports | 4 | L | 4 | Not built |
| 4.3 | Complaints and internal affairs | 4 | L | 3 | Not built |
| 4.4 | Notifications (in-app and email) | 4 | M | 3 | Partly built: on the React home, a small box says what happened to the user's own work (a report returned or approved, one they returned that is back, a case or a task given to them, an answer to a request), each a link to its record and read through the same visibility rules as everything else. Email and deadline notifications are not built (`Documents/specs/4.4-notifications.md`) |
| 4.5 | Single sign-on and phishing-resistant MFA | 4 | M | 3 | TOTP MFA exists |
| 4.6 | Calls-for-service import from file | 4 | M | 3 | Built (specified with 1G.0; two PRs of its own): PR 5a built (a dispatch file in CSV, JSON or XML uploaded to a connection, the calls and who sees them, a report started from a call; how long a call is kept; server and API), and its fields and codes are matched on screen (1G.0 PR 7); and the upload, the calls and the review queue have their screens (1G.0 PR 8); PR 10 built (the demo: a simulated dispatch system whose calls arrive and wait for review) |
| 4.7 | Links to body camera and digital evidence | 4 | M | 3 | Not built |
| 4.8 | Photo lineup builder | 4 | M | 3 | Mugshots exist |
| 4.9 | Public transparency portal and open data | 4 | M | 3 | Not built |
| 4.10 | Explicit cross-agency sharing | 4 | L | 3 | Shared names and locations only |
| 4.11 | Agency-defined custom fields | 4 | L | 4 | Specified for incidents (`Documents/specs/4.11-added-fields.md`, seven build PRs). PR 1 built: the page where an administrator adds a field and previews it, on the demo only; no report shows one yet. PR 2, the answers, waits for the 1.20 PRs that change how a court order is carried out (its PR 7b, 7c, 4d and 10) |
| 4.12 | Gang intelligence under CCP ch. 67 and 28 CFR Part 23 | 4 | L | 2 | Not built; built only if an agency asks, with its own specification (owner, 7 December 2026) |
| 4.13 | Record screens built around common entries: who, what, when and where first, empty parts folded, entry by what happened | 4 | L | 5 | Specified (`Documents/specs/4.13-record-screens.md`; entry by what happened in `Documents/specs/4.13-entry-by-type.md`, which splits PRs 8 to 13 into twelve); PRs 1 to 6 built: an incident, an arrest, a citation, a field contact, a case, a name, a vehicle and a property item say who, what, when and where at their top, and an incident's empty parts are one card; a name, a vehicle and a property item say when they were last on a report the reader may open; an incident that is not being edited reads like a report, with its people, property and vehicles as short rows that open and its state report as one line that opens; changing one leaves it as it is read, and opens only the part being changed; PRs 7 to 12b built: a new report starts from "What happened?", a list each agency can change, and each kind of report it offers has a page of its own that is saved at once, fills in most of the state report where there is a crime, and starts the narrative; left are arrests, citations and locations (PRs 13a to 14) |
| 5.1 | Recently viewed records | 5 | S | 2 | Built: Recent, on the right edge of every page of the React app, slides out the records the user opened lately, newest first, with their pinned ones on top; it stays open beside the page at a desk, from the start on a wide screen, and slides over the page on a phone. The latest are in Ctrl K too. Private to the user, 30 days by default, read through the same visibility rules as everything else (`Documents/specs/5.1-recent-records.md`). While an incident report, an arrest or a citation is edited, a person, place or vehicle is dragged from it onto a field, or put there with "Use"; the other forms come next |
| 5.2 | Agency logo and header on prints | 5 | S | 2 | Built with 1.7: header text is an agency setting (`PrintHeaderText`), and the Agency Settings page uploads (PNG or JPEG) and removes the logo that prints on reports (#277) |
| 5.3 | Per-user hotkey overrides | 5 | S | 1 | Built: a user sets their own New, Modify, Save and Release shortcuts, or resets one to the agency's, on My settings in the React app (`/app/settings`; `GET`/`PUT /api/v1/me/settings`). Kept once per user in `UserSettings` since 3.11 PR 9a, and put aside where the region has locked the shortcut; the classic pages and the React app both read the result (`/agency/settings` `hotkeys` is what applies to the caller). A key the browser keeps, the command palette's Ctrl+K, a malformed shortcut or one two actions would share is refused on its field |
| 5.4 | Dark theme | 5 | S | 1 | Built: system, light or dark in the React app and on the classic pages. Both read the same `ar.theme` browser preference (`js/theme.js` on the classic pages; a Theme selector in their header); "system" follows `prefers-color-scheme`. Classic colours are CSS custom properties with dark values; prints and print layouts stay light; the axe crawl runs the classic pages in both themes (gradient backgrounds it can only report as incomplete were checked by hand) |
| 5.5 | Pinned or favourite records | 5 | S | 1 | Built: a Pin toggle on the React page of an incident, arrest, citation, case, name, location, property item or warrant (vehicles are pinnable over the API; they have no React page yet), and "Pinned records" on the React home beside "My recent work". At most 25 per user and agency; read through the same visibility rules as everything else |
| 5.6 | Weather lookup on incidents | 5 | S | 1 | Not built |
| 5.7 | Spanish user interface | 5 | M | 2 | Not built |
| 5.8 | Pawn and secondhand dealer matching | 5 | M | 2 | Needs 1.10 |
| 6.1 | Native iOS and Android apps | 6 | XL | 2 | Not built |
| 6.2 | Our own video storage and redaction | 6 | XL | 2 | Not built |
| 6.3 | Full jail management system | 6 | XL | 2 | Not built |
| 6.4 | Our own CAD | 6 | XL | 3 | Not built |
| 6.5 | Active-active high availability | 6 | XL | 2 | Single instance |
| 6.6 | Our own geocoder or GIS | 6 | XL | 1 | Google Maps |

## Tier 0: Open defects that undermine the baseline

Fix these before demonstrating to an agency. An evaluator who finds an empty incident that
can be closed or a citation issued without a court date will stop looking at features.
Eleven of the twelve defects first listed here are fixed and closed (#123, #124, #126,
#127, #128, #129, #130, #131, #132, #133 and #135). #134 has one step left, which waits on
a deploy. #210 and #211 are follow-ups the owner agreed in #196. #210 is done and closed:
the generic Fraud row is retired in favour of rows for PC 32.31 and 32.51(c)(1), and a
Class C row for refusing to identify after arrest (PC 38.02(a)) sits beside the Class B
Failure to Identify row, without a DPS code because the DPS list has none for it (the owner
chose that over the generic `48999999 OBSTRUCT POLICE CLASS C`). The owner then had a second
Class C row added the same way, for a detained driver's refusal (PC 38.02(b-1)), typically
at a traffic stop. #211 is parked work, kept
here so it is not lost, and does not block a demonstration. Each row says what is left; the
issue's latest status comment has the detail.

| Issue | Problem | What is left | Why it matters |
|---|---|---|---|
| [#134](https://github.com/jneb170/Authority.Records/issues/134) | Time handling inconsistencies and daylight-saving ambiguity | Step 5 of `Documents/time-handling-decision.md`: dropping the old wall-clock columns once a deploy snapshot holds the finished backfill. Steps 1 to 4 (zone labels, the UTC, offset and zone columns, the backfill, and the daylight-saving prompts) are done | NIBRS dates, deadlines and statistics depend on it |
| [#211](https://github.com/jneb170/Authority.Records/issues/211) | Deferred from #196: rename `Charge.UcrCode`, a search-first Names list, keyset paging | Nothing to do yet: each waits for other work (1.26, a real agency's data, 3.2) | Bundled so none is lost |

### 0.1 Always-on public demo

Effort M · Value 4 · Status: in progress. Done: `/health`, automatic rollback with a pre-deploy database snapshot, the post-deploy visitor check from GitHub, and a nightly run (`.github/workflows/nightly.yml`) that deploys `master` when it moved and resets the demo to the seeded data (`.github/workflows/demo-reset.yml`), with a visitor check that emails on failure; the hourly check is now run on demand only (development efficiency plan, A7). Landing page done (public `/app/about`, linked from sign-in). Still to do: the external uptime monitor (an owner setup step, in `Documents/aws-deployment-guide.md`), feature switches · Depends on: nothing to build; the reset moved to PostgreSQL with 1.6D (done)

Not an open defect, but placed in tier 0 because the demo is public now. See
[Always demo-ready](#always-demo-ready).

**Why.** Visitors open the demo without warning. Today a deploy that breaks the app
fails the workflow but leaves the broken version running until someone notices, nothing alerts anyone when the site is down, and records created
by visitors accumulate.

**Scope.**
- **Automatic rollback.** The deploy keeps the previous image and returns to it if the
  post-deploy check fails.
- **A real post-deploy check:** sign in as a demo visitor and open a seeded incident,
  reusing `scripts/demo-browser/smoke.js`, instead of only loading the sign-in page.
- **External uptime monitoring** with an alert to the owner's phone (a free uptime service,
  or a Route 53 health check with an alarm).
- **Nightly reset** of the demo data to the seeded set.
- **Feature switches** that keep unfinished modules hidden for the demo agency.
- **A landing page:** what the demo shows, a notice that all data is fictional, the demo
  accounts, and an "About this demo" page saying what it shows, how to explore it and who built it.
- A choice of role on the way in, supervisor, patrol officer or records clerk, and a way to change it inside the demo: built
  (`Documents/specs/frontend-shell.md`, "As built: the demo's role"). Later: the "what's new" panel from 2.9.

**Done when.** A deliberately broken deploy rolls back by itself within minutes and sends
an alert, and each morning the demo is back to its seeded state.

## Tier 1: Standard features every RMS is expected to have

Ordered so that each item's dependencies come before it, and so that the gaps an evaluator
notices first close first. Where a later item adds to an earlier one (for example the
property segment of NIBRS, which needs the property index), that part is listed under the
later item. Items 1.1 to 1.6 make the existing modules trustworthy. Items
1.7 to 1.21 complete the records set. Items 1.22 to 1.24 are standard but less often
decisive for the small and mid-sized Texas agencies this product suits. Item 1.25, the
API, was added after the dependency analysis. It is numbered last, but the build order
schedules it early because it is needed whichever way decision D0 goes. Items 1.3R, the
role editor, and 1.26, agency configuration, were added when the owner made
configurability a rule for the whole product (see
[Configurable, with defaults](#configurable-with-defaults)); both are scheduled early. Item 1.29, history on index records, was added by the
owner on 31 December 2026.
Item 1.6 was split into 1.6D (PostgreSQL), 1.6I (the AWS platform as code) and 1.6
(production readiness) when the hosting plan was made concrete; 1.6I has since moved to
[tier 1G](#tier-1g-standard-but-gated-by-an-outside-party).

### 1.1 Supervisor report review and approval

Effort M · Value 5 · Status: in progress, see the Progress list in `Documents/specs/1.1-report-approval.md` (incident review built in the domain, application, API and the Blazor and React incident screens; amendments after approval enforced; supplement review on the Blazor and React case pages, arrest review (off by default) on the React arrest screen, an approved arrest report amended only with a reason (#501); reopen on request on the React incident screen; a dedicated React review queue screen (the home page lists reports awaiting review, returned to me and requests to reopen) remains) · Depends on: builds on #123; later stage with 1.3

**Why.** Every RMS routes reports to a supervisor before they become official. Today an
incident moves Draft → Open → Closed → Archived with no review step. Since #123 it can't leave
Draft or close without the agency's required fields, and a supervisor reopens a closed report
in one step with a reason; a request-and-approve reopen belongs here. Cases already have
approval of suspension and closure, so the pattern exists.

**Scope.**
- Submit for review on incidents, arrests and supplements (narratives written after the
  original report). Approve, or return with comments the author must address.
- An approved report is fixed. Later changes are supplements or audited amendments, not
  edits in place.
- A review queue for supervisors, and a "returned to me" queue for authors (see 2.2).
- Agency setting for self-approval, following `ConfigurationKeys.CaseClosureApproval`.
- At first route to any supervisor in the agency; route by unit once 1.3 exists.
- Run the NIBRS check from #181 on submit and show its findings to the reviewer. Findings
  never block submission; agencies decide whether they block approval.

**Done when.** A report cannot become official without an approval or a recorded
self-approval. A returned report shows the comments to its author. Every step is in the
audit trail with who and when.

### 1.2 NIBRS completion

Effort L · Value 5 · Status: offenses, victims and offenders in #181; built under `Documents/specs/1.2-nibrs-completion.md` (PRs 1 to 9; the Texas drug seizure segment waits for 1.10N): the Administrative Segment's back end built (ORI setting, incident number and date rules, cargo theft answered on the incident page, exceptional clearance with the case closure "Cleared by exceptional means", set, changed or removed on the incident page and chosen in the case's closure dialogs (PR 7a)); the arrestee segment and Group B arrest reports' back end built (NIBRS fields on arrests and citations, the "report as arrestee" link flag, apprehensions, the arrest type setting, clearance by arrest, 071; the incident page's Arrestees panel in PR 7b, and the arrest and citation pages' NIBRS section with their seeded demo data in PR 8); the Texas addendum built (Texas rules on segments 1 to 7, family violence, sexual assault lines, and their panels on the incident page, PR 7b; drug seizure waits for 1.10N); report status and resubmission built (#359: acceptance and deletion recorded by hand, the tracker, the work queue; the incident page's report status panel records them, PR 7a); the HTTP API built (PR 6a: the incident routes and the work queue; PR 6b: the arrest and citation routes and the offense, victim and offender writes; PR 6c: the code lists and field rules the segment editors follow, and each finding's source); the work queue's React screen built, with accepted reports seeded in the demo (PR 9); the React incident's NIBRS section (web-incidents PR 6: the segments, the findings with their source, the administrative segment and clearance) · Depends on: builds on #181, #126; before go-live, #134; later stage with #183

**Why.** Texas agencies must report NIBRS, and RFPs ask for a certified state submission.

**Scope** (what #181 leaves out, per its description):
- Clearance on the incident (data elements 4 and 5) and its rules (557, 558, 071), tied to
  case closure in the `Case` aggregate. This is case-management step 7.
- Arrestee segment from linked arrests and citations, including the "summoned or cited"
  arrest type for citations.
- The property segment is not part of this item. It needs the property index, so it ships
  with 1.10.
- Group B arrest reports for arrests with no linked Group A incident.
- The Texas addendum segments: family violence, drug seizure and sexual assault (see the
  `nibrs-ucr-reporting` skill).
- Mark an incident for resubmission when a reportable field changes after acceptance.
- ~~Fix the gap #181 notes: a name merge must move victims and offenders to the surviving
  name.~~ Done: merge and unmerge move them, and the merge preview counts them.

**Done when.** A complete Group A incident with no property involved passes every rule in
`NibrsRules`, including clearance and arrestee rules, and a change after submission marks
it for resubmission.

### 1.3 Permissions model

Effort L · Value 5 · Status: a fixed permission catalogue checked on every request and on the pages and links that narrow access, held through flat roles whose permissions each agency can change (migration steps 2 and 4), with the Command and Analyst defaults added; modules can be switched off per agency, and every list and related-record query shows only the record types the user can read; the agency structure (units and divisions, shifts, dated assignments), modules limited to units and each record's owning unit are built (their screens are 1.3R PR 2's); deleted records are seen only by who may restore them, and a record with a juvenile subject only by a holder of `restricted.juvenile` or someone who took part in it (computed in the save, enforced in the queries), with a row for every open of or refused attempt at one; Sensitive and Internal applied by a person with an access list of users and units, the audit viewer withholding the text of rows about a record its reader may not see, a row for every grant, a holder's lock released when a restriction takes their sight of the record, and a juvenile restrained person's date of birth and address withheld on a protection order; a unit's default restriction applied to the records it owns from their creation, and each audit row stamped with the record it is about; a name of the shared index that is only a juvenile subject hidden from the index for whoever may see none of its records (juvenile-only names, D15), with the warrant and order checks on a name looking past it (a hidden juvenile's warrant or order shown on their duplicate as a restricted item); role grants carry a scope, and the read of incidents, arrests, citations and cases at own, assigned, unit or division scope narrows what a user sees on every page and route, as `restricted.juvenile`, `restricted.sensitive` and `restricted.internal` at unit or division scope narrow which restricted records a user qualifies for (the scope is set through the API; a case covered by its incident's unit or the unit it is assigned to), and every command on an existing record checks its permission's scope against the records it acts on, the review queues following the approver's scope, with `records.route` for moving a record and `admin.roles` needed to set `OrganizationScope` back to `AgencyWide` (1.3 PR 5); the thirteen default roles with existing agencies kept on their access (PR 6), and in a new agency a second officer or the case's investigator makes the arrest or citation on another officer's report (its follow-up); the account-review reads (PR 7a); a user's roles given and taken away through one request (`SetUserRolesCommand`) that keeps each agency's last administrator, deactivation and deletion refused for oneself and for a user who holds more, user administration within the agencies where the caller holds `admin.users`, and Super's reset of an agency's role (PR 7b); no role taken away from, or reactivation of, a user who holds more than the caller, and no change of a demo account's roles while the demo runs (PR 7b-2); the separation-of-duties catalogue (no self-assignment, author and approver, closure requester and approver, user administration and restricted access with its Off, Warn and Enforce modes on every role and user save, a reactivation recorded as a grant, and the agency's own permission pairs) and no change of a demo account's agencies while the demo runs (PR 7c). Built: every PR in the Progress list of `Documents/specs/1.3-permissions-remaining.md`; the screens for units, roles and separation rules are 1.3R's · Depends on: builds on decision D5; later stage with 1.12

**Why.** The CJIS Security Policy requires least privilege, and any agency larger than a
handful of officers needs to keep juvenile, sealed, sensitive and internal affairs records
from most staff. A supervisor reviews their own squad, not the whole department. Every
agency divides this up differently, so the model must be data the agency controls, not
roles fixed in code (decision D5).
`.claude/skills/agency-structure-and-permissions/references/authority-records-today.md`
describes what exists and a migration path.

**Scope.**
- **Agency structure:** units, divisions and shifts, with dated personnel assignments.
- **Modules.** Each functional area is a module with its own permissions: incidents,
  arrests, citations, cases, names and other indices, evidence, warrants, field contacts,
  protection orders, use of force, internal affairs, records release, sealing, reports
  and statistics, and administration. A module's permissions are actions such as view,
  create, edit, approve, export and delete.
- **Roles are data.** A role is a named set of module permissions, each with a scope: own
  records, assigned records, unit, division or agency. The permission names are fixed in
  code, because each one is a check the code makes; which roles hold them is up to the
  agency (1.3R).
- **Modules restricted to units.** A module can be limited to members of named units. The
  internal affairs module is limited to the internal affairs unit by default: anyone
  outside it does not see the module in navigation, search, related-record links,
  dashboards, counts, exports or the API. The agency can change the units, for example
  where the chief handles complaints in a small department.
- **Modules switched off.** An agency that does not use a module (booking, say) turns it
  off and it disappears for everyone.
- **Record-level restrictions:** juvenile, sealed, sensitive and internal. A restricted
  record is hidden from lists and search for anyone without the permission, and an
  attempt to open it is audited. The agency chooses which roles may see each category,
  within the limits the law sets.
- **Separation of duties** where the law or policy expects it: evidence custodian versus
  destruction approver, report author versus approver. Conflicts the law requires are
  always enforced; the agency can add its own.
- **Default roles**, applied when an agency is set up, so it starts with a recommended
  set and changes it later. The proposal:

  | Default role | Modules and scope | Today's role |
  |---|---|---|
  | Agency administrator | Administration: users, roles, settings, units. No access to records unless the agency adds it, following least privilege | Admin |
  | Command staff | All operational modules, view agency-wide; approve | (new) |
  | Patrol supervisor | Incidents, arrests, citations, field contacts, use of force: view agency-wide, approve and return for their unit | Supervisor |
  | Patrol officer | Incidents, arrests, citations, field contacts: create, and edit their own; view agency-wide records that are not restricted; indices | Officer |
  | Investigator | Cases assigned to them: edit; incidents and supplements; evidence requests | Investigator |
  | Investigations supervisor | Cases: assign, approve suspension and closure, for their unit | (new) |
  | Dispatcher | Names, locations, vehicles, warrants, protection orders: view only | Dispatcher |
  | Records clerk | Records release, sealing, name merges, NIBRS submission, prints | Records |
  | Records supervisor | As records clerk, plus approving releases and sealing | (new) |
  | Evidence technician | Evidence custody | (new) |
  | Internal affairs investigator | Internal affairs module, for members of the internal affairs unit only | (new) |
  | Crime analyst | Reports and statistics; view of records that are not restricted, agency-wide | (new) |
  | Auditor | Audit log, view only | (new) |

  Existing users keep equivalent access: each of today's six roles maps to the default
  role beside it. The jurisdiction-level `Super` role stays outside agency roles.
- Give `Records` real duties: merge, release, sealing.
- Visibility rules live in the queries, not only in the pages.

**Done when.** A patrol officer cannot find a juvenile record or anything in the internal
affairs module by any search, list, relationship page, export or API call; a supervisor's
review queue holds only their unit's reports; a new agency starts with the default roles;
and the existing role-coverage test is extended to permissions and modules.

### 1.3R Role editor and unit setup

Effort L · Value 4 · Status: in progress, PRs 2, 3a, 3b, 4, 5a, 5b, 5c, 6, 7, 9 and 10 built, 8a and 8b left (`Documents/specs/1.3R-role-editor-and-units.md`: custom roles created, copied, renamed and retired, a plain-language preview, comparison with the default and permissions a release adds shown as pending, roles given per agency with start and end dates, the last administrator kept on every date ahead, restricted access confirmed, React screens for roles, units, shifts, assignments, modules and record restrictions, and the setup's roles and units steps, in thirteen build PRs; re-sized to L by the owner on 7 December 2026). The roles screens create, copy, rename, change, compare, reset, retire and reinstate roles, with a preview in plain words, and the administrator's user and role management locked on (PR 6); units, shifts, personnel with their unit assignments, and modules have React screens (PR 2: #642, #709); roles are data (custom and retired roles in the model and every check, restricted access confirmed on the API's role grants and resets: PR 3a's first part); what the structure opens (modules, unit limits, moves, assignments, unit scope) is confirmed too (PR 4a); a role is previewed in plain words and compared with its default, and what its default gained is accepted into it (PR 4b); the settings that name roles take the agency's own, anyone who holds `case.work` may hold a case, and the configuration file carries the agency's own roles (PR 3b); a record is marked Sensitive or Internal, unmarked, and given its list of people and units from its own screen (PR 10); agency setup renames or leaves out default roles and enters the first units, and grants nothing (PR 9) · Depends on: builds on 1.3 (PRs 3a and 9 after its PR 6, PRs 4 and 5a after its PR 7; PRs 2 and 10 are built)

**Why.** Default roles only help if the agency can change them. Agencies have roles no
default anticipates (reserve officer, school resource officer, civilian report taker,
part-time records clerk), and they reorganise.

**Scope.**
- Create, copy, rename and retire roles. Copying a default role is the usual start.
- For each module, choose the permissions and the scope. A preview shows, in plain
  language, what someone with the role can see and do.
- Compare a role with the default it came from, and reset it to that default.
- Manage units, divisions and shifts, and which units a restricted module is limited to.
- Assign roles to users, with start and end dates.
- Safeguards: the last agency administrator cannot be removed; granting access to a
  restricted category or module asks for confirmation; separation-of-duties conflicts are
  shown, and those the law requires are blocked. Every change is audited (1.4).

**Done when.** An administrator can create a "Reserve officer" role from Patrol officer
without approval rights, and limit the internal affairs module to a different unit, and
tests show both changes take effect in navigation, search, lists and the API without a
restart.

### 1.4 Complete audit

Effort M · Value 5 · Status: done (`Documents/specs/1.4-complete-audit.md`); changes, a citation's court appearance and earlier-hearing demand, a correction to an issued citation with its reason (required by default, the `CitationCorrectionReason` setting), and every MediatR request (views, searches with their redacted criteria and results, lists, prints, exports, administration, audit reads, refusals and failures, a refused change naming the record it was about), sign-ins (each outcome, with a session id on every row of the session), administration calls outside MediatR, every change to an account, password, second factor, role, agency membership, agency or jurisdiction, refusals decided before MediatR (a page's or endpoint's permission policy, the router's refusal), the filing packet and the agency settings export as exports naming what they hold, jurisdiction settings and arrest finalisation as change rows audited; tamper evidence built (PR 5a: every row MAC'd as it is saved, hash chains with their heads in the accounts database, epochs, a daily verifier that records each break); identifiers in criteria and account rows, and SSN- and phone-shaped runs in typed text, kept only as keyed tokens (PR 5b: an identifier key, and a user-name key no lookup holds); `audit.manage` and `super.audit-manage`, with the audit-read and integrity rows and the audit settings' history shown only to their holders, and the three audit settings (retention, the purge suspension, recording reference reads) written only by `SetAuditSettingsCommand` (PR 5c; a fourth, the identifier lookups per hour, in PR 6b2), with `audit.manage` given once, at start-up, to each Admin role an agency edited before it; retention built (PR 5d: access entries older than the agency's period removed daily behind MAC'd checkpoints the verifier continues from, a cut waiting 30 days, a suspension keeping everything, successful reference reads recorded while the agency asks, maintenance updates named); alerting built (PR 5e: alerts in the accounts database for a failed audit write, the sealer behind, a break, an audit key that cannot be read and the verifier overdue, posted to an optional webhook; the integrity status, an agency seeing the logs it shares only as healthy or not; an on-demand verification; acknowledging an alert with a recorded reason, a break's as a known exception retention may go past); the audit search with its filters and `/api/v1/audit` (PR 6a and 6b); the identifier lookup, limited per user and hour by a fourth audit setting, and free text matching the message only within 31 days (PR 6b2); the viewer (PR 6c: the outcome, source, session, request and address filters and columns, a change row's request outcome, an entry's detail that follows its session, request, address or record, the integrity panel with "Verify now", "Acknowledge" with a reason and the audit settings, and the alert banner on every classic page for audit readers) · Depends on: none

**Why.** CJIS requires audit of access, not just change.

**Scope.**
- Audit record views (at least for restricted and person records), searches with their
  criteria, exports, prints, sign-in success and failure, and permission changes.
- Audit changes to a citation's offense details: the court appearance time, and the
  earlier-hearing demand that waives the minimum days to appearance (#219). Done:
  `CitationCourtAppearanceChangedDomainEvent`.
- Make audit tamper-evident (for example a hash chain), and alert if audit writing fails.
- Set a stated audit retention, and keep cleanup jobs away from audit tables.
- An audit search screen for the agency's security officer, filtered by user, record and
  date.

**Done when.** For any record, an administrator can list who viewed, printed or exported it
and when, and an altered audit row is detected.

### 1.5 Session and password hardening

Effort M · Value 4 · Status: in progress; the owner's questions were answered on 6 December 2026 (`Documents/specs/1.5-session-and-password-hardening.md`: server-side sessions, the idle lock, the absolute limit, the logon notice, the second factor, passwords, privileged re-authentication and account inactivity, in twelve build PRs). Built: server-side sessions with the absolute limit, `__Host-` cookies, sign-out by POST and session-bound antiforgery tokens (PR 2); the password rules: no composition rules, the primary agency's minimum length (default 12), the bundled banned list and the account's context words, and the optional Pwned Passwords range check, off by default (PR 6a); temporary passwords and the set-password page: an administrator's create and reset generate a password shown once and valid 7 days, a second-factor reset asks for a new password, the bootstrapped Super's configured password is temporary, a session that must set one is confined to the Razor `/account/set-password` (which also replaced the Blazor change-password page, ending the account's other sessions), and the API refuses its sign-in (PR 6b-1); a sign-in that asks for a new password, once the code was right, when the one used has come onto the banned list or is older than the agency allows (`PasswordMaxAgeDays`, 365 days by default and at most) (PR 6b-2); the notice about using the system before every sign-in (CJIS AC-8), with a paragraph the installation may add and, where it asks, a separate tick (PR 4); authenticator codes that work once, and wrong recovery codes counted toward the lockout (PR 5a); the password again before an administrator's change, 15 minutes after it was last given or sooner by the agency's setting (PR 7b); limits on wrong passwords and codes from one address (10 a minute for one account, 60 in all, a right one never counted) on every sign-in, unlock and set-password page and the API, and server settings looser than the CJIS Security Policy ignored over a network and shown to administrators, the demo accounts' exemptions among them only while the demo is on (PR 7a); an agency's first administrator made while the agency is set up, with a temporary password (PR 9). Built before it: TOTP MFA, lockout after 5 failures, 8-hour sliding cookie · Depends on: none

**Scope.** Idle timeout with re-authentication, an absolute session limit, a logon banner
the user acknowledges, and a breached-password check on set and change. See the gap list in
`.claude/skills/production-operations/references/agency-readiness.md`.

**Done when.** An idle session locks after the agency's configured period (default 30
minutes), and every item in the authentication section of the readiness gap list is met or
recorded as the agency's responsibility.

- From 1.4 PR 4a, both closed: a flood of attempts on the web sign-in pages wrote an audit row each
  (1.5 PR 7a); a session replaced by a new sign-in, or one that expires, got no end row in the audit
  trail (1.5 PR 2). See "Not in PR 4a" in `Documents/specs/1.4-complete-audit.md`.

### 1.6D PostgreSQL for production and the demo

Effort M · Value 5 · Status: done, see the Progress checklist in `Documents/specs/1.6D-postgresql.md`. Done: the Npgsql provider can be selected (`DefaultDatabaseProvider=Postgres`), the model builds for PostgreSQL, and `Build & Test` runs it on a real server; the demo host has a PostgreSQL container beside the app, and `deploy/aws/deploy.sh` snapshotted, rolled back and reset both SQLite files and PostgreSQL databases until PR 8 (rehearsed by `deploy/aws/test-deploy.sh`); the host starts on PostgreSQL (startup path, host tests and a query sweep, `scripts/run-local-demo.sh --postgres`, a browser smoke workflow); the account import from `auth.db` at the cutover (`LegacyAuthImport`, deleted in PR 8 once it had run); the cutover (PR 6): one PostgreSQL migration set per context, the image, the local demo and the accessibility crawl on PostgreSQL, SQL Server refused; SQL Server retired (PR 7): its provider, package, tool, script and connection settings deleted, and the entity configurations written for PostgreSQL; the close-out (PR 8): the account import deleted, `deploy/aws/deploy.sh` PostgreSQL only (an image from before the cutover is refused), and the app no longer mounts the SQLite files' volume, which the owner deletes (the runbook's "Back up") · Depends on: builds on decision D2

**Plan.** `Documents/specs/1.6D-postgresql.md` has the pull requests in order with a
Progress checklist, and the decisions taken.
`.claude/skills/production-operations/references/postgresql.md` lists every place SQLite,
SQL Server and PostgreSQL differ in this codebase and how each statement was verified.

**Why.** SQLite allows one writer at a time, cannot be shared by more than one app server,
and has no replication or failover, so no agency can run on it. PostgreSQL is chosen over
SQL Server (decision D2) for hosted cost, PostGIS for maps and beats (1.12, 2.8, 4.1),
fuzzy name matching and search (1.14), and `jsonb` for custom fields (4.11, whose specification
of 24 December 2026 stores one row per answer instead). Switching
before go-live means no real records ever move between databases.

**Scope.**
- The Npgsql provider and one PostgreSQL set of migrations, replacing the SQLite and SQL
  Server sets. Tests keep in-memory SQLite, which they build with `EnsureCreated()`, not
  from migrations.
- Fix the behavior differences once: case-insensitive comparison for names, record
  numbers and search (a case-insensitive collation or `citext`); UTC-only timestamps,
  together with #134; record numbers from database sequences instead of
  `SqliteRecordNumberRepair`; and the provider branches in `AppDbContext`.
- CI runs the integration tests against a real PostgreSQL as well as in-memory SQLite.
- The demo runs a PostgreSQL container on Lightsail; check memory on the 2 GB instance.
  The demo data is reseeded, not migrated, because it is fictional.
- `scripts/run-local-demo.sh` and the cloud environment's setup script install a local
  PostgreSQL.
- Update the deployment guide and the operations runbook.

**Done when.** The demo runs on PostgreSQL, CI is green against both databases, and the
SQLite and SQL Server migration folders are deleted.

### 1.6 Production readiness for real criminal justice information

Effort L · Value 5 · Status: in progress (`Documents/specs/1.6-production-readiness.md`); the control matrix and its checker (PR 2, `Documents/cjis-evidence/`) and the installation notice with the vulnerability reporting channel (PR 5) are built; today a single Lightsail instance, PostgreSQL in a container beside the app (1.6D), daily snapshots, no monitoring · Depends on: builds on 1.6I; before go-live, #133 (closed)

**Specification.** `Documents/specs/1.6-production-readiness.md` has the gap list by CJIS Security Policy control
(each met, partly met or not met, with the PR, owner action or agency duty that closes it), the decisions, thirteen
pull requests in order, the owner's checklist of what no software provides (the Security Addendum, fingerprint-based
checks, training, the written plans, the state's approval) and eleven open questions. It recommends AWS GovCloud for
staging and production (its question 1), which the hosting table above already assumes. Four of its PRs need no AWS
and no pilot: the control matrix (built), field protection for Social Security numbers, the operational events and incident
hooks, and the installation notice with the vulnerability reporting channel (built).

**Why.** No agency will put live records on the current demo deployment, and an evaluator
asks for uptime, backup and CJIS evidence before features. Start this when a pilot agency
is near, because it is the point where hosting costs begin.

**Scope** (from the readiness gap list):
- Build staging and production in GovCloud with the production setting of 1.6I.
- Encryption at rest for databases, mugshots, attachments and backups; Data Protection
  keys protected; field-level protection for SSNs and similar identifiers.
- Off-account backups at an interval measured in hours, with tested restores and written
  recovery time and recovery point targets.
- External uptime monitoring and alerts to a person.
- Scheduled releases through staging with notice to connected users (see 2.9), and
  restricted administrative access.
- A one-day test of the production shape: fail over the database and lose an app task,
  then confirm users keep working.
- A CJIS evidence package: each Security Policy control marked as met by the application,
  met by the hosting, or the agency's responsibility.

**Done when.** A restore from an off-account backup has been performed and timed, the
failover test has passed, and the CJIS evidence package is complete enough to hand to a
CJIS Systems Agency auditor.

### 1.7 Report prints and general data export

Effort M · Value 4 · Status: done (`Documents/specs/1.7-prints-and-export.md`): the output log (`RecordOutput`), `records.print` and `records.export`, the print and export settings, the logo store, the CSV exports and the incident, arrest and case report prints (application layer and PDF), with the name print and the citation form logged, are built, every print and export is under `/api/v1` (`OutputApiEndpoints`), and the incident, arrest and case pages have Print report and every list page Export CSV, in the React screens too (arrest report and the arrest, citation, name and location exports, #419); the incident report also prints the property on the report (write-flow demo audit, item 1), and an agency's default sections are stored as the sections it leaves out, so a section added later prints for every agency until it turns it off (#424, option 3; `PrintSectionsAsExclusions` moved the saved lists) · Depends on: before go-live, 1.3, 1.4

**Scope.** A printable, paginated PDF for incidents (front page, persons, offenses,
property, narratives), arrests and cases; CSV export of any list view; every print and export audited
(1.4) and filtered by the viewer's permissions (1.3).

**Done when.** An officer can print a complete incident report for court, and every list
can be exported to CSV under the same visibility rules as the screen.

### 1.8 Attachments on any record

Effort L · Value 4 · Status: built (the malware scanner and the S3 store come with 1.6 and 1.6I): the first half, PRs 2, 8a, 3, 4a, 4b, 5 and 6 (the file store and the file checks, the demo reset setting attachments aside, the attachment record with its settings and catalogs, the requests that add, list, edit, remove and restore files on reports and cases, with their visibility and audit, the content view and download with the stored file's hash checked first and a report's files withheld under a victim pseudonym, and their routes under `/api/v1` with the streamed multipart upload, and the React attachments section on the incident, arrest, citation and case screens), and of the second half PR 8b (the demo's seeded files on two reports and a case), PR 7a (the files' index on the incident, arrest and case prints, and the release workbench's notice that the incident's files are never in a copy), PR 4c (files on names, locations, property items and vehicles, each agency's own, a protected victim's name's files withheld, a report's or case's file cleared of protected names by a holder, and files moved by name merges), PR 6b (the section on the name, location, property and vehicle screens, and the Clear action), PR 2b (Word and Excel documents, plain text and sound recordings, off until an agency takes them, each read for macros, embedded files and outside content), PR 3b (a daily sweep that sets aside, and never deletes, files no record names) and PR 7b (the report's and the case's files, the narratives and files of the report's arrests and citations, the files of its property and the arrests' booking photos, disclosed to the prosecutor: listed in the filing packet with their hashes, and downloaded with it as one ZIP) are built (`Documents/specs/1.8-attachments.md`, re-sized from M to L by the owner on 7 December 2026: one owner per file, the record's visibility and the pseudonym rule, type checked by bytes, hashed, audited, on the prints, the filing packet and the removal catalog; re-split on 16 December into a first half of seven build PRs in the MVP (files on incidents, arrests, citations and cases; images and PDFs) and a second half of seven) · Depends on: before go-live, 1.6; later stage with 1.20

**Scope.** Files, photos and PDFs on incidents, arrests, citations, cases and index
records, with a type, description and author. Storage follows the mugshot pattern
(`IMugshotStorageService`). Attachments follow the record's retention, sealing and
expunction rules (1.20).

**Done when.** A file attached to an incident is included in the incident print's index and
in the case filing packet, follows the record's soft delete and restore, and is on the
list of stores that 1.20's removal path must clear.

### 1.9 Vehicle index

Effort L · Value 5 · Status: built (`Documents/specs/1.9-vehicle-index.md`): the vehicle record, its plates, matching and search, owners and status history, vehicles on reports, the HTTP API (`/api/v1/vehicles`, `/api/v1/incidents/{id}/vehicles`) and the React screens (`web/src/features/vehicles/`, the incident's Vehicles card) built, and the citation link (PR 7, #722) · See `Documents/master-indices-plan.md`, phase 4 · Depends on: builds on #180

The citation link (PR 7, #722): each issued citation's vehicle linked to a vehicle record by `CitationVehicleLink` and the citation vehicle indexer, with `/api/v1/citations/{id}/vehicle-link`.

Includes VIN validation, plate history, owner links, status history (stolen, recovered,
towed), and turning `CitationVehicle` into a snapshot of an index record.

### 1.10 Property index

Effort L · Value 5 · Status: built (item index, property on reports, owner links, the stolen notice, the HTTP API and the React screens built; the NIBRS property segment, 1.10N, specified in `Documents/specs/1.10N-nibrs-property-segment.md` and built: PRs 2a and 2b built the segments' derivation with the drug entries, the offense's property answer and the drugs not seized, the `NibrsDrugPriority` setting with the incident's own choice, and the projection; PR 3 loads the property, marks accepted reports on property events and on a change of the drug order or state, adds `RecheckNibrsReportsCommand`, the NIBRS view's property part and the routes for the answer, the drug choice and the re-check; PRs 4a and 4b check the FBI property errors and warnings, 072 to 392 and 1302 to 1343, and PR 4c the RMS checks RMS-012 to RMS-020; PR 4d adds the demo property so every seeded Group A incident with a property offense passes them; PR 4e adds the roadmap's done test, a burglary with stolen and recovered items, a robbery, a 35A and 35B seizure and a completed 240 entered through the commands with no finding in any segment; PR 5a adds Texas Segment 8's drug seizure, the incident's fields and gardens, labs and precursors with `SetTexasDrugSeizureCommand` and its route, and the drug overflow in the projection; PR 5b adds its Texas DPS edits T-825, T-842 and T-843 and writes the overflow in code order; PR 6 shows the property, the offenses' answers, the drug choice and the Texas drug seizure on the classic incident page; PR 7 adds the React incident's Property (Segment 3) panel, each property offense's "Property involved" with its answer None or Unknown and a 35A's drug types not seized, the choice of the drug types reported first, the work queue's "Check accepted reports again" button, and the view's `valueFixed`) · See `Documents/specs/1.10-property-index.md` and `Documents/master-indices-plan.md`, phase 5 · Depends on: builds on #180

Includes NIBRS property description codes, NCIC article and gun codes, serial numbers, and
automatic cross-reference on serial number when an item is entered.

Also includes, as a second part (1.10N in `Documents/rms-feature-dependencies.md`), the
NIBRS property segment moved here from 1.2. That part also depends on 1.2; the index
itself does not, so it can be built alongside the NIBRS work. It covers loss type, value, quantity
and recovery from the property involvements, and the property rules in `NibrsRules`.
Done when a Group A incident with property passes every NIBRS rule.

1.10N is sized L (seven build PRs; the owner re-sized it from M on 6 December 2026). The schedule's unit numbers in
`Documents/rms-feature-dependencies.md` are not recomputed.

### 1.11 Property and evidence custody

Effort XL · Value 5 · Status: built: PR 2 (the `evidence.*` permissions and their default grants, the `evidence` module, the "Property and evidence" settings and picklists, and the storage location tree with `/api/v1/evidence-locations`) and PR 3a (the evidence item and its append-only chain of custody, domain and persistence; the PostgreSQL triggers on the chain and the items; each custody event's keyed digest in its change row) and PR 3b (intake, the batch of custody acts, confirmations, corrections, reclassification and the reads, `/api/v1/evidence`) and PR 3c (visibility by `evidence.read`'s scope and the restricted-report rule, the report guards, the demo's evidence) and PR 9 (the first React screens: the evidence list, an item with its chain and acts, My evidence, the scan station, "Take into evidence" on the incident's Property card; the module on for demo visitors) and PR 6 (inventories and audits of a storage location, `/api/v1/evidence-inventories`: what is missing, misplaced or unexpected, an audit only by people who did not handle the items) and PR 8 (the recordings other systems hold, named on an incident and linked only through the agency's template, `/api/v1/incidents/{id}/digital-evidence`) and PR 7a (barcode labels for items and storage locations and the hand-off receipt, as logged PDFs; a used location code is fixed) and PR 7b-1 (the chain of custody for court, checked both ways against the audit trail as it is printed) and PR 7b-2 (the disposition record, a count's discrepancy report, the evidence list as CSV, and each item's tag and status on the incident print) and PR 4a (holds: those a person places on an item or a report, and those an open or voided report, an open case, a prosecution or a court order gives, each stopping a disposition already under way) and PR 4b (how long evidence is kept: the agency's rules by class and reason, Texas's two legal minimums, the day each item may be looked at and the list of those whose day has come, `/api/v1/evidence/eligible`; a change that loosens an evidence rule waits 30 days) and PR 5a-1 (the request to dispose of evidence, `/api/v1/evidence-dispositions`: signed off by the case officer and the prosecutor, approved or denied item by item by someone who had no part in it) and PR 5a-2 (carrying an approved request out: everything checked again, the item's custody ended in its chain, a destruction only once its witness confirms it) and PR 5b-1 (Texas's rules for a disposal, the grounds, notices, orders and days its statutes ask for, for no other state) and PR 5b-2 (the return to the owner, a person or an organization of the name index that merges of names move: the checks and the identification at the hand-over, Texas's orders and written request, a conditional return) and PR 10a (the property room's screens: storage locations, counts by scanner with their discrepancies, labels, receipts and prints from the browser, recounts, corrections and reclassification on an item's page, and an incident's digital evidence card) and PR 10b (holds on an item and a report, how long each item is kept, the items kept long enough, and disposition requests from asking to carrying out, with their record printed); specified in `Documents/specs/1.11-evidence-custody.md` ( storage locations, intake with tag numbers and labels, an append-only chain of custody, holds, retention with the state's legal floors, disposition approved by a second person, audits and inventories, the chain printed for court, and digital evidence as references, in fourteen build PRs; the owner re-sized it from L to XL on 6 December 2026) · Depends on: builds on 1.10; before go-live, 1.3

**Why.** Every RFP lists evidence with chain of custody and barcode tracking, and a broken
chain of custody can lose a prosecution.

**Scope.**
- Evidence intake against a property item: tag number, barcode label, storage location,
  packaging, submitting officer.
- Chain of custody as an append-only list of transfers (who, to whom, when, why). Lab
  submissions and court checkouts are transfers.
- Disposition: release to owner, destruction, auction, retention hold, each needing approval
  by someone other than the custodian.
- Audits and inventories by storage location, with a discrepancy report.
- Printed labels from the browser; a barcode scanner acting as a keyboard needs no
  integration.

**Done when.** The full custody history of any item can be printed for court, and
destruction cannot be approved by the person who requested it.

### 1.12 Location index upgrade

Effort L (was M; re-sized by the owner on 7 December 2026) · Value 4 · Status: partly built (`Documents/specs/1.12-location-index.md`): PR 2 built (the five location kinds with the fields each needs, the cross street, several place names, unit type, county, premise type, floors, `LocationRequiredFields`, and the reads, prints and public outputs that follow them; on the location form since PR 8a) and PR 3 built (latitude and longitude as numbers with their source, accuracy and geocoder quality, the older text read into them once in the background, the maps on the numbers) and PR 4a built (stored match keys filled in the background; the location list by kind, block range, any place name, cross street and distance from a point; the search box by a place's other names and second street; a protected person's own place is found by no name of theirs, and shown without it, on the addresses that arrests and citations copy, on prints and in the filing packets of other cases too) and PR 4b built (a new location compared with the index, on the location screens since PR 8a: the matches listed, and a strong one confirmed as another place before the save where the agency asks for it; the license scan by the same rule) and PR 5a built (each agency's area layers as dated versions, loaded from map polygons or address ranges under `admin.geofile`) and PR 5b built (which area of each layer a location is in, by address range or by its point, per agency and never written on the shared location) and PR 6a built (each report's own areas, by the boundaries of the day it happened) and PR 6b built (the standard reports by any of the agency's layers, as rows, columns and a filter; the public blotter and statistics by beat or another area where the agency chooses it, `PublicAreaLayer`, the ZIP code by default; the Locations list by area) and PR 7a built (each agency's own hazard notes on a place, a dog or a gate code, with where it was learned and a review day, out of view when nobody reviews them, and seen by other agencies only where the writing agency shares them) and PR 7b built (a person verifies a location, for every agency that shares it, until the location moves; and the queue of locations to review, each with why: unverified and lately used, unreadable coordinates, a possible intersection, no known beat, a hazard note past its review day) and PR 8 built (the location screens: the form by kind, with two streets for an intersection, the map writing the point with where it came from, the server's matches as a place is typed, in the new-location window of other screens too; hazard notes first on a location's page, its areas and Verify; the list's filters; and the review queue) and PR 9 built (the screens that load, look at and put in force an agency's beats and districts, and have reports' areas worked out again; the reports' filter by them; the beat on a report's header) · See `Documents/master-indices-plan.md`, phase 3

Intersections, numeric coordinates, a geofile of beats, districts and reporting areas copied
onto reports at event time, premise information and hazard notes. Beats and districts are
needed by 1.21 and 4.1. 1.3 ships with scoping by unit and owner; scoping by beat or
district is built on request only, if an agency asks for it (owner, 7 December 2026).

### 1.13 Organization index

Effort L · Value 3 · Status: built (`Documents/specs/1.13-organization-index.md`): PR 2 built (organization type and closed date, the type filters and suggestion, `OrganizationRequiredFields`, the two retired picklists switched off at every start), PR 3a built (names over time, premises and identifiers, the identifier search, the defaults for existing agencies), PR 3b built (matching at the premises and on identifiers, on create and edit, and the one-time key rewrite with a full duplicate scan), PR 4 built (contacts with review, the people view, the person's organizations, organizations at a location, contacts in merges), PR 5a built (the React create form with the type first, the profile's type and closed date, the list's type filters and suggestions, the classify screen, the "Organizations" menu entry), PR 5b built (the React profile: names over time and the prior-name prompt, the people with contacts and review, a person's organizations, the location's "Organizations here"), PR 6 built (organizations as NIBRS victims: the link on a business, financial institution, government, religious or other victim, the relink tool and type changes kept to the right kind, the victim form's organization picker and suggested type) · See `Documents/master-indices-plan.md`, phase 6

Businesses, schools, financial institutions, government bodies, other agencies, religious and nonprofit organizations,
kept in the name index with a fixed type, dated names and premises, identifiers and key-holder contacts. Gangs are not
recorded here: a gang designation needs its own legal process (Code Crim. Proc. ch. 67 in Texas) and would be its own
item (4.12), built on request.

### 1.14 Search across all indices

Effort L · Value 4 · Status: built (`Documents/specs/1.14-search-across-indices.md`): PR 2 (the `pg_trgm` trigram and plain indexes the search reads, migration `AddSearchIndexes`, and `SearchText`), and PR 3a (`SearchAllQuery`, audited, with its term reader, the two settings, the time budget and the wait for a rebuild, the incident, arrest, citation, case and location groups through the existing visibility filters, and the vehicle and property groups through new ones, a make resolved to its codes), and PR 3b (the person and organization groups through one name matcher, with "Last, First", a date or year of birth and sounds-like, which the Names search and list now use too, the juvenile-only rule, and the 1.27 pseudonym rule on every name lookup with the withheld audit term), and PR 4 (`POST /api/v1/search`, its problems `search-timeout`, `search-rebuilding` and `search-busy`, and two searches at once for a user), and PR 5 (the React screen at `/app/search` and the command palette's "Search all records"), and PR 6 (organizations from 1.13's organization index: the organization name, so "Walgreen Co." finds "Walgreens", their type and closed date, closed after open, and a type filter on the organizations group), and field contacts by their number (1.17 PR 9) · See `Documents/master-indices-plan.md`, phase 7 · Depends on: builds on 1.9, 1.10, 1.13; before go-live, 1.3

One search box across persons, locations, vehicles, property, organizations and report
numbers, filtered by the viewer's permissions. When 1G.1 exists, NCIC and state results join
it.

### 1.15 Texas NIBRS submission file and submission tracking

Effort L · Value 5 · Status: in progress (`Documents/specs/1.15-nibrs-submission.md`, seven build PRs, the flat-file writer built in PR 2 and its Level 3 and Segment 8 drug part in PR 7, the submission with `nibrs.submit` and its settings in PR 3, the month's preparation and its worker in PR 4a, Prepare, Discard and the submission queries in PR 4b, the agency-wide re-check's queue and worker in PR 5a, the download, sent, withdrawn and the state's outcomes by hand in PR 5b, the FBI EDS and WDS reader with response loading, removal and accepting the rest in PR 5c, the submission routes under `/api/v1/nibrs` in PR 6a, the record views' last submission, the work queue's submission kinds (`/api/v1/nibrs/queue/submitted`), the demo's first submission and `nibrs.submit` for its Supervisor in PR 6b, the React submissions screens (the months with those past due, preparing, the submission's page with its file, responses and outcomes) in PR 8a (#670); DPS's channel, response format and open file readings are questions for DPS before 1G.3) · Depends on: builds on 1.2; before go-live, #134; later stage with 1.10N

**Scope.**
- Build the submission from a projection, format it with a pure formatter, and store each
  file and the state's response (shape in the `nibrs-ucr-reporting` skill).
- Monthly submission workflow: select, validate, generate, record submission, import
  errors, show each rejected incident with its FBI error number and a link to fix it.
- Resubmissions and deletes for changed or voided incidents.

**Done when.** A month's incidents produce a file the Texas DPS test environment accepts
(certification itself is 1G.3), and every rejection maps back to the incident and rule.

### 1.16 Warrants

Effort L · Value 4 · Status: specified in `Documents/specs/1.16-warrants.md`; the warrant record (PR 2) and its history, worklists and demo data (PR 3) built in the application layer, its HTTP API (PR 4, `/api/v1/warrants`), and its React screens: list, validation worklist, warrant page, entry and correction, and the history's actions (PR 5, #462); and where an officer meets the person (PR 6): the warrant section first on the React name profile, the marker in the React name list, the warning on both React arrest screens with "Serve warrant with this arrest" once the arrest is finalized, and one read-only line on the classic name, arrest and citation pages · Depends on: builds on #180; before go-live, 1.3; later stage with 1.9

**Scope.** Local warrant file: type, issuing court and judge, charges, bond, the wanted
person, service attempts, served or recalled, and the person's warrant status on their name
record. NCIC entry, confirmation and validation wait for 1G.1, but use NCIC field rules and
codes now so entry later needs no remodelling (see the `ncic-cjis` skill).

**Done when.** An officer searching a name sees active local warrants, and serving one
records the arrest link and clears it.

### 1.17 Field interviews and field contacts

Effort L · Value 3 · Status: built (`Documents/specs/1.17-field-interviews.md`): the record, its module (`field-contacts`), permissions, picklists and settings are built (PR 2), and so are its restrictions (PR 3) and, over the API, entry, review, links and name merges (PR 4a), the view, the list, the review queue and the contacts on reports (PR 4b), Texas stop data (PR 5), and the React screens for them (PR 8a), which completes the stop data slice, and over the API the search, the index sections and the export (PR 4c), and contacts in the search box by their number (PR 9), and over the API retention and holds (PR 6a) and the disposal of expired contacts by two people (PR 6b), and the screens for all of these (PR 8b), which completes it · Depends on: builds on 1.9 (the vehicle index); before go-live, 1.3

Person, location, vehicle, reason, time and officer for a contact that is not an incident,
searchable from the name index. Keep the data separable for intelligence retention rules
(see the `modern-policing-practices` skill).

### 1.18 Protection orders

Effort M · Value 3 · Status: specified in `Documents/specs/1.18-protection-orders.md`; the order, its parties, status, confidential details and name merges (PR 2, #303) and its history (service, modifications, expiry changes, custody notices, terminations, related orders, demo data; PR 3, #321) built in the application layer, and the HTTP API under `/api/v1/protection-orders` (PR 4, #336); the React list, the order page, the section on the name profile with one line on the classic name page, entry and correction under the lock, the confidential details and the history's actions (PR 5, #367) · Depends on: none

Protective orders and Texas magistrate's orders for emergency protection: protected and
restrained persons, conditions, issuing court, dates, service, and expiry. Shown on both
persons' name records. See the `texas-arrest-to-court` skill.

### 1.19 Records release and redaction (Texas Public Information Act)

Effort L · Value 5 · Status: specified in `Documents/specs/1.19-records-release.md`, building in the 2026-11 sprint; release copies are decided (PR 3a, #358) and issued, drawn through the 1.7 pipeline (PR 3b, #372); the HTTP API is built (PR 4, #500); the React screens and the demo's requests are built (PR 5, #503); a victim's pseudonym replaces their name on the internal prints and exports (PR 6) · Depends on: builds on 1.7, #183; before go-live, 1.3

**Why.** Records requests are rising fast (Albuquerque up 69% this year), and Texas law
sets deadlines: an agency that wants to withhold must generally ask the Attorney General
within ten business days (Gov't Code 552.301).

**Scope.**
- A request log: requester, what was asked for, received date, the ten-business-day date,
  status, and what was released.
- A release copy of a report with redactions, each tied to a reason code (for example
  552.108 law enforcement, 552.130 motor vehicle records, 552.147 SSN). The original is
  never altered.
- The front-page "basic information" that must be released (552.108(c)) is easy to produce.
- Victim pseudonyms (Code Crim. Proc. ch. 58) substituted in every public copy.
- Every release audited.

**Done when.** A records clerk can log a request, produce a redacted release copy with a
reason for each redaction, and see every request approaching its deadline.

### 1.20 Sealing, nondisclosure and expunction

Effort L · Value 5 · Status: specified (`Documents/specs/3.3-sealing-and-expunction.md`, with 3.3); the court order register is built (orders logged, scoped and confirmed by a second person; changing the two-person rule `CourtOrderConfirmation` takes `court-order.confirm` as well as `admin.config`, #413), with its candidate search, set-asides and HTTP API (`/api/v1/court-orders`, PR 3), and what is read before a removal: the copies that left the agency and the return package printed for the court (PR 4a, no route yet); and the executor that deletes the records of a confirmed order for good, every copy the database holds and their files, with its journal (PR 4b; it refuses an order it cannot finish, and no route starts it before PR 11, so on a running system removal is still soft delete only), the check at start-up that removes again, or hides, what a restored backup brought back (PR 4c), the review in which a person marks or clears every text of the records that stay before an order is carried out (PR 5a), the taking of one person out of an incident and its case that stay for the others on them (PR 5b), the emptying of the audit entries that name what went, by which the audit chains still verify (PR 9), and the deciding of a mistaken identity: the wrongly named person, who takes their place, and each detail the record put on somebody else's name record (PR 8a), and carrying that out (PR 8b); and what an order of nondisclosure closes, which is release copies, the blotter and every other public output, with who inside the agency still reads the record as a setting (PR 6a), and the carrying out of one, its lift by two people and its marks after a restored backup (PR 6b); and who may open a sealed record, which is the new custodian of records alone, with what a seal closes beside it (PR 7a; of its evidence the property room sees the tag, the shelf and "legal hold"; nothing seals one before PR 7b); and how an order ends, by its letters to the court, the certificate and a verification after which the register forgets the person of an order that took records away (PR 10a), which holds as well for an order whose records a later one took, and after a restored backup (PR 10b), and what still told of a sealed record beside it (PR 10d); no screen yet · Depends on: before go-live, 1.3

**Why.** An expunction order (Code Crim. Proc. ch. 55A) requires the agency to return or
destroy the records and delete index references. Soft delete does not do that, and the
scheduled read-model rebuild could bring removed data back.

**Scope.**
- Record an order (court, cause number, date, the person and the arrests it covers).
- Expunction: an audited hard removal that reaches aggregates, read models, arrest and
  citation snapshots, narratives, mugshot and attachment files, outbox payloads, audit
  rows that hold identifiers, and the rebuild path. The project's notes in the
  `modern-policing-practices` skill list each place.
- Nondisclosure (Gov't Code ch. 411, subch. E-1): hidden from public release but
  available to criminal justice users.
- Sealed juvenile records restricted under 1.3.
- Retention schedules with a review queue, and holds on a record that stop removal: moved to 1.20R (the owner,
  9 December 2026). A hold on an order stays here.

**Done when.** After an expunction is carried out, no search, page, export, read-model
rebuild or file store returns the expunged arrest, and a log records that the order was
carried out without keeping the expunged identifiers.

### 1.20R Records retention and scheduled destruction

Effort L · Value 4 · Status: in progress, the schedule built (PRs 2 and 3: every rule "keep" until an agency writes one, and in Texas none shorter than the state's own schedule; `Documents/specs/1.20R-records-retention.md`, eight build PRs; rulings in `Documents/rulings/1.20R.md`) · Depends on: 1.20 PR 10 (the executor's `Remove`, the journal and restore check, the audit tombstones, the reach suite); 1.11 PR 4b for the close time and the delayed loosening; before go-live, 1.3 and 1.6

**Why.** A local government may destroy a record only under its records control schedule,
after the retention period has run, and never while the record is in litigation or under
a public information request (Texas: Local Government Code chs. 202 and 203). Today
nothing leaves the system, and 1.6's SI-12 row has no owner for "retention by law". The
owner made this an item of its own on 9 December 2026: 1.20's last scope line, built on
1.20's removal path so that one walker reaches every store.

**Scope.**
- A retention schedule per agency: a rule for each record series and offense band, never
  shorter than the state profile's floor, every default "keep" (Texas first, any state).
- The clock for each record type, computed from the records (the last close, the case's
  close, the prosecution's recorded conclusion, the last evidence disposition).
- Holds: placed by a person on a record or on a person, and derived (an open report or
  case, a pending prosecution, evidence not disposed, a court order, an open records
  request, a live warrant or protection order, a NIBRS report in flight).
- A queue of records past their period, a destruction batch proposed by one person and
  approved by another after a review window, and a destruction log that keeps numbers,
  the schedule item, dates and counts, and nothing of the content.
- Destruction through 1.20's executor: aggregates, read models, report facts, files,
  outbox rows, audit content (tombstones), the NIBRS tables, index entries nothing refers
  to any more, and a restore check so a backup cannot bring a record back.
- Evidence (1.11), field contacts (1.17), court-ordered removal (1.20) and the audit
  trail's own retention (1.4) keep their own rules.

**Done when.** A records officer can enter the agency's schedule, see which reports have
outlived it and why the others have not, hold a record, and carry out a batch a second
person approved; afterwards no search, page, export, rebuild, file store or restored
backup returns a destroyed record, the log says what was destroyed and under which
schedule item, and no held record was touched.

### 1.21 Standard reports and statistics

Effort L (was M; re-sized with the specification) · Value 4 · Status: built (`Documents/specs/1.21-reports.md`, with 1.28): the `reports` module and its four permissions, the `Report` audit kind, the shared report contracts and the Reports settings (the spec's PR 2), the nine fact tables with their projector, worker and readiness (PR 3), the measure catalog, the internal standard reports (offenses by period and area, arrests by charge, citations by officer, case workload and aging, clearance) with drill-down, the daily activity report and the analytics tiles and map over HTTP (PR 4), their prints and CSV files (PR 5), their React screens and the analytics page (PR 6), the media blotter and public statistics over HTTP with masking, suppression and the separation of preparing from issuing (PR 9, with the owner's rulings of 4, 6 and 7 December), and their React screens at `/app/reports/public` (PR 10: prepare a day's blotter or a table for an ended period, decide held rows, issue by a second person, and the issued outputs with their stored files and corrections; the demo's Supervisors prepare and issue them), and the classic home page's counts, recent activity and activity map. The classic home page's counts and map stay · Depends on: builds on 1.2, 1.12 (beats and districts; ZIP code and city until then); before go-live, #134, 1.3

Daily activity and media blotter, offenses by period and area, arrests by charge,
citations by officer, case workload and aging, clearance rates. Every number can be drilled
down to its records and states its counting rule (see the `police-analytics` skill).
Printable and exportable. The specification adds:

- an analytics page for the agency-wide counts and the activity map that left the home page;
- for outside the agency, the media blotter and public statistics, with hundred-block masking
  and small-number rules.

### 1.22 Booking record

Effort L · Value 3 · Status: not built · Depends on: later stage with 1.8

For agencies with holding facilities: booking against an arrest, prisoner property,
screening questions, release, and Texas magistration and release-deadline timers (see the
`texas-arrest-to-court` skill). A full jail management system is tier 6.

### 1.23 Field-usable layout on tablets and phones

Effort L (re-sized from M, `Documents/rulings/1.23.md`) · Value 4 · Status: specified (`Documents/specs/1.23-field-usable-layout.md`, React app only, eight build PRs in `Documents/build-packets/`); PR 2 built: the crawl checks layout rules R1 to R5 at five profiles against a debt list that may only shrink (`scripts/demo-browser/layout-baseline.json`); PR 3 built: an Automatic density, the default, gives a device with a touch screen 44 px controls, rows and targets and 16 px field text, and `TextField` takes the on-screen keyboard's attributes; PR 6a built: every editor's lock bar (Viewing with Modify, Editing with the clock, Release and Save, and the lock's notices) is stuck to the bottom of the screen after the form, with scroll padding so nothing stuck hides the focus; PR 4 built: at 52 rem and below the navigation is a modal drawer (focus on its first link, Escape and its own Close button, the page behind inert), and every dialog is at most the screen's height, scrolls, keeps its buttons in view and is a sheet at 40 rem and below; PR 5 built: a list is a table when its own width has room for its columns' declared widths (a long value cut with an ellipsis, never a wider table) and cards otherwise, so no list is cut off at any size, and a report's two-dimensional table scrolls in a labelled region; PR 6b built: a Sections menu, on incidents first; PR 8 built: names, locations, property and vehicles have the Sections menu, the new-record buttons in the bar, the right on-screen keyboard for each field, maps that let one finger scroll the page, and no sideways scroll down to 320 px; the other feature screens are still desktop-first (PRs 7 and 9; 4.13 lays out incidents, arrests and citations before PR 7); #132 (closed) fixed labels and landmarks, shows lists as cards on phones, made the save bar sticky on the classic pages, and runs the accessibility crawl at desktop and phone width on every pull request · Depends on: builds on #132

Every entry screen usable on an in-car laptop or tablet: touch-sized controls, no
horizontal scroll, fast keyboard paths kept. This is online-only; offline is 3.10 and
decision D1.

### 1.24 Administrative modules

Effort L each · Value 2 · Status: not built · Depends on: later stage with 1.3

The LEITSC specification lists personnel and training, equipment, fleet, permits and
licensing, and civil process. Agencies often run these in city HR, fleet or court
systems, so an RFP answer of "by integration" is usually accepted. Build only when a pilot
agency needs one. Personnel assignments needed by 1.3 are part of 1.3, not this item.

### 1.25 Authenticated HTTP API

Effort L · Value 4 · Status: built (sprint 2026-11 and December 2026, `Documents/specs/1.25-http-api-remaining.md`): `/api/v1` in the UI host with cookie sign-in (same accounts and second factor, rate-limited), antiforgery on unsafe methods, problem-details errors, an OpenAPI document for signed-in users, incidents (list, search, read, create, save under the lock, lifecycle transitions, delete and restore, the readiness and possible-duplicate checks, narratives), narratives on their own routes, arrests (list, read, create, save under the lock, the lifecycle, delete and restore with the deleted list, charges, incidents and narratives), citations (the same, with issuing and its checks, the charge statute, the printed notices, and an issued citation's corrections with their reason), cases (the queues, a case by its id or its incident, opening, assignment, status, suspension and closure with their approvals, screening, solvability, the activity log, tasks, and filings with the prosecutor and the filing packet), names and locations (list, read, create, save under the lock, delete and restore, and name matching with the duplicate check's 409), the property index and the property on an incident (1.10: list, read, cross-references, create with the duplicate check's 409, save under the lock, delete and restore, match and serial searches by POST, and link, facts, role, refresh and unlink on an incident), warrants (1.16: the list with the number search by POST, read, enter, correct under the lock, links, seal, delete and restore, the history and its withdrawals, the name section, the name list's markers and the warrants an arrest served), lock takeover for every record in the API, record versions (`version` on every record, a required `expectedVersion` on every record save (400 without it), a 409 when it is stale), the picklist and charge lookups, the location map's settings and the names of the users a record names, the client settings (`/agency/settings`) and sign-in options (`/auth/options`) the React front end reads, the agency's settings for administrators (`/configuration/settings`, roadmap 1.26), reports and the analytics page (1.21: the catalog, a standard report's run and drill-down, daily activity, the analytics tiles and map), the custom report builder (1.28: a definition's or a saved report's run, a list of records, saved reports and code groups with sharing, and the officers and investigators its filters may choose), the audit log (1.4 PR 6a, 6b and 6b2: the search by POST with its identifier lookup and message search, the integrity status with its alerts, an on-demand verification, acknowledging an alert, and the audit settings), the NIBRS submissions (1.15 PR 6a: the due counts, a month asked for, the submissions and their items, the file's download, sent, withdrawn and discarded, a response loaded, downloaded and removed, the rest accepted, an item's outcome and the state's copy by hand, and the unmatched lines; 6b: the work queue's submission kinds and the NIBRS views' last submission), the search across indices (1.14 PR 4: `POST /search`, two at once for a user), and TypeScript types generated from a committed OpenAPI snapshot (`web/openapi/v1.json`). Conventions in `.claude/skills/http-api-conventions/SKILL.md`. The name profile items, merging, mugshots (#373), the persons on an incident (#387) and the relationship graph (#698) are built; the home page's counts and map are struck. The charge catalogue, picklist, nickname and read-model administration (slice G, 1.25 PR 14) is built under `/admin`. Not yet: per-agency client credentials, and auditing beyond what the commands already record · Depends on: nothing to build; 1.3, 1.4 and 1.6 before outside systems use it with real records

**Why.** RFPs ask for a full API. An offline field client (3.10), a native app (6.1), an
inbound CAD interface (1G.2) and any replacement front end (decision D0) all need one.
Today UI services call MediatR directly.

**Scope.**
- An authenticated HTTP entry point that sends the same MediatR requests the UI sends, so
  `AuthorizationBehavior`, validators and aggregates apply unchanged. No direct database
  writes.
- Authentication for users (the same accounts and MFA) and for systems (per-agency client
  credentials). The tenant comes from the credential, never from ambient state.
- Record locking over HTTP: acquire, renew and release, with a clear error when another
  user holds the lock.
- Versioned, documented endpoints, starting with the requests a field client needs:
  incidents, persons, locations, narratives and lookups.
- Every call audited (1.4).

**Done when.** A test client can sign in, create and edit an incident under a lock, and
read it back, with the same validation errors, authorization refusals and audit entries
as the Blazor UI.

### 1.26 Agency configuration and setup

Effort L · Value 5 · Status: built (sprint 2026-11, `Documents/specs/1.26-agency-configuration.md`). The settings catalog is built: every setting is declared once with its type, default, range and legal floor, unknown keys are refused, and a setting can be reset to its default. The Agency Settings page lists every setting by area with Default, Changed and reset, and `/api/v1/configuration/settings` serves the same. The settings export to a file and import from one, previewed row by row and applied all or nothing (`/api/v1/configuration/export` and `/import`), picklists and customised roles included (official code tables never imported; no role gains a permission its importer lacks). A jurisdiction admin sets up a new agency from the defaults on the Agencies page or `POST /api/v1/agencies` (state, time zone, clock and number formats checked against the state's rules; non-official picklists seeded; audited under the new agency); an agency's own Admin no longer can; the guided React wizard (`/app/agencies/setup`) previews the time and numbers before it sends the same request, and makes the agency's first administrator with a temporary password (1.5 PR 9). The print logo is managed over `/api/v1/configuration/print-logo`. Editable picklists. · Depends on: nothing to build; later stage with 1.3R (the setup gains the roles and units steps)

**Why.** Configurability is only useful if an agency can find the settings, see the
recommended value, and get started without configuring everything first. This item turns
today's key and value list into the base for the
[Configurable, with defaults](#configurable-with-defaults) rule.

**Scope.**
- **A settings catalog.** Each setting is declared once in code with its type, default,
  allowed values or range, description and area. Today's keys move into it unchanged.
- **Settings pages by area**, replacing the raw key list, showing which values are
  defaults and which were changed, with reset to default.
- **Every change audited** and limited to a settings permission (1.3).
- **New-agency setup.** A guided setup that asks for the agency's details, time zone and
  numbering formats; offers an agency structure template (small or mid-sized department)
  for units and divisions; applies the default roles, picklists, code tables and
  templates; and creates the first administrator. Everything it applies can be changed
  later.
- **Export and import** of an agency's configuration (settings, roles, units, picklists,
  templates) as a file, with a preview of the differences before importing.
- From then on, every new feature adds its settings to the catalog, with defaults, and to
  the setup.

**Done when.** A new agency can be set up using only defaults and start entering reports;
every existing setting appears in the catalog with its default; and exporting one
agency's configuration and importing it into another gives identical settings.

### 1.27 Victim pseudonyms on internal records (CCP ch. 58)

Effort L · Value 5 · Status: **done: a statutory duty met on release copies, the internal prints and exports, the internal screens (PR 1 and PR 2, below) and the audit log (PR 3, below).** 1.19 records a victim's pseudonym and substitutes it on every release copy (PR 3) and on the internal prints and exports (PR 6: the incident, arrest and case prints, the list exports and the daily activity report's files). **Built in 1.27 PR 1** (the owner's rulings of 6 December 2026, decision 11): a per-agency setting, `PseudonymOnScreens`, on by default and not removable where the state's law requires it (`StateProfile.RequiresPseudonymOnInternalRecords`: Texas), off elsewhere unless the agency turns it on; with it on, a user without `records.pseudonym` sees the pseudonym in place of a victim's name, with their date of birth, address, phone and any id leading to their name record withheld, on the incident's people and linked arrestees, NIBRS victims and offenders, narratives (list and edit read, each by every record it is on), property owners and remarks, linked arrests and citations, the relationships panel, the daily activity screen, supplement review comments, the case screen's free text, narrative titles in case activities, review queues and locks, the name's links (shown as withheld, never left out) and its profile's sources (`ScreenPseudonyms`, enforced in the queries). The name print withholds the victim's name and identifiers from everyone, as every print does, and names the pseudonym in its place only to a holder. Holders of `records.pseudonym` (Records, Investigator, Supervisor, Admin by default) see the true name with the pseudonym beside it on the incidents their grant's scope covers, and every pseudonym whose true name a request showed is named on its audit row (`AuditScope.ProtectedShown`). Saves keep what a screen withheld and confirm no guess: a name id sent back empty keeps the link and any other is refused alike, and text shown with a victim's details replaced is kept when sent back as shown and refused otherwise, the stored text included. Free text also withholds a shared surname alone (never giving it the pseudonym, and keeping it inside the other person's full name), dates of birth written in words and street lines in their other forms (#508). The citation (its own screens and form) and the prosecutor's filing packet keep the true name (the owner's ruling). **Built in 1.27 PR 2:** the incident's own description, void and reopen reasons on its page and wherever it is listed (the incident lists and search, review and reopen queues, the review panel's comments, locks, recent work, relationships, and a case's incident summary in its lists, page and task list); the driver, owner, damage and remarks of a vehicle on a report; the release workbench, whose values a preparer without the permission sees with the victim's details masked character for character, so its spans still fit (a hidden stretch keeps its length), and which refuses to include what that preparer was shown masked unless the copy withholds it; no search or sort reads the description of an incident with a pseudonym in force that the caller's grant does not cover, whether or not it names the victim (the incident and case searches do not match it, the incident list sorts it as if empty, so a non-holder finds such an incident by its number, not by words in its description); a case summary cut short inside a victim's details is substituted from the whole description on screens, the case print and the case export; and the correction of free text already holding a true name: a holder is offered the incident's description and a narrative's title and text with the victim's name replaced by the pseudonym and their phone, address and date of birth withheld (a surname someone else on the report shares stays as written, for the holder to decide), to save as any edit is saved, after which anyone may edit it unless the text still holds a shared surname (other free text a holder corrects by editing it). **By the owner's rulings of 7 December 2026** (`Documents/specs/1.19-records-release.md`, "Owner decisions"): an arrest's and a protection order's own screens and a name's own page keep the true name; screens substitute for every basis; screens keep the incident's and property's location. **Built in 1.14 PR 3b** (its D12, D13 and D16, the owner's 1.14 ruling, question 1, which leaves a protected victim out of the Names search too): the search box's person and organization groups, the Names search and list (with its export and the pickers that read it) and the jurisdiction's names leave out, for a user without `records.pseudonym` at a scope covering every protecting incident, each victim with a pseudonym in force (the pseudonym's name record and the involvement's current one, followed through merges), whichever reading matched; a holder sees the true name (the box shows the pseudonym beside it), the view is named on the audit row, and the row keeps what was typed only as its token. The possible-matches check on New name still shows the record (the 1.14 ruling of 15 December 2026). **Built in 1.27 PR 3** (the owner's rulings of 7 December 2026 on #569): the audit viewers withhold the message and payload of a row tied to an incident with a pseudonym in force (naming it, about a part of it, or about a person, narrative or vehicle on an arrest linked to it) from a reader without `records.pseudonym` at a scope covering it, keep who did what to which record and the link, and leave such rows out of the text search, as a restricted record's rows are (`AuditLogPseudonyms`); an arrest's and a citation's own rows keep their text unless they name the incident. While one is in force, a row about any name record, or a file, photo, merge, possible duplicate or proposed update of one, says to readers without `records.pseudonym` agency-wide only who did what to which record and when, every name's alike, so the log does not say which is protected (`AuditLogNameRows`, the owner's ruling of 22 December 2026). Withdrawing a pseudonym moves the content versions of its incident and of every narrative shown under it, so a form loaded while it was in force is refused as stale; a NIBRS victim or offender segment and a vehicle's, property's or person's entry on a report, which have no version of their own, carry the incident's (the 1.27 follow-up, the owner's ruling of 7 December 2026 on #579), so a form of one loaded before is refused alike rather than saving screened text or unlinking the hidden person. A release copy's mandatory spans include each protected person's recorded dates of birth (D15). A vehicle's and a location's own pages keep the true name on their person links, as a name's own page does (pinned by a test). An arrest report's review comments and amendment reasons show the pseudonym too (the owner's ruling of 24 December 2026, `Documents/rulings/1.27.md`), and so does the reason told to whoever lost the lock of an incident, an arrest, a narrative or a field contact (a default there, which the owner may change) · Depends on: 1.19

**Why.** For a victim of a sex offense, stalking, invasive visual recording or indecent
assault, or trafficking who returns the pseudonym form, the agency must "remove the victim's
name and substitute the pseudonym for the name on all reports, files, and records in the
agency's possession" (Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1); read
2026-11-27). Only family violence is narrower: art. 58.208 does not require a political
subdivision to use the pseudonym in a record not intended for distribution to the public and
not the subject of a Chapter 552 request. Disclosing the name, address or phone of such a
victim to someone not assisting in the investigation or prosecution is an offense (58.107,
58.156, 58.256).

**Scope.**
- Substitute the pseudonym on internal screens for subchapters C, D and F, enforced in the
  queries rather than the screens: the report's persons (`GetReportPersonsQuery`), the name
  profile's involvements, name search and its counts, the relationships graph, the case filing
  packet, protection orders, property owners, linked arrests and citations, and the audit
  trail's subjects. A withheld involvement is shown as withheld, never as none, and no person
  row carries an id that resolves to the true name.
- Who may see the true name: those assisting the investigation and the records unit, as a
  permission, with every view of it audited.
- Free text (narratives, supplements, descriptions) that already holds the true name: the
  release workbench's mandatory spans are the starting point, but internal text needs its own
  review and correction flow.
- One test per path.

**Done when.** No internal screen, list, search, export, print or audit view shows a
pseudonym victim's true name to a user without the permission, on the incident or on any
record linked to it. As the owner ruled on 6 and 7 December 2026, the citation, the filing packet,
an arrest's and a protection order's own screens and a name's own page keep the true
name, and screens keep the incident's and a property's location; the search box and the Names search
and list leave a protected victim out for non-holders (1.14 PR 3b). The audit log's rows tied to such an incident are withheld from
non-holders by PR 3.

### 1.28 Custom report builder

Effort L · Value 5 · Status: built with 1.21 (`Documents/specs/1.21-reports.md`, D22 to D26): the back end (the spec's PR 7): the allow-listed field catalog with each field's permission, validation of a definition, running a definition or a saved report with its drill-down and a list of records, saved reports and agency code groups with sharing; and their files (PR 7b): figures as a PDF or CSV naming no record, and a list of records as a CSV or PDF naming every record it holds, withholding a juvenile's and a child victim's rows; and the React screens (PR 8): the builder at `/app/reports/builder` and a saved report's page, Run, Save, Save as, Share and Delete, the catalog's Mine and Shared with me, and the code groups; and (Q2) the officer and investigator filters, chosen from the officers and investigators on the records the reader may open (`reports.officer`), with a saved charge filter's charges named, and named for a sharee who holds `reports.officer` without `reports.build` (the owner's ruling of 6 December 2026) · Depends on: builds on 1.21 (its fact projections, measures and report pipeline) and 1.7; before go-live, 1.3

**Why.** Agencies want to answer their own questions without asking a vendor, and RMS RFPs
commonly ask for ad hoc reporting. The owner made reports the first priority once the 4 December showing is over. A
builder that counts wrongly, or shows a user what they may not see, is worse than none.

**Scope.**
- **Sources.** One source per report, at one grain: incidents, offenses, victims, arrests, arrest
  charges, citations, violations or cases.
- **Fields.** From an allow-list, each with its permission. No names, identifiers or free text.
- **Shape.** Filters, up to two groupings and a period, measures from 1.21's catalog, and sorting.
  The output is a table, a chart or a list of records.
- **Officer fields.** Only with `reports.officer`, and never ranked.
- **Saved reports.** A saved report is a definition, never results. It is shared privately, with
  units or with the agency, and each run is under the runner's own permissions.
- **Outputs and audit.** Print and CSV go through 1.7, and every run is audited.

**Done when.**
- An analyst builds, saves and shares a report.
- A colleague without one of its permissions is refused, or sees the column left out.
- Every number drills down to the records it counts.
- The run, the drill-down and the file are in the audit trail.

### 1.29 History on index records

Effort L · Value 5 · Status: specified (`Documents/specs/1.29-index-history.md`; rulings in `Documents/rulings/1.29.md`); PRs 2a-1 to 2a-4, 2b-1 and 2b-2a, the store for people and organizations, their merges, the internal reader, what a court order asks about past values, the protection of a victim's earlier names, a person's height, weight and colors by report and what a name shows after a court order, built, nothing shown yet · Depends on: 1.20 PR 10e before its first migration; before 1.20 PR 11 (the saving part) and 3.2 PR 4

**Why.** "What was this person's hair color three years ago?" can be answered today for five
descriptors and not at all for a name, a phone, a vehicle's color, a serial number or an
address: a change writes over the old value, and the audit log does not hold it. An agency
that moves from another system brings years of such history. The owner made it a
requirement on 31 December 2026, for all index records.

**Scope.**
- A dated fact for each past value: when it was true, how sure the date is, when it was
  recorded, its source, and whether it changed or was wrong.
- Two answers for a past day: what was true, as best known, and what the record showed.
- Merges and undone merges, court orders and seals, protected victims' names, retention.
- History from an imported system in the same place, through 3.2.
- A report keeps the address it named when it was approved.
- One tap on a phone from a value to its history; a print; search by former numbers.

**Done when.** The specification's "Done when" holds: a past value in a second on a phone, a
record as of a date on screen and paper, imported values beside native ones, and nothing
in history that the record and its reports would not show the same reader.

## Tier 1G: Standard, but gated by an outside party

These are expected, but none can be finished on our own. Each needs a certified interface,
a partner, or a state agency's test cycle. Do the parts we control now: define the port,
build a fake for tests and the demo, use the right code tables, and keep the data in the
shape the interface needs. Build the adapter when a pilot agency commits, because the
agency is usually what gets us access.

1.6I, the AWS platform, is here because the owner placed it here (22 December 2026). It is not an
interface and does not wait for a pilot agency; what it needs from outside is the owner's AWS account.

| ID | Feature | Outside party | What to do now |
|---|---|---|---|
| 1G.0 | Interface engine | None for the engine itself: it is the port, the fake and the operator screens every item below shares | Build it first (`Documents/specs/1G.0-interface-engine.md`): the first release is the file import of 4.6 and our own call-for-service contract, on simulators |
| 1G.1 | NCIC, TCIC and TLETS queries and entry | Texas DPS; a certified message switch provider | Port and fake; NCIC code tables (merged in #180); query screens against the fake: specified in `Documents/specs/1G.1-state-and-national-lookups.md` (lookups against a simulator first; what a real switch then needs is listed there) |
| 1G.2 | CAD interface: incidents created from calls for service | The agency's CAD vendor | Port and fake; start with 4.6 (file import). Inbound calls arrive on the engine's own routes for systems with a key (1G.0, D25), not the signed-in API (1.25) |
| 1G.3 | Texas NIBRS certification | Texas DPS UCR | Finish 1.15 against published specifications first |
| 1G.4 | Criminal history reporting to DPS (TRN, fingerprints, dispositions) | Texas DPS; Livescan vendor | The TRN, TRS, SID and booking number are on arrests since post-MVP item 5 ([arrest to court](specs/arrest-to-court.md)) |
| 1G.5 | Crash reports through TxDOT CRIS | TxDOT | Low urgency: Texas agencies can enter CR-3 reports in CRIS directly. Link a CRIS crash ID to the incident |
| 1G.6 | Electronic filing with the prosecutor | County or district attorney's system | 3.8 (prosecutor portal) covers counties without a system |
| 1G.7 | Jail booking interface | The county's or the agency's jail system | The arrest-for-booking message, the release decision and a jail simulator (1G.0's PRs 12a to 13b). Does not need the booking record (1.22) |

### 1.6I AWS platform as code, deployed to development

Effort L · Value 5 · Status: specified (`Documents/specs/1.6I-aws-platform.md`, see its Progress list); nothing built: single Lightsail instance running Docker Compose behind Caddy · Depends on: builds on decision D3 (answered 9 December 2026), 1.6D

**Placement.** Moved here from tier 1 on 22 December 2026 (owner, `Documents/rulings/1.6I.md`): it stays on the list
and is built at the back of the core items, not when a pilot agency signs: after every core item that can be built
without it. Only PRs 6 to 13 of 1.6, which need it, and the 1G items that wait for a vendor, a state agency or a pilot
agency can come later. It keeps its number, which its specification, packets and rulings use.

**Specification.** `Documents/specs/1.6I-aws-platform.md` has the decisions, the pull requests in order and the
owner's questions; `.claude/skills/production-operations/references/terraform-aws.md` has the Terraform conventions,
state and identity setup and the CJIS evidence by resource, each statement marked verified or not. The specification
refines two rows of the table below: development has subnets in two zones (a load balancer and a database subnet
group need two) with everything running in one, and an idle development environment is destroyed, not stopped. It
also found that two app tasks need more than the five changes listed (the background workers and three permission
caches assume one process): its PR 8.

**Why.** Lightsail suits the demo, not real records: it is not offered in GovCloud, gives
little control over networking, keys and audit, and runs everything on one host. This
item builds the real architecture once, as code, with a cheap development setting so it
can be built and tested without paying for production while in development.

**Target architecture (the production setting).**
- Separate AWS accounts for production, staging, and logs plus backups.
- A VPC across two availability zones; the app and database in private subnets, only the
  load balancer public.
- An Application Load Balancer with AWS WAF and ACM certificates, replacing Caddy, with
  sticky sessions because Blazor Server ties each user to one server.
- The existing container image on ECS Fargate, two or more tasks, pulled from ECR.
- RDS for PostgreSQL, Multi-AZ, encrypted with KMS, with point-in-time recovery and AWS
  Backup copies to the backup account.
- Mugshots and attachments in S3, encrypted, with versioning.
- Secrets in Secrets Manager instead of `app.env`.
- CloudWatch logs and alarms, an organization CloudTrail, GuardDuty and AWS Config.
- Terraform for all of it, and GitHub Actions deploying through OIDC (no stored AWS keys).

**The development setting.** The same Terraform modules, turned down:

| Piece | Development | Production |
|---|---|---|
| Region | Commercial | GovCloud |
| Availability zones | One | Two |
| NAT gateway | None (app in a public subnet behind a locked-down security group), or a small NAT instance | One per zone |
| App | One Fargate Spot task, 0.5 vCPU and 1 GB, scaled to zero when idle | Two or more on-demand tasks |
| Database | Single-zone `db.t4g.micro`, stopped when idle | Multi-AZ |
| Security services | CloudTrail, short log retention | GuardDuty, Config, Security Hub, a year of logs |
| Paid VPC endpoints | None (the S3 endpoint is free) | As needed |

Set an AWS Budget alert on the first day. Destroy the development environment between
sessions; it rebuilds in minutes.

**App changes the architecture needs.**
- File storage behind an interface, with a disk version for local work and tests and an S3
  version for AWS.
- Data Protection keys shared across app instances.
- Migrations run as a one-off deploy step, not at startup, so two tasks never apply them
  at once.
- A health endpoint covering the database and background processors.
- Configuration read from Secrets Manager.

**Done when.** One command builds a working development environment from nothing, the
demo smoke test passes against it, one command removes all of it, and the AWS bill for a
month in which it was destroyed between sessions is under about $10.

## Tier 2: Easy wins

Not standard, each a small PR, each noticeable in a demo or to an officer.

| ID | Feature | Why | Scope | Depends on |
|---|---|---|---|---|
| 2.1 | Driver's licence barcode scan to prefill a person or citation | Removes the most retyped data; scanners act as keyboards | Parse the AAMVA PDF417 payload from a keyboard-wedge scanner; prefill name, DOB, address, licence; search the name index first (see the `rms-interfaces` skill) | none |
| 2.2 | "My work" queue | Officers open the system to see what they owe | My drafts, returned reports, my case tasks and overdue items, my open locks, on the dashboard | 1.1 for returned reports |
| 2.3 | Per-record access log | Agencies use it to check misuse | "Who viewed or printed this" tab on each record for authorized users | 1.4 |
| 2.4 | Narrative templates by offense | Faster, more complete reports | Agency-defined templates inserted into a new narrative, selected by offense code | none |
| 2.5 | Command palette and jump-to-record | Keyboard-first users move faster | Ctrl+K: type a record number or name to open it; list available hotkeys | none |
| 2.6 | Completeness checklist before submit | Fewer returned reports | Show required items, NIBRS findings and missing persons or offenses before submit | 1.1 |
| 2.7 | Possible-duplicate warning on incident create | Two officers often write the same call | Warn on same location and overlapping time or same CFS number | none |
| 2.8 | Hot-spot layer on the activity map | Analytics in the demo at little cost | A heat-map toggle on the existing Google map, aggregated server-side | none |
| 2.9 | Maintenance banner and release notes | Every deploy restarts the app (nightly, or one started by hand) | Banner before a restart; "what's new" panel after | none |

## Tier 3: Marketability multipliers

Not standard. These are the features that would make Authority.Records stand out, chosen
because they address gaps other records systems have not closed and because the existing
architecture (domain events, outbox, rebuildable read models, snapshots, outside services
behind interfaces) suits them.

### 3.1 Data portability guarantee

Effort M · Value 5 · Depends on: builds on 1.7; before go-live, 1.4; later stage with 1.9, 1.10, 1.25

**Why.** Agencies complain of vendor lock-in and export fees, and migrations fail on data
nobody can get out cleanly. A product that promises "your data, complete, any time, no
fee" turns the biggest buying fear into a selling point.

**Scope.** A documented export of every record type and relationship (JSON aligned with NIEM
where practical, plus CSV), with a published schema; on-demand and scheduled export to
storage the agency controls; exports audited and restricted to administrators.

**Done when.** An agency administrator can export the complete agency dataset, and a test
re-imports it into an empty instance with every record and link intact.

### 3.2 Legacy import toolkit with reconciliation

Effort L · Value 5 · Status: specified in `Documents/specs/3.2-legacy-import.md` (see its Progress checklist); nothing built · Depends on: builds on 3.1; later stage with 1.9, 1.10; before an agency loads real records, 1.3's record restrictions (juvenile, sealed and sensitive records are held out of every load until then)

**Why.** Data migration is the most common reason RMS replacements fail. The playbook in
`.claude/skills/production-operations/references/legacy-data-import.md` already describes
the pipeline. (`tools/Authority.Records.DataMigration` only converted between our own providers; 1.6D PR 7 deleted it.)

**Scope.** A staged import pipeline: load source extracts, map codes with editable mapping
tables, dry run, load through the domain with legacy flags, and produce reconciliation
reports (counts by type, offense code and status before and after mapping; unmatched
codes; rejected rows with reasons). Rerunnable for the cutover delta.

**Done when.** A sample legacy dataset imports with a reconciliation report whose totals
match the source, and rerunning it does not create duplicates.

### 3.3 Expunction that reaches every copy

Effort M (after 1.20) · Value 5 · Status: specified with 1.20 (`Documents/specs/3.3-sealing-and-expunction.md`); the store catalog and the test that every table is classified are built; so are the certificate (1.20 PR 10a, no route yet) and the reach test suite (1.20 PR 10b) · Depends on: 1.20; 4.10 for the second stage only

**Why.** An expunction order has to reach every copy, including copies shared with other
agencies, and the agency has to be able to show that it did.

**Scope**, in two stages:
- **First, without 4.10:** a completion certificate listing each store checked and cleared;
  a list of the prosecutor disclosures already recorded by the case filing tracking, so the
  agency knows whom to notify; a test suite that proves rebuilds and replays do not restore
  expunged data.
- **Second, with 4.10:** the same notification list for copies shared with other agencies.

### 3.4 Release and redaction workbench

Effort L · Value 5 · Depends on: builds on 1.19

**Why.** Records units are overwhelmed, and redaction tools are separate from the RMS.
Phoenix now blurs every released video frame by default to keep up.

**Scope.** Suggested redactions in narratives (names of juveniles and pseudonymous victims,
SSNs, licence and plate numbers, phone numbers) for the clerk to accept or reject; a Texas
exemption library with reason codes; Attorney General ruling requests and deadlines; links
to external video redaction for camera footage (4.7). An AI helper that proposes what the record cannot find alone
(nicknames, relatives, details that identify a child) is planned in `Documents/ai-features-plan.md`; the clerk decides each.

**Built so far.** The letters to a requester (post-MVP queue item 17, PR 1): notice of a ruling request, more time
needed, in use or in storage, nothing found, withheld under a previous determination, and a clarification, each with the
statements Government Code chapter 552 requires fixed, the agency's own opening and closing marked as reviewed by its
attorney or not, a stored PDF, and "mark sent", which records the request's step. Neutral letters for another state.
What a request costs (PR 2): estimates and final charges worked out at the Attorney General's rates, which the agency
confirms first, with the law's limits applied and shown beside each line; the itemized statement as a letter; the written
answer, deposits, payments written down (the system takes no money) and a month's payments as a file for finance.
Specification: `Documents/specs/3.4-letters-and-fees.md`. That finishes queue item 17; the rest of the scope above is
not started.

### 3.5 AI form filling from the officer's words, with provenance and disclosure

Effort L · Value 5 · Depends on: builds on decision D4, 1.1, 4.13 (through PR 10)

**Why.** Officers already say what happened; entering it again field by field is the slow part. The owner ruled on
25 December 2026 that AI fills in the form and does not draft narratives, so the officer's account stays in their own
words (`Documents/rulings/3.5.md`).

**Scope.** The plan is `Documents/ai-features-plan.md`; it also waits for post-MVP item 10 and 4.13 through PR 10.
- The officer types what happened and accepts suggested people, vehicles, property and times one by one. Voice needs its
  own decision.
- Each suggestion shows the words it came from. Saves use the same commands, validation and duplicate matching as today.
- What came from AI is recorded, with the model. A disclosure prints where state law requires it, and by default in
  Texas. Dismissed suggestions are kept with the report.
- The agency switches it on; it is off by default.

**Done when.** For any report filled with AI help, a reviewer can see which entries came from AI and from which words, and
the print states that AI was used where the law or the agency asks.

### 3.6 AI review assistant for officers and supervisors

Effort L · Value 4 · Depends on: builds on 1.1, decision D4, 4.13 (through PR 10); later stage with #181

The narrative check of `Documents/ai-features-plan.md`, built first of the three AI helpers. It flags, for the officer
before submitting and for the reviewer to accept or dismiss: narrative statements that contradict the structured fields
(time, location, persons, weapons), and offense elements that the narrative does not support for the charged offense. It
never approves or returns a report itself. A later stage, not among the plan's pull requests, explains NIBRS findings in
plain language.

### 3.7 Texas compliance pack

Effort M for the first stage · Value 5 · Depends on: 1.17 (stop data) for the first stage; before go-live, #134; later stage with 4.2 (effort L)

**Why.** Texas agencies must file reports that their RMS rarely produces directly. Each one
is a deadline and a liability. 1.17 PR 5 (`Documents/specs/1.17-field-interviews.md`, "PR 5: stop
data") captures the elements of art. 2B.0054 on a motor vehicle stop recorded as a field contact,
linked to the citation or arrest it ended in, and lists the citations and arrests whose stop is
missing them. Nothing counts or reports them yet.

**Scope** (duties as checked in `.claude/skills/modern-policing-practices/references/texas-duties.md`), in two stages:
- **First, from the stop data 1.17 captures:**
  - Annual racial profiling report to TCOLE by 1 March, built from stop data and matching
    TCOLE's current form field for field (Code Crim. Proc. ch. 2B). Include stops that
    ended in a warning or no action, not only citations.
  - A deadline calendar that shows each report's due date and status.
- **Second, once use-of-force reports exist (4.2):**
  - Officer-involved injury or death and injury or death of an officer, to the Office of
    the Attorney General within 30 days (arts. 2A.206, 2A.207).
  - Custodial death reports to the Attorney General within 30 days (art. 49.18).

### 3.8 Prosecutor portal

Effort L · Value 4 · Depends on: builds on 1.3, 1.7; before go-live, 1.6

For counties without an electronic filing system: a secure, read-only portal where the
prosecutor receives the filing packet, requests supplements, and records charging
decisions and dispositions. Every item delivered is recorded in the existing disclosure
tracking. This is the "enter once through to court" gap for small counties.

### 3.9 Turnkey hosted tier for small agencies

Effort L · Value 5 · Depends on: builds on 1.6, 1.26

**Why.** Small agencies have no IT staff, and a shared hosted deployment suits them. What
is missing is everything that lets them trust it.

**Scope.** Automated provisioning of a new agency into the shared GovCloud deployment
from 1.6, using the setup from 1.26; the evidence package from 1.6; automatic backups
with restore tests; a status page; and published, transparent pricing.

### 3.10 Offline field reporting

Effort XL · Value 4 · Depends on: builds on decision D1, 1.23, 1.25

For rural areas without coverage: write reports offline on a laptop or tablet and sync
when connected, with conflict handling against record locks. Blazor Server cannot do this,
so it needs a separate field client that talks to the API (1.25).

**Decided 27 December 2026** (`Documents/rulings/3.10.md`): the React app itself, kept on the device (D1), not a second
client. Its first three PRs are useful with a connection too, and are specified in `Documents/specs/3.10-record-numbers.md`:
one list of numbers in use, so two arrests or two citations of an agency can't share one (PR 1), then books of numbers held
in advance (PRs 2a, 2b and 3). The offline work itself is specified in `Documents/specs/3.10-offline-mode.md` (27 December
2026): registered devices, a passkey that unlocks the device's encrypted store with no connection, unsent work sealed to the
server's key and filed once. It starts with a trial on a real laptop and a real iPhone (PR 4, built, off unless the host turns it
on; steps in `Documents/offline-trial-steps.md`); the rest waits for 1.5 and for
the owner's word. Open questions for the state's CJIS office are listed there, and nothing in it claims compliance.

### 3.11 Customization layers

Effort XL · Value 4 · Depends on: builds on 1.26, 1.3R; list columns on 1.23's lists

**Why.** A county or a group of agencies on one system wants shared defaults and a few values every agency must keep;
an agency wants each role to start on its own work; a person wants their own shortcuts and starting screen wherever
they sign in. Today the product, the state and the agency are layers, the region is nine fixed columns, six of which
any agency's administrator can change, and nothing is held per role.

**Scope.** Six layers (base, state, region, agency, role, user) over the settings catalog of 1.26: each setting
declares the layers that may hold it, a value is kept at the layer that chose it, and every screen says where the
value in use came from. The region (the existing jurisdiction) sets defaults and locks, with its own permission and
audit rows, and publishes picklists to its agencies. The role and user layers hold experience only (starting screen,
shortcuts, theme, density, list columns and filters, templates) and are read through a reader no rule can use. State packs wait for a second
state. Specified in `Documents/specs/3.11-customization-layers.md`; the owner's plan and rulings are in
`Documents/rulings/3.11.md`. Field positions, labels and custom fields per layer are not part of it; an agency's own fields on incidents are 4.11.

## Tier 4: Worthwhile middle ground

Not standard, not easy wins, not decisive, but each is worth building when a pilot agency
asks for it or when the tiers above are done.

| ID | Feature | Effort | Value | Notes |
|---|---|---|---|---|
| 4.1 | Crime analysis: period comparisons, hot spots, time-of-day patterns, repeat locations and victims | L | 4 | Build on analysis-shaped projections; follow the counting rules in the `police-analytics` skill |
| 4.2 | Use-of-force and pursuit reports | L | 4 | Restricted access; feeds the second stage of 3.7 and the FBI use-of-force collection |
| 4.3 | Complaints and internal affairs | L | 3 | Strictest access rules; separate from officers' ordinary records. Its module is limited to the internal affairs unit by default (1.3), and the agency can change which units |
| 4.4 | Notifications in-app and by email (in-app built on Home: `Documents/specs/4.4-notifications.md`; email and deadlines are not) | M | 3 | Returned reports, assignments, overdue tasks, expiring deadlines |
| 4.5 | Single sign-on (OpenID Connect or SAML) and phishing-resistant MFA (WebAuthn) | M | 3 | Larger agencies expect city SSO |
| 4.6 | Calls-for-service import from a CAD export file | M | 3 | Prefills incidents before a full CAD interface (1G.2) exists. Specified with the interface engine (1G.0, its PRs 5a and 10) |
| 4.7 | Links to body camera and digital evidence | M | 3 | Store external evidence IDs and links; no media storage (see 6.2) |
| 4.8 | Photo lineup builder | M | 3 | From mugshots, with fillers and administration records following the agency's eyewitness identification policy |
| 4.9 | Public transparency portal and open data | M | 3 | Aggregated, small counts suppressed, locations generalized to block level |
| 4.10 | Explicit cross-agency sharing | L | 3 | Sharing agreements and a log of every shared record; needed by the second stage of 3.3 |
| 4.11 | Agency-defined custom fields | L | 4 | Raised from 3 because configurability is a product rule; scheduled, not pilot-driven. Builds on 1.26: fields are declared per record type with a type, a required flag and, for choice fields, a code table, and are included in setup, export and import. They appear in prints, search and the API (list exports later), never in state or FBI submissions. Approved for incidents on 23 December 2026 and specified in `Documents/specs/4.11-added-fields.md`; other record types follow it. Harms data quality if overused, so prefer a standard field where one exists |
| 4.12 | Gang intelligence under Code Crim. Proc. ch. 67 and 28 CFR Part 23 | L | 2 | Not built, and built only on an agency's request (owner, 7 December 2026), with its own specification: ch. 67's entry criteria, review and removal and Part 23's submission, review and purge rules. 1.13 records no gang type, membership, symbols or territory; automated gang scoring stays out (see "Deliberately not building") |
| 4.13 | Record screens built around common entries | L | 5 | Asked for by the owner after entering a report in the demo (24 December 2026), so it is scheduled, not pilot-driven. Every record says who, what, when and where on its first screen, empty parts take one line, and a new report starts from what happened with a list each agency can change. Goes ahead of 1.23 PR 7. Specified in `Documents/specs/4.13-record-screens.md` |

## Tier 5: Low value, low effort

Fill-in work. None of these changes a buying decision.

| ID | Feature | Effort | Value |
|---|---|---|---|
| 5.1 | Recently viewed records list (built: `Documents/specs/5.1-recent-records.md`) | S | 2 |
| 5.2 | Agency logo and header on prints | S | 2 |
| 5.3 | Per-user hotkey overrides | S | 1 |
| 5.4 | Dark theme | S | 1 |
| 5.5 | Pinned or favourite records | S | 1 |
| 5.6 | Weather lookup on incidents from date and location | S | 1 |
| 5.7 | Spanish user interface | M | 2 |
| 5.8 | Pawn and secondhand dealer matching against stolen property; many Texas agencies already use a third-party service | M | 2 |

## Tier 6: Hard and not high value

Avoid unless a large customer pays for it. Integrate instead.

| ID | Feature | Effort | Value | Instead |
|---|---|---|---|---|
| 6.1 | Native iOS and Android apps | XL | 2 | A responsive web app (1.23), plus an offline field client if D1 says so |
| 6.2 | Our own video storage and redaction | XL | 2 | Link to the agency's evidence system (4.7) |
| 6.3 | Full jail management system (housing, classification, medical, commissary) | XL | 2 | Booking record (1.22) and an interface to the county jail |
| 6.4 | Our own CAD | XL | 3 | CAD interface (1G.2) |
| 6.5 | Active-active high availability across instances | XL | 2 | The production setting of 1.6I already runs two app tasks across two zones with a Multi-AZ database. What remains is keeping users' live Blazor sessions when a server is lost |
| 6.6 | Our own geocoder or GIS | XL | 1 | Google Maps now; agency GIS layers through the geofile (1.12) |

## Decisions to make now

These choices affect many items above. Making them late means rework.

| ID | Decision | Options | Affects | Recommendation |
|---|---|---|---|---|
| D0 | Technology stack | Stay on .NET and Blazor; keep the .NET back end and move the front end to TypeScript; rewrite everything | D1, 1.25, every new screen | **Decided 2026-11-24:** keep the .NET back end; if the Blazor front end is rewritten, it moves to a React + TypeScript single-page app (Vite, TanStack Query, React Hook Form + Zod) over an ASP.NET Core API, with a new visual theme and workflows where they improve the app. Build 1.25 early. See `Documents/frontend-stack-decision.md` |
| D1 | Field client | Online-only Blazor Server; or a separate offline-capable client (Blazor WebAssembly or a progressive web app with a sync queue) | 1.23, 3.10, every new entry screen | Decide after D0 and before 1.16 to 1.18. If rural agencies are the target, plan the offline client and keep entry logic in the application layer so both clients share it. **Decided 27 December 2026:** the React app, kept on the device (a progressive web app), Windows laptops first, then iPhone and Android (`Documents/rulings/3.10.md`) |
| D2 | Database | SQLite, SQL Server or PostgreSQL | 1.6D, 1.6I, 3.9, analytics | **Decided 2026-11-23:** PostgreSQL for production and the demo; in-memory SQLite for tests only; retire SQL Server unless a pilot agency's IT department requires it. See 1.6D |
| D3 | Hosting model | Region (GovCloud or a commercial region); one shared deployment or a stack per agency; Terraform or AWS CDK; also whether to offer agency-hosted installs | 1.6I, 1.6, 3.9 | **Decided 2026-12-09 for development:** the commercial region `us-east-2`; one shared deployment, agencies isolated in the application; Terraform (`Documents/rulings/1.6I.md`). Still to confirm, with 1.6 (`Documents/specs/1.6-production-readiness.md`, question 1, which recommends it): GovCloud for staging and production; a dedicated stack from the same code for large agencies that want one. The public demo stays on Lightsail. Agency-hosted remains possible with the container image and PostgreSQL. Ask Texas DPS whether a commercial region under an AWS CJIS agreement is acceptable |
| D4 | AI provider and data handling | Which model provider, where it runs, what data leaves the system | 3.5, 3.6 | **Decided 2026-12-25:** the demo, on made-up data only, uses Anthropic's API, capped at $20 a month; real records use AWS GovCloud with no retention of text and a Sonnet or Haiku class model, checked again when building starts. Send the minimum data needed and audit every request. See `Documents/rulings/3.5.md` |
| D5 | Permissions model shape | Extend the fixed roles in code; or configurable roles built from module permissions with scopes; or a custom rules engine | 1.3, 1.3R and every new module | **Decided 2026-11-23:** configurable roles. Permissions are grouped by module, roles are data each agency can edit or create (1.3R), modules can be limited to units, and every agency starts from a default role set. A custom rules engine is ruled out: very large effort, hard to audit, and not asked for |

## Deliberately not building

| Feature | Reason |
|---|---|
| Person-based predictive risk scores | Civil-liberties and bias concerns, legal exposure, loss of public trust. Place-based analysis (4.1) answers the operational question |
| Facial recognition search | High error and bias risk, a growing set of state and local restrictions, and it needs its own governance. Not an RMS function |
| Automated gang membership scoring | Intelligence data with strict retention and review rules; inclusion decisions need a person and a documented basis |

## Suggested release sequence

The build order, with parallel tracks, is in `Documents/rms-feature-dependencies.md`,
which also holds the dependency matrix. It supersedes the sequence that was here. In
outline:

0. **Foundations:** decisions D1 and D3 (D0, D2, D4 and D5 are decided), the tier 0
   defects, and 0.1 the always-on demo. (#180, #181 and #183 have merged.)
1. **Core expected features and the go-live gate:** 1.25 API, 1.3 permissions, 1.26 agency
   configuration, 1.3R role editor, 1.7 prints and export, 1.6D PostgreSQL,
   1.6 production readiness, 1.4 audit, 1.1 report approval, 1.10 property
   index, 1.2 NIBRS completion, 1.19 records release, 1.12 location upgrade and 1.5
   sessions. The go-live gate closes when 1.6 does, and 1.6 finishes only after 1.6I the
   AWS platform, which is built last of all core items (owner, 22 December 2026). Until then
   no agency puts real records in the modules that exist.
2. **The rest of tier 1:** the NIBRS property segment, sealing and expunction,
   organizations, vehicles, reports, field layout, attachments, contacts, evidence,
   search, protection orders, the NIBRS submission file and warrants.
3. **Tier 2 easy wins.**
4. **Tier 3 differentiators**, with 4.2 and 4.10 to complete the second stages of 3.7 and
   3.3, and 4.11 custom fields.

Pilot-driven items (the 1G interfaces that need a vendor or a state agency, 1.22, 1.24, 3.10 and the other tier 4 items) start
when a pilot agency commits. Tiers 5 and 6 are unscheduled: tier 5 is fill-in work for
gaps between phases, and tier 6 is built only if a customer pays for it.

## Sources

- [IJIS/IACP Standard Functional Specifications for Law Enforcement RMS, Version IV (2025)](https://ijis.org/wp-content/uploads/2025/05/RMS-Functional-Specifications_Version-IV_2025-FINAL.pdf)
- [LEITSC Standard Functional Specifications for Law Enforcement RMS](https://bja.ojp.gov/sites/g/files/xyckuh186/files/media/document/leitsc_law_enforcement_rms_systems.pdf) (copy in `Documents/leitsc_law_enforcement_rms_systems.pdf`)
- [Dallas County RMS RFP, 2026](https://www.dallascounty.org/Assets/uploads/docs/purchasing/Annual-Quotes-Bids-RFPs/IFB-RFP-RFQ/2026/Bid%20Packet%202026-012-7097.pdf)
- [COPS Office on AI-drafted reports](https://cops.usdoj.gov/html/dispatch/01-2025/ai_reports.html), [FAS on safe AI police reports](https://fas.org/publication/safe-ai-police-reports/)
- [WGLT on the Bloomington RMS dispute](https://www.wglt.org/local-news/2025-10-06/another-aspect-of-the-city-county-town-dispute-on-sales-tax-money-comes-to-light), [ABC13 on Houston's RMS delay](https://abc13.com/post/houston-police-department-delays-launch-new-rms-system-following-sl-code-debacle/16098834/), [New Orleans RMS contract termination](https://www.opcdla.gov/?p=4468)
- [RAND on law enforcement information sharing](https://www.rand.org/pubs/research_reports/RR645.html)
- [Albuquerque body camera records requests](https://www.officer.com/on-the-street/body-cameras/news/55366370/albuquerque-new-mexico-sees-jump-in-public-records-requests-for-police-body-camera-footage), [Phoenix video release process](https://www.phoenix.gov/newsroom/police-department-news/updated-process-expedites-public-release-of-video-requests.html)
- Texas statutes as checked in `.claude/skills/modern-policing-practices/references/texas-duties.md`

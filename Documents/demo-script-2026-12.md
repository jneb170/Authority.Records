# Demo script for the showing

About 15 minutes (the optional parts, marked, add a few), as a demo visitor, in the React app at desktop width. Brief DS of
`Documents/demo-prep-2026-12.md`.

**Basis.** Everything here was walked on a fresh local demo (`scripts/run-local-demo.sh --fresh`) built
from `master` at `99f54f3c8a60476437c900546b341c774d9e557d` (PR #472, the reports catalog and analytics page), at
desktop width as a demo visitor. It holds the reports catalog, the standard reports and the analytics page, switched on for the demo (#472), the warrants screens switched on for the demo (#449, #462), the warrant
marker, section and arrest-form warning (#469), the case card on the incident page
(#459), the command palette (#457), the licence scan on the new-name screen (#458) and "My recent work" keeping what
you changed (#446). The live site gets what is on `master` with the
Nightly run at 09:07 UTC, which then resets the demo data, so the record numbers below are the seeded ones. Nothing
was run on the live site (cloud sessions cannot reach it): run through the checklist the day before. Later PRs are
not covered, nor the custom report builder (back end in #471, no screens). The warrant lines on the classic name, arrest and citation pages (#469) were not walked.

`#10000` is a record number; `26-004512` is an incident number. The visitor is a Supervisor at a
fictional agency, "Demo Police Department".

## Before you start

Checklist:
- [ ] The demo was reset last night. Home should show **Awaiting my review: 2**, and under Work waiting
  **Awaiting approval 1**, **To screen 3**, **Unassigned 1**, **Overdue cases 1**, **To file 1**, **No recent activity 1**.
- [ ] Sign in fresh: sign out, then press "Explore the live demo". Each press is a new visitor.
- [ ] Browser at 100%, a window about 1366 wide, one tab.
- [ ] A visitor may create 30 records an hour. This script creates one.

Q&A cheat sheet (six likely questions):
1. **"Is this real data?"** No. Every person, record and photo is made up. The photos are generated
   silhouettes marked "DEMO - NOT A PHOTO".
2. **"Does it do NIBRS?"** It shows the offense, victim, offender and arrestee segments, checks them, and
   keeps a queue of accepted reports that changed or must be deleted. The submission file to the state (roadmap 1.15) is not built. The ORI, `TXDEMO000`, is fictional.
3. **"Can we build our own reports?"** Not yet, and say so. The agency gets six standard reports (step 5), each
   with filters, a drill-down to the records counted, a PDF and a CSV, plus an analytics page. A custom report
   builder is planned (`Documents/specs/1.21-reports.md`): its back end exists (#471), but it has no screens yet, so a
   visitor cannot build a report today.
4. **"Who can see what?"** By permission, checked on the server on every request, and views are audited.
   Juvenile records are withheld by rule; the other restriction kinds (sensitive, internal) are on the roadmap, not built. You are signed in as a Supervisor.
5. **"What about warrants and the old screens?"** Warrants are in this build (step 8): the agency's own file of
   warrants, with the wanted person, charges, cautions, bond, extradition, a history and a validation worklist.
   It is a record kept by hand: recording an entry or a validation sends nothing to the state file or NCIC, and
   every page says to confirm with the court and in TCIC or NCIC before acting. A few other pages are the older
   "classic" layout, marked in the sidebar; they are moving over module by module.
6. **"Can it read a driver's licence?"** Yes, on the New name screen: **Scan licence** reads the barcode (the
   AAMVA format) and fills the form for you to check; nothing is saved until you create the name. It needs a
   scanner that types, or pasted text (see "Quick tips"); this script does not rely on one.

## The walk

### 1. Start (1 min)
1. Press "Explore the live demo". You land on the React home (`/app/`).
2. Point at **Reports needing you** (two drafts waiting for review), **My recent work** ("Nothing yet": it
   fills as you work, see step 4.4) and **Work waiting** (case counts, each a link).
   *Why:* home shows the signed-in person's own work, not an agency-wide feed.

### 2. An incident (2.5 min)
1. Incidents → **26-004512** (burglary of a business, `10000`). Show the offense, narrative, **Property** (the
   register cash and medication stolen, a duffel bag as evidence), **People** (the arrestee comes from the linked arrest) and the linked arrest.
2. Press **Print report**: a PDF downloads with persons, the charge and statute (PC 30.02(c)(1)), a
   **Property** section, the narrative, the arrest and the case.
   *Why:* what the officer enters is what the prosecutor receives.
3. Open **26-004595** (`10007`, a draft vehicle theft). It says "Ready to submit this report for review".
   Press **Submit for review**.
   *Why:* a report is not part of the record until a supervisor opens it. (It then says "You submitted a report you
   didn't write, so someone else must approve it": you cannot approve this one.)
4. Open **26-004593** (`10013`, found property, waiting for review). Press **Approve**, then **Confirm
   approval** in the dialog. (A Supervisor may approve their own report: an agency setting, shown as
   "self-approved" on other records.)
5. Optional, if time allows: open **26-004571** (`10006`, approved) and press **Modify**. Changing an approved report
   asks for a reason. Press Cancel.

### 3. Names (3 min)
1. Names → **Carter, Marcus James** (`10000`). Show the **Photos** card: two pictures, the primary one large,
   each marked "DEMO - NOT A PHOTO". Show the **Protection orders** card: order #50003, terminated, with the line
   to confirm in TCIC or NCIC before acting.
   *Why:* one master index serves every record.
2. Back on the **Names** list. Five rows carry an **ACTIVE WARRANT** marker beside the last name: Morales `10012`,
   Foster `10010`, Simmons `10009`, Doyle `10008` and Nguyen `10002`; Kim `10011` reads **RESTRICTED WARRANT ON
   FILE**. The marker is words, not only colour. Hollis (served), Reyes (recalled) and Carter (served) have none.
   *Why:* an officer looking someone up sees the warrant before opening anything.
3. Open **Doyle, Kevin Patrick** (`10008`). A red **Warrants** section sits above the rest of the profile:
   **ACTIVE WARRANT**, "Caution: Armed and dangerous (CMC 00); Violent tendencies (CMC 05)", the line "Entry not yet
   checked against the warrant. Per this agency's records: confirm before acting.", and the warrant (#60000, the
   offense, the $75,000 surety bond, full extradition, issued 2026-10-22 by Demo County District Court, Division 1).
   The warrant number links to the warrant. Below it, an in-effect protection order (#50000) on the same profile.
   *Why:* the officer meets the warrant where they meet the person.
4. Starting an arrest: Arrests → **New arrest**, type "Doyle" in the arrestee search and choose **Doyle, Kevin
   Patrick**. **Warrants on the arrestee** appears under the arrestee with the same warrant and caution, and "An
   active warrant on file for the arrestee." It says each warrant can be served with the arrest from the arrest's
   page after the arrest is created. Do not create the arrest; leave with Cancel or the sidebar.
   *Why:* the warning arrives before the arrest is written, not after.
5. Optional, +1 min: the restricted notice. As a Supervisor, Kim (`10011`) shows only **RESTRICTED WARRANT
   ON FILE**, "do not release; contact the warrants unit", with no warrant details. The same notice shows under
   the arrestee in a new arrest for Kim. It shows the person is flagged without saying why.

### 4. A citation (2 min)
1. Citations → **New citation**. Type "Doyle" in Defendant, choose **Doyle, Kevin Patrick**, and press
   **Create the citation**.
2. The citation (`10006` on a fresh demo) is **pending**, with a checklist of what it needs before it can
   be issued. *Why:* an incomplete citation cannot be issued.
3. Optional, +1 min: open citation `10000` (CT-2026-000001, issued, Brooks, Hannah Lee). Press **Correct issued citation…**, read the
   warning that the defendant's copy does not change, then **Continue**. **Reason for the correction** is
   required. Press **Release** when done.
   *Why:* a correction to an issued document is kept with its reason in the audit trail.
4. Return to Home: **My recent work** lists the citation you created, under **My drafts**; records you change
   (for example, a name you edit and save) appear under **Recently created or changed**, marked "Changed".

### 5. Reports (3 min)
1. **Reports** in the sidebar (under REPORTS). The catalog says "Counts include only the records you may open" and
   lists an Analytics link and six standard reports: Daily activity, Offenses by period and area, Arrests by
   charge, Citations by officer, Case workload and aging, Clearance rates. Each is a question ("What are we
   arresting for?").
2. Open **Offenses by period and area**. Set **Period** to **Last 28 days**, **Rows** to **Offense**, and press
   **Run report** (the filters also include comparison, columns, count, owning unit, areas and codes). On a fresh
   demo it reads "Nov 4, 2026 to Dec 1, 2026 · Offense by period", **5 records counted**: six offense rows, one
   each of 120 Robbery, 13B Simple Assault, 220 Burglary, 23C Shoplifting, 35A and 35B (the drug incident
   `26-004102` has two). "How this is counted" is at the bottom, and the page says "Provisional: recent reports
   are still being written, reviewed and classified." Read it out.
   *Why:* every figure says how it is counted and what it leaves out.
3. Drill down: press the **6** in the Total column ("list the records counted"). The rows page names each record
   ("Incident 26-004512, Nov 25, 2026, 220 Burglary/Breaking & Entering"); a row opens the incident. Use Back.
   *Why:* a number can be checked against the records behind it.
4. On the report, press **Print** (a one-page PDF with the filters, "Records counted 5", the notes and the footer
   "Internal copy. Not a public release... Output P-2026-000002") or **Export to CSV** (columns Offense, Period,
   Measure, Unit, Value, Same period last year, Change from last year). Each print or export takes the next output
   number.
   *Why:* the same figures leave in a form the agency can file.
5. Optional, +30 seconds: **Daily activity** → **Run report**. For yesterday (Nov 30 on the walk) it lists one
   incident approved (26-004571), no arrests, one citation issued (CT-2026-000003), one case opened, and "Waiting
   now: 1 draft report not yet submitted, 2 reports waiting for first review".
6. **Analytics** (catalog link or sidebar), 30 seconds: tiles for the last 7 days, each with prior period, last
   year, "How this is counted" and "See the report": 6 incidents entered, 1 violent crime offense, 2 property, 1
   other, 3 arrests, 3 citations, 7 open cases, 1 with no recent activity. The **Activity map** lists 12 records with
   coordinates; on the local demo it says "This jurisdiction has no map key, so the records are listed without a
   map". I did not see the live site: look before the showing, and if it is a list, say the map needs a key.
   *Why:* the same counts as the reports, at a glance.
7. Only if asked: **Export to CSV** on Incidents, Arrests, Citations, Names and Locations, and **Print report** on
   an arrest (Arrests → Carter, Marcus James, `10000`). I walked the incident CSV before this change, not again.

### 6. NIBRS (1 min)
1. **NIBRS work queue** in the sidebar: three rows. Incidents `10005` and `10000` are "changed since
   acceptance" (Resubmit); `10002` is "deletion needed".
2. Click a row. It opens the incident's classic page at its **NIBRS reporting** section: the segments and
   the check, and **ORI (DE 1): TXDEMO000**. This is a classic page: say so, and use Back.
   *Why:* the agency learns which accepted reports are out of step with the state.

### 7. Cases (1 min)
1. Incidents → **26-004512** (`10000`) again and scroll to the **Case** card at the bottom: "Pending: prosecution",
   investigator Dana Whitfield · Property Crimes, "Task due ... · 2 open tasks", "3 of 10 solvability factors
   present". Press **Open case file**.
   *Why:* an officer goes from the report to its follow-up in one click.
2. The case file (**26-004512**): show **Solvability** (3 of 10), **Tasks** (two open: a pawn check for Samuel
   Okafor, due the day after the reset, and a victim contact due four days after that), the **Activity log** (latest
   first; a mistaken entry is struck, never removed) and the **Prosecutor filing** (filing 1, "Filed, awaiting
   decision", one log entry not yet disclosed to the prosecutor).
   *Why:* follow-up is managed on the case, not buried in the report.

### 8. Warrants (1 min)
1. **Warrants** in the sidebar. The list shows the five active warrants (the Status filter, then **Search**,
   adds the others): `60000` W-25-03318 (Doyle, Kevin Patrick; badges ARMED AND DANGEROUS and VIOLENT TENDENCIES),
   `60001` CPF-26-01142 (Simmons, a capias pro fine), `60005` MTR-25-00222 (Morales, VALIDATION OVERDUE),
   `60007` DC-26-14421 (Nguyen, another state's fugitive warrant) and `60008` W-26-00912 (Foster, LOCATED, HELD FOR
   PICKUP). With every status there are eight: `60002` W-26-00871 (Carter, SERVED), `60003` (Reyes, RECALLED) and
   `60006` (Hollis, served, STATE FILE CLEAR PENDING) join them. A ninth, sealed warrant is not shown to a visitor.
   *Why:* the file shows at a glance which warrants need action.
2. Press **Validation worklist**: one warrant, `60005`, due within 30 days (overdue). Press **Validate**. The
   form asks when, who was contacted (default "The court"), the outcome (default "Still valid") and a note;
   press **Record a validation**. The worklist empties, and the warrant's history reads "Validation: still valid
   on <today>, with the court", with the next validation due a year on.
   *Why:* the agency proves to the state that it checked its entries with the court. This is shared data on the
   live site: do it once after the reset.
3. Back on the list, open `60000` (W-25-03318), the warrant Doyle's profile showed in step 3. Show the **Caution**
   panel, the charge (aggravated assault with a deadly weapon, NCIC 1314), **Bond and extradition** and **State file**
   ("Entered ... W123456789, by TCIC operator, dispatch"). The note under it says recording an entry here sends
   nothing to the state file or NCIC.
   *Why:* the page is honest about what it does and does not do.
4. Skip, unless asked: **New warrant** (Alt N) then **Enter the warrant** with nothing filled in gives an error
   summary, "9 fields need attention". Do not enter a warrant in front of an audience: the form has about twenty
   fields.

### Quick tips (30 seconds)
- **Ctrl+K** (Cmd+K on a Mac) opens the command palette ("Go to"), from any screen. Type part of a screen name
  ("warr" offers **Warrants**) or a record number ("10000" offers an incident, arrest, citation, protection order
  and warrant by that number); Enter opens it. It lists only the screens the sidebar shows. It does not find an
  incident by its incident number (26-004512): say "record number".
- **Licence scan** (New name → Scan licence): it needs a scanner, but pasted text works. Paste this made-up card
  (no real person) into the box; the form fills in after a moment (or press **Read scan**), listing what it filled
  from the card: SAMPLE, JOHN QUINCY, born 1/31/1990, a Texas licence number and an address. Press **Clear
  results** and leave: nothing is saved until you create the name.
  ```
  @

  ANSI 636015100001DL00310240DLDAQ12345678
  DCSSAMPLE
  DACJOHN
  DADQUINCY
  DBB01311990
  DBA04152030
  DBD04152022
  DBC1
  DAYBRO
  DAZBLK
  DAU070 IN
  DAG123 MAIN ST
  DAIAUSTIN
  DAJTX
  DAK787011234
  DCGUSA
  DDEN
  DDFN
  DDGN
  ```
  Keep this text in a file you can copy from: nobody can type it live. Skip the tip if you did not rehearse it.

## What to steer around

- **Classic-only pages**, marked with an external-link icon in the sidebar: Possible duplicate names,
  Picklist items, Charges and Test data. Back returns you.
- **Links labelled "classic view"** inside records: Add citation, and on a name
  the aliases, identifiers and photo upload.
- **Warrants**: the sealed warrant (`60004`) is Kim's; his marker and profile say only "restricted" (step 3.5). It shows "Warrant not found" to a visitor if you type its number into the
  palette. Don't enter a new warrant live (about twenty fields). Validating `60005` (step 8.2) empties the
  worklist until the reset; if it is already empty, say it was done, and show the history on `60005`.
- **Recording a NIBRS acceptance or deletion** removes a row from the queue until the nightly reset.
- **Admin pages** (Users, Roles, Logs) are not in the visitor's sidebar; a typed address shows "You don't
  have access".
- **Shared data on the live site.** Every visitor sees the same seeded reports. Steps 2.3 and 2.4 change `10007`
  and `10013` until the next reset, so do them only after the morning's reset. If they are already submitted or
  approved, use `10012` (26-004590, waiting for review) for the approve step and skip the submit.
- **Reports and analytics**: the standard reports and analytics are on; steer away from the custom builder (no
  screens: say it is planned). The walk above had a small dataset: 5 records in the last 28 days, 6 offenses year to date, and
  "Last year: 0" everywhere. Since the year of history (demo sprint S-c) the demo also holds 130 incidents from 30 to 410 days
  back, written a few minutes after a reset (it needs `Demo__History__Enabled=true` in `app.env`; check the Offenses report's
  "Last 12 months" shows more than the weeks' six offenses before you rely on it). **The 28-day and 7-day figures in steps 5.2
  to 5.6 do not change**: the history stops 30 days back. What it adds: year to date, last 12 months and monthly breakdowns now
  have a year behind them, "Prior period" is no longer empty, and the same 28 days a year earlier hold 8 offenses on 8
  incidents on the local run of 19 December (a percent change still shows only against an earlier figure of 10 or more, so
  expect "n/a" on the small tiles). Its cases are all finished: the case queues ("To screen", "No recent activity",
  "Awaiting approval") and the daily activity are the seeded weeks'. The history's reports have no property, so the
  property reports and the Property tab stay the weeks'. I walked only Offenses by period and area, Daily activity and Analytics; rehearse the other reports
  before running them live.
- **"The figures are being refreshed".** Report figures are rebuilt after a start. On the local walk I never saw it:
  the first run, about 8 seconds after the app reported ready (67 s after the start), already showed figures and
  "5 records counted". How long it lasts on the live site after the nightly reset, I did not see: run a report after
  the reset the day before.
- **Approving a report opens its case**, so **To screen** on the home page goes up by one for each report approved
  (3 to 5 after two approvals on the local walk).

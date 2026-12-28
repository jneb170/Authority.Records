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
was run on the live site (cloud sessions cannot reach it): run through the checklist the day before. The custom report builder
(back end in #471, no screens) is not covered.

**Added 21 December from `master` at `04c7bc7` (PR #809), not walked.** Steps 9 to 14 and the notes under "What to steer around"
cover what the demo sprint added: the evidence screens (1.11 PR 9, #789), organizations (1.13, #794 to #803, and in search, 1.14 PR 6,
#804), supplements from the incident (#792, #793), attachments (1.8, #809 for the prints), Class C charges (#790), the frame, drawer
and dialogs and the lists (1.23, #807, #808) and the year of seeded history (#788). They were written from the code, the seed data
and the specs, not clicked through, so every number and label in them is to be checked on the rehearsal the day before (the seed
files are named so you can find the source). Steps 1 to 8 above still carry the figures of the earlier walk. The warrant lines on the classic name, arrest and citation pages (#469) were not walked.

`#10000` is a record number; `26-004512` is an incident number. The visitor is a Supervisor at a
fictional agency, "Demo Police Department".

## Before you start

Checklist:
- [ ] The demo was reset last night. Home should show, under Waiting for you, a **Review** group (reports
  to review, field contacts, calls that need a report) and a **Cases** group (to screen, with no investigator, requests to
  approve, and one line of cases to watch), then the New buttons, and **The agency's numbers** at the foot.
- [ ] Sign in fresh: sign out, press "Explore the live demo" to reach the first page, and stop there: step 1
  presses its button. Each press of that button is a new visitor.
- [ ] Browser at 100%, a window about 1366 wide, one tab.
- [ ] A visitor may create 30 records an hour. This script creates one, and step 15 one more.
- [ ] For step 15: **Incoming review** in the sidebar shows a number of 3 or more. The simulated dispatch system fills it within a minute of a start.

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
1. On the first page, press "Explore the live demo". You land on the React home (`/app/`).
2. Point at **Waiting for you** (a card for each queue of a supervisor's job that holds something: reports to
   review, the case queues), **The agency's numbers** at the foot (three counts, the last 28 days against last year), and
   the line under them, **Show them**, which opens the records unit's queues for whoever covers that desk. **My recent
   work** joins the page once you have made or changed a record (see step 4.4).
   *Why:* home shows the work of the signed-in person's job, leaves out what is somebody else's, and counts only the
   records they may open.

### 2. An incident (2.5 min)
1. Incidents → **26-004512** (burglary of a business, `10000`). Show the offense, narrative, **Property** (the
   register cash and medication stolen, a duffel bag as evidence), **People** (the store manager who called it in, the suspect, and the arrestee from
   the linked arrest), the linked arrest, and **Supervisor review** (written by Ofc. Ramirez, approved by Sgt. Thompson).
2. Press **Print report**: a PDF downloads with persons, the charge and statute (PC 30.02(c)(1)), a
   **Property** section, the narrative, the arrest and the case.
   *Why:* what the officer enters is what the prosecutor receives.
3. Open **26-004595** (`10007`, a draft vehicle theft). It says "Ready to submit this report for review".
   Press **Submit for review**.
   *Why:* a report is not part of the record until a supervisor opens it. (It then says "You submitted a report you
   didn't write, so someone else must approve it": you cannot approve this one.)
4. Open **26-004593** (`10013`, found property, waiting for review). Press **Approve**, then **Confirm
   approval** in the dialog. (Whether a Supervisor may approve their own report is an agency setting; one approved that way
   says "self-approved". None of the seeded reports is.)
5. Optional, if time allows: open **26-004571** (`10006`, approved) and press **Modify**. Changing an approved report
   asks for a reason. Press Cancel.

### 3. Names (3 min)
1. Names → **Carter, Marcus James** (`10000`). Show the **Photos** card: two pictures, the primary one large,
   each marked "DEMO - NOT A PHOTO". (**Kim, Jason** (`10011`) has the **Protection orders** card with a terminated order, #50003,
   and the line to confirm in TCIC or NCIC before acting.)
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
   other, 6 arrests, 3 citations, 7 open cases, 1 with no recent activity. The **Activity map** lists 15 records with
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

### 9. Evidence (2 min)
1. **Evidence** in the sidebar (a Supervisor holds the evidence permissions on the demo). The list holds the three seeded items, taken
   in on the marijuana (`26-004102`), the duffel bag (`26-004512`) and the robbery cash (`26-004588`). Open the marijuana: its chain of
   custody runs from intake (witnessed by Officer Marcus Feld) through acceptance by the technician Priya Holloway, a check-out to the
   crime laboratory (reference LAB-26-0193) and a check-in. *Why:* every hand-off is kept, with who, when and where.
2. Back on the list, press **My evidence** (the items in your own custody) and **Scan station** (tags scanned in a batch for a
   hand-off or a move). A scanner types, so pasting a tag works. Optional, +1 min: **Take into evidence** from an incident's property
   and record a drop-locker intake. Do not rely on a second person to accept it live: the person has to be another user.
   *Why:* an item is never "somewhere": it is with a named person or in a named place.
3. Say what is not built: recount and reseal, corrections, reclassification and the evidence prints (1.11 PR 10), and a demo visitor
   cannot be named as custodian or witness (visitor accounts are left out of the people directory).

### 10. Organizations (2.5 min)
1. **Organizations** in the sidebar (the Names list narrowed to businesses and other organizations). Rows: Cottonbell Pharmacy, Redbud Corner Store, Harvest
   Lane Market, Cedar Elm Public Library, Prairie Creek Community Bank, Prairie Creek High School, Grace Fellowship Church,
   Downtown Plano Video (closed last year) and Cedar Elm Credit Union (no type yet). The type is a column and a filter.
   *Why:* the burglary's victim is the store, not a person.
2. Open **Cottonbell Pharmacy**. Show the type and closed date card, the other names (Cottonbell Pharmacy Co., Cottonbell Drugs), the premises and
   identifiers, and **People**: the key holder Marisol Ybarra (reviewed) and the emergency contact Glen Hutchins, due for review
   because he was recorded fourteen months ago. Reviewing a contact needs the lock, so Edit first; do not save a change you will not
   explain.
3. **Classify** (Organizations list → the classify screen): Cedar Elm Credit Union is the "type not recorded" row. Optional, not saved.
4. Open a location (Locations → the Cottonbell Pharmacy address): **Organizations here** lists the store. Open **26-004512** and show that its
   victim is the organization, not a pseudonymised person (NIBRS victim type Business, linked to the profile).
5. Search: type "Cottonbell Pharmacy" in the search box. The organization is found with its type, closed date and a type filter in the
   organizations view. *Why:* one index, found by any name it has gone by.

### 11. A supplement from the incident (1.5 min)
1. Incidents → **26-004530** (the closed taproom report). Show **Narratives**: the report's narrative and, beside it, the pending
   supplement "Assisting officer's statement" by Ofc. J. Ramirez, waiting for review. A supplement is written on the report itself,
   on an open or a closed one, without opening a case.
2. Home: **My supplements to finish** lists the ones the signed-in person owes. The print shows each supplement's standing and a
   release copy labels an unapproved one "Supplement n (not approved)". *Why:* a late statement does not rewrite the report.
3. Who may write one is an agency setting (**Supplement writing**: the case, the named officers, or every report writer).

### 12. Attachments (1.5 min)
1. Open **26-004512** and scroll to **Attachments**: "Rear service door, pry marks", a scene photograph. **26-004590** has the
   restroom wall photograph; the case file of **26-004466** has the signed consent to search a phone (a PDF stamped "DEMO - NOT A REAL
   DOCUMENT"). Each shows a type, a description and when it was taken and added.
2. **Print report** on **26-004512** again: the print now carries an **Attachments** index (title, type, hash), not the files. The
   release workbench tells the clerk that attachments are never in a release copy. *Why:* a file is released on its own decision.
3. Not built: files on names, vehicles and property (1.8 PR 4c and 6b). Do not upload live: an upload is a shared record on the live site.

### 13. A Class C citation (1 min)
1. Citations → **New citation** (step 4's form). In the charge picker the traffic charges are there now (Ran Stop Sign, speeding and
   the other 18 Texas Transportation Code offenses) beside the Class C assault by threat and criminal mischief under $100. The seeded
   Morales stop citation carries Ran Stop Sign. *Why:* every citation needs a charge with a statute.
2. Type "speeding", "TC 545.351" or "DWLI": shorthand and a statute's section find the charge (post-MVP item 11), and the charges
   the agency uses most come first. Say what is not built: the traffic rows are loaded by the demo only; a real Texas agency adds
   its own.

### 14. A tablet or a phone (1 min, optional)
1. Narrow the window to about 1024 wide, then 400. The sidebar becomes a drawer under a menu button, dialogs fit the screen, and
   a list becomes cards when its columns no longer fit. *Why:* officers use this in a car and at a scene.
2. A year of history: Reports → Offenses by period and area, **Last 12 months**, shows many months, not the seeded weeks'.

### 15. Dispatch (2 min; from the first deploy or reset after 1G.0 PR 10)
1. **Calls** in the sidebar: the day's calls for service, sent by Northline CAD, an invented dispatch system that runs inside the demo. Two
   of its columns to point at: **Units**, and **Report** ("Needs a report" or "None needed"). *Why:* the call arrives by itself, and nobody retypes it.
2. **Incoming review** (the number beside it is what waits). Open the first call. Dispatch's call number and time are filled in; the place is
   not, and the matching one from the agency's own locations is offered. Choose it. *Why:* nothing from another system changes a report until a person accepts it.
3. Press **Accept and next** (or the A key). A draft report is started and the next call opens. Press **Open incident** in the message
   and show **Dispatch** on the report: the call, and "Started from a message of Northline CAD". It can be undone.
   Accept or reject as many as you like: below three, the simulator sends more within a minute.
4. **Interfaces** in the sidebar (a visitor looks and changes nothing): two connections that are live, to dispatch and to the jail (step 16), and one in test. The one in test has
   **2 messages held**: open **Messages**, where one card says why, a call type nobody has matched. *Why:* a code nobody knows is held for
   a person, never guessed, and a test never reaches live records.
5. Optional, as the demo admin, +4 min: connect it from nothing. **Interfaces** → **Add a connection** → **Northline CAD (simulated)** → a
   name → **Match fields** → **Start matching** → upload `scripts/demo-assets/northline-cad-sample.json` → **Fill in suggested
   matches**, and set **Our unit** back to "Not matched" (a call sign is not one of the agency's units) → **Save and test with the sample** → **Match codes** (16 of them), **Save answers** →
   **Test with the sample** → **Put version 1 live** → **Start testing** → **Manage its keys** → **Make a test key** (the simulated system is handed it; a real one's people would be given it). Two of its four test calls are held for `DRONE CMPL`: match it, **Save answers**, then **Turn on**, and make its live key.
   Retire it afterwards. Visitors cannot do this: it takes the administrator's permissions.

### 16. An arrest sent to the jail (2 min; from the first deploy or reset after 1G.0 PR 15a)
1. **Interfaces** → **What was sent**: one line **Sent** and one **Held back**, to the County Jail, an invented jail that runs inside the demo, and the
   monthly report to the state, which a person sends. Open the one that was sent to the jail: which fields left, never what they said. *Why:* the agency can say what it sent to whom, and what it held back.
2. **Arrests** → **Crane, Tobias**: **Sent to other systems** says that it goes to the County Jail, and under the numbers **From other systems**
   has the jail's booking number and "In custody". *Why:* the officer types the arrest once, and the jail's own number comes back by itself.
3. Open the line that was held back: no date of birth, so nobody can say that the person is an adult. On **Teague, Roland** add a date of birth to the
   name, then on the arrest **Modify** → **Copy from the name record** → **Save**. Within a minute the list has a new line, **Sent**. *Why:* the rule is the law's and the
   software keeps it; nobody has to remember it. Do it once: it stays so until the reset.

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

- **Classic pages are gone.** The classic incident, arrest, citation, name and picklist pages were removed (classic ports B3 to B11):
  their old addresses redirect to the React screens. If the sidebar still shows an external-link icon, or step 6.2 still opens a
  classic page, the demo is behind `master`: tell the audience it is a build in progress and check what `https://authorityrecords.dev/health`
  reports as its revision.
- **Warrants**: the sealed warrant (`60004`) is Kim's; his marker and profile say only "restricted" (step 3.5). It shows "Warrant not found" to a visitor if you type its number into the
  palette. Don't enter a new warrant live (about twenty fields). Validating `60005` (step 8.2) empties the
  worklist until the reset; if it is already empty, say it was done, and show the history on `60005`.
- **Sprint additions (steps 9 to 14)**: evidence and organizations are shared data on the live site. Do not accept intakes or edit
  Cottonbell Pharmacy in front of an audience unless you will say it stays until the reset. The year of history appears only when the
  host's `app.env` has `Demo__History__Enabled=true`, a few minutes after a reset.
- **Recording a NIBRS acceptance or deletion** removes a row from the queue until the nightly reset.
- **Admin pages** (Users, Roles, Logs) are not in the visitor's sidebar; a typed address shows "You don't
  have access". **Interfaces** is there, to read only (step 15).
- **Dispatch** (step 15): the calls and what waits are shared data, so another visitor may answer the one you have open; you are told, and
  the next one is there. **Import a file** says visitors cannot. Do not say it is connected to a real dispatch system: it is simulated, and the catalog says so.
- **The jail** (step 16): the same holds. If another visitor already put Teague right, show the two lines instead.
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

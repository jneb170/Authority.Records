# Demo script for the showing

About 15 minutes, as a demo visitor, in the React app at desktop width. Brief DS of
`Documents/demo-prep-2026-12.md`.

**Basis.** Everything here was walked on a fresh local demo (`scripts/run-local-demo.sh --fresh`) built
from `master` at `428b4c6b`, which holds briefs U to Y. The live site gets what is on `master` with the Nightly run at
09:07 UTC, which then resets the demo data, so the record numbers below are the seeded ones. Nothing was run on the live site (cloud sessions cannot reach it): run through the
checklist the day before. Later PRs, such as Brief Z, are not covered.

`#10000` is a record number; `26-004512` is an incident number. The visitor is a Supervisor at a
fictional agency, "Demo Police Department".

## Before you start

Checklist:
- [ ] The demo was reset last night. Home should show **Awaiting my review: 2**, and under Work waiting
  **Awaiting approval 1**, **To screen 3**, **Unassigned 1**, **Overdue cases 1**, **To file 1**, **No recent activity 1**.
- [ ] Sign in fresh: sign out, then press "Explore the live demo". Each press is a new visitor.
- [ ] Browser at 100%, a window about 1366 wide, one tab.
- [ ] A visitor may create 30 records an hour. This script creates one.

Q&A cheat sheet:
1. **"Is this real data?"** No. Every person, record and photo is made up. The photos are generated
   silhouettes marked "DEMO - NOT A PHOTO".
2. **"Does it do NIBRS?"** It shows the offense, victim, offender and arrestee segments, checks them, and
   keeps a queue of accepted reports that changed or must be deleted. The submission file to the state (roadmap 1.15) is not built. The ORI, `TXDEMO000`, is fictional.
3. **"Can we build our own reports?"** Standard reports and a custom report builder are planned
   (`Documents/specs/1.21-reports.md`); the builder is not built, and of the standard reports only the classic home
   page's counts and map exist. Today: the prints and CSV exports below.
4. **"Who can see what?"** By permission, checked on the server on every request, and views are audited.
   Juvenile records are withheld by rule; the other restriction kinds (sensitive, internal) are on the roadmap, not built. You are signed in as a Supervisor.
5. **"What about warrants and the old screens?"** Warrants are hidden in this build. A few pages are the older
   "classic" layout, marked in the sidebar; they are moving over module by module.

## The walk

### 1. Start (1 min)
1. Press "Explore the live demo". You land on the React home (`/app/`).
2. Point at **Reports needing you** (two drafts waiting for review), **My recent work** ("Nothing yet": it
   fills as you work, see step 4.4) and **Work waiting** (case counts, each a link).
   *Why:* home shows the signed-in person's own work, not an agency-wide feed.

### 2. An incident (3 min)
1. Incidents → **26-004512** (burglary of a business, `10000`). Show the offense, narrative, **Property** (a
   duffel bag, as evidence), **People** (the arrestee comes from the linked arrest) and the linked arrest.
2. Press **Print report**: a PDF downloads with persons, the charge and statute (PC 30.02(c)(1)), a
   **Property** section, the narrative, the arrest and the case.
   *Why:* what the officer enters is what the prosecutor receives.
3. Open **26-004595** (`10007`, a draft vehicle theft). It says "Ready to submit this report for review".
   Press **Submit for review**.
   *Why:* a report is not part of the record until a supervisor opens it.
4. Open **26-004593** (`10013`, found property, waiting for review). Press **Approve**, then **Confirm
   approval** in the dialog. (A Supervisor may approve their own report: an agency setting, shown as
   "self-approved" on other records.)
5. Optional: open **26-004571** (`10006`, approved) and press **Modify**. Changing an approved report
   asks for a reason. Press Cancel.

### 3. Names (1.5 min)
1. Names → **Carter, Marcus James** (`10000`). Show the **Photos** card: two pictures, the primary one large,
   each marked "DEMO - NOT A PHOTO". Others with photos: Reyes `10006`, Doyle `10008`, Simmons `10009`,
   Foster `10010`.
2. Show the **Protection orders** card: order #50003, terminated, with the line to confirm in TCIC or
   NCIC before acting.
   *Why:* one master index serves every record.

### 4. A citation (3 min)
1. Citations → **New citation**. Type "Doyle" in Defendant, choose **Doyle, Kevin Patrick**, and press
   **Create the citation**.
2. The citation (`10006` on a fresh demo) is **pending**, with a checklist of what it needs before it can
   be issued. *Why:* an incomplete citation cannot be issued.
3. Open citation `10000` (CT-2026-000001, issued, Brooks, Hannah Lee). Press **Correct issued citation…**, read the
   warning that the defendant's copy does not change, then **Continue**. **Reason for the correction** is
   required. Press **Release** when done.
   *Why:* a correction to an issued document is kept with its reason in the audit trail.
4. Return to Home: **My recent work** lists the citation you created, under My drafts.

### 5. Reports and exports (2 min)
1. Arrests → **Carter, Marcus James** (`10000`) → **Print report** (an arrest report PDF).
2. Incidents, Arrests, Citations, Names and Locations each have **Export to CSV**. Press it on Incidents: a
   CSV downloads (with a byte-order mark, so Excel opens it).
   *Why:* the agency's data leaves in a form it can use.

### 6. NIBRS (2 min)
1. **NIBRS work queue** in the sidebar: three rows. Incidents `10005` and `10000` are "changed since
   acceptance" (Resubmit); `10002` is "deletion needed".
2. Click a row. It opens the incident's classic page at its **NIBRS reporting** section: the segments and
   the check, and **ORI (DE 1): TXDEMO000**. This is a classic page: say so, and use Back.
   *Why:* the agency learns which accepted reports are out of step with the state.

### 7. Cases (2 min)
1. Cases → the **All open** tab → **26-004512** (it is not on the first screen; the React incident page has no
   link to its case): case **26-004512**, "Pending: prosecution", investigator
   Dana Whitfield, unit Property Crimes.
2. Show **Solvability** (3 of 10), **Tasks** (two open, one due the day after the reset), the **Activity log** (latest first;
   a mistaken entry is struck, never removed) and the prosecutor filing.
   *Why:* follow-up is managed on the case, not buried in the report.

## What to steer around

- **Classic-only pages**, marked with an external-link icon in the sidebar: Possible duplicate names,
  Picklist items, Charges and Test data. Back returns you.
- **Links labelled "classic view"** inside records: Relationships, Related records, Add citation, and on a name
  the aliases, identifiers and photo upload.
- **Warrants**: hidden until their screens exist. If they land before the code freeze, a later PR adds a step
  for them to this script.
- **Recording a NIBRS acceptance or deletion** removes a row from the queue until the nightly reset.
- **Admin pages** (Users, Roles, Logs) are not in the visitor's sidebar; a typed address shows "You don't
  have access".
- **Shared data on the live site.** Every visitor sees the same seeded reports. Steps 2.3 and 2.4 change `10007`
  and `10013` until the next reset, so do them only after the morning's reset. If they are already submitted or
  approved, use `10012` (26-004590, waiting for review) for the approve step and skip the submit.
- **Reports and analytics**: no builder and no agency-wide counts yet. Say they are planned.

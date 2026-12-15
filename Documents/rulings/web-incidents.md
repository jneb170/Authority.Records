# Owner rulings: the React incidents screen

## Owner decisions (13 December, about 21:54 UTC)

Answered by: the owner
Source: owner's usability review, 13 December

- Linked-record actions on an incident (Add property and the property entries' edit buttons, Add arrest, Add citation)
  stay available outside Modify, on an approved report too: agencies add late evidence, arrests and citations after
  approval, these create or change separate linked records, and the server enforces their own rules. Carried out in
  this PR: each such card says once, near its actions, "These actions add or change linked records. They do not
  change the report itself." (`web/src/components/LinkedRecordsNote.tsx`). Only cards whose actions change the report
  itself (People, Vehicles, Offenses, narratives) say "press Modify". Which actions are offered is unchanged.

## Owner decisions (13 December, about 22:05 UTC)

Answered by: the owner
Source: #712

- The Property card's line reads "These actions add or change linked records. They do not need Modify.", because its
  per-entry actions (edit facts, change role or date, refresh, take off) change the report's own property entries.
  The Arrests and Citations cards keep "...They do not change the report itself." Carried out in #712
  (`LinkedRecordsNote`, its `needsNoModify` prop).

## Owner decisions (14 December, about 22:30 UTC)

Answered by: the owner
Source: the usability quick wins (`Documents/backlog-react-usability.md`, "Quick wins": incident number read only)

- The incident number stays editable on the create screen (blank takes the agency's next number) and is **read only
  once the incident exists**, on every edit. Carried out in `IncidentScreen.tsx` ("Report numbers"); the end-to-end
  specs now start an edit at the CFS number.

## Owner decisions (14 December, about 22:42 UTC)

Answered by: the owner
Source: PR 724 (read-only incident number)

- A report whose incident number is wrong (NIBRS errors 115, 117 and RMS-001 reject a blank, malformed or too long
  number) is fixed by a separate **"Correct incident number" action**: audited, with a reason, limited to users
  granted a permission for it, not by leaving the field editable. Queued as its own Opus build after vehicles PR 7;
  not built yet.

## Owner decisions (15 December, about 07:49 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: #729 (the Correct incident number action that the 14 December, about 22:42 entry asked for; built there)

- Ordinary saves cannot change an existing report's number, on the server too (`incident.number.read-only`); the
  Correct incident number action is the only way. Carried out in `Incident.UpdateDetails` and
  `Incident.NumberCorrection.cs`.
- Correcting an approved report's number needs no amendment and does not send the report back for re-approval: an
  audited act of its own, whose actor does not become an author (`IncidentReviewFreeze`).
- `incident.correct-number` is held by default by Records, Records supervisor and Admin, not Officer or Supervisor.
  Roles an agency edited get it as a pending default under 1.3R R9, with no data step.
- A corrected number is one NIBRS takes (DE 2: at most 12 characters, A to Z, 0 to 9 and hyphens, no blank), saved in
  capitals (`IncidentNumberCorrectionRules`).
- A correction is refused on a voided, archived or deleted report and while the report waits for review.
- Each is described in `Documents/specs/web-incidents.md`, "As built: Correct incident number".

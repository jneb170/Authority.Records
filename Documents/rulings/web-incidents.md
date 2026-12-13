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

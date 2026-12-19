# Rulings: the React usability backlog

Rulings on the items of `Documents/backlog-react-usability.md` that are not part of a roadmap item's file. Format in
`README.md`.

## Owner decisions (15 December, about 11:07 UTC)

Answered by: no reply in 15 minutes; taken as recommended under the owner's standing rule of 9 Dec
Source: usability item 7, "warn, don't block, on drafts" (the project thread's questions of 15 December, about 10:45 UTC)

- Q1: where the agency requires an arrest type, a missing type blocks at Finalize, not when the arrest leaves Draft
  (Open and Submit for review do not ask for it); until then the save warns and the readiness checklist lists it, and
  a final arrest's save still needs it. Carried out in `FinalizeArrestHandler` (`arrest.finalize.type-required`) and
  `SaveArrestPageCommandValidator`; the web-arrests spec, "As built: warn, don't block, on drafts".
  - Builder's additions within Q1, reported to the owner: Close is refused without the type too
    (`arrest.close.type-required`), because a closed arrest is no longer edited and so would never get one; and a
    closed arrest that has no type (closed before this rule, or before the agency required a type) is still finalized,
    because it cannot be locked to add one and an incident may need it final to close.
- Q2: no setting to keep blocking at save. The Court and ArrestType picklists' "Required" now means required before
  Issue or Finalize (and Close); a setting can be added if an agency asks. Where the court is concerned, a pending
  citation is created and saved without one, issuing still needs one (a legal element), and an issued citation's save
  needs one where the setting requires it (`SaveCitationPageCommandValidator`); the web-citations spec, "As built:
  warn, don't block, on drafts".

## Owner decisions (19 December, about 03:42 UTC)

Answered by: the owner
Source: usability item A, "InfoTip help text" (the project thread's question of 19 December, about 02:55 UTC)

- Q1: the (i) that opens a field's help is a Tab stop, right after the field's label, so a keyboard user can open
  every help popover (Enter or Space); long forms take a few more Tab presses. Carried out in `InfoTip.tsx`; the
  frontend-shell spec, "As built: `InfoTip`".

## Owner decisions (19 December, about 04:45 UTC)

Answered by: the owner
Source: usability item 6, "NIBRS add-from-people" (the project thread's question of 19 December, about 04:08 UTC)

- Q1: the report's people are offered inside the NIBRS victim and offender editors, above the name index search, as
  one-press choices; no separate "Add from people" button beside Add victim and Add offender. Carried out in
  `NibrsFields.tsx` (`NameLink`) and `reportPeople.ts`; the web-incidents spec, "As built: NIBRS victims and offenders
  from the report's people".

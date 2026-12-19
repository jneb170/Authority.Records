# React usability backlog

Owner's usability findings on the React app, kept here so they are not lost between sessions. **Backlog only:** none
is scheduled unless a line says it is queued or being built. Each item names the roadmap PR it fits with, so it can be
folded into that PR's packet when the PR comes up. Sizes and models follow the `next-steps` skill.

Source: the owner's review of master `da1ca47` against the `rms-data-entry` skill (code review and API checks), and a
live demo pass (13 December 2026), with details and screenshots in the owner's "Authority.Records usability review"
document.

## From the code review (13 December, about 21:42 UTC)

Ranked, most important first:

1. Location search misses full addresses ("909 E 14th St" finds nothing; "909 14th" works). Strip direction/street type before searching (reuse matchStreet) in LocationPicker and NewLocationDialog.
2. Name search takes one piece only ("Doyle, Kevin", "Kevin Doyle", "Doile" find nothing). Parse Last, First + year; search aliases and a sounds-like key. BUILT in 1.14 PR 3b, first part (`rulings/1.14.md`, 15 December; the 1.14 spec's "As built: PR 3b, first part"): the Names list, its pickers and the search box share one matcher.
3. Incident has one Occurred on; add occurred from/to and a reported date defaulting to now.
4. One shared date-time field: types 1430/14:30/2:30p, Now button, agency clock (incidents use datetime-local). BUILT (the frontend-shell spec's "As built: `DateTimeField`"): every date-and-time entry in the React app.
5. Unknown/unidentified person from Add person on the incident, with age range and description. BUILT (the web-incidents spec's "As built: unidentified person from Add person").
6. NIBRS victims/offenders: offer the report's own people first ("Add from people"). BUILT (the web-incidents spec's "As built: NIBRS victims and offenders from the report's people"): the victim and offender editors list the report's people above the name search.
7. Warn, don't block, on drafts: citation court on save, arrest type on create; block at issue/finalize. BUILT (usability item 7 PR; `rulings/usability.md`, the web-arrests and web-citations specs' "As built: warn, don't block, on drafts").
8. New citation opens in Modify at Vehicle; reorder record cards to the Texas form.
9. One height parser (510, 5-10, 5'10", 70) for names, arrests, citations. BUILT (the frontend-shell spec's "As built: `HeightField`"): every height entered in the React app.
10. Default plate/licence state to the agency's state; show codes in state lists.
11. Reviewer sees missing items and NIBRS error counts beside Approve/Return. BUILT (the web-incidents spec's "As built: the reviewer's checks beside Approve and Return"): a "Before you decide" region in the incident review slot.
12. "Me" button for the citation officer; arrests have no officer field (API gap).

**Quick wins** (built: inputMode numeric/tel #721, licence upper-cased and NIBRS "Press Modify" hint #723, incident number read only after create (owner ruling 14 Dec, `rulings/web-incidents.md`), "Received by" renamed "How it arrived", Unidentified box first on New name, the create screen's duplicate-call warning under When and where; arrest "Create and start another" keeps the time, place and type, property "Can it be told apart?" answers Yes when a serial or owner-applied number is typed (owner: "Both", 15 Dec); item 1 address search #725 and the case-insensitive licence search #726; the lock holder's name was already shown): inputMode numeric on numeric fields; show lock holder name; move duplicate-call warning under When and where; incident number read-only; NIBRS view-mode hint "Press Modify"; visible Save key and a key for Create and start another on arrest/citation create; arrest start-another keeps time/place/type, list says Arrestee; property "Can it be told apart?" auto Yes with a serial; rename "Received by" to "How it arrived"; Unidentified box first on New name, licence upper-cased.

## From the live demo pass (13 December, about 21:52 UTC), with the conductor's plan

A. Wordy help text → shared (i) popover by the label; examples in placeholders; errors/warnings/officer-safety cautions stay visible; amendment note once in the mode bar.
   PLAN: new InfoTip component (React Aria DialogTrigger/Popover, opens on click/focus/tap, keeps aria-describedby so screen readers still get the text) + per-field triage of ~205 `description=` uses (which are help vs. caution). Not in 1.23. Size M, Opus high (every form; a11y). BUILT (the frontend-shell spec's "As built: `InfoTip`"): the (i) on every field component, the notes sorted on every screen. The amendment note already stood once, in the review slot, so nothing moved for it.
B. Edit vs read mode → (1) sticky mode bar (Viewing + Modify F2 / amber Editing + Save + Release + lock timer): 1.23 PR 6a builds the sticky slot and LockBanner's edit group in it → BUILT in 1.23 PR 6a (#720), with the Viewing state and Modify. (2) plain text in read mode on every record (incident uses read-only inputs): M, BACKLOG, with 1.23 PR 7/8 which restructure the record screens. (3) card actions on an approved report (Add property, property edit, Add citation, Add arrest) without Modify: RULED by the owner (13 December, about 21:54 UTC): keep them outside Modify and label them as linked-record actions; only actions that change the report itself need Modify. Being built (branch `claude/incident-linked-actions-label`).
C. Sidebar (39 entries, none collapsible) → collapsible role-based groups, Reports/Analytics/Public outputs one entry with tabs, one Administration hub page, My shortcuts in the user menu. PLAN: navigation.tsx + new admin hub + tabbed reports page; collides with every React PR's one nav line and 1.23 PR 4 (drawer). Size M-L, Opus high. BACKLOG — after 1.23 PR 4.

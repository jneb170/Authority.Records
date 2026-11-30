# Demo walkthrough audit, write flows (29 November 2026)

Brief H of `Documents/ui-demo-plan-2026-11.md`. No code changed. The first audit
(`Documents/ui-demo-audit-2026-11.md`) walked reading only; this one does things. Method: a fresh local
demo (`scripts/run-local-demo.sh --fresh`, master at `91857232`), driven with Playwright as one "Explore the
live demo" visitor (a Supervisor) in the React app (`/app/`) at 1366×900, plus a phone-width (390×844) pass
over the create forms and the incident page. Each step was timed by eye: no step took longer than about two
seconds, and no screen showed a console error except the 422 a refused submit is expected to log.

Limits, so the owner knows what this is:
- The `design-skills:design-critique` skill is not available in this session; the method is my own.
- Screenshots stay with me; findings are in words.
- At phone width I checked layout (no page-level horizontal scroll, no clipped controls) on the new incident
  form, the incident page and the new arrest form, not every write flow by touch.
- Not walked: Return and Withdraw in the review flow, Void and Close of an incident, an arrest's own Modify and
  close, a second visitor taking a lock, and what Escape or navigating away does to typed text.
- "One press" for the arrest and citation I read as "press Create once (and twice fast)". A double click on
  "Create the arrest" made one arrest, not two.

## What worked, so it is not re-checked

Create an incident with a time, a place and an offense; add a narrative, a property item (by description)
and a person; Save; Submit for review; Approve; Modify on an approved report (asks why, an empty reason is
refused on the field); Save after the change; print the incident (a PDF downloads); export the incident list
(a CSV downloads, with a byte-order mark so Excel opens it); create an arrest with an arrestee, a time, a
linked incident and a charge; open a case from the screening queue, Screen in (a panel opens in place and the
page then says "Screened in"); print the case report; correct an issued citation (a clear warning that the
defendant's copy is not changed, then Continue). Validation uses an error summary with the field's own
message ("Choose the arrestee.") everywhere I provoked it. A lock you already hold shows "You hold this
record's lock from another tab or an earlier visit" with "Resume editing".

## Ranked list

Likelihood = chance a stakeholder hits it while trying the write flows; Look = how bad it looks. Model and
effort follow the `next-steps` skill.

| # | Page | What is wrong | Fix | Size | Model, effort |
|---|---|---|---|---|---|
| 1 | Incident report PDF (Print report) | The PDF has no property section. I put a stolen Dell laptop on the report; the screen lists it, the PDF says nothing about it, while the narrative says "laptop missing". The offense row of the generic "Burglary" charge shows a blank statute and "DPS —". | Add a Property section to the incident report print (item, role, serial, value as recorded). Check the other sections the screen has (people are there) against the print. | M | Opus 5.5 `high` (an output officers hand on; size M) |
| 2 | Incident page, Save | Pressing Save with an "Add person" form open and part filled (I had chosen the role, not yet the person) saves and closes the form with no warning, so typed input is lost silently. The same applies to the other inline "Add …" forms I did not try (property, narrative). | Either keep the Add form open after Save, or ask "Discard the person you were adding?" before saving. Check Release the same way. | S–M | Sonnet 5.5 `medium` |
| 3 | New citation, New incident | Pressing Create on an empty form succeeds. A new citation is created with no defendant, no charge and nothing else ("Citation #10006, No defendant recorded, PENDING"); a new incident makes a blank draft (a row with no description in the list and the CSV). Both use the visitor's create quota, and the new arrest form (which asks for an arrestee first) shows the difference. | Ask a citation for a defendant before Create, as the arrest asks for an arrestee. For the incident, keep the draft but show "No description yet" in the list. | S | Sonnet 5.5 `medium` |
| 4 | Incident page, read mode | "Submit for review" is a live button while the panel above it says "Before you submit this report for review, add: a narrative". Pressing it gives a red "Could not complete the review step. Before you submit this incident, add a narrative." (a 422). | Disable it with the reason when the panel already lists what is missing, or keep it and move the message next to the button. | S | Sonnet 5.5 `medium` |
| 5 | Incident page, Approve | "Approve" opens a form further down the page, and its confirm button is also called "Approve", so two buttons with one name sit on screen. A Supervisor may approve their own report ("Approved (self-approved)", shown plainly). | Name the second button "Confirm approval" and move focus to the form. Whether a demo should let a visitor self-approve is the owner's call; it is a per-agency setting in the product. | S | Sonnet 5.5 `medium` |
| 6 | Charge picker (incident, arrest, citation) | Searching "burglary" lists the generic "Burglary, Felony, degree per statute, NIBRS 220" first, above the statute-specific Texas charges. Choosing it gives a charge with no statute on the report and the print. | Put charges that carry a statute first, and label the generic ones "no statute". | S–M | Opus 5.5 `xhigh` (charge catalog, statute data) |
| 7 | Property, Add property | The "Find the item by" box starts on "Serial or owner-applied number" and asks for four letters or digits. Typing "laptop" answers "No item in the index matches." with no hint to switch to Description. | When a search finds nothing, say which field it searched and offer the other ones. | S | Sonnet 5.5 `medium` |
| 8 | Issued citation, correction | After Save the screen says "Saved." but stays in editing, with the lock still held, unlike the incident where Save releases. "Resume editing" asks the same warning again. The correction asks for no reason, unlike changing an approved incident. | Release the lock on Save as the incident does, or say "still editing" in the saved message. Ask the owner whether a correction needs a reason (an audit question, so it goes in a separate step). | S | Sonnet 5.5 `medium` |
| 9 | Classic incident page, NIBRS section | The agency ORI reads `TX0000000`, a placeholder, on every incident. The robbery `10004` shows "Enter the arrest offense (DE 45) … (FBI error 601)" as plain text with no link to the arrest that must be corrected. The sentence "Arrestees come from the linked arrests and citations: correct them there" does not name where. | Seed a plausible demo ORI; link the error to the arrest. | S | Opus 5.5 `xhigh` (NIBRS data and codes) |
| 10 | Case page, screening | The investigator list in "Screen in" includes "Demo User (Supervisor, 0 open)", the shared sign-in account, beside the real investigators. | Leave the shared demo account out of the assignee list, as the visitor accounts are. | S | Sonnet 5.5 `medium` |

## Walked, no finding

Creating an arrest (double click made one, with the incident linked and the arrestee's details copied), the
arrest page after creating, the case screening panel, the case report print (matches the screen: not
screened, no tasks), the CSV export, and the phone layout of the new incident form, the incident page and
the new arrest form. On the phone the incident page's arrests table scrolls inside its own box rather than
widening the page.

## Top five for the conductor

1. The incident report PDF leaves out the property that is on the report (item 1).
2. Save silently drops a half-filled Add person form (item 2).
3. Create on an empty citation or incident makes a blank record (item 3).
4. "Submit for review" is live when the page says it cannot work (item 4).
5. Approve needs two presses on two buttons with the same name (item 5).

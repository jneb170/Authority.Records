# Demo walkthrough audit (29 November 2026)

Brief A of `Documents/ui-demo-plan-2026-11.md`. No code changed. Method: a fresh local demo
(`scripts/run-local-demo.sh --fresh`, master at `4636c9e3`), driven with Playwright as two
"Explore the live demo" visitors (Supervisors), at 1366×900 and 390×844. For each page I took a
screenshot (home, incident, name, and the classic home and incident in detail; the rest by text and layout checks) and listed every link in `<main>` that leaves `/app/`. No console errors, failed requests or
horizontal scrolling showed up on any page walked, in either layout.

Limits, so the owner knows what this is: the `design-skills:design-critique` skill is not available in this
session, so the method is my own (first-impression walk, then each link followed). I did not walk the
write flows (modify, save, new-record submit), the NIBRS section or the print output, and the phone pass
looked at the pages' layout, not every interaction. Screenshots stay with me; they are described in words.

## Recommended entry point

**Start in the React app, at `/app/`, not at the page the demo button lands on.** The "Explore the live
demo" button lands on the classic home (`/`); the React app is only reached by a small "New interface
(preview)" entry in the classic sidebar. Why React: every record page the stakeholders will open
(incident, arrest, citation, case, name, location, property, protection orders) is cleaner there, has a
working phone layout, and the report-review queue on its home opens React pages. Property and protection
orders exist only there. The classic pages look like a different product (different sidebar, fonts, icons,
a cyan banner, an agency switcher), so any jump between them is noticed.

Two conditions: fix the React home's three "on the classic home page for now" placeholders first (item 1),
and make the demo button land on `/app/` (item 2). Until then, tell the presenter to click the sidebar
entry once and stay there.

**How the jumps feel.** Every jump is a full page load into the classic layout with no way to tell the
destination from the link text alone ("Open in the classic view" is honest; "Relationships" and "Print"
on a name page are not). Back goes back, and the session carries over, so nothing breaks, but the look
changes at once. Keep a stakeholder on a path with none (list: incident, case, property, protection
orders, locations).

## Ranked list

Likelihood = chance a stakeholder hits it in the first fifteen minutes; Look = how bad it looks.
Model and effort follow the `next-steps` skill.

| # | Page | What is wrong | Fix | Size | Model, effort |
|---|---|---|---|---|---|
| 1 | React home (`/app/`) | Three of its five sections say "…is on the classic home page for now. Open the classic home page" (counts, recent activity, activity map). It is the first screen. | The home counts, recent activity and map in React (see "Home" below), or for the showing only, hide the three placeholder sections. | M (full); S (hide) | Opus 5.5 `xhigh` (new read endpoint, audit); Sonnet 5.5 `medium` (hide) |
| 2 | Sign-in | The demo button lands on the classic home; the new interface is a small "New interface (preview)" link. | Land demo visitors on `/app/` (after item 1) and keep "Open the classic view" in the sidebar. Check the sign-in redirect logic; it must not break classic deep links. | S | Sonnet 5.5 `medium` |
| 3 | Name page | "More in the classic view" lists what is missing (aliases, other dates of birth, scars and tattoos, address history, emails, employers, photos, proposed updates). Print, Relationships and Merge are classic links. The most visible gap is photos (Brief C). | Brief C for photos; show Relationships and Print as buttons labelled as classic; the rest stays classic until its module is done. | S (labels) | Sonnet 5.5 `medium` |
| 4 | Home cards, incident page | Home's "New citation" goes to the classic `/citations/create` although `/app/citations/new` exists. The incident page's "Add citation (classic view)" and "Relationships (classic view)" leave React. | Point the home card at the React route; keep the incident-page links, they are labelled. Check why the card was left on classic before changing it. | S | Sonnet 5.5 `medium` |
| 5 | Sidebar | "Possible duplicate names", "Picklist items", "Charges" and "Test data" open the classic layout with no hint. | Mark them with the external-link icon and a "classic" hint, or move them under one "Classic pages" group. | S | Sonnet 5.5 `medium` |
| 6 | Arrest, citation, name, location screens | No Print or Export button where the classic pages have them. | Brief B (already in Phase 1). | M | Sonnet 5.5 `medium` |
| 7 | Arrest and citation screens | "Related records" and "Open in the classic view" leave React for the relationships page. | Labels only until Relationships exists in React. | S | Sonnet 5.5 `medium` |
| 8 | Classic home | "Mapped events 0 past 24 hours" on the shift summary: it reads as an empty system on a page stakeholders may see. | If the classic home stays reachable, seed mapped events within 24 hours (the seed must work on an existing database), or word the tile as 7 days. | S | Sonnet 5.5 `medium` |

Not an item: Users, Roles, Logs and the other Admin pages do not appear in the visitor's sidebar (visitors
are Supervisors, not Admins), and opening one by URL shows a clear "You don't have access" page. A
hand-typed React URL that does not exist (for example `/app/names/by-number/…`) shows "Page not found" in
the new layout, which is acceptable.

## Home: counts, recent activity and the map in React — **yes**

Item 1 ranks it first, because every stakeholder passes through the home page and three placeholder
sections look unfinished. Do it only as a new read endpoint under the rules of the `http-api-conventions`
skill: an audited, permission-checked request (the counts and the "last 20 records" feed show record
identifiers, so they need `AuditSubject` handling; the map shows locations), with the same data the classic
home uses. Two sizes: the full version (Opus 5.5 `xhigh`), or, if the showing is within days, hide the
three sections (Sonnet 5.5 `medium`) and do the full version after.

## Walked, no finding

Incident list, an incident, new incident, a case and the cases list, the locations, property and protection
order lists and records, the review queue on home (a row opens the React incident), and the phone layout of
all of them: no horizontal scroll, no errors, readable at 390 wide.

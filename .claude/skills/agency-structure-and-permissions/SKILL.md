---
name: agency-structure-and-permissions
description: How a police department is organised and how that decides who can see and do what in an RMS - bureaus, divisions, units, shifts, beats and districts, rank and chain of command, personnel assignments with dates, and a permission model built on them (permissions grouped into roles, scoped to own, unit or agency records), record-level restrictions for juvenile, sealed, sensitive and internal cases, separation of duties, emergency access, and auditing of views as well as changes - with an honest account of what Authority.Records enforces today (a fixed permission catalogue, held through flat roles whose permissions each agency can change on a Roles page, checked on every MediatR request and on the pages and links that narrow access) and a migration path. Use this whenever a task adds a page, command, query, export or report and has to answer "who is allowed to do this" or "who can see this record"; when adding or changing a role, an Authorize attribute, RequiresPermission, a nav menu entry or a user admin screen; when work mentions a unit, division, shift, squad, beat, district, supervisor, chain of command, approval routing or reassignment; or when a record should be hidden from part of the agency. Read it before writing any query that lists or searches records, because visibility rules belong in the query, and before inventing a new role name.
---

# Agency structure and permissions

A five-officer department runs on trust: everyone sees everything and the chief approves
reports. A four-hundred-officer department cannot. A patrol officer should not open an
internal affairs case, the juvenile unit's files are separated by law, the evidence
custodian must not be the person who authorises destruction, and a sergeant reviews
their own squad's reports, not the whole city's. Software that only knows "Officer" and
"Supervisor" forces a large agency to choose between over-sharing and working around the
system.

`Documents/personas.md` sets the rule for this project: design to the large agency's
workflow, stay deployable at the small one. For permissions that means a model that can
express a large department's structure and collapses to "everyone in the agency" when no structure is
configured.

## Principles

1. **Check permissions, not role names.** Code asks "may this user approve reports?",
   never "is this user a Supervisor?". Roles are bundles of permissions an agency can
   edit. Every hard-coded role name is a future support call.
2. **A permission has a scope.** Own records, my unit's, my division's, the whole agency.
   "Approve reports for my unit" and "approve reports agency-wide" are the same
   permission at different scopes.
3. **Visibility is enforced where data is read.** A restricted record must be absent
   from lists, search, counts, involvement lists, exports, print and the audit viewer,
   not merely unopenable. Filtering in a Blazor page is not enforcement.
4. **Structure is data with dates.** People transfer. A report written last year belongs
   to the unit the officer was in then. Assignments have start and end dates and history
   is never overwritten.
5. **Default deny for the dangerous, default open for the routine.** Restricting too much
   makes officers stop trusting search; restricting too little leaks a juvenile's name.
   Routine reports are visible agency-wide. Restriction is a deliberate, logged act.
6. **Every exception leaves a trace.** Emergency access, supervisor override of a lock,
   opening a restricted record: allowed for the right people, always with a reason,
   always in the audit trail.

## Which reference to read

| You are working on | Read |
|---|---|
| Divisions, units, shifts, beats, rank, assignments, supervisors, how routing and queues use them | `references/organization-structure.md` |
| Permissions, roles, scopes, record restrictions, separation of duties, emergency access, view auditing, the persona-to-permission matrix | `references/permission-model.md` |
| What the code enforces today, the known gaps, and the steps to move from roles to permissions without breaking the demo | `references/authority-records-today.md` |

Related skills: `ncic-cjis` has the CJIS Security Policy access control and audit
requirements; this skill is how to meet them in this application. `modern-policing-practices`
has the law on juvenile, sealed, expunged and victim-protected records.
`texas-arrest-to-court` has the Texas juvenile record rules. `investigations-case-management`
depends on units and on restricted cases.

## Working method

For any new page, command, query or export:

1. **Name the permission.** Use an existing one from the catalogue in
   `references/permission-model.md` if it fits. If you need a new one, add it to the
   catalogue in the same change.
2. **Decide the scope** it is normally granted at for each persona in
   `Documents/personas.md`.
3. **Guard the request, not the page.** Put the check on the MediatR request so every
   caller is covered. The page attribute and the hidden menu item are conveniences on
   top. See `references/authority-records-today.md` for the mechanism that exists.
4. **Filter the query.** If the feature lists or searches records, apply tenant, scope
   and restriction filters in the query handler. Check counts and aggregates too.
5. **Ask what a restricted record does here.** Hidden entirely, shown as a redacted
   placeholder, or shown? Decide per surface and write the test.
6. **Write the denial test first.** A test that a user without the permission gets
   refused, and that a user in another agency gets nothing, is worth more than the
   happy-path test.
7. **Keep the small agency working.** With no units configured and the default roles,
   the feature must behave sensibly for a department where one person is officer,
   investigator, records clerk and evidence custodian.

## Things not to do

- Do not add a role to solve a single feature's access question. Add a permission.
- Do not reuse `Admin` as "person who can see everything". Administration of users and
  picklists is a different power from access to sensitive records, and CJIS expects them
  separated.
- Do not put authorization only in `[Authorize]` attributes on Razor pages. Blazor Server
  components can send any MediatR request the UI services expose.
- Do not make restriction a client-side concern or a display flag.
- Do not delete or rewrite assignment history when someone transfers.
- Do not let an agency administrator read restricted internal investigations by default,
  and do not let anyone grant themselves a permission without it being logged.

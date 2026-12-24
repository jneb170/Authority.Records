# Permission model

## Contents

- [The shape](#the-shape)
- [Permission catalogue](#permission-catalogue)
- [Scopes](#scopes)
- [Default roles](#default-roles)
- [Record-level restrictions](#record-level-restrictions)
- [Where a restricted record can leak](#where-a-restricted-record-can-leak)
- [Separation of duties](#separation-of-duties)
- [Emergency access and overrides](#emergency-access-and-overrides)
- [Auditing access](#auditing-access)
- [Administration of permissions](#administration-of-permissions)
- [Evaluation order](#evaluation-order)

## The shape

```
User ──has──▶ Role(s) ──contain──▶ Permission @ Scope
User ──has──▶ Assignment(s) ──place them in──▶ Org units      (organization-structure.md)
Record ──has──▶ Owning agency, owning unit, author, optional Restriction
```

A request is allowed when the user holds the permission at a scope that covers the
record, and no restriction on the record excludes them.

Roles are data the agency can edit, seeded with defaults. Permissions are a fixed list
defined in code, because each one corresponds to checks the code performs.

## Permission catalogue

Name permissions `area.action`. A starting list for the modules that exist or are planned;
extend it in the same change that adds a feature.

| Permission | Meaning |
|---|---|
| `incident.read`, `incident.write` | View; create and edit |
| `incident.approve` | Approve or return a submitted report |
| `incident.amend` | Correct a finalised report through an audited amendment |
| `incident.archive`, `incident.delete-draft` | |
| `arrest.read`, `arrest.write`, `arrest.approve` | |
| `citation.read`, `citation.write`, `citation.void` | Voiding an issued citation is a supervisor act with a reason |
| `name.read`, `name.write`, `name.merge` | Merging master records is hard to undo; keep it to records staff |
| `location.read`, `location.write`, `location.merge` | |
| `case.read`, `case.work`, `case.assign`, `case.approve-closure`, `case.file` | See `investigations-case-management` |
| `evidence.read`, `evidence.intake`, `evidence.custody`, `evidence.approve-disposition`, `evidence.hold`, `evidence.audit`, `evidence.manage` | As built by roadmap 1.11 (D23): the custodian (`custody`) requests and carries out a disposition, a second person approves it (`approve-disposition`), and the aggregate refuses an approver who handled the item; custody, approval and holds are restricted access |
| `restricted.juvenile`, `restricted.sensitive`, `restricted.internal` | Access to records carrying that restriction; see below |
| `restricted.nondisclosure` | As built by roadmap 1.20 PR 6a: access to a record under an order of nondisclosure, only in an agency whose `NondisclosureAccess` is `PermissionOnly` |
| `restricted.sealed` | As built by roadmap 1.20 PR 7a: access to a record a court sealed; held by the "Custodian of records" role alone, which no agency can change |
| `record.restrict`, `record.unrestrict` | Apply or lift a restriction |
| `record.seal`, `record.expunge` | Carry out a court order |
| `release.prepare`, `release.approve` | Redact and release to the public |
| `report.run`, `export.bulk` | Statistical reports; bulk data export |
| `state-reporting.submit` | Build and send NIBRS and other state submissions (in Authority.Records, `nibrs.submit`, roadmap 1.15: restricted access, agency-wide only) |
| `lock.override` | Take over another user's record lock |
| `audit.read` | View the audit trail |
| `admin.users`, `admin.roles`, `admin.picklists`, `admin.charges`, `admin.org`, `admin.config` | Agency administration, each separately grantable |
| `emergency.access` | Break-glass; see below |

Guidance:

- Split read from write always. Split approve from write always.
- Do not create per-field permissions. If one field is sensitive (SSN, a victim's
  address), gate it with one named permission (`name.read-identifiers`) and mask it
  otherwise.
- Printing and exporting are reads that leave the system. Gate bulk export separately;
  log single-record prints.

## Scopes

| Scope | Covers |
|---|---|
| `own` | Records the user authored or is assigned to (primary investigator, assisting, task assignee) |
| `unit` | Records owned by the user's assigned units and every unit beneath them |
| `agency` | Every record in the active agency |

- Read permissions for routine records default to `agency`. Police work depends on
  seeing other people's reports.
- Write defaults to `own`; approve to `unit`.
- A user in several agencies (the `UserAgencies` table exists for this) gets their roles
  per agency. A sergeant in one agency is not a sergeant in the other.
- There is deliberately no cross-agency scope. The shared master name and location
  indexes are visible across agencies in a jurisdiction by design; event records are not.

## Default roles

Seeded bundles, editable per agency. They map the personas in `Documents/personas.md`.

| Role | Holds, in summary |
|---|---|
| Officer | Read incidents, arrests, citations, names, locations at agency scope; write own; work own cases |
| Investigator | Officer, plus `case.work` and `case.file` on assigned cases, read cases at agency scope |
| Supervisor | Officer, plus approve at unit scope, `case.assign` and `case.approve-closure` at unit scope, `lock.override`, `citation.void`, `report.run` |
| Records | Read at agency scope, `incident.amend`, `name.merge`, `location.merge`, `state-reporting.submit`, `release.prepare`, `record.seal`, `record.expunge`, `restricted.juvenile` |
| Evidence custodian | `evidence.read`, `evidence.intake`, `evidence.custody`, `evidence.manage`; never `evidence.approve-disposition` (Authority.Records: the `EvidenceTechnician` role) |
| Analyst | Read at agency scope, `report.run`, `export.bulk`; no write |
| Dispatcher | Read names, locations and a summary of events; no narratives; no write |
| Command | Read at agency scope, `report.run`, `audit.read`, `release.approve`, `evidence.approve-disposition`, `evidence.hold`, `evidence.audit` |
| Agency admin | `admin.*`; no `restricted.*`, no `emergency.access` by default |

The existing six role names (`Records` among them) stay valid as seeded roles; see
`authority-records-today.md` for the migration.

## Record-level restrictions

A restriction is a property of a record that removes it from view for everyone who does
not qualify, on top of ordinary permissions.

| Restriction | Applies to | Who may see | How it is applied |
|---|---|---|---|
| Juvenile | Records where a child is a suspect or arrestee, and the child's master record entries arising from them | Holders of `restricted.juvenile`, plus the author and assigned investigator | Automatically, from the person's age at the event and role. Legal basis and the Texas separation rules are in `texas-arrest-to-court` and `modern-policing-practices` |
| Sensitive | Sexual assault, trafficking, cases with protected victims, cases involving officials or employees as victims or witnesses, active covert work | Named users and units on the record's access list, plus holders of `restricted.sensitive` | Manually by the author or a supervisor, or by default from the offense type or the owning unit |
| Internal | Internal affairs and employee investigations | Only the access list. Not agency admins | By the owning unit's default |
| Sealed | A court has ordered the record sealed | The custodian of records alone (`restricted.sealed`): not the author, the investigator, an access list or an administrator | By records staff from the order |
| Expunged | A court has ordered expunction | Nobody; the record and its index entries are removed or de-identified as the order requires | By records staff; see `modern-policing-practices` before designing this, because expunction is destruction, not hiding |

Design rules:

- **Store the restriction on the record** with who applied it, when and why. Lifting it is
  a separate permission and also logged.
- **An access list** (users and units) accompanies Sensitive and Internal. The author and
  the assigned investigator are on it implicitly.
- **Restrictions travel to children and links.** Narratives, supplements, attachments,
  mugshots, case activity, the arrest linked to the incident and the audit entries about
  all of them inherit the strictest restriction of their parent.
- **Victim identity protection is not a record restriction.** A sexual assault victim's
  name is masked (pseudonym) for most readers and on every released copy while the report
  itself stays visible. That is field-level masking driven by victim type; see
  `modern-policing-practices`.
- **Decide the placeholder behaviour per surface.** For Sensitive and Internal, hide
  entirely: even "a restricted record exists for this person" is a disclosure. For
  Juvenile, agencies often want officers to see that a juvenile record exists and who to
  ask; make that an agency setting.

## Where a restricted record can leak

Check every one of these when adding a feature or a restriction:

- List pages and their counts and pagers.
- Global search and type-ahead suggestions.
- A person's, vehicle's or location's involvement list.
- Dashboards, charts, map pins and "recent activity" feeds.
- Read models and projections, including after a rebuild.
- Record numbers in sequence: a gap is acceptable; a clickable neighbour is not.
- Linked records: the arrest shown on an unrestricted incident.
- Print, PDF and export, including bulk export and state submissions (state reporting
  still includes restricted records; that is a system function, not a user read).
- Notifications and emails ("you were assigned case ...").
- The audit viewer: entries about a restricted record are restricted the same way.
- Error messages: "record is restricted" versus "not found". Use "not found" for
  Sensitive and Internal.
- Lock indicators ("locked by Detective Smith").
- Caches keyed without the user or their permissions.
- Logs and domain event payloads.

## Separation of duties

Pairs of powers one person should not exercise on the same record:

| First act | Second act | Why |
|---|---|---|
| Write a report | Approve it | Review means a second person |
| Request case closure | Approve it | Same |
| Take evidence in | Authorise its disposal | Protects the custodian and the evidence |
| Authorise disposal | Carry it out and witness it | Same |
| Prepare a public release | Approve the release | Redaction errors are permanent once released |
| Administer users and roles | Hold restricted-record access | CJIS expects privileged administration separated from ordinary use |
| Grant a permission | Receive it | Nobody edits their own access |

Enforce the "not the same person" rule in the aggregate, comparing the acting user with
the recorded first actor. Provide an agency setting that relaxes report and case
self-approval for very small agencies, off by default, and log each self-approval.

## Emergency access and overrides

Three situations need a controlled exception rather than a refusal:

1. **Lock override.** A record is locked by someone who has gone home. A holder of
   `lock.override` takes the lock, with a reason; the previous holder is notified. The
   domain already has `CanOverrideLocks` on the modification context for this.
2. **Amending closed records.** `CanModifyClosedRecords` exists on the modification
   context. It should be granted from `incident.amend` and its use always produces an
   audit entry with a reason.
3. **Break-glass access to a restricted record.** A homicide detective at 3 a.m. needs a
   sealed juvenile contact and the juvenile sergeant is asleep. A holder of
   `emergency.access` may open it after typing a reason; the access is time-limited
   (minutes, one record), flagged in the audit trail and sent to the restriction's owner
   and a command-level reviewer the next day. Few people hold it. Never for Expunged.

## Auditing access

Change auditing exists in this codebase. Agency-grade access control also needs:

- **View auditing** for restricted records always, and for any record's full view, print
  and export in general. CJIS expects use of access permissions to be logged; see the
  audit section of the `ncic-cjis` skill for the exact events and fields.
- **Search auditing**: who searched for which person or plate. Misuse investigations
  ("an officer looked up their ex-partner") depend on it.
- **Dissemination log**: each time a record leaves the system to an outside party, with
  recipient and purpose.
- **Permission change log**: every role edit, grant and revocation, and every restriction
  applied or lifted.
- An "access history" panel on a record, visible to supervisors, showing who has opened
  it. Its existence deters misuse.

Volume matters: view logs grow far faster than change logs. Keep them in their own table
with a retention setting (CJIS minimum retention is in `ncic-cjis`), not in the domain
event outbox.

## Administration of permissions

- Role editing is `admin.roles`; it is separate from `admin.users`.
- A user cannot change their own roles or restrictions. Enforce in the handler.
- The seeded roles can be edited but not deleted; offer "reset to default".
- Show an effective-permissions view for a user ("what can this person do and why"), and
  a reverse view for a permission ("who can do this"). The annual account review that
  CJIS expects is done from these two screens.
- Role and assignment changes take effect on the user's next request, not their next
  sign-in. In Blazor Server that means the cached permission set on a live circuit must
  be invalidated; the code already revalidates the security stamp periodically, which is
  the hook to use.

## Evaluation order

For any request:

1. Authenticated and active? Otherwise sign in.
2. Tenant and agency: is the record in the user's jurisdiction and active agency? This is
   the existing global query filter. Failing it looks like "not found".
3. Restriction: is there one, and does the user qualify through a permission or the
   access list?
4. Permission and scope: does a role grant the permission at a scope covering the record?
5. Separation of duties: is this user barred as the first actor?
6. Record state: lifecycle and lock rules in the aggregate.

Steps 2 to 4 belong in queries as filters and in commands as checks. Step 5 and 6 belong
in the aggregate. Deny by default at each step.

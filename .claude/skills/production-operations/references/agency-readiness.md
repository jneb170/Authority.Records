# From demo deployment to agency deployment

## Contents

- [How to use this file](#how-to-use-this-file)
- [Deployment shapes](#deployment-shapes)
- [Gap list](#gap-list)
- [SQLite or SQL Server](#sqlite-or-sql-server)
- [Hosting and CJIS](#hosting-and-cjis)
- [Availability targets](#availability-targets)
- [Monitoring to add](#monitoring-to-add)
- [Readiness checklist](#readiness-checklist)

## How to use this file

The "today" column below was checked against the code and deployment files when written.
Re-check before quoting it; several items are one-line changes that may already be done.
The "agency needs" column summarises requirements whose authoritative text is the CJIS
Security Policy digest in the `ncic-cjis` skill
(`.claude/skills/ncic-cjis/references/cjis-security-policy.md`, "Application checklist"
and "Cloud responsibility for a SaaS RMS"). Quote that file, and behind it the policy, for
exact numbers. Texas DPS is the state CJIS Systems Agency and has the final say on what
is acceptable in Texas.

For a portfolio piece the honest position is: the demo is not CJIS compliant and does not
need to be, because it holds only fictional data. The value is in showing that the gaps
are known, ranked and designed for.

## Deployment shapes

| Shape | Fits | Notes |
|---|---|---|
| Single instance, SQLite (today) | Demo; a very small agency with modest uptime needs | Simplest to run and back up. No redundancy: the instance is a single point of failure |
| Single instance, SQL Server on the same or a managed host | Small to mid agency whose city IT already runs SQL Server | Uses the supported `DefaultDatabaseProvider=SqlServer` path; familiar backup tooling |
| Agency-hosted on city infrastructure | Agencies that will not put CJI in a vendor cloud | The container image and compose file run anywhere Docker does; city IT owns network, backup and patching |
| Multi-instance behind a load balancer | Large agency (hundreds of sworn) | Not supported by the current topology. Needs SQL Server, shared file storage for mugshots, a shared Data Protection key store, sticky sessions for Blazor Server circuits (the deployment guide lists these) |

One agency per deployment is the simplest answer to isolation and to "where is our data".
The app is multi-tenant by jurisdiction and agency, which suits a county consortium
sharing one system, but a shared SaaS instance across unrelated agencies raises the
isolation and key-management questions in the CJIS cloud matrix. Do not promise it
casually.

## Gap list

Ordered roughly by how early an agency evaluation would stop on them.

### Authentication and sessions

| Today | Agency needs |
|---|---|
| Done: authenticator-app (TOTP) MFA with recovery codes (`Pages/Account/Mfa`, `LoginMfa`). `Authentication:RequireMfa` (default true) confines a session without a second factor to enrollment (`MfaEnforcementMiddleware`); demo accounts are exempt. Admins reset a lost authenticator in Admin, Users. No phishing-resistant factor (FIDO2/WebAuthn, PIV) yet | MFA for every account (IA-2(1), IA-2(2)); PIV acceptance (IA-2(12)) only where the CSA asks |
| Done: five consecutive failed password or code attempts lock the account until an admin unlocks it in Admin, Users (`Authentication:MaxFailedAccessAttempts`, `Authentication:LockoutMinutes`, 0 = admin release). The shared public demo account has lockout off | Lockout after consecutive failures, administrator release (AC-7) |
| Minimum length 8, digit required (`AddRecordsIdentity`); no check against breached-password lists | Banned-password check on set and change |
| Cookie expires after 8 hours, sliding. No idle timeout shorter than that; no forced re-authentication | Idle re-authentication and an absolute session limit enforced server-side |
| No system-use notification before sign-in | A logon banner the user acknowledges |
| No single sign-on | Larger agencies expect city SSO (OpenID Connect or SAML), which can also carry MFA |

SSO is the efficient route for a large agency: delegating authentication to the city's
identity provider satisfies MFA, lockout, password rules and account lifecycle in one
integration, leaving the app to enforce session limits and authorization. Keep local
accounts for small agencies and add MFA to them (authenticator app first).

### Authorization and audit

Covered by `agency-structure-and-permissions`
(`references/authority-records-today.md`). In short: every command and query carries
`[RequiresPermission(...)]`, which `AuthorizationBehavior` enforces first in the MediatR
pipeline (issue #125, roadmap 1.3), and `CommandAuthorizationCoverageTests` fails when a new request
lacks it. Permissions are a fixed catalogue (`Permissions`); each agency can change which permissions
its roles hold (Administration > Roles), but cannot yet create its own roles, and there is no scope
by unit or owner, and no record-level restrictions for juvenile, sealed or sensitive records, so
every agency user can read every record in the agency.
The audit trail records changes and, since roadmap 1.4 PR 3, every request: views,
searches with their redacted criteria, lists, prints, exports and every refused or failed
attempt, with the source, client address and session, and since PR 4a every sign-in, refused
attempt, second step, sign-out and revoked session. Account changes are not recorded yet.

Additional operations-side audit gaps:

- Account changes (users, roles, memberships) are not written to the audit trail yet (1.4 PR 4b).
- The web sign-in pages have no rate limit (the API's sign-in has one), so a flood of attempts writes one audit row each (roadmap 1.5).
- Audit rows live in the same database file as the data they describe, with no
  tamper-evidence and no alert if audit writing fails.
- No stated audit retention. Do not let outbox or log cleanup jobs touch audit tables.

### Data protection

| Today | Agency needs |
|---|---|
| TLS terminated by Caddy with Let's Encrypt certificates | Encryption in transit with validated cryptography; confirm what the proxy's TLS library and configuration provide. The app to proxy hop is plain HTTP on the Docker network on one host, which is acceptable only while both stay on that host |
| SQLite files, mugshots and backups are not encrypted by the application. Disk-level encryption is whatever the hosting provider applies | Encryption at rest for data and backups outside a physically secure location, with attention to who controls the keys |
| Data Protection keys stored unencrypted on a volume (the guide says so) | Keys protected at rest (a certificate or a key vault), since they sign authentication cookies |
| Sensitive identifiers stored in clear in the database; SSNs were scrubbed from event payloads once | Field-level protection for SSN and similar, and masking in the UI by permission |
| Demo data is fictional and seeded; a test-data generator exists and is refused outside demo mode | Keep it that way: no real data in non-production environments |

### Backup and recovery

| Today | Agency needs |
|---|---|
| Daily crash-consistent instance snapshots, seven kept, same account and region | Backups at an interval matching how much work the agency can afford to re-enter, typically hours or less |
| No off-host, off-account copy | A separated alternate storage site |
| No documented restore test | Tested restores, with records |
| No stated recovery time or recovery point | Written targets the agency agrees to |
| Retention is seven days | Retention that matches the agency's records schedule and litigation holds |

### Operations

| Today | Agency needs |
|---|---|
| `/health` checks that both databases answer and reports the commit; a failed deploy rolls back by itself, restoring a pre-deploy database snapshot | A health endpoint that also checks background processors, for monitoring and for a load balancer; migrations that let the previous image run, so a rollback loses no records |
| An hourly visitor check in GitHub Actions emails the owner on failure; an external uptime monitor on `/health` is a manual setup step | Alerts to a person on downtime, error rate, disk, backup failure, audit failure |
| Container logs capped at 50 MB per container on the host | Central log retention, searchable, kept as long as policy requires |
| Deploy on every merge to `master`, restarting the app | A staging environment, scheduled releases, release notes, and a way to warn connected users before a restart |
| SSH port open to the internet with key-only access (GitHub runners have no fixed addresses) | Restricted administrative access; a self-hosted runner or a pull-based deploy |
| Vulnerability handling: NuGet audit fails the build on high and critical advisories; Dependabot is configured | Also scheduled scanning of the image and host with remediation deadlines, and evidence kept |
| One person operates it | Named on-call, a support process, and background-screened staff for anyone who can reach CJI |

### Procedural, not software

Things no code change provides, which an agency will ask a vendor for: a signed CJIS
Security Addendum, fingerprint-based background checks and security awareness training
for everyone with access to the system, a written incident response plan, a system
security plan, and willingness to be audited. A solo developer can meet these, but they
are commitments, not features. Say so plainly rather than implying the software covers
them.

## SQLite or SQL Server

| Consideration | SQLite | SQL Server |
|---|---|---|
| Operations | A file; backup is a file copy done correctly | A server; needs administration, which city IT usually already has |
| Concurrency | One writer at a time. Fine for tens of concurrent users doing short transactions; long writes (bulk import, large rebuilds, table-rebuilding migrations) block everyone | Row-level locking, many concurrent writers |
| Scale-out | Single node only | Enables multiple app instances |
| High availability | None beyond restoring a backup | Availability groups, managed failover |
| Encryption at rest | Not built in to the default build | Transparent data encryption on supporting editions and managed services |
| Point-in-time recovery | Not without extra tooling | Native with log backups |
| Reporting access | Analysts cannot easily connect BI tools to a file inside a container | Read replicas and familiar tooling |
| Migrations in this repo | Applied at startup | Applied by an operator with `scripts/update-db.ps1`; startup refuses pending migrations |
| Test coverage in this repo | Integration tests run on in-memory SQLite | Not exercised by CI; treat as supported but less proven |

Guidance:

- Stay on SQLite for the demo and for a single small agency that accepts restore-from-backup
  as its recovery plan.
- Move to SQL Server when any of these is true: more than one app instance is needed, the
  agency requires point-in-time recovery or database-level encryption, bulk jobs start
  producing lock errors, or city IT mandates it.
- Before recommending SQL Server to anyone, run the full integration suite against a real
  SQL Server and bring the SQL Server migration set up to date; the SQLite path is the one
  exercised daily.
- Moving existing data between providers: `tools/Authority.Records.DataMigration` copies
  SQL Server to SQLite through the EF model. The reverse direction is not written; the
  same approach (read with one provider, write with the other, ids preserved) applies.
- Provider differences that have bitten this project already: default-value generation for
  record numbers, `rowversion` concurrency tokens, date and time storage, and case
  sensitivity of text comparison. Search behaviour on names must be tested on both.

## Hosting and CJIS

What can be said with confidence, from the policy digest:

- CJI must stay in facilities in the United States (or the other locations the policy
  lists), encrypted in transit and at rest when outside a physically secure location.
- Responsibility is shared between agency and provider, and the agency remains
  accountable. The RMS vendor and its hosting provider together are the "service
  provider".
- Vendor personnel with unescorted or logical access to unencrypted CJI need
  fingerprint-based checks, and the agency needs the Security Addendum signed.
- Key management is expected to be under the agency's control.

What must not be asserted from memory:

- That a particular cloud product (Lightsail, a specific region, a government region) is
  or is not acceptable. There is no FBI certification of cloud services. Providers publish
  CJIS guidance and offer agreements; whether a given service and configuration is
  acceptable is decided by the agency and the state CSA. Check the provider's current CJIS
  documentation and ask Texas DPS.
- That a hosting choice makes the application compliant. Most controls in the SaaS column
  are the application's and the vendor's to implement.

Practical consequence for architecture: keep the app portable (it is: one container, a
database, three directories), keep cloud-specific services optional, and document how to
run it on city-owned infrastructure. That is the easiest hosting answer an agency can
approve.

## Availability targets

Agree numbers with the agency before designing for them. Reasonable starting points for a
small agency:

- Recovery point: no more than an hour of entered work lost.
- Recovery time: restored within a few hours, with a paper fallback meanwhile.
- Planned maintenance: announced, at the quietest hour, minutes not hours.

Blazor Server specifics: every app restart drops every circuit and discards unsaved
component state. Until there is draft autosave, a restart during a shift costs officers
their in-progress narrative. Autosave of drafts is therefore an availability feature, not
only a convenience.

## Monitoring to add

Smallest useful set, in order:

1. A health endpoint: database reachable (done: `/health`), migrations applied, outbox
   backlog below a threshold, last audit write succeeded.
2. An external check of that endpoint every minute, alerting a person.
3. Disk space and memory alerts on the host.
4. Backup success and age alert (the absence of a recent backup must page someone).
5. Error-rate alert from application logs, shipped off the host.
6. Certificate expiry check, as a backstop to Caddy's automatic renewal.
7. Dead-letter and outbox backlog on an admin page, so stale read models have a visible
   cause.

## Readiness checklist

Before real records go in:

- [ ] MFA or SSO, lockout, idle and absolute session limits, logon banner.
- [ ] Server-side permission checks on every command and query, beyond today's coarse
      role-group check; restrictions for juvenile records.
- [ ] Audit of sign-ins, views, searches and exports; audit retention set; audit failure
      alert.
- [ ] Encryption at rest for databases, uploads, keys and backups, with key custody
      agreed.
- [ ] Backups off-host and off-account on an agreed interval; restore drill done and
      recorded.
- [ ] Health endpoint, uptime monitor, alerts with a named recipient.
- [ ] Logs shipped and retained.
- [ ] Staging environment; release procedure with user notice; rollback rehearsed.
- [ ] Administrative access restricted and logged.
- [ ] Vulnerability scanning of image and host on a schedule.
- [ ] Data import rehearsed twice with counts reconciled (`legacy-data-import.md`).
- [ ] The procedural items: Security Addendum, background checks, training, incident
      response plan, security plan.
- [ ] The state CSA's or agency security officer's review of the hosting arrangement.

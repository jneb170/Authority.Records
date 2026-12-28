# From demo deployment to agency deployment

## Contents

- [How to use this file](#how-to-use-this-file)
- [Deployment shapes](#deployment-shapes)
- [Gap list](#gap-list)
- [The database](#the-database)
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

The honest position for the demo is: it is not CJIS compliant and does not need to be,
because it holds only fictional data. What matters is that the gaps are known, ranked and
designed for.

## Deployment shapes

| Shape | Fits | Notes |
|---|---|---|
| Single instance, PostgreSQL in a container beside the app (today) | Demo; a very small agency with modest uptime needs | Simplest to run and back up. No redundancy: the instance is a single point of failure |
| Single instance, PostgreSQL on a managed service or a host of its own | Small to mid agency | The same image, with the two connection strings pointing at that server; managed backups and point-in-time recovery |
| Agency-hosted on city infrastructure | Agencies that will not put CJI in a vendor cloud | The container image and compose file run anywhere Docker does; city IT owns network, backup and patching |
| Multi-instance behind a load balancer | Large agency (hundreds of sworn) | Not supported by the current topology. Needs PostgreSQL outside the app's host, shared file storage for mugshots and attachments, a shared Data Protection key store, sticky sessions for Blazor Server circuits (the deployment guide lists these) |

One agency per deployment is the simplest answer to isolation and to "where is our data".
The app is multi-tenant by jurisdiction and agency, which suits a county consortium
sharing one system, but a shared SaaS instance across unrelated agencies raises the
isolation and key-management questions in the CJIS cloud matrix. Do not promise it
casually.

## Gap list

Ordered roughly by how early an agency evaluation would stop on them. The same gaps control by control, each with
the pull request, owner action or agency duty that closes it, are in `Documents/specs/1.6-production-readiness.md`
("The gap, control by control" and "Owner checklist: what no software provides"); where that table and this list
disagree, check the code and correct both.

### Authentication and sessions

| Today | Agency needs |
|---|---|
| Done: authenticator-app (TOTP) MFA with recovery codes (`Pages/Account/Mfa`, `LoginMfa`), each code accepted once (1.5 PR 5a). `Authentication:RequireMfa` (default true) confines a session without a second factor to enrollment (`MfaEnforcementMiddleware`); false holds only for a browser on the server itself, and demo accounts are exempt only while the demo is on (roadmap 1.5 PR 7a). Admins reset a lost authenticator in Admin, Users. No phishing-resistant factor (FIDO2/WebAuthn, PIV) yet | MFA for every account (IA-2(1), IA-2(2)); PIV acceptance (IA-2(12)) only where the CSA asks |
| Done: five consecutive failed password or code attempts lock the account until an admin unlocks it in Admin, Users, or a Super user unlocks an administrator nobody else can (`Authentication:MaxFailedAccessAttempts`, `Authentication:LockoutMinutes`, 0 = admin release; looser values are ignored outside Development, roadmap 1.5 PR 7a). Before it, wrong tries from one address are limited (10 a minute for one account, 60 in all; a right password or code never counts), and wrong ones sent at the same moment all count toward the five. The shared public demo account has lockout off | Lockout after consecutive failures, administrator release (AC-7) |
| Done (roadmap 1.5 PR 6a): no composition rules; at least the primary agency's `PasswordMinimumLength` (8 to 64, default 12), at most 256 characters; refused, with the reason, when on the bundled banned list (refreshed quarterly, runbook) or containing the account's name, user name, e-mail name, agency name or code; the Pwned Passwords range check optional (`Authentication:PasswordRangeCheck`, off by default); compared with the list again at a sign-in after a refresh or 90 days, and changed at least once a year (`PasswordMaxAgeDays`), each asked for before anything else (PR 6b) | Banned-password check on set and change (IA-5(1)(a)) |
| Partly done (roadmap 1.5 PR 2): the session is a server-side row (`UserSessions`) that sign-out, revocation, replacement and the absolute limit end, so a copied cookie stops working; the limit is the agency's `SessionAbsoluteLimitHours` (default and maximum 12). PR 3a adds the idle lock (`SessionIdleLockMinutes`, default 30; unlock by password, and the second factor from 30 minutes), stops the cookie sliding (a 12-hour ticket, a backstop) and SC-10's hour for a circuit; PR 3b the React shell's lock screen over the whole page and the warnings before the lock and the end (a classic page leaves for `/account/unlock`); PR 7b asks for the password again before an administrator's change (`PrivilegedReauthenticationMinutes`, default 15), and so, since #1028, does replacing one's own authenticator app or recovery codes | Idle re-authentication and an absolute session limit enforced server-side |
| Done (roadmap 1.5 PR 4): the four statements of AC-8 before every sign-in, on the sign-in page, the React screen and the API, with the installation's own paragraph (`Authentication:LogonNotice:Text`); selecting the button acknowledges it, or a tick where `Authentication:LogonNotice:Acknowledgement` is `Checkbox`; the sign-in's audit row names which text was acknowledged | A logon banner the user acknowledges (AC-8); the agency asks its CJIS Systems Agency whether it wants wording of its own or a separate tick |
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
lacks it (a person's own theme, density, shortcuts, starting screen and lists, on its closed list, ask only for a signed-in user). Permissions are a fixed catalogue (`Permissions`); each agency can change which permissions
its roles hold (Administration > Roles) and limit a module or a permission to a user's own or unit's
records. Juvenile, sensitive and internal records are hidden from those who do not qualify (1.3 PR 4b
and 4c, `Documents/architecture/record-restrictions.md`). Still to come: giving someone a role the
agency made itself (1.3R PR 5b) and sealed records (roadmap 1.20).
The audit trail records changes and, since roadmap 1.4 PR 3, every request: views,
searches with their redacted criteria, lists, prints, exports and every refused or failed
attempt, with the source, client address and session, and since PR 4a every sign-in, refused
attempt, second step, sign-out and revoked session. Since PR 4b account changes (users, roles,
memberships, agencies, jurisdictions) and every administration call are recorded, and since PR 4c
a page or endpoint refused by its permission policy before any request runs.

Additional operations-side audit gaps:

- Audit rows live in the records database beside the data they describe. Since roadmap 1.4 each row carries a
  MAC and a hash chain whose heads are in the accounts database, a verifier runs, and a failed write or a broken
  chain opens an alert shown to `audit.read` holders and posted to `Audit:AlertWebhookUrl` when the host sets one.
  Still open: the keys sit on the same host as the databases, the application's database role can delete rows, and
  no alert reaches a person outside the application (roadmap 1.6I and 1.6).
- Audit retention is the agency's setting with a floor of 365 days (`AuditAccessRetentionDays`, 1.4). Do not let
  outbox or log cleanup jobs touch audit tables.

### Data protection

| Today | Agency needs |
|---|---|
| TLS terminated by Caddy with Let's Encrypt certificates | Encryption in transit with validated cryptography; confirm what the proxy's TLS library and configuration provide. The app to proxy hop is plain HTTP on the Docker network on one host, which is acceptable only while both stay on that host |
| The PostgreSQL data, mugshots, attachments and backups are not encrypted by the application. Disk-level encryption is whatever the hosting provider applies | Encryption at rest for data and backups outside a physically secure location, with attention to who controls the keys |
| Data Protection keys stored unencrypted on a volume (the guide says so) | Keys protected at rest (a certificate or a key vault), since they sign authentication cookies |
| Sensitive identifiers stored in clear in the database; SSNs were scrubbed from event payloads once | Field-level protection for SSN and similar, and masking in the UI by permission |
| Demo data is fictional and seeded (the test-data generator page is gone, classic retirement A3) | Keep it that way: no real data in non-production environments |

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
| A nightly visitor check in GitHub Actions (after the reset, and after every deploy) emails the owner on failure; an external uptime monitor on `/health` is a manual setup step | Alerts to a person on downtime, error rate, disk, backup failure, audit failure |
| Container logs capped at 50 MB per container on the host | Central log retention, searchable, kept as long as policy requires |
| A nightly deploy of `master` when it moved (or one started by hand), restarting the app | A staging environment, scheduled releases, release notes, and a way to warn connected users before a restart |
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

## The database

PostgreSQL is the only database since roadmap 1.6D's cutover (PR 6). The demo, development and
every deployment run on it; the migrations are one PostgreSQL set per context and apply at
startup; CI runs the PostgreSQL tests on a real server. SQLite is the tests' in-memory database
only. SQL Server is refused at startup with a message naming 1.6D, and its code was deleted (1.6D PR 7). `postgresql.md` has what
differs from the old providers and what the SQLite tests hide.

What that means for an agency:

- **Concurrency and scale-out.** Row-level locking and many concurrent writers. More than one app
  instance still needs shared files and keys (see "Deployment shapes").
- **Recovery.** Today: the daily instance snapshot, and the copies `deploy.sh` keeps inside the cluster
  before a deploy or a reset. The runbook's `pg_dump` backup is written and not yet exercised.
  Point-in-time recovery needs
  WAL archiving or a managed service, which the demo does not have.
- **Encryption at rest.** Not built in: the disk's, or a managed service's.
- **Reporting access.** Analysts can be given a read-only role or a replica, never the app's role.
- **Legacy data.** Roadmap 3.2 covers importing an agency's old records. (The old
  `tools/Authority.Records.DataMigration`, which copied SQL Server to SQLite, was deleted by 1.6D PR 7.)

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

The status of each CJIS control, with who answers for it, its evidence and what closes it, is the control matrix,
`Documents/cjis-evidence/controls.yml` (`README.md` beside it explains the fields; `scripts/check-cjis-evidence.py`
checks it). This list is the short form. Take a status from the matrix, not from here.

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

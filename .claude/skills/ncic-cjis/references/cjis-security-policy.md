# CJIS Security Policy v6.1: digest for RMS engineering

This is a working digest of the FBI "Requirements Companion Document to the FBI CJIS
Security Policy Version 6.1", dated 06/25/2026 and prepared by the FBI CJIS Information
Security Officer. The companion lists every "shall" statement of the policy (the source
abbreviates the policy as CJISSECPOL) with its priority, audit status and cloud
responsibility. The full policy text and the agency's CJIS Systems Agency (CSA) are the
authority: use this file to find the control and its parameters, then confirm the wording
there before committing a design.

## Contents

- [How to read the companion document](#how-to-read-the-companion-document)
- [Policy areas at a glance](#policy-areas-at-a-glance)
- [Roles and scope (Sections 1 to 4)](#roles-and-scope-sections-1-to-4)
- [Information exchange agreements (5.1)](#information-exchange-agreements-51)
- [Access control (AC)](#access-control-ac)
- [Awareness and training (AT)](#awareness-and-training-at)
- [Audit and accountability (AU)](#audit-and-accountability-au)
- [Assessment, authorization, and monitoring (CA)](#assessment-authorization-and-monitoring-ca)
- [Configuration management (CM)](#configuration-management-cm)
- [Contingency planning (CP)](#contingency-planning-cp)
- [Identification and authentication (IA)](#identification-and-authentication-ia)
  - [Identification, MFA and identifiers](#identification-mfa-and-identifiers)
  - [Authenticator management and AAL2](#authenticator-management-and-aal2)
  - [Passwords (memorized secrets)](#passwords-memorized-secrets)
  - [Other authenticator types](#other-authenticator-types)
  - [Session management](#session-management)
  - [Identity proofing and assurance levels](#identity-proofing-and-assurance-levels)
- [Incident response (IR)](#incident-response-ir)
- [Maintenance (MA)](#maintenance-ma)
- [Media protection (MP)](#media-protection-mp)
- [Physical and environmental protection (PE)](#physical-and-environmental-protection-pe)
- [Planning (PL)](#planning-pl)
- [Personnel security (PS)](#personnel-security-ps)
- [Risk assessment (RA)](#risk-assessment-ra)
- [System and services acquisition (SA)](#system-and-services-acquisition-sa)
- [Systems and communications protection (SC)](#systems-and-communications-protection-sc)
- [System and information integrity (SI)](#system-and-information-integrity-si)
- [Supply chain risk management (SR)](#supply-chain-risk-management-sr)
- [Mobile devices (5.20)](#mobile-devices-520)
- [Cloud responsibility for a SaaS RMS](#cloud-responsibility-for-a-saas-rms)
- [What changed in v6.1](#what-changed-in-v61)
- [Application checklist](#application-checklist)
- [Caveats](#caveats)

## How to read the companion document

Each row of the companion has: the Ver 6.0 location, the Ver 6.1 location (a control ID
such as `AC-7` or a section number such as `5.1.2`), a title, the shall statement, an
"Audit / Sanction Date", a "Priority", and three cloud columns (IaaS, PaaS, SaaS).

**ID notation in this digest.** The companion prints some enhancement IDs with a space
(`IA-5 (1)`, `AU-3 (1)`, `SC-7 (4)`) and others without (`AC-2(1)`, `CM-8(3)`). This digest
writes all of them without the space. Sub-items are cited the way the source cites them,
for example `IA-5 j (10)` or `IA-5(1)(a)(5)`. Where one control mixes statuses, the cell
says which lettered item has which status.

**Audit / Sanction Date** ("Audit status" in the tables below). The source says this column
"indicates the date when modernized security controls will become sanctionable for audit".

| Value | What the source says |
|---|---|
| Existing | Requirements and modernized controls already in CJISSECPOL version 5.9 (shown in green). Auditable and sanctionable now: the source reserves "not yet sanctionable" for Zero-cycle rows |
| Zero-cycle | "New requirements modernized after that version are not yet sanctionable" (shown in yellow). "The 'Zero-cycle' began for all agencies on October 1, 2024." The source states no end date for the zero cycle |
| 10/1/2024 or 12/27/2024 | A Priority 1 control, marked with the publication date of the policy version in which it first appeared, and sanctionable from that date. 12/27/2024 is printed only on CA-7, CA-7(1) and CA-7(4) |

**Priority.** A column added under the "CJISSECPOL Security Control Priority and
Implementation Deadlines" topic paper (endorsed by the Fall 2023 APB).

| Priority | What the source says | Audit status values it appears with |
|---|---|---|
| P1 | "Priority 1 [P1] controls are immediately sanctionable upon publication of CJISSECPOL they first appear in" | Existing, 10/1/2024, 12/27/2024 (never Zero-cycle) |
| P2 | "the approved assigned priority for each control"; no further definition in the companion text | Existing or Zero-cycle |
| P3 | Same as P2: not defined further | Existing or Zero-cycle |
| P4 | Same as P2: not defined further | Existing or Zero-cycle |
| Existing | Rows from the parts of the policy that are not control families (Sections 1 to 4, 5.1, IA-0, 5.20) print the word "Existing" in the Priority column instead of a P value | Existing |

<!-- VERIFY: the companion text defines only P1 and gives no end date for the zero cycle. The meaning of P2 to P4 and the dates on which Zero-cycle controls become sanctionable must be taken from the policy PDF, the APB topic paper or the CSA. -->

Practical reading: a row marked Existing or carrying a date can be cited in an audit
finding today. A Zero-cycle row is a published requirement the source calls "not yet
sanctionable". Build to all of them; use the status to order the work.

**Cloud matrix.** Three columns (IaaS, PaaS, SaaS) say who "has the technical capability to
perform the actions necessary to ensure a particular requirement is being met" for each
cloud service model the agency buys.

| Value | Colour in source | Meaning |
|---|---|---|
| CJIS/CSO | Dark gray | The FBI CJIS Division ("CJIS") or the CJIS Systems Officer |
| Agency | Dark green | The agency |
| Service Provider | Dark blue | The cloud service provider |
| Both | Orange | Both the agency and the service provider |
| TBD | Aqua | "Some modernized controls have not been assigned cloud matrix values" |

Accountability does not move with the matrix: "NOTE: The Agency is always ultimately
accountable to ensure Policy compliance." In this text extraction no control row actually
carries TBD (the word appears only in the legend); a few heading and explanatory rows have
blank cells. Each section below starts with a "Cloud matrix" line in the order
IaaS / PaaS / SaaS.

## Policy areas at a glance

The companion numbers only the two areas that are not control families (Section 5-1 and
Section 5-20). The eighteen control families are printed by name and prefix, in
alphabetical order of prefix, with no section number, so none is given here.

| Order | Number printed | Policy area as printed | Prefix | Governs |
|---|---|---|---|---|
| 0 | Sections 1 - 4 | Introduction, Approach, Roles & Responsibilities, and CJI/PII | none | Relationship to local policy, CSA, CSO, ISO, agency coordinator and security officer roles, handling of PII extracted from CJI |
| 1 | Section 5-1 (rows 5.1 to 5.1.2.1), "Policy Area 1" | Information Exchange Agreements | none | Formal agreements before CJI is exchanged; monitoring and change control of service providers |
| 2 | none | Access Control | AC | Accounts, authorization, least privilege, logon attempts, banners, device lock, remote, wireless and mobile access, sharing, public content |
| 3 | none | Awareness and Training | AT | Security literacy and role-based training, training records |
| 4 | none | Audit and Accountability | AU | Events logged, record content, time stamps, review, protection, retention |
| 5 | none | Assessment, Authorization, and Monitoring | CA | Control assessments, user agreements, secondary dissemination, plan of action, authorization, continuous monitoring |
| 6 | none | Configuration Management | CM | Baselines, change control, settings, least functionality, inventory, software rules, location of CJI |
| 7 | none | Contingency Planning | CP | Contingency plan, training and testing, alternate sites, backup, recovery |
| 8 | none | Identification and Authentication | IA | ORI use, unique identification, MFA, authenticators, passwords, sessions, re-authentication, identity proofing |
| 9 | none (cross-referenced once as "Section 5.3 Incident Response") | Incident Response | IR | Training, testing, handling, monitoring, reporting, response plan |
| 10 | none | Maintenance | MA | Controlled and nonlocal maintenance, tools, personnel |
| 11 | none | Media Protection | MP | Access, marking, storage, transport, sanitization and use of digital and non-digital media |
| 12 | none | Physical and Environmental Protection | PE | Facility access, visitors, monitoring, power, fire, HVAC, alternate work sites |
| 13 | none | Planning | PL | Security and privacy plans, rules of behavior, architecture, baselines |
| 14 | none | Personnel Security | PS | Fingerprint-based screening, termination, transfer, access agreements, external personnel, sanctions |
| 15 | none | Risk Assessment | RA | Categorization, risk assessment, vulnerability scanning and remediation |
| 16 | none | System and Services Acquisition | SA | Life cycle, acquisition contracts, documentation, external services (MCA, Security Addendum, outsourcing standards), developer duties, unsupported components |
| 17 | none | Systems and Communications Protection | SC | Boundary protection, encryption in transit and at rest, key management, sessions, DNS, cloud data location |
| 18 | none | System and Information Integrity | SI | Patching, malicious code, monitoring, alerts, integrity checks, input validation, error handling, retention, memory protection |
| 19 | none | Supply Chain Risk Management | SR | Supply chain plan, suppliers, notification, tamper inspection, disposal |
| 20 | Section 5-20 (rows 5.20 to 5.20.7.3) | Mobile Devices | none | Wireless protocols, cellular, Bluetooth, hotspots, MDM, device authentication |

## Roles and scope (Sections 1 to 4)

Cloud matrix: CJIS/CSO in all models for the CSA, CSO, CSA ISO, FBI CJIS ISO and Compact
Officer duties; Agency in all models for 1.3, 3.2.6, 3.2.7, 3.2.9 and 4.3.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| 1.3 | The CJIS Security Policy "shall always be the minimum standard"; local policy may augment or increase the standards but shall not detract from them. The agency develops, disseminates and maintains documented procedures | Existing | Existing |
| 3.2.2 | The CSO role "shall not be outsourced". The CSO sets standards for selection, supervision and separation of personnel with access to CJI, ensures a Terminal Agency Coordinator (TAC) in each agency with device access, ensures each agency with CJI access designates Organizational Personnel with Security Responsibilities, and approves access to FBI CJIS systems | Existing | Existing |
| 3.2.6, 3.2.7 | A Contracting Agency (CA) that enters an agreement with a private contractor subject to the CJIS Security Addendum or an Outsourcing Standard "shall appoint an Agency Coordinator". The Agency Coordinator keeps up-to-date records of the Contractor's employees who access the system (name, date of birth, social security number, date fingerprint card(s) submitted, date security clearance issued, date initially trained, tested, certified or recertified); schedules new operators for the certification exam within six (6) months of assignment and biennial re-certification testing within thirty (30) days prior to expiration; does not permit an untrained, untested or non-certified Contractor employee to access CJI; provides completed applicant fingerprint cards on each Contractor employee who accesses the system for criminal background investigation before access | Existing | Existing |
| 3.2.9 | Organizational Personnel with Security Responsibilities (LASO, ARSO, Security Point of Contact): identify who uses the CSA approved hardware, software and firmware and ensure no unauthorized access; document how equipment is connected to the state system; ensure personnel screening procedures are followed; ensure approved security measures are in place and working; ensure the CSA ISO is promptly informed of security incidents | Existing | Existing |
| 4.3 | PII is extracted from CJI "for the purpose of official business only"; agencies develop policies, based on state and local privacy rules, for handling PII extracted from CJI | Existing | Existing |

## Information exchange agreements (5.1)

Cloud matrix: Agency / Agency / Agency for every row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| 5.1, 5.1.1 | Information shared through communication mediums is protected with appropriate security safeguards. "Before exchanging CJI, agencies shall put formal agreements in place that specify security controls." Agreements for CJI sent to or received from FBI CJIS specify the controls and conditions of the policy and are supported by documentation committing both parties | Existing | Existing |
| 5.1.2 | The services, reports and records provided by a service provider are regularly monitored and reviewed, as specified in inter-agency agreements, MCAs and contracts with private contractors. The CJA, authorized agency or FBI maintains "sufficient overall control and visibility into all security aspects", including identification of vulnerabilities and incident reporting and response. The provider's incident reporting and response process conforms to the policy | Existing | Existing |
| 5.1.2.1 | Any changes to services provided by a service provider are managed by the CJA, authorized agency or FBI, with a risk evaluation based on the criticality of the data, the system and the impact of the change | Existing | Existing |

The agreement types themselves are in other families: user agreements, noncriminal justice
agreements and secondary dissemination logging in [CA-3](#assessment-authorization-and-monitoring-ca);
the management control agreement, CJIS Security Addendum and outsourcing standards in
[SA-9](#system-and-services-acquisition-sa); contractor screening in
[PS-3 and PS-7](#personnel-security-ps).

## Access control (AC)

Cloud matrix: Agency / Both / Both for every row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| AC-1 | Agency-level access control policy and procedures; review and update annually and following any security incident involving unauthorized access to CJI or systems that process, store or transmit CJI | P2 | Zero-cycle |
| AC-2 a to g, i to l | Define and document the types of accounts allowed and specifically prohibited; assign account managers; require conditions for group and role membership; specify authorized users, group and role membership, and access authorizations; require approval of requests to create accounts; create, enable, modify, disable and remove accounts per agency policy; monitor the use of accounts; authorize access on a valid authorization and intended usage; review accounts for compliance "at least annually"; change shared or group account authenticators (if deployed) when individuals are removed from the group; align account management with termination and transfer processes | P1 | Existing |
| AC-2 d.3, i.3 | Specify, and authorize access on, the attributes listed for each account (list below this table) | P1 | 10/1/2024 |
| AC-2 h | Notify account managers and system/network administrators within one day when accounts are no longer required, within one day when users are terminated or transferred, and within one day when system usage or need-to-know changes for an individual | P1 | 10/1/2024 |
| AC-2(1) | Support account management with automated mechanisms "including email, phone, and text notifications" | P1 | 10/1/2024 |
| AC-2(2) | Automatically remove temporary and emergency accounts within 72 hours | P1 | 10/1/2024 |
| AC-2(3) | Disable accounts within one (1) week when they have expired, are no longer associated with a user or individual, are in violation of organizational policy, or have been inactive for 90 calendar days | P1 | 10/1/2024 |
| AC-2(4) | Automatically audit account creation, modification, enabling, disabling, and removal actions | P1 | Existing |
| AC-2(5) | Require that users log out when a work period has been completed | P1 | 10/1/2024 |
| AC-2(13) | Disable accounts of individuals within 30 minutes of discovery of direct threats to the confidentiality, integrity, or availability of CJI | P1 | 10/1/2024 |
| AC-3 | Enforce approved authorizations for logical access to information and system resources | P1 | Existing |
| AC-3(14) | Provide automated or manual processes for individuals to have access to elements of their personally identifiable information | P1 | Existing |
| AC-4 | Enforce information flow by "preventing CJI from being transmitted unencrypted across the public network", blocking outside traffic that claims to be from within the agency, and not passing web requests to the public network that are not from agency-controlled or internal boundary protection devices (proxies, gateways, firewalls, routers) | P1 | Existing |
| AC-5 | Identify and document separation of duties based on specific duties, operations or information systems as necessary to mitigate risk to CJI; define access authorizations that support it | P1 | Existing |
| AC-6 | Least privilege: allow only the accesses users (or processes acting for them) need for assigned tasks | P1 | Existing |
| AC-6(1) | Authorize security administrators, system and network administrators and other privileged users for security functions (established system accounts, configured access authorizations, events to be audited, intrusion detection parameters) and security-relevant information | P1 | Existing |
| AC-6(2) | Users of accounts or roles with access to privileged security functions or security-relevant information (for example audit logs) use non-privileged accounts or roles for nonsecurity functions | P1 | Existing |
| AC-6(5), AC-6(10) | Restrict privileged accounts to privileged users; prevent non-privileged users from executing privileged functions | P1 | Existing |
| AC-6(7) | Review annually the privileges assigned to non-privileged and privileged users; reassign or remove as needed | P1 | Existing |
| AC-6(9) | Log the execution of privileged functions | P1 | Existing |
| AC-7 | Enforce "a limit of five (5) consecutive invalid logon attempts by a user during a 15-minute time period" and automatically lock the account or node "until released by an administrator" when the limit is exceeded | P3 | Existing |
| AC-8 | Before granting access, display a system use notification stating that (1) users are accessing a restricted information system; (2) system usage may be monitored, recorded, and subject to audit; (3) unauthorized use is prohibited and subject to criminal and civil penalties; (4) use of the system indicates consent to monitoring and recording. Retain the banner on screen until users acknowledge the conditions and take explicit action to log on. For publicly accessible systems: display system use information before further access, any monitoring references consistent with privacy accommodations, and a description of authorized uses | P2 | Existing |
| AC-11, AC-11(1) | Initiate a device lock "after a maximum of 30 minutes of inactivity"; require users to lock before leaving the system unattended; retain the lock until the user re-establishes access with identification and authentication; conceal, via the device lock, information previously visible on the display with a publicly viewable image. Exempt from AC-11 in the interest of safety: devices that are (1) part of a criminal justice conveyance, (2) used to perform dispatch functions and located within a physically secure location, or (3) receive only terminals (ROT) designated solely for alert notifications and used within physically secure location facilities that remain staffed when in operation | P4 | Existing |
| AC-12 | "Automatically terminate a user session after a user has been logged out" | P3 | Zero-cycle |
| AC-14 | Identify user actions that can be performed without identification or authentication; document them with rationale in the security plan | P4 | Zero-cycle |
| AC-17 | Establish and document usage restrictions, configuration and connection requirements and implementation guidance for each type of remote access; authorize each type before allowing connections | P1 | Existing |
| AC-17(1), AC-17(2), AC-17(3) | Automated mechanisms to monitor and control remote access methods; cryptographic mechanisms to protect the confidentiality and integrity of remote access sessions; route remote accesses through authorized and managed network access control points | P1 | Existing |
| AC-17(4) | Authorize privileged commands and access to security-relevant information via remote access only in a format that provides assessable evidence and for compelling operational needs; document the rationale in the security plan | P1 | Existing |
| AC-18, AC-18(1), AC-18(3) | Configuration and connection requirements and implementation guidance for each type of wireless access, authorized before connections are allowed; protect wireless access using authentication of authorized users and agency-controlled devices, and encryption; disable embedded wireless networking capabilities when not intended for use, before issuance and deployment | P2 | Existing |
| AC-19, AC-19(5) | Configuration and connection requirements and implementation guidance for organization-controlled mobile devices, including outside controlled areas; authorize the connection of mobile devices to organizational systems; full-device encryption on full- and limited-feature operating system mobile devices authorized to process, store, or transmit CJI | P2 | Existing |
| AC-20 | Either (a) establish agency-level policies governing use of external systems, allowing authorized individuals to access the system from them and to process, store or transmit organization-controlled information on them, or (b) prohibit personally-owned information systems including mobile devices (BYOD) and publicly accessible systems for accessing, processing, storing, or transmitting CJI | P1 | a: Existing; b: 10/1/2024 |
| AC-20(1), AC-20(2) | Permit use of an external system only after verifying the controls on it, or retaining approved connection or processing agreements with the entity hosting it; restrict the use of organization-controlled portable storage devices on external systems | P1 | Existing |
| AC-21 | Enable authorized users to determine whether a sharing partner's access authorizations match the information's access and use restrictions in an executed information exchange agreement; use attribute-based access control (see AC-2(d)(3)) or manual processes to support sharing decisions | P3 | Existing |
| AC-22 | Designate individuals authorized to make information publicly accessible; train them; review proposed content before posting; review content on the publicly accessible system for nonpublic information quarterly and remove it if found | P4 | Zero-cycle |

AC-2(d)(3) account attributes (all P1, 10/1/2024): Email Address Text, Employer Name,
Federation Id, Given Name, Identity Provider Id, Sur Name, Telephone Number, Unique Subject
Id, Display Name, Local Id, Employer ORI, Employer Organization General Category Code,
Employer State Code, Public Safety Officer Indicator, Sworn Law Enforcement Officer
Indicator, Intelligence Analyst Indicator, Authenticator Assurance Level, Federation
Assurance Level, Identity Assurance Level, NCIC Certification Indicator, NDEx Privilege
Indicator, PCII Certification Indicator, 28 CFR Certification Indicator, and five "Data Self
Search Home Privilege Indicator" attributes (Counter Terrorism, Criminal History, Criminal
Intelligence, Criminal Investigative, Government).

## Awareness and training (AT)

Cloud matrix: Both / Both / Both for every row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| AT-1 | Awareness and training policy and procedures for all personnel whose unescorted logical or physical access gives the ability to view, modify or make use of unencrypted CJI; review annually and after changes in the operating environment, security incidents or changes to the CJIS Security Policy | P2 | Zero-cycle |
| AT-2 | Security and privacy literacy training for system users "(including managers, senior executives, and contractors)" as part of initial training "prior to accessing CJI and annually thereafter", when required by system changes, and within 30 days of any security incident for individuals involved in it; use one or more awareness techniques (posters, inscribed supplies, logon screen messages, email advisories, awareness events); update content annually; incorporate lessons learned | P2 | Existing |
| AT-2(2), AT-2(3) | Literacy training on recognizing and reporting potential indicators of insider threat, and on social engineering and social mining | P2 | Existing |
| AT-3 | Role-based training before authorizing access and annually thereafter, and when required by system changes, for four roles: all individuals with unescorted access to a physically secure location; General User; Privileged User; Organizational Personnel with Security Responsibilities. Topic lists are cumulative by role. General User topics include Sections 4.1, 4.2.3 and 4.3, AC-3, AC-6, AC-8, AC-11, AC-18, AC-20, AU-6, CA-3, IA-2, IA-5(1)(a), MP, PE-5, SC-13, SC-28, SI-3, SI-8 and mobile sections 5.20.1.2 and 5.20.2. Privileged User adds AC, CP-6, CP-9, SC, SI-2 and the most recent policy changes | P2 | Existing (topic "Authorized Recipient Security Officer Role": Zero-cycle) |
| AT-3(5) | Initial and annual training in PII processing and transparency controls for all personnel with unescorted access to unencrypted CJI | P2 | Zero-cycle |
| AT-4 | Document and monitor training activities; "retain individual training records for a minimum of three years" | P4 | Existing |

## Audit and accountability (AU)

Cloud matrix: Both / Both / Service Provider for AU-2, AU-3, AU-3(1) a to d, AU-4, AU-8,
AU-9, AU-9(4), AU-11 and AU-12. Both / Both / Both for AU-1, AU-3(3), AU-5, AU-6, AU-6(1),
AU-6(3), AU-7 and AU-7(1). Agency in all models for the four III log identity items of
AU-3(1) e.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| AU-1 | Agency and system-level audit and accountability policy and procedures; review annually and after security incidents involving unauthorized access | P2 | Zero-cycle |
| AU-2 a, b, d, e | Identify the event types the system can log: "authentication, file use, user/group management, events sufficient to establish what occurred, the sources of events, outcomes of events, and operational transactions (e.g., NCIC, III)"; coordinate event logging with other entities that need audit information; give a rationale for why the selected event types are adequate for after-the-fact investigations; review and update the event types annually | P2 | Existing |
| AU-2 c | Log "All successful and unsuccessful": (1) "System log-on attempts"; (2) attempts to use access, create, write, delete or change permission "on a user account, file, directory, or other system resource"; (3) "Attempts to change account passwords"; (4) "Actions by privileged accounts (i.e., root, Oracle, DBA, admin, etc.)"; (5) attempts for users to access, modify or destroy "the audit log file" | P2 | Existing |
| AU-3 | Each audit record establishes: what type of event occurred; when; where; the source of the event; the outcome; and the "identity of any individuals, subjects, or objects/entities associated with the event" | P2 | Existing |
| AU-3(1) a to d | Additional content: session, connection, transaction, and activity duration; source and destination addresses; object or filename involved; number of bytes received and bytes sent (for client-server transactions) | P2 | Existing |
| AU-3(1) e | "The III portion of the log shall clearly identify" the operator, the authorized receiving agency, the requestor, and the secondary recipient | P2 | Existing |
| AU-3(3) | Limit PII in audit records to the minimum necessary for the purpose for which it is collected (see Section 4.3) | P2 | Zero-cycle |
| AU-4 | Allocate audit log storage capacity to meet the retention requirement (AU-11) | P2 | Zero-cycle |
| AU-5 | Alert personnel with audit responsibilities and system/network administrators "within one (1) hour in the event of an audit logging process failure"; restart all audit logging processes and verify systems are logging properly | P2 | Existing |
| AU-6 | "Review and analyze system audit records weekly" for inappropriate or unusual activity; report findings to audit and security personnel; adjust the level of review when risk changes | P2 | Existing |
| AU-6(1), AU-6(3) | Integrate audit record review, analysis, and reporting using automated mechanisms; analyze and correlate audit records across different repositories | P2 | Zero-cycle |
| AU-7, AU-7(1) | Audit record reduction and report generation that supports on-demand review and after-the-fact investigation and "does not alter the original content or time ordering of audit records"; capability to process, sort, and search audit records for events of interest based on the AU-3 content | P3 | Zero-cycle |
| AU-8 | Use internal system clocks to generate time stamps; record time stamps "that meet hundredths of a second (i.e., hh:mm:ss:00) interval" and that use Coordinated Universal Time, have a fixed local time offset from UTC, or include the local time offset in the time stamp | P2 | Existing |
| AU-9 | Protect audit information and audit logging tools from unauthorized access, modification, and deletion; alert audit, security and system/network administration personnel on detection of unauthorized access, modification, or deletion of audit information | P2 | Existing |
| AU-9(4) | Authorize access to management of audit logging functionality only to personnel with audit and accountability responsibilities, personnel with information security and privacy responsibilities, and system/network administrators | P2 | Zero-cycle |
| AU-11 | "Retain audit records for a minimum of one (1) year or until it is determined they are no longer needed for administrative, legal, audit, or other operational purposes" | P4 | Existing |
| AU-12 | Provide audit record generation for the AU-2a event types on all systems generating required audit logs; let designated personnel select which event types specific components log; generate records for the AU-2c event types with the AU-3 content | P2 | Zero-cycle |

Not in the companion: any non-repudiation control, and any time-synchronisation
requirement beyond "internal system clocks" in AU-8. Secondary dissemination logging is
CA-3 d.

## Assessment, authorization, and monitoring (CA)

Cloud matrix: Both / Both / Both for CA-1, CA-2, CA-2(1). Agency in all models for CA-3,
CA-5, CA-6. Both / Both / Service Provider for CA-7, CA-7(1), CA-7(4), CA-9.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| CA-1 | Assessment, authorization, and monitoring policy and procedures; review annually and following changes to the assessment criteria | P2 | Zero-cycle |
| CA-2, CA-2(1) | Select an assessor; write a control assessment plan approved by the authorizing official before the assessment; assess the controls "at least once every three years"; produce an assessment report; provide the results to the individual who executed the CJIS User Agreement or is in contract with the FBI; employ independent assessors or assessment teams | P3 | Zero-cycle |
| CA-3 a.1 | Executed CJIS User Agreements: each CSA, SIB or IA signs a written agreement with the FBI CJIS Division before accessing CJIS systems; it includes the standards, audit and sanctions; the FBI CJIS Division may periodically test the ability to penetrate the FBI's network through the external connection | P2 | Existing |
| CA-3 a.2 | Criminal Justice Agency User Agreements: any CJA receiving access to CJI signs a written agreement with the CSA that specifies the systems and services and the policies to follow, and includes audit, dissemination, hit confirmation, logging, quality assurance, screening (criminal justice employment), security, timeliness, training, use of the system, and validation | P2 | Existing |
| CA-3 a.3 | Agreements for Noncriminal Justice Use of CHRI: an Authorized Recipient cannot make CHRI available to another agency or a private contractor for noncriminal justice administrative functions without the Security and Management Control Outsourcing Standard for Non-Channelers, the Outsourcing Standard for Channeling, or a Management Control Agreement or Security Addendum (28 CFR 20.33 (a)(6) or (7)) | P2 | Existing |
| CA-3 b, c | Document in each exchange agreement the interface characteristics, security and privacy requirements, controls and responsibilities for each system, and the impact level of the information; review and update agreements "at least triennially or when responsibilities or signatories change" | P2 | Existing |
| CA-3 d | Secondary dissemination: (1) "Log the dissemination of CHRI when released to another authorized agency, and that agency was not part of the releasing agency's primary information exchange agreement(s)"; CJI that does not contain CHRI and is not part of an information exchange agreement does not need to be logged. (2) Validate the requestor of CJI as an employee or contractor of a law enforcement agency or civil agency requiring the CJI to perform their mission, or a member of the public receiving CJI via authorized dissemination | P2 | Existing |
| CA-5 | Plan of action and milestones documenting planned remediation of weaknesses and known vulnerabilities; update "at least every six (6) months" or when new information is available from assessments, audits, reviews and continuous monitoring | P4 | Zero-cycle |
| CA-6 | Assign a senior official responsible for the system; the CSO, SIB Chief or IA Official is the authorizing official for common controls; the authorizing official authorizes the system to operate before operations begin; update authorizations at least every three (3) years | P3 | Zero-cycle |
| CA-7 | System-level continuous monitoring strategy: twenty named metrics (AC-2(g), AC-17(1), AT-4(a), CM-3(f), CM-6(d), CM-11(c), IR-5, MA-2(b), MA-3(a), MA-4(a), PE-3(d), PE-6, PE-14(b), PE-16, PS-7(e), SA-9(c), SC-7(a), SC-7(24)(b), SC-18(b), SI-4); set frequencies for monitoring and for assessing control effectiveness; ongoing control assessments; correlation and analysis; response actions; report the security and privacy status "annually, when security events/incidents occur, and when requested" | P1 | 12/27/2024 |
| CA-7(1), CA-7(4) | Independent assessors or assessment teams monitor the controls on an ongoing basis; risk monitoring is part of the strategy (effectiveness monitoring, compliance monitoring, change monitoring) | P1 | 12/27/2024 |
| CA-9 | Authorize internal connections of components that can process, store or transmit CJI; document for each the interface characteristics, security and privacy requirements and nature of the information; terminate connections no longer required; review the continued need at least annually | P3 | Zero-cycle |

Penetration testing: the companion has no penetration testing control in the CA family or
elsewhere. The only mentions are the FBI's right to test penetration of its own network
through an external connection (CA-3) and periodic penetration testing of Channelers (SA-9).

## Configuration management (CM)

Cloud matrix: Agency / Both / Both for CM-1, CM-2, CM-5, CM-7 and its enhancements.
Agency / Both / Service Provider for CM-2(2), CM-2(3), CM-8, CM-8(1), CM-8(3).
Agency / Agency / Both for CM-3, CM-3(2), CM-3(4), CM-6. Agency in all models for CM-2(7),
CM-4, CM-4(2), CM-9, CM-10, CM-11, CM-12, CM-12(1).

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| CM-1 | Configuration management policy and procedures; review annually and following any hardware or software changes to systems that process, store or transmit CJI | P2 | Zero-cycle |
| CM-2 | (a) Develop, document and maintain under configuration control a current baseline configuration; (b) maintain a current and complete topological drawing of the interconnectivity of the agency network to criminal justice information systems and services; (c) review and update both at least annually, when security-relevant changes or incidents occur, and when components are installed or upgraded | P1 | a: 10/1/2024; b, c: Existing |
| CM-2(2) | Keep the baseline current, complete, accurate and available using automated mechanisms such as configuration management tools, hardware, software and firmware inventory tools, and network management tools | P1 | 10/1/2024 |
| CM-2(3) | "Retain at least one (1) previous versions of baseline configurations of the system to support rollback" | P1 | 10/1/2024 |
| CM-2(7) | (a) Issue devices with compliant configurations to individuals traveling to locations of significant risk; (b) on return examine for physical tampering, purge and reimage as required, and confirm controls are in place | P1 | a: 10/1/2024; b: Existing |
| CM-3 | Determine which changes are configuration-controlled; review proposed changes and approve or disapprove with explicit consideration of security and privacy impact; document change decisions; implement approved changes; "retain records of configuration-controlled changes to the system for two (2) years"; monitor and review change activities; oversight by configuration management personnel, a Configuration Control Board or a Change Advisory Board | P2 | Zero-cycle |
| CM-3(2), CM-3(4) | Test, validate, and document changes before finalizing their implementation; personnel with information security and privacy responsibilities are members of the Configuration Control Board or Change Advisory Board | P2 | Zero-cycle |
| CM-4, CM-4(2) | Analyze changes for potential security and privacy impacts before implementation; after changes, verify the impacted controls are implemented correctly and operating as intended | P3 | Zero-cycle |
| CM-5 | Define, document, approve, and enforce physical and logical access restrictions associated with changes to the system | P1 | Existing |
| CM-6 | Establish, document and implement configuration settings that reflect the most restrictive mode consistent with operational requirements, using guidelines such as DISA STIGs, CIS Benchmarks, or Federal Information Processing Standards; identify, document and approve deviations for components that store, process or transmit CJI; monitor and control changes to the settings | P1 | 10/1/2024 |
| CM-7 | (a) Configure the system to provide only essential capabilities; (b) prohibit or restrict functions, ports, protocols, software and services that are not required | P1 | a: 10/1/2024; b: Existing |
| CM-7(1) | (a) Review the system annually, as it changes, or when incidents occur, to identify unnecessary or nonsecure functions, ports, protocols, software and services; (b) disable or remove them | P1 | a: Existing; b: 10/1/2024 |
| CM-7(2) | Prevent program execution in accordance with rules of behavior or rules authorizing the terms and conditions of software program usage | P1 | 10/1/2024 |
| CM-7(5) | Identify software programs authorized to execute; apply a deny-all, permit-by-exception policy; review and update the authorized list annually | P1 | 10/1/2024 |
| CM-8, CM-8(1) | Inventory of system components that accurately reflects the system, includes all components, has no duplicates, and records at minimum: "date of installation, model, serial number, manufacturer, supplier information, component type, software owner, software version number, software license information, and hardware and physical location"; review and update annually, and update as part of component installations, removals, and system updates | P1 | 10/1/2024 |
| CM-8(3) | Detect unauthorized hardware, software, and firmware components using automated mechanisms "continuously or at least weekly"; disable or isolate them and notify personnel with security responsibilities | P1 | 10/1/2024 |
| CM-9 | Configuration management plan covering roles, processes, configuration items through the development life cycle; reviewed and approved; protected from unauthorized disclosure and modification | P2 | Zero-cycle |
| CM-10 | Use software and documentation in accordance with contract agreements and copyright laws; track quantity licenses; control and document peer-to-peer file sharing | P3 | Zero-cycle |
| CM-11 | Agency-level policies governing installation of software by users; enforce through automated methods; monitor compliance through automated methods at least weekly | P2 | Zero-cycle |
| CM-12, CM-12(1) | Identify and document the location of CJI and the specific system components on which it is processed, stored or transmitted; the users who have access to it; and changes to its location; use automated tools to identify CJI on software and hardware system components | P2 | Zero-cycle |

## Contingency planning (CP)

Cloud matrix: Agency / Both / Both for every row. Every row is Zero-cycle. The source gives
no backup frequency or recovery time for the system itself: both come from the agency's
contingency plan.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| CP-1 | Contingency planning policy and procedures; review annually and following security incidents, training simulations or exercises | P2 | Zero-cycle |
| CP-2 | Contingency plan that identifies essential mission and business functions, gives recovery objectives, restoration priorities and metrics, assigns roles, and addresses full restoration without deterioration of the controls; approved by the agency head or designee; reviewed annually; updated after changes and tests; protected from unauthorized disclosure and modification | P2 | Zero-cycle |
| CP-2(1), CP-2(8) | Coordinate plan development with organizational elements responsible for related plans; identify critical system assets supporting essential mission and business functions | P2 | Zero-cycle |
| CP-2(3) | Plan for the resumption of essential mission and business functions "within twenty-four (24) hours of contingency plan activation" | P2 | Zero-cycle |
| CP-3 | Contingency training within thirty (30) days of assuming a contingency role, when required by system changes, and annually thereafter; review training content annually | P3 | Zero-cycle |
| CP-4, CP-4(1) | Test the contingency plan annually using checklists, walk-through and tabletop exercises, simulations (parallel or full interrupt), or comprehensive exercises; review results and take corrective action; coordinate testing with related plans | P3 | Zero-cycle |
| CP-6, CP-6(1), CP-6(3) | Alternate storage site with agreements for storage and retrieval of backup information and controls equivalent to the primary site; sufficiently separated from the primary storage site; identify accessibility problems in an area-wide disruption and mitigations | P2 | Zero-cycle |
| CP-7, CP-7(1), CP-7(2), CP-7(3) | Alternate processing site with agreements to resume essential functions within the time defined in the contingency plan; equipment and supplies available or contracted; equivalent controls; separated from the primary site; accessibility assessed; priority-of-service provisions | P2 | Zero-cycle |
| CP-8, CP-8(1), CP-8(2) | Alternate telecommunications services; primary and alternate service agreements with priority-of-service provisions; alternate services that do not share a single point of failure with the primary | P2 | Zero-cycle |
| CP-9 | Conduct backups of user-level information, system-level information and system documentation (including security- and privacy-related documentation) as required by the contingency plans; protect the confidentiality, integrity, and availability of backup information | P2 | Zero-cycle |
| CP-9(1) | Test backup information as required by the contingency plans to verify media reliability and information integrity | P2 | Zero-cycle |
| CP-9(8) | Cryptographic mechanisms to prevent unauthorized disclosure and modification of CJI in backups | P2 | Zero-cycle |
| CP-10, CP-10(2) | Recover and reconstitute the system to a known state within the timeframe required by the contingency plans; implement transaction recovery for systems that are transaction-based | P2 | Zero-cycle |

## Identification and authentication (IA)

Cloud matrix: Agency in all models for IA-0, IA-1 and IA-2. Agency / Both / Both for every
other IA row, including MFA, passwords, sessions and identity proofing.

### Identification, MFA and identifiers

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-0 | An FBI authorized originating agency identifier (ORI) is used in each transaction on CJIS systems to identify the sending agency. The CSA, SIB or Channeler ensures the ORI for each transaction "can be traced, via audit trail, to the specific agency which is requesting the transaction". An agency with a limited access ORI shall not use another agency's full access ORI for an inquiry | Existing | Existing |
| IA-1 | Identification and authentication policy and procedures; review annually and after security incidents involving unauthorized access | P2 | Zero-cycle |
| IA-2 | "Uniquely identify and authenticate organizational users and associate that unique identification with processes acting on behalf of those users" | P1 | Existing |
| IA-2(1) | "Implement multi-factor authentication for access to privileged accounts" | P1 | 10/1/2024 |
| IA-2(2) | "Implement multi-factor authentication for access to non-privileged accounts" | P1 | 10/1/2024 |
| IA-2(8) | Replay-resistant authentication mechanisms for access to privileged and non-privileged accounts | P1 | 10/1/2024 |
| IA-2(12) | Accept and electronically verify Personal Identity Verification-compliant credentials | P1 | 10/1/2024 |
| IA-3 | Uniquely identify and authenticate agency devices before establishing all remote and network connections; for a local connection the device must be approved by the agency and identified and authenticated before connecting to an agency asset | P2 | Zero-cycle |
| IA-4 a to c | Manage identifiers: get authorization to assign an individual, group, role, service or device identifier; select an identifier that identifies it; assign it to the intended party | P2 | Existing |
| IA-4 d | "Preventing reuse of identifiers for one (1) year" | P2 | Zero-cycle |
| IA-4(4) | Uniquely identify each individual as agency or non-agency | P2 | Zero-cycle |
| IA-6 | Obscure feedback of authentication information during the authentication process | P3 | Existing |
| IA-7 | Authentication to a cryptographic module meets applicable laws, policies, standards and guidelines for such authentication | P2 | Zero-cycle |
| IA-8, IA-8(1), IA-8(2), IA-8(4) | Uniquely identify and authenticate non-organizational users or processes acting on their behalf; accept and electronically verify PIV-compliant credentials from other federal, state, local, tribal, or territorial agencies; accept only external authenticators that are NIST-compliant and keep a list of those accepted; conform to Security Assertion Markup Language (SAML) or OpenID Connect profiles for identity management | P2 | Zero-cycle |
| IA-11 | Require users to re-authenticate "when: roles, authenticators, or credentials change, security categories of systems change, the execution of privileged functions occur, or every 12 hours" | P2 | Zero-cycle |

MFA scope and deadline: IA-2(1) and IA-2(2) require MFA for both privileged and
non-privileged accounts, print no exception by location or network, and give no future
deadline. Both rows are P1 dated 10/1/2024, so they are already sanctionable. The source has no "disable the
identifier after N days" rule under IA-4; inactivity disablement is AC-2(3) (90 calendar
days, within one week).

### Authenticator management and AAL2

All rows are P1. "CSP" here is the credential service provider (whoever issues and verifies
credentials), "RP" the relying party.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-5 a, b, d, e, g | Verify identity as part of initial authenticator distribution; establish initial authenticator content; administrative procedures for initial distribution, for lost, compromised or damaged authenticators, and for revocation; change default authenticators prior to first use; protect authenticator content from unauthorized disclosure and modification | P1 | Existing |
| IA-5 f | "Changing or refreshing authenticators annually or when there is evidence of authenticator compromise; changing or refreshing all other authenticator types as they expire or when there is evidence of authenticator compromise" | P1 | Existing |
| IA-5 c, h, i | Authenticators have sufficient strength of mechanism for their intended use; individuals and devices apply specific controls to protect authenticators; change authenticators for group or role accounts when membership changes | P1 | 10/1/2024 |
| IA-5 j (1) to (5) | Criteria for CSPs authenticating at Authenticator Assurance Level 2 (AAL2): authentication uses "either a multi-factor authenticator or a combination of two single-factor authenticators"; a two single-factor combination includes "a Memorized Secret authenticator and a possession-based authenticator"; cryptographic authenticators use approved cryptography; at least one authenticator is replay resistant; claimant and verifier communicate over an authenticated protected channel | P1 | 10/1/2024 |
| IA-5 j (6) to (9) | Verifiers operated by federal government agencies at AAL2, and authenticators procured by federal government agencies, are validated to FIPS 140 Level 1; unlocking a device such as a smartphone (PIN or biometric) "SHALL NOT be considered one of the authentication factors"; a biometric factor at AAL2 must meet IA-5 m | P1 | 10/1/2024 |
| IA-5 j (10), (11) | "Reauthentication of the subscriber SHALL be repeated at least once per 12 hours during an extended usage session" and "following any period of inactivity lasting 30 minutes or longer" | P1 | 10/1/2024 |
| IA-5 j (12) to (14), k | The CSP employs tailored security controls from the moderate baseline and tailored privacy controls of the CJIS Security Policy; complies with records retention law; if it retains records without a mandate, it runs a risk management process and tells subscribers the retention policy | P1 | 10/1/2024 |
| IA-5 l | General AAL2 rules: instruct subscribers how to protect a physical authenticator; revoke or suspend an authenticator immediately on notice of suspected loss or theft; protect against online guessing where the authenticator type requires it; unless the authenticator type says otherwise "limit consecutive failed authentication attempts on a single account to no more than 100"; signed attestations use at least 112 bits of security strength; a separate verifier and CSP talk over a mutually-authenticated secure channel (such as client-authenticated TLS); an expired authenticator is not usable; revoke authenticator binding immediately when the identity ceases to exist, on request, or when eligibility ends; a documented process requires subscribers to surrender or report loss of any physical authenticator containing certified attributes signed by the CSP within five (5) days after revocation or termination | P1 | 10/1/2024 |
| IA-5 m | Biometrics: only as part of MFA with a physical authenticator; authenticated protected channel between sensor and verifier; false match rate of 1 in 1000 or better; no more than 5 consecutive failed attempts, or 10 if presentation attack detection with at least 90% resistance is implemented; then a delay of at least 30 seconds increasing exponentially, or disable the biometric and offer another factor; biometric samples and derived data are zeroized immediately after any training or research data has been derived | P1 | 10/1/2024 |
| IA-5 n | Authenticator binding: bind by CSP issuance at enrollment or by accepting a subscriber-provided authenticator; keep a record of all authenticators that are or have been associated with each identity, with the date and time of binding; keep the information needed to throttle authentication attempts; bind and provision keys at AAL2; require authentication at AAL2 or higher before adding a new authenticator; at enrollment bind at least one (SHOULD two) physical authenticators in addition to a memorized secret or biometric; do not expose personal information to a subscriber authenticated at AAL1; a subscriber proofed at IAL2 who loses all authenticators of a factor repeats identity proofing (IA-12). Confirmation code for binding a new memorized secret using two physical authenticators: at least 6 random alphanumeric characters, valid for a maximum of 7 days (up to 21 days by exception for addresses outside the direct reach of the U.S. Postal Service), or a maximum of 5 minutes if sent by means other than physical mail | P1 | 10/1/2024 |
| IA-5(2), IA-5(6) | Public key-based authentication: enforce authorized access to the private key; map the authenticated identity to the account. With PKI: validate certificates by building and verifying a certification path to an accepted trust anchor, including certificate status; keep a local cache of revocation data. Protect all authenticators commensurate with the security category of the information they give access to | P1 | Existing |

<!-- VERIFY: IA-5 f is quoted exactly as extracted. Its first clause names no authenticator type while the second says "all other authenticator types", so the first clause probably applies to one specific type (likely memorized secrets). Confirm in the policy PDF before building an annual forced password change. -->

<!-- VERIFY: IA-5 l (5) is garbled in the extraction ("the minimum security strength specified in the latest revision of 112 bits as of the date of this publication"). The 112-bit figure is printed; the referenced publication is not. -->

### Passwords (memorized secrets)

All rows are P1, in IA-5(1)(a) "Memorized Secret Authenticators and Verifiers".

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-5(1)(a)(1) | "Maintain a list of commonly-used, expected, or compromised passwords via API or download from a third party. Update the list quarterly and when organizational passwords are suspected to have been compromised directly or indirectly. Compare current memorized secrets against the list quarterly" | P1 | Existing |
| IA-5(1)(a)(2) | Require immediate selection of a new password upon account recovery | P1 | 10/1/2024 |
| IA-5(1)(a)(3) | Allow user selection of long passwords and passphrases, "including spaces and all printable characters" | P1 | 10/1/2024 |
| IA-5(1)(a)(4) | Employ automated tools to assist the user in selecting strong password authenticators | P1 | 10/1/2024 |
| IA-5(1)(a)(5) | "If chosen by the subscriber, memorized secrets SHALL be at least 8 characters in length" | P1 | Existing |
| IA-5(1)(a)(6) | If chosen by the CSP or verifier using an approved random number generator, at least 6 characters | P1 | 10/1/2024 |
| IA-5(1)(a)(7) | "Truncation of the secret SHALL NOT be performed" | P1 | 10/1/2024 |
| IA-5(1)(a)(8), (9) | No "hint" accessible to an unauthenticated claimant; no prompts to use specific types of information (for example "What was the name of your first pet?") when choosing a secret | P1 | Existing |
| IA-5(1)(a)(10) to (13) | When a secret is established or changed, compare it against the IA-5(1)(a)(1) list; if found, advise the subscriber to select a different secret, give the reason for rejection, and require a different value | P1 | Existing |
| IA-5(1)(a)(14) | "Verifiers SHALL implement a rate-limiting mechanism that effectively limits failed authentication attempts that can be made on the subscriber's account to no more than five" | P1 | Existing |
| IA-5(1)(a)(15) | Force a change of memorized secret if there is evidence of compromise of the authenticator | P1 | Existing |
| IA-5(1)(a)(16), (17) | Use approved encryption and an authenticated protected channel when requesting memorized secrets | P1 | Existing |
| IA-5(1)(a)(18) to (21) | Store memorized secrets in a form resistant to offline attacks: "salted and hashed using a suitable one-way key derivation function"; the salt "SHALL be at least 32 bits in length" and chosen arbitrarily; store both the salt and the resulting hash for each subscriber | P1 | Existing |
| IA-5(1)(a)(22) to (24) | If an additional key derivation iteration with a salt value known only to the verifier is used: generate that secret salt with an approved random bit generator, give it at least the minimum security strength, and store it separately from the memorized secrets | P1 | 10/1/2024 |

Not in the source: composition rules (upper case, lower case, digit, symbol), a maximum
length, password history, a minimum age, or a fixed-day expiry such as 90 days. The only
periodic rules are IA-5 f above and the quarterly list comparison. Lockout is AC-7 (five
attempts in 15 minutes, administrator release). Note that IA-5(1)(a)(14) says "no more than
five" for passwords while the general IA-5 l limit is 100 for authenticator types that do
not set their own.

### Other authenticator types

All rows are P1 and dated 10/1/2024 unless the cell says otherwise.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-5(1)(b) | Look-up secrets (for example recovery codes): generated with an approved random bit generator; at least 20 bits of entropy; each secret used successfully only once; stored resistant to offline attacks (hashed with an approved one-way function if at least 112 bits of entropy, otherwise salted with a salt of at least 32 bits and hashed with a key derivation function); rate limiting if less than 64 bits of entropy; approved encryption and an authenticated protected channel | P1 | 10/1/2024 |
| IA-5(1)(c) | Out-of-band authenticators: a separate channel to the verifier; the secondary channel is encrypted unless sent via the public switched telephone network (PSTN); "Methods that do not prove possession of a specific device, such as voice-over-IP (VOIP) or email, SHALL NOT be used for out-of-band authentication"; authentication is invalid if not completed within 10 minutes; a secret is accepted only once; random secrets have at least 20 bits of entropy; rate limiting if less than 64 bits. PSTN (SMS or voice) is a RESTRICTED authenticator: verify the pre-registered number is tied to a specific physical device, offer at least one alternate authenticator that is not restricted, give subscribers notice of the risk, cover it in the risk assessment, and keep a migration plan | P1 | 10/1/2024 |
| IA-5(1)(d) | OTP authenticators: secret key and algorithm of at least 112 bits security strength; output of at least 6 decimal digits (approximately 20 bits) of entropy; a clock-based nonce changes at least once every 2 minutes; "The OTP value associated with a given nonce SHALL be accepted only once"; a time-based OTP has a defined lifetime (recommended 30 seconds) and is accepted only once in its validity period; software OTP generators do not facilitate cloning the secret key onto multiple devices; verifier keys strongly protected; rate limiting when the output has less than 64 bits of entropy; a multi-factor OTP device requires its additional factor on each use, and an activation secret is a random numeric secret of at least 6 decimal digits or meets IA-5(1)(a) | P1 | 10/1/2024 (6-digit output and accept-once: Existing) |
| IA-5(1)(e) | Cryptographic authenticators, software and hardware: software keys in suitably secure storage, access-controlled and not clonable; single-factor hardware keys not exportable; hardware key and algorithm of at least 112 bits; challenge nonce at least 64 bits and unique or statistically unique; verification uses approved cryptography; verifier keys protected against modification (and disclosure if symmetric); a multi-factor authenticator needs its activation factor on each authentication | P1 | 10/1/2024 |

### Session management

IA-5 o applies "to applications where a session is maintained between the subscriber and
relying party". All rows are P1, 10/1/2024.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-5 o (1) a to g | A session is maintained by a session secret shared between the subscriber's software and the service. The secret is generated by the session host in direct response to an authentication event, by an approved random bit generator, and contains "at least 64 bits of entropy". A session is never considered at a higher AAL than the authentication event | P1 | 10/1/2024 |
| IA-5 o (1) h to l | The session secret is erased or invalidated when the subscriber logs out; sent and received only over an authenticated protected channel; times out and is not accepted after the times in IA-5 j (10) and (11); is never available to insecure communications; "Authenticated sessions SHALL NOT fall back to an insecure transport, such as from https to http" | P1 | 10/1/2024 |
| IA-5 o (1) m | "URLs or POST content SHALL contain a session identifier that SHALL be verified by the RP to ensure that actions taken outside the session do not affect the protected session" | P1 | 10/1/2024 |
| IA-5 o (1) n to q | Browser cookies are tagged to be accessible only on secure (HTTPS) sessions and to the minimum practical set of hostnames and paths; "Expiration of browser cookies SHALL NOT be depended upon to enforce session timeouts"; the presence of an OAuth access token is not by itself evidence that the subscriber is present | P1 | 10/1/2024 |
| IA-5 o (2) a to e | Session continuity rests on a session secret issued by the verifier at authentication. Session secrets are non-persistent: not retained across a restart of the application or a reboot of the host device. "Periodic reauthentication of sessions (at least every 12 hours per session) SHALL be performed". A session is not extended on presentation of the session secret alone; before expiry the time limit is extended by prompting for a memorized secret or biometric | P1 | 10/1/2024 |
| IA-5 o (2) f to i | Federation: no assumption of correlation between CSP and RP sessions; an RP requiring reauthentication specifies the maximum acceptable authentication age to the CSP where the protocol allows; the CSP reauthenticates if that age is exceeded and tells the RP the authentication event time | P1 | 10/1/2024 |

Timeouts side by side: device lock at 30 minutes of inactivity (AC-11, with safety
exemptions); re-authentication after 30 minutes of inactivity and at least every 12 hours
(IA-5 j, IA-5 o, IA-11); network connection terminated at session end or after one (1) hour
of inactivity (SC-10). IA-5 j and IA-5 o print no dispatch or vehicle exemption.

### Identity proofing and assurance levels

All rows are P2, Zero-cycle.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IA-12, IA-12(2) | Identity proof users that require accounts for logical access "based on appropriate identity assurance level requirements"; resolve user identities to a unique individual; collect, validate, and verify identity evidence; require evidence of individual identification be presented to the registration authority | P2 | Zero-cycle |
| IA-12(3) | Validate and verify evidence through agency defined methods; identity proofing is not used to decide suitability or entitlement; collect only the PII needed; give explicit notice at collection; follow a written practice statement; "maintain a record, including audit logs, of all steps taken to verify the identity of the applicant as long as the identity exists in the information system"; record the types of evidence presented; run the whole proofing transaction over authenticated protected channels. Evidence: one piece of SUPERIOR or STRONG evidence (if its issuing source confirmed the identity with two or more forms of SUPERIOR or STRONG evidence and the CSP validates it directly with that source), or two pieces of STRONG, or one STRONG plus two FAIR. Knowledge-based verification is not used for in-person verification. An enrollment code is minimally a random six character alphanumeric, or an optical label such as a QR code of similar or higher entropy. Supervised remote proofing items (1) to (8) and the biometric collection items apply at IAL3 | P2 | Zero-cycle |
| IA-12(5) | Address confirmation: deliver a registration code or notice of proofing through an out-of-band channel to the address of record; confirm the address from issuing or authoritative sources (self-asserted address data is not used). An in-person IAL2 enrollment code is valid for a maximum of seven (7) days. Remote IAL2 enrollment codes are valid for at most 10 days (postal address in the contiguous United States), 30 days (postal address outside it), 10 minutes (telephone, SMS or voice), or 24 hours (email); a code also used as an authentication factor is reset on first use | P2 | Zero-cycle |

What the source says about assurance levels:

- **AAL2** is the level the IA-5 rules are written for: IA-5 j sets the AAL2 criteria and
  IA-5 n requires binding at AAL2. No AAL3 requirement appears in the companion.
- **IAL2** appears through IA-5 n (10) ("At enrollment, authenticators at AAL2 and IAL2
  SHALL be bound to the account") and the IAL2 rules in IA-12(3) and IA-12(5). IAL3 appears
  only for supervised remote proofing and biometric collection.
  <!-- VERIFY: the companion never states in one sentence that IAL2 is the required level; IA-12 says "appropriate identity assurance level requirements". Confirm the required IAL in the policy PDF. -->
- **FAL** (federation assurance level) appears only as an account attribute in AC-2(d)(3).

## Incident response (IR)

Cloud matrix: Both / Both / Both for every row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| IR-1 | (a, b) Incident response policy and procedures for all personnel with unescorted access to unencrypted CJI; (c) review annually and after security incidents | P2 | a, b: Existing; c: Zero-cycle |
| IR-2 | (a) Incident response training before assuming an incident response role or acquiring system access, when required by system changes, and annually thereafter; (b) review and update training content annually and after incidents | a: P2; b: P3 | a: Existing; b: Zero-cycle |
| IR-2(3) | Training on how to identify and respond to a breach, including the process for reporting a breach | P3 | Zero-cycle |
| IR-3, IR-3(2) | Test the incident response capability annually using tabletop or walk-through exercises, simulations, or other agency-appropriate tests; coordinate testing with related plans | P3 | Zero-cycle |
| IR-4, IR-4(1) | Incident handling capability consistent with the incident response plan, covering preparation, detection and analysis, containment, eradication, and recovery; coordinate with contingency planning; feed lessons learned into procedures, training and testing; support incident handling with automated mechanisms (for example online incident management systems, collection of live response data, full network packet capture, forensic analysis) | P2 | Existing |
| IR-5 | Track and document incidents | P2 | Existing |
| IR-6 | Require personnel to report suspected incidents to the organizational incident response capability "immediately but not to exceed one (1) hour after discovery"; report incident information to personnel with incident handling responsibilities, "the CSO, SIB Chief, or Interface Agency Official, and FBI CJIS ISO" | P2 | Zero-cycle |
| IR-6(1) | Report incidents using automated mechanisms | P2 | Existing |
| IR-6(3) | Provide incident information to the provider of the product or service and other organizations in the supply chain for systems or components related to the incident | P2 | Zero-cycle |
| IR-7, IR-7(1) | An incident response support resource that offers advice and assistance to users; use automated mechanisms to increase the availability of incident response information and support | P3 | IR-7: Existing; IR-7(1): Zero-cycle |
| IR-8 | Incident response plan: roadmap, structure, definition of reportable incidents, metrics, sharing of incident information; reviewed and approved by executive leadership annually; designates responsibility to personnel with incident reporting responsibilities and the CSO or CJIS WAN Official; distributed, updated and protected | P2 | Existing |
| IR-8(1) | For breaches involving PII the plan includes: a process to determine whether notice to individuals or other organizations is needed; an assessment of harm and mitigation; identification of applicable privacy requirements | P2 | Zero-cycle |

## Maintenance (MA)

Cloud matrix: Both / Both / Both for every row. Every row is Zero-cycle.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| MA-1 | Maintenance policy and procedures; review annually and after security incidents | P2 | Zero-cycle |
| MA-2 | Schedule, document and review records of maintenance, repair and replacement; approve and monitor all maintenance whether on site or remote; security personnel approve removal for off-site maintenance; sanitize equipment before removal; verify controls afterwards; records hold component name, component serial number, date/time of maintenance, maintenance performed, and name(s) of the entity performing maintenance including escort if required | P3 | Zero-cycle |
| MA-3, MA-3(1), MA-3(2), MA-3(3) | Approve, control and monitor maintenance tools; inspect tools for improper modifications; check diagnostic media for malicious code; prevent removal of maintenance equipment containing organizational information | P4 | Zero-cycle |
| MA-4 | Nonlocal maintenance: approve and monitor; allow only tools documented in the security plan; "employ strong authentication in the establishment of nonlocal maintenance and diagnostic sessions"; maintain records; terminate session and network connections when complete | P3 | Zero-cycle |
| MA-5 | Authorize maintenance personnel and keep a list; verify that non-escorted maintenance personnel hold the required access authorizations; supervise those who do not | P3 | Zero-cycle |
| MA-6 | Obtain maintenance support or spare parts for critical components that process, store or transmit CJI within agency-defined recovery time and recovery point objectives | P3 | Zero-cycle |

## Media protection (MP)

Cloud matrix: Agency in all models for MP-1. Both / Both / Both for MP-2, MP-3, MP-4 and
MP-5 b to d. Agency / Both / Both for MP-5 a, MP-6 and MP-7.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| MP-1 | (a, b) Media protection policy and procedures; (c) review at least annually and after security incidents involving digital or non-digital media | P2 | a, b: Existing; c: Zero-cycle |
| MP-2 | Restrict access to digital and non-digital media to authorized individuals | P2 | Existing |
| MP-3 | Mark system media with distribution limitations, handling caveats and security markings; media containing CJI are exempt if they remain within physically secure locations and controlled areas | P3 | Zero-cycle |
| MP-4 | Physically control and securely store digital and non-digital media within physically secure locations or controlled areas and "encrypt CJI on digital media when physical and personnel restrictions are not feasible"; protect media until destroyed or sanitized with approved equipment, techniques and procedures | P2 | Existing |
| MP-5 | Protect and control media during transport outside physically secure locations or controlled areas using encryption as defined in SC; protect physical media at the same level as the information in electronic form; maintain accountability; document transport activities; restrict transport to authorized personnel | P2 | Existing |
| MP-6 | Sanitize or destroy digital media before disposal, release out of agency control, or release for reuse "using overwrite technology at least three times or degaussing". Inoperable digital media are destroyed. Non-digital media are securely disposed of when no longer needed for investigative or security purposes, whichever is later, by crosscut shredding or incineration. Sanitization strength matches the security category of the information | P2 | Existing |
| MP-7 | Restrict the use of digital and non-digital media on agency-owned systems approved for CJI; prohibit personally-owned digital media devices on agency-owned or controlled systems that store, process or transmit CJI; prohibit digital media devices with no identifiable owner | P2 | Existing |

## Physical and environmental protection (PE)

Cloud matrix: Both / Both / Both for every row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| PE-1 | Physical and environmental protection policy and procedures; review annually and after physical, environmental or security incidents | P2 | Zero-cycle |
| PE-2 | Maintain a list of individuals with authorized access to the facility where the system resides; issue authorization credentials; review the access list annually and when personnel changes occur; remove individuals who no longer need access | P2 | Existing |
| PE-3 | Verify access authorizations before granting facility access and control ingress; "maintain physical access audit logs for the physically secure location and agency-defined sensitive areas"; control non-public areas with keys, locks, combinations, biometric readers, placards or card readers; "escort visitors and control visitor activity in all physically secure locations"; secure keys and access devices and inventory them annually; change combinations and keys when lost, compromised, or when holders are transferred or terminated. If these conditions cannot be met, the PE-17 requirements apply | P2 | Existing |
| PE-4 | Control physical access to information system distribution and transmission lines and devices | P2 | Existing |
| PE-5 | Control physical access to output from monitors, printers, scanners, audio devices, facsimile machines and copiers | P3 | Existing |
| PE-6, PE-6(1) | Monitor physical access to the facility; review physical access logs quarterly and on any incident; coordinate with incident response; use physical intrusion alarms and surveillance equipment | P2 | Existing |
| PE-8, PE-8(3) | Maintain visitor access records for one (1) year; review them quarterly; report anomalies; limit PII in them to the minimum necessary | P4 | Zero-cycle |
| PE-9, PE-10, PE-11, PE-12, PE-13, PE-13(1), PE-14, PE-15 | Protect power equipment and cabling; emergency shutoff; uninterruptible power supply; emergency lighting; fire detection and suppression with automatic notification; HVAC at manufacturer levels with continuous monitoring; water damage protection | P2 | Zero-cycle |
| PE-16 | Authorize and control system components entering and exiting the facility; maintain records | P3 | Existing |
| PE-17 | Alternate work sites: document the allowed locations; limit access during CJI processing times to authorized personnel; lock the area, room or storage container when unattended; position devices and documents containing CJI to prevent unauthorized viewing; follow the SC-13 and SC-28 encryption requirements; assess the controls; give employees a way to reach security personnel | P3 | Existing |

The companion uses "physically secure location" and "controlled area" as terms (AC-11,
AC-19, MP-3 to MP-5, PE-3, SC-10, SC-13, SC-28) but prints no definition of either. What
matters to an application: SC-13 and SC-28 require encryption of CJI "outside" a physically
secure location, and PE-17 is the fallback set when PE-3 cannot be met.

## Planning (PL)

Cloud matrix: Agency in all models for PL-1, PL-2, PL-4, PL-4(1), PL-8. CJIS/CSO in all
models for PL-9, PL-10, PL-11. Every row is Zero-cycle.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| PL-1 | Planning policy and procedures; review annually and after security incidents | P2 | Zero-cycle |
| PL-2 | System security and privacy plans: define the system components, operational context, roles, information types, security categorization, threats, privacy risk assessment results, dependencies and connections, and the controls in place or planned; approved by the authorizing official before implementation; reviewed at least annually or on system changes; protected from unauthorized disclosure and modification | P2 | Zero-cycle |
| PL-4, PL-4(1) | Rules of behavior given to everyone requiring access, with documented acknowledgment before access; reviewed at least annually; re-acknowledged annually or when revised; include restrictions on social media and external sites, posting organizational information publicly, and using organization-provided identifiers and authentication secrets for external accounts | P3 | Zero-cycle |
| PL-8 | Security and privacy architectures for the system, reviewed at least annually or when the system changes | P2 | Zero-cycle |
| PL-9, PL-10, PL-11 | The CJISSECPOL is centrally managed by the FBI CJIS ISO; a control baseline is selected and tailored | PL-9: P4; PL-10, PL-11: P3 | Zero-cycle |

## Personnel security (PS)

Cloud matrix: Agency in all models for PS-1, PS-2, PS-3, PS-6, PS-7 a to c and e, PS-8.
Both / Both / Both for PS-4, PS-5, PS-7 d and PS-9.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| PS-1 | Personnel security policy and procedures; review annually and after audit findings, incidents or changes in law | P2 | Zero-cycle |
| PS-2 | Assign a risk designation to all positions; establish screening criteria | P2 | Zero-cycle |
| PS-3 a.1 | "Screen individuals prior to authorizing access to the information system": "state of residency and national fingerprint-based record checks shall be conducted", the national check under an FBI approved authority such as a federal statute or a state statute approved pursuant to Public Law 92-544. If the person resides in a different state than the assigned agency, the agency also conducts state (of the agency) record checks | P2 | Existing |
| PS-3 a.2, a.3 | Requests for access are made as specified by the CSO, Authorized Recipient Official or IA Official, who approve access to CJI. If a criminal history record of any kind exists, access is not granted until reviewed. A felony conviction of any kind means the agency "shall deny access to CJI" (a variance review is possible in extenuating circumstances). Misdemeanors may be accepted on review. If a record is found on a contractor, the Contracting Agency is formally notified, system access is delayed pending review, and the CA notifies the contractor's security officer | P2 | Existing |
| PS-3 a.4, a.5, a.6 | A person who appears to be a fugitive or has an arrest history without conviction is reviewed; a person with access who is subsequently arrested or convicted has continued access determined by the CSO or designee; if access would not be in the public interest it is denied and the appointing authority notified in writing | P2 | Existing |
| PS-3 a.7 | The agency maintains "a list of personnel who have been authorized unescorted access to unencrypted CJI" and provides a current copy on request | P2 | Existing |
| PS-3 b | Rescreening in accordance with PS-3(a)(1) is recommended; the authority for the national fingerprint-based check must also authorize rescreening | P2 | Existing |
| PS-4 | On termination of employment: "disable system access within twenty-four (24) hours"; terminate or revoke authenticators and credentials; hold an exit interview covering non-disclosure of CJI and PII; retrieve security-related property; retain access to information and systems formerly controlled by the individual | P2 | Zero-cycle |
| PS-5 | On reassignment or transfer: review and confirm the ongoing need for logical and physical access; initiate closing and establishing accounts and changing access authorizations within twenty-four (24) hours; modify authorizations; notify security, personnel security, administrators and account managers prior to the transfer | P3 | Existing |
| PS-6 | Access agreements for organizational systems, reviewed at least annually; signed before access is granted and re-signed when updated or when signatories change | P4 | Zero-cycle |
| PS-7 | External providers: establish and document personnel security requirements including roles and responsibilities; require providers to comply with the organization's personnel security policies; require providers to notify the organization of any transfers or terminations of external personnel who hold organizational credentials or badges, or who have system privileges, within twenty-four (24) hours; monitor provider compliance | P2 | Existing |
| PS-8, PS-9 | Formal sanctions process; notify security, administrators or account managers within twenty-four (24) hours when a formal sanctions process is initiated, identifying the individual and the reason; incorporate security and privacy roles and responsibilities into position descriptions | P4 | Zero-cycle |

Vendor staff: PS-3 applies to anyone given access to the system; 3.2.7 and PS-3 a.3 name
contractor employees explicitly, and SA-9 requires private contractors to meet the same
training and certification criteria as governmental agencies. The matrix assigns PS-3 to
the Agency in every cloud model, and 3.2.7 has the Agency Coordinator submit contractor
fingerprint cards to the CJA or CSA.

## Risk assessment (RA)

Cloud matrix: Agency in all models for RA-1, RA-2, RA-7, RA-9. Both / Both / Both for RA-3
and RA-5(11). Both / Both / Service Provider for RA-5, RA-5(2), RA-5(5).

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| RA-1 | Risk assessment policy and procedures; review annually and after security incidents | P2 | Zero-cycle |
| RA-2 | Categorize the system and its information; document the categorization and rationale in the security plan; authorizing official approves | P2 | Zero-cycle |
| RA-3 | Conduct a risk assessment (threats, vulnerabilities, likelihood and magnitude of harm, adverse effects on individuals from processing PII); document results in a risk assessment report; "review risk assessment results at least quarterly"; update at least quarterly or on significant changes | P2 | Zero-cycle |
| RA-5 a to c, e, f | "Monitor and scan for vulnerabilities in the system and hosted applications at least monthly and when new vulnerabilities potentially affecting the system are identified and reported"; use tools that follow standards for enumerating platforms, software flaws and improper configurations, formatting checklists and test procedures, and measuring vulnerability impact; analyze scan reports; share findings; use tools whose vulnerability list can be readily updated | P1 | 10/1/2024 |
| RA-5 d | Remediate legitimate vulnerabilities within: Critical 15 days; High 30 days; Medium 60 days; Low 90 days | P1 | 10/1/2024 |
| RA-5(2), RA-5(5) | Update the vulnerabilities to be scanned within 24 hours prior to running a new scan or when new vulnerabilities are identified and reported; privileged access authorization to components containing or processing CJI for scanning activities that require privileged access | P1 | 10/1/2024 |
| RA-5(11) | "Establish a public reporting channel for receiving reports of vulnerabilities in organizational systems and system components" | P1 | 10/1/2024 |
| RA-7, RA-9 | Respond to findings from assessments, monitoring and audits in accordance with organizational risk tolerance; criticality analysis for components containing or processing CJI at the planning, design, development, testing, implementation and maintenance stages | P2 | Zero-cycle |

## System and services acquisition (SA)

Cloud matrix: Agency in all models for SA-1, SA-2, SA-4 and its enhancements, SA-8,
SA-8(33), SA-9, SA-9(2). Agency / Agency / Both for SA-3. Both / Both / Both for SA-5,
SA-10, SA-11, SA-15, SA-15(3), SA-22. Every row is Zero-cycle.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| SA-1, SA-2 | System and services acquisition policy and procedures for systems that process, store or transmit CJI, reviewed after security incidents; determine security and privacy requirements in mission planning; determine, document and allocate the resources to protect the system | P2 | Zero-cycle |
| SA-3 | Acquire, develop and manage the system using an agency documented system development life cycle that incorporates information security and privacy; define and assign security and privacy roles through the life cycle; integrate risk management into life cycle activities | P2 | Zero-cycle |
| SA-4 | The acquisition contract includes, explicitly or by reference: security and privacy functional requirements; strength of mechanism requirements; assurance requirements; the controls needed; documentation requirements and their protection; a description of the development and operating environments; allocation of responsibility for information security, privacy and supply chain risk management; acceptance criteria | P2 | Zero-cycle |
| SA-4(1), SA-4(2), SA-4(9), SA-4(10) | Require the developer to provide: a description of the functional properties of the controls; design and implementation information including security-relevant external system interfaces and high-level design; the functions, ports, protocols and services intended for use. Employ only products on the FIPS 201-approved products list for PIV capability | P2 | Zero-cycle |
| SA-5 | Administrator documentation (secure configuration, installation and operation; use and maintenance of security and privacy functions; known vulnerabilities in configuration and use of administrative or privileged functions) and user documentation (user-accessible security and privacy functions, secure use, user responsibilities); distribute to responsible personnel | P2 | Zero-cycle |
| SA-8, SA-8(33) | Apply agency documented security and privacy engineering principles in specification, design, development, implementation and modification; apply minimization, using only the PII necessary | P2 | Zero-cycle |
| SA-9 a.1 | Management control agreement (MCA): a governmental noncriminal justice agency (for example a city IT department) designated to perform criminal justice functions for a CJA signs an MCA "stipulating management control of the criminal justice function remains solely with the CJA" | P2 | Zero-cycle |
| SA-9 a.2 | CJIS Security Addendum: the uniform addendum, approved by the Director of the FBI (28 CFR 20.33 (a)(7)), to the agreement between a government agency and a private contractor. It authorizes access to CHRI, limits use to the purposes for which it is provided, ensures security and confidentiality consistent with regulations and the CJISSECPOL, and provides for sanctions. Private contractors that perform criminal justice functions for a CJA, or dispatching or data processing/information services for a governmental NCJA, get access under an agreement that identifies their purpose and scope and incorporates the CJISSECPOL. They "shall meet the same training and certification criteria required by governmental agencies performing a similar function", are subject to the same audit review as local user agencies, and acknowledge compliance by signing the CJIS Security Addendum Certification page. Only the FBI may modify the Addendum | P2 | Zero-cycle |
| SA-9 a.3, a.4 | Outsourcing Standards for Channeling and for Non-Channeling: cover Channelers and contractors performing noncriminal justice functions (civil fingerprint-based background checks and ancillary functions) under the Compact Council standards; a Channeler that directly accesses CJI allows FBI periodic penetration testing | P2 | Zero-cycle |
| SA-9 b, c | Define and document oversight and user roles for external services. Monitor provider compliance: agencies permit an inspection team to audit alleged security violations; "at a minimum, triennially audit all external service providers which have access to the information system"; authority for unannounced security inspections and scheduled audits of provider facilities; a CSA may audit contractor facilities on behalf of another CSA | P2 | Zero-cycle |
| SA-9(2) | Providers of any system with a local, network, or remote connection to an agency information system identify the functions, ports, protocols and other services required | P2 | Zero-cycle |
| SA-10 | Require the developer to: perform configuration management through design, development, implementation, operation and disposal; control the integrity of changes with access restrictions such as least privilege; implement only organization-approved changes; document approved changes and their security and privacy impact; track security flaws and flaw resolution and report findings | P2 | Zero-cycle |
| SA-11 | Require the developer, at all post-design stages, to: plan and implement ongoing security and privacy control assessments; perform system and regression testing at a level of comprehensive testing; produce evidence of the plan's execution and the test results; implement a verifiable flaw remediation process; correct flaws identified | P2 | Zero-cycle |
| SA-15 | Require the developer to follow a documented development process that explicitly addresses security and privacy requirements, identifies the standards and tools used, documents tool options and configurations, and manages the integrity of changes to the process and tools; review that process | P2 | Zero-cycle |
| SA-15(3) | Require the developer to perform a criticality analysis at the design, development, implementation and operational decision points, at the rigor of comprehensive testing (printed at SA-15(1) in v6.0) | P3 | Zero-cycle |
| SA-22 | Replace system components when support is no longer available from the developer, vendor or manufacturer; or provide continued support from the original manufacturer or original contracted vendor | P2 | Zero-cycle |

## Systems and communications protection (SC)

Cloud matrix: Both / Service Provider / Service Provider for SC-2, SC-4, SC-7, SC-7(5),
SC-7(8), SC-8, SC-8(1), SC-13, SC-17, SC-28, SC-28(1), SC-39. Service Provider in all models
for SC-7(4) and the SC-8 metadata statement. Both / Both / Both for SC-5, SC-7(3), SC-7(7),
SC-20 to SC-23. Agency / Agency / Both for SC-10 and SC-18. Agency / Both / Both for SC-12.
Agency in all models for SC-1, SC-7(24), SC-15.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| SC-1 | System and communications protection policy and procedures; review annually and after changes and security incidents | P2 | Zero-cycle |
| SC-2 | "Separate user functionality, including user interface services, from system management functionality" | P2 | Existing |
| SC-4 | "Prevent unauthorized and unintended information transfer via shared system resources" | P2 | Existing |
| SC-5 | Protect against or limit the effects of denial-of-service events (distributed denial of service, DNS denial of service, etc.) using boundary protection devices and intrusion detection or prevention devices | P2 | Zero-cycle |
| SC-7 | Monitor and control communications at the external managed interfaces and key internal managed interfaces; implement subnetworks for publicly accessible system components that are physically or logically separated from internal organizational networks; connect to external networks only through managed interfaces with boundary protection devices | P1 | Existing |
| SC-7(3), SC-7(7) | Limit the number of external network connections to the system; prevent split tunneling for remote devices connecting to organizational systems | P1 | 10/1/2024 |
| SC-7(4) | For each external telecommunication service: a managed interface; a traffic flow policy; protection of the confidentiality and integrity of transmitted information; each exception documented with its mission need and duration; exceptions reviewed annually, after any incident and after major changes; unauthorized control plane traffic prevented and filtered | P1 | 10/1/2024 |
| SC-7(5) | "Deny network communications traffic by default and allow network communications traffic by exception at boundary devices" for systems used to process, store, or transmit CJI | P1 | 10/1/2024 |
| SC-7(8) | Route internal communications traffic that may be proxied to untrusted networks through authenticated proxy servers at managed interfaces, except traffic specifically exempted | P1 | Existing |
| SC-7(24) | For systems that process PII: apply the applicable processing rules; monitor for permitted processing at external interfaces and key internal boundaries; document each processing exception; review and remove unsupported exceptions | P1 | 10/1/2024 |
| SC-8 | "Protect the confidentiality and integrity of transmitted information." Also: "Metadata derived from unencrypted CJI shall be protected in the same manner as CJI and shall not be used for any advertising or other commercial purposes by any cloud service provider or other associated entity" | P2 | Existing |
| SC-8(1) | Cryptographic mechanisms to prevent unauthorized disclosure and detect unauthorized changes or access to CJI during transmission | P2 | Existing |
| SC-10 | "Terminate the network connection associated with a communications session at the end of the session or after one (1) hour of inactivity." The same three safety exemptions as AC-11 apply (criminal justice conveyance; dispatch within a physically secure location; staffed receive only terminals) | P3 | Zero-cycle |
| SC-12 | Establish and manage cryptographic keys so that "encryption key generation, distribution, storage, access, and destruction is controlled by the agency" | P2 | Existing |
| SC-13 a | Determine the use of encryption for CJI in-transit when outside a physically secure location | P2 | Existing |
| SC-13 b | Use "cryptographic modules which are Federal Information Processing Standard (FIPS) 140-3 certified, or a FIPS validated algorithm for symmetric key encryption and decryption (FIPS 197 [AES]), with a symmetric cipher key of at least 256-bit strength for CJI in-transit" | P2 | Existing |
| SC-13 note | Subsequent versions of approved cryptographic modules under current review for FIPS 140-3 can be used in the interim until certification is complete. "FIPS 140-2 certificates will not be acceptable after September 21, 2026" | P2 | Existing |
| SC-15 | Prohibit remote activation of collaborative computing devices and applications; give an explicit indication of use to users physically present | P2 | Zero-cycle |
| SC-17 | Issue public key certificates under an agency-level certificate authority or obtain them from an approved service provider; include only approved trust anchors in trust stores or certificate stores | P2 | Existing |
| SC-18 | Define acceptable and unacceptable mobile code and mobile code technologies; authorize, monitor, and control the use of mobile code within the system | P3 | Zero-cycle |
| SC-20, SC-21, SC-22 | Name/address resolution: authoritative sources return data origin authentication and integrity verification artifacts and support a chain of trust between parent and child domains; resolvers request and verify them; the resolution service is fault-tolerant with internal and external role separation | P2 | Zero-cycle |
| SC-23 | "Protect the authenticity of communications sessions" | P2 | Zero-cycle |
| SC-28 (encryption) | Protect the confidentiality and integrity of CJI at rest "when outside physically secure locations using cryptographic modules which are certified FIPS 140-3 with a symmetric cipher key of at least 256-bit strength, or FIPS 197 with a symmetric cipher key of at least 256-bit strength". The SC-8 metadata rule is repeated here | P2 | Existing |
| SC-28 (cloud location) | "The storage of CJI, regardless of encryption status, shall only be permitted in cloud environments" (government or third-party/commercial datacenters) that are within the physical boundaries of an APB-member country (United States, U.S. territories, Indian Tribes, and Canada) and under the legal authority of an APB-member agency (United States federal, state or territory, Indian Tribe, or the Royal Canadian Mounted Police). Exchanges with foreign government agencies under international exchange agreements are excepted | P2 | Existing |
| SC-28(1) | Cryptographic mechanisms to prevent unauthorized disclosure and modification of CJI at rest on information systems and digital media outside physically secure locations | P2 | Existing |
| SC-39 | "Maintain a separate execution domain for each executing system process" | P2 | Existing |

Not in the companion: rows on virtualization or partitioning. The nearest requirements are
SC-2 (separate management functionality), SC-4 (shared resources), SC-7 b (separate
subnetworks for public components) and SC-39 (process isolation). Cloud-specific text is
limited to the SC-8 and SC-28 metadata and data-location statements. The mobile section
(5.20.1.1) still cites FIPS 140-2 and 128-bit keys for wireless access points; SC-13 and
SC-28 are the current rule for CJI.

## System and information integrity (SI)

Cloud matrix: Agency in all models for SI-1. Both / Service Provider / Service Provider for
every other SI row.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| SI-1 | System and information integrity policy and procedures; review annually and after security incidents | P2 | Zero-cycle |
| SI-2 a, c | Identify, report, and correct system flaws; install security-relevant software and firmware updates within the listed number of days after release | P1 | Existing |
| SI-2 c (time frames) | Critical 15 days; High 30 days; Medium 60 days; Low 90 days | P1 | 10/1/2024 |
| SI-2 b, d | Test updates for effectiveness and potential side effects before installation; incorporate flaw remediation into the configuration management process | P1 | 10/1/2024 |
| SI-2(2) | Determine whether components have applicable security-relevant updates installed, using vulnerability scanning tools at least monthly or following any security incident involving CJI or systems that handle it | P1 | 10/1/2024 |
| SI-3 | (a) Signature-based and/or nonsignature-based malicious code protection at system entry and exit points; (b) automatic updates as new releases are available; (c.1) "periodic scans of the system at least daily and real-time scans of files from external sources at network entry and exit points and on all servers and endpoint devices as the files are downloaded, opened, or executed"; (c.2) block or quarantine malicious code, take mitigating action, and alert administrators or security personnel; (d) address false positives | P1 | b, c.1: Existing; a, c.2, d: 10/1/2024 |
| SI-4 | Monitor the system to detect attacks and indicators of potential attacks (intrusion detection and prevention, malicious code protection, vulnerability scanning, audit record monitoring, network monitoring, firewall monitoring) and unauthorized local, network, and remote connections; identify unauthorized use through event logging; place monitoring strategically and ad hoc; analyze detected events and anomalies; adjust monitoring when risk changes; obtain legal opinion on monitoring activities; provide the monitoring tool logs to security personnel weekly | P1 | 10/1/2024 |
| SI-4(2), SI-4(5) | Automated tools and mechanisms to support near-real-time analysis of events; alert personnel with system monitoring responsibilities when system-generated indications of compromise or potential compromise occur | P1 | Existing |
| SI-4(4) | Define criteria for unusual or unauthorized activity; "monitor inbound and outbound communications traffic continuously" for it (malicious code, unauthorized use of legitimate code or credentials, signaling to external systems, unauthorized exporting of information) | P1 | Existing |
| SI-5 | Receive security alerts, advisories and directives from external sources (for example CISA, MS-ISAC, USCERT, hardware and software providers, federal and state advisories) on an ongoing basis; generate internal alerts as needed; issue them to personnel who implement, operate, maintain and use the system; implement security directives within established time frames or notify the issuer of the degree of noncompliance | P2 | Existing |
| SI-7 | Employ integrity verification tools to detect unauthorized changes to software, firmware, and information systems that contain or process CJI; on detection notify responsible personnel and implement incident response procedures | P1 | 10/1/2024 |
| SI-7(1) | Perform an integrity check at agency-defined transitional states or security relevant events "at least weekly or in an automated fashion" | P1 | 10/1/2024 |
| SI-7(7) | Incorporate detection of unauthorized changes to established configuration settings, or unauthorized elevation of system privileges, into the incident response capability | P1 | 10/1/2024 |
| SI-8, SI-8(2) | Spam protection mechanisms at system entry points, updated when new releases are available; automatically update spam protection mechanisms at least daily | P3 | SI-8: Existing; SI-8(2): Zero-cycle |
| SI-10 | Check the validity of "all inputs to web/application servers, database servers, and any system or application input that might receive or process CJI" | P1 | 10/1/2024 |
| SI-11 | "Generate error messages that provide information necessary for corrective actions without revealing information that could be exploited"; reveal error messages only to personnel with information security responsibilities | P3 | Zero-cycle |
| SI-12 | Manage and retain information within the system and information output from the system in accordance with applicable laws, regulations, policies and operational requirements | P3 | Existing |
| SI-12(1) | Limit PII processed in the information life cycle to the minimum necessary for the purpose for which it is collected (see Section 4.3) | P3 | Existing |
| SI-12(2) | Minimize the use of PII for research, testing, or training using "data obfuscation, randomization, anonymization, or use of synthetic data" | P3 | Zero-cycle |
| SI-12(3) | Dispose of, destroy, or erase information following the retention period as defined in MP-6 | P3 | Existing |
| SI-16 | Protect system memory from unauthorized code execution with "data execution prevention and address space layout randomization" | P2 | Zero-cycle |

The companion sets no retention period for records in SI-12: retention follows applicable
law and agency schedules. The only fixed periods in the source are audit records (AU-11,
one year), training records (AT-4, three years), change records (CM-3, two years) and
visitor records (PE-8, one year).

## Supply chain risk management (SR)

Cloud matrix: Agency in all models for SR-1, SR-2, SR-2(1), SR-5, SR-8. Service Provider in
all models for SR-10 and SR-12. Every row is Zero-cycle.

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| SR-1 | Supply chain risk management policy and procedures; review annually and after security incidents | P2 | Zero-cycle |
| SR-2, SR-2(1) | Supply chain risk management plan for systems used to process, store or transmit CJI, reviewed annually or as required and protected from disclosure; a supply chain risk management team | P3 | Zero-cycle |
| SR-5 | "Use preferred suppliers who can provide attestation or demonstration of compliance with state or federal standards" | P2 | Zero-cycle |
| SR-8 | Agreements and procedures with supply chain entities for notification of supply chain compromises to systems used to access, process, store, or transmit CJI | P3 | Zero-cycle |
| SR-10, SR-12 | Inspect systems or components used to access, process, store or transmit CJI on initial procurement and periodically as needed to detect tampering; dispose of CJI using the techniques and methods described in Media Protection (MP) | P3 | Zero-cycle |

## Mobile devices (5.20)

Cloud matrix: Agency / Agency / Agency for every row. Every row prints "Existing" in both
the Audit and the Priority column. Related AC rows: AC-18 (wireless), AC-19 and AC-19(5)
(mobile devices and full-device encryption), AC-20 b (personally owned devices).

| Control | Requirement in brief | Priority | Audit status |
|---|---|---|---|
| 5.20 | Establish usage restrictions and implementation guidance for mobile devices; authorize, monitor and control wireless access to the information system | Existing | Existing |
| 5.20.1.1 | 802.11: Wired Equivalent Privacy (WEP) and Wi-Fi Protected Access (WPA) "do not meet the requirements for FIPS 140-2 and shall not be used". For agency-managed access points with access to a network that processes unencrypted CJI, sixteen controls, including: test for rogue access points; keep a complete inventory of access points and 802.11 devices; place access points in secured areas; limit coverage to what is needed; authentication and encryption on the management interface; strong administrative passwords; change the default SSID, disable SSID broadcast, and keep agency-identifiable information out of the SSID; encryption key sizes of at least 128 bits with default shared keys replaced; disable ad hoc mode and nonessential management protocols; management access only via FIPS compliant secure protocols; enable logging and review logs at least monthly; insulate the wireless network from the wired infrastructure; clear configuration when disposing of access points | Existing | Existing |
| 5.20.1.2.1, 5.20.1.3 | Cellular service abroad: when devices are authorized to access CJI outside the U.S., inspect them before and after deployment to confirm controls are in place. Bluetooth: organizational security policy dictates the use of Bluetooth and its associated devices | Existing | Existing |
| 5.20.1.4 | Mobile hotspots on devices approved to access or store CJI: enable encryption; change the default SSID so it does not identify the device make or model or agency ownership; create a wireless network password (pre-shared key); enable port filtering or blocking if present; only allow connections from agency controlled devices; or use an MDM solution that provides the same security | Existing | Existing |
| 5.20.2 | Mobile Device Management (MDM): devices with any unauthorized changes (including rooted or jailbroken) "shall not be used to process, store, or transmit CJI at any time". For direct access to CJI from limited feature operating system devices: transfer CJI only between CJI authorized applications and storage areas, and run MDM with centralized administration that performs at least remote locking; remote wiping; setting and locking device configuration; detection of rooted and jailbroken devices; enforcement of folder or disk level encryption; application of mandatory policy settings; detection of unauthorized configurations; detection of unauthorized software or applications; ability to determine the location of agency controlled devices; prevention of unpatched devices from accessing CJI or CJI systems; automatic device wiping after a specified number of failed access attempts | Existing | Existing |
| 5.20.3 | Wireless devices at a minimum: apply available critical patches and upgrades as soon as they become available after necessary testing; use local device authentication; use advanced authentication or CSO approved compensating controls; "encrypt all CJI resident on the device"; "erase cached information, to include authenticators ... in applications, when session is terminated"; personal firewall and malicious code protection on full-featured operating system devices, or MDM that provides them from the agency level | Existing | Existing |
| 5.20.4.1, 5.20.4.2, 5.20.4.3 | Monitor mobile devices to ensure their patch and update state is current; have a process to approve the use of specific software or applications on smartphones and tablets that access CJI; a personal firewall on all devices with a full-feature operating system that manages program access to the Internet, blocks unsolicited requests to connect, filters incoming traffic by IP address or protocol and by destination ports, and maintains an IP traffic log | Existing | Existing |
| 5.20.5 | Additional or enhanced incident reporting and handling procedures for mobile devices, with special reporting for: loss of device control (by lock state and duration); total loss of device; device compromise; device loss or compromise outside the United States | Existing | Existing |
| 5.20.6 | "Access control (see Access Control (AC)) shall be accomplished by the application that accesses CJI" | Existing | Existing |
| 5.20.7.1 | Local device authentication is used to unlock a mobile device authorized to access CJI; the authenticator meets the IA requirements | Existing | Existing |
| 5.20.7.2, 5.20.7.2.1 | Advanced authentication is used when accessing CJI from an authorized mobile device unless the access is indirect. CSO-approved compensating controls require MDM first (5.20.2), must meet the intent of the requirement and give similar protection, and expire on the CSO approved date or when a compliant solution is implemented. Minimum compensating controls: possession and registration of an agency-issued smartphone or tablet; device certificates per 5.20.7.3; compliant authenticator protection on the secure location where CJI is stored | Existing | Existing |
| 5.20.7.3 | Device certificates or keys used in lieu of compensating controls are protected against extraction, configured for remote wipe on demand or self-deletion after a number of unsuccessful login or access attempts, and unlocked with a secure authenticator (password or PIN) | Existing | Existing |

<!-- VERIFY: 5.20.3 item 2 cross-references "Section 5.20.8.1" for local device authentication, but the companion prints local device authentication at 5.20.7.1. The section still uses the older term "advanced authentication"; how it maps to IA-2(1), IA-2(2) and AAL2 should be confirmed in the policy PDF. -->

## Cloud responsibility for a SaaS RMS

The matrix is written from the point of view of an agency buying a cloud service. When the
agency consumes the RMS as SaaS, read the SaaS column: "Service Provider" is the RMS vendor
together with whatever hosting the vendor uses. The source does not split responsibility
between a SaaS vendor and the infrastructure provider under it. The IaaS column shows what
a customer keeps when it runs its own software on rented infrastructure, which is a
reasonable guide to what the vendor keeps relative to AWS, but that reading is an inference
and not a statement in the source. Whatever the cell says, "The Agency is always ultimately
accountable to ensure Policy compliance."

| SaaS column says | Kinds of controls | Representative control IDs |
|---|---|---|
| Service Provider | Audit record generation, content, time stamps, storage, protection and retention | AU-2, AU-3, AU-3(1) a to d, AU-4, AU-8, AU-9, AU-9(4), AU-11, AU-12 |
| Service Provider | Continuous monitoring and internal connections | CA-7, CA-7(1), CA-7(4), CA-9 |
| Service Provider | Baseline automation, rollback versions, component inventory | CM-2(2), CM-2(3), CM-8, CM-8(1), CM-8(3) |
| Service Provider | Vulnerability scanning and remediation | RA-5, RA-5(2), RA-5(5) |
| Service Provider | Boundary protection, isolation, encryption in transit and at rest, certificates, data location | SC-2, SC-4, SC-7, SC-7(4), SC-7(5), SC-7(8), SC-8, SC-8(1), SC-13, SC-17, SC-28, SC-28(1), SC-39 |
| Service Provider | Patching, malicious code, monitoring, alerts, integrity, input validation, error handling, retention, memory protection | Every SI row except SI-1 (SI-2 to SI-16) |
| Service Provider | Tamper inspection and disposal | SR-10, SR-12 |
| Both | All access control: accounts, least privilege, lockout, banner, device lock, remote access, sharing | Every AC row (AC-1 to AC-22) |
| Both | MFA, authenticators, passwords, sessions, re-authentication, identifiers, identity proofing | IA-2(1), IA-2(2), IA-2(8), IA-3, IA-4, IA-5, IA-5(1), IA-6, IA-11, IA-12 |
| Both | Audit review, failure alerts, analysis and reporting | AU-1, AU-5, AU-6, AU-6(1), AU-6(3), AU-7, AU-7(1), AU-3(3) |
| Both | Change control, settings, least functionality | CM-1, CM-2, CM-3, CM-3(2), CM-5, CM-6, CM-7, CM-7(5) |
| Both | Contingency planning, backup and recovery | Every CP row (CP-1 to CP-10(2)) |
| Both | Training, incident response, maintenance, physical protection, media handling | Every AT, IR, MA and PE row; MP-2 to MP-7 |
| Both | Termination, transfer, external personnel notification | PS-4, PS-5, PS-7 d, PS-9 |
| Both | Risk assessment, public vulnerability reporting | RA-3, RA-5(11) |
| Both | Secure development, documentation, unsupported components | SA-3, SA-5, SA-10, SA-11, SA-15, SA-15(3), SA-22 |
| Both | Denial-of-service protection, network disconnect, key management, mobile code, DNS, session authenticity | SC-5, SC-7(3), SC-7(7), SC-10, SC-12, SC-18, SC-20 to SC-23 |
| Agency | Unique identification of users, ORI use, IA policy | IA-0, IA-1, IA-2 |
| Agency | Agreements, secondary dissemination, authorization to operate, plan of action | 5.1 to 5.1.2.1, CA-3, CA-5, CA-6 |
| Agency | Personnel screening, access agreements, sanctions | PS-1, PS-2, PS-3, PS-6, PS-7 a to c and e, PS-8 |
| Agency | Acquisition contracts, Security Addendum, provider audits | SA-1, SA-2, SA-4, SA-8, SA-9, SA-9(2) |
| Agency | Plans, categorization, impact analysis, location of CJI, user-installed software | PL-1, PL-2, PL-4, PL-8, RA-1, RA-2, RA-7, RA-9, CM-4, CM-9, CM-10, CM-11, CM-12 |
| Agency | PII processing at boundaries, collaborative devices, family policies, supply chain plan | SC-1, SC-7(24), SC-15, SI-1, MP-1, SR-1, SR-2, SR-5, SR-8 |
| Agency | The four III log identity items; all mobile device rules | AU-3(1) e items 1 to 4; 5.20 to 5.20.7.3 |
| CJIS/CSO | CSA and CSO duties, central policy management, baseline selection | 3.2.1, most of 3.2.2, 3.2.8, 3.2.10, 3.2.13, PL-9, PL-10, PL-11 |
| TBD | None in this extraction. The introduction says some modernized controls are unassigned, so check the PDF for aqua cells | none found |

Points that surprise people:

- MFA and passwords (IA-2(1), IA-2(2), IA-5) are "Both" in SaaS: the vendor builds the
  mechanism, the agency enrols and manages its users. Plain IA-2 is "Agency".
- Key management (SC-12) is Agency / Both / Both, and its text says key generation,
  distribution, storage, access and destruction are "controlled by the agency". A SaaS
  design in which only the vendor holds the keys needs the CSA's view.
- Screening (PS-3) and the Security Addendum (SA-9) are "Agency" even though they are about
  vendor staff: the agency has to fingerprint the vendor's people, get the Addendum signed
  and audit the provider at least triennially.
- Audit logging splits: producing, protecting and retaining the records is the provider's
  job in SaaS (AU-2, AU-9, AU-11), while the weekly review (AU-6) is shared.

## What changed in v6.1

Transcribed from the "Summary of Changes" page and the preamble of the companion.

- Preamble: "Recommended changes to version 6.0 of the CJIS Security Policy (CSJISECPOL)
  were approved by the Advisory Policy Board (APB) in June 2025 and subsequently approved
  by the Director, FBI. The Policy contains current requirements carried over from previous
  versions along with newly approved requirements for agencies to implement."
- APB Approved Changes, Version 6.1:
  1. "Addressing Omissions, Corrections, and Additions to the Modernized CJIS Security
     Policy (CJISSECPOL) Part 1, Spring 2025, APB#16, SA#1: update sections with approved
     changes."
  2. The same title, "Part 2, Spring 2025, APB#16, SA#2: update sections with approved
     changes."
  3. The same title, "Part 3, Spring 2025, APB#16, SA#3: update sections with approved
     changes."
- Administrative Changes:
  1. "Administrative Changes approved by the Security and Access Subcommittee on November
     14, 2025." Note in the source: "Administrative changes are vetted through the Security
     and Access Subcommittee and not the entire APB process."
- The page ends with a "KEY TO APB APPROVED CHANGES" line that only shows the citation
  format (its example is "Modernizing Personnel Security (PS) in the CJISSECPOL, Spring
  2024, APB#11, SA#7").

What the table itself shows: the companion carries a "Ver 6.0 Location" and a "Ver 6.1
Location" column for every row. The only row where the two differ is the developer
criticality analysis, which moved from SA-15(1) to SA-15(3). No row is flagged as a new
requirement in the first two columns.

<!-- VERIFY: the preamble says the Summary of Changes page "lists the sections with changes", but the extracted text contains only the items above and no per-section list. Check the PDF for a section list lost in extraction before telling anyone that nothing else changed in v6.1. -->

## Application checklist

Each item traces to the control IDs in parentheses. "Must" here means the source has a
shall statement for it; whether it is sanctionable yet is in the tables above.

### Authentication and sessions

- [ ] Give every user a unique identifier and authenticate it before any access, so that every action can be tied to one person (IA-2).
- [ ] Require multi-factor authentication for every privileged and non-privileged account, using a multi-factor authenticator or a password plus a possession-based authenticator, with at least one replay-resistant factor (IA-2(1), IA-2(2), IA-2(8), IA-5 j).
- [ ] Accept user-chosen passwords of at least 8 characters, allow long passphrases with spaces and all printable characters, never truncate, and offer no password hints or knowledge questions (IA-5(1)(a)(3), IA-5(1)(a)(5), IA-5(1)(a)(7), IA-5(1)(a)(8), IA-5(1)(a)(9)).
- [ ] Check new and changed passwords against a list of commonly used, expected or compromised passwords, tell the user why one is rejected, refresh the list quarterly and recheck existing passwords against it quarterly (IA-5(1)(a)(1), IA-5(1)(a)(10) to (13)).
- [ ] Store passwords only as a salted hash from a suitable one-way key derivation function with a salt of at least 32 bits (IA-5(1)(a)(18) to (21)).
- [ ] Lock the account after five consecutive invalid logon attempts within 15 minutes and keep it locked until an administrator releases it (AC-7, IA-5(1)(a)(14)).
- [ ] Force a password change on evidence of compromise and require a new password immediately on account recovery (IA-5(1)(a)(2), IA-5(1)(a)(15)).
- [ ] Require re-authentication after 30 minutes of inactivity, at least every 12 hours, when roles, authenticators or credentials change, and when privileged functions are executed, enforced on the server and not by cookie expiry (IA-5 j (10), IA-5 j (11), IA-5 o, IA-11).
- [ ] Generate the session secret on the server after authentication with at least 64 bits of entropy, never persist it across restarts, invalidate it at logout, mark cookies Secure with the narrowest host and path scope, and verify a session-bound identifier on requests so outside actions cannot affect the session (IA-5 o, AC-12, SC-23).
- [ ] Lock the display after at most 30 minutes of inactivity behind a pattern-hiding screen, with configuration for the exempt device classes (AC-11, AC-11(1)).
- [ ] Show the system use notification before logon with its four required statements and keep it on screen until the user acknowledges it (AC-8).
- [ ] Mask authentication input, and if one-time codes or out-of-band factors are offered use codes of at least 6 decimal digits that are accepted once and never deliver them by email or VoIP (IA-6, IA-5(1)(c), IA-5(1)(d)).

### Authorization and accounts

- [ ] Enforce role and permission checks on the server for every operation and prevent ordinary users from executing privileged functions (AC-3, AC-6, AC-6(10)).
- [ ] Provide separate privileged roles or accounts and a separate management surface for administration, support separation of duties, and log every privileged function executed (AC-5, AC-6(2), AC-6(5), AC-6(9), SC-2).
- [ ] Record for each account its authorized user, group and role membership, privileges and the AC-2(d)(3) attributes the agency uses, and require approval before an account is created (AC-2).
- [ ] Audit account creation, modification, enabling, disabling and removal automatically, disable accounts that have expired or been inactive for 90 calendar days within one week, and remove temporary and emergency accounts within 72 hours (AC-2(2), AC-2(3), AC-2(4)).
- [ ] Give administrators a way to disable an account and revoke its sessions and authenticators at once, to meet the 30 minute limit for high-risk individuals and the 24 hour limit on termination (AC-2(13), PS-4).
- [ ] Never reissue a user identifier within one year, and mark each user as agency or non-agency (IA-4, IA-4(4)).
- [ ] Keep each agency's data isolated on shared infrastructure and never send CJI unencrypted across a public network (SC-4, AC-4).

### Audit logging

- [ ] Log every successful and unsuccessful logon attempt, use of access, create, write, delete or change permission, password change attempt, privileged account action, and attempt to access, modify or destroy the audit log (AU-2, AU-12).
- [ ] Put in every audit record the event type, a time stamp to hundredths of a second in UTC or with an explicit offset, where it occurred, its source, its outcome, the identity involved, the session or transaction duration, source and destination addresses and the object or file name (AU-3, AU-3(1), AU-8).
- [ ] Make audit records tamper-resistant, restrict who can manage logging, and alert on unauthorized access, modification or deletion (AU-9, AU-9(4)).
- [ ] Retain audit records for at least one year with storage sized for it, and alert the responsible staff within one hour if audit logging fails (AU-4, AU-5, AU-11).
- [ ] Provide search, sort, filter and report tools over audit records that do not alter their content or order, so the agency can do its weekly review (AU-6, AU-7, AU-7(1)).
- [ ] Log each secondary dissemination of CHRI with requestor and recipient, and keep PII in audit records to the minimum needed (CA-3, AU-3(1), AU-3(3)).

### Data protection

- [ ] Encrypt CJI in transit with FIPS 140-3 certified modules or FIPS 197 AES with a key of at least 256 bits, and do not rely on FIPS 140-2 certificates after September 21, 2026 (SC-8, SC-8(1), SC-13, AC-17(2)).
- [ ] Encrypt CJI at rest outside a physically secure location, backups included, with FIPS 140-3 certified modules or FIPS 197 and a key of at least 256 bits (SC-28, SC-28(1), CP-9(8)).
- [ ] Store CJI only in cloud facilities inside the United States, U.S. territories, Indian Tribes or Canada, and never use CJI-derived metadata for advertising or other commercial purposes (SC-28, SC-8).
- [ ] Keep encryption key generation, distribution, storage, access and destruction under the agency's control (SC-12).
- [ ] Use synthetic or obfuscated data in test, training and demo environments and collect only the PII the function needs (SI-12(1), SI-12(2), SA-8(33)).

### Application security and integrity

- [ ] Validate all input to web, application and database servers, and return error messages that help the user without revealing exploitable detail (SI-10, SI-11).
- [ ] Follow a documented secure development life cycle with configuration management, security and regression testing and tracked flaw remediation, and keep the evidence (SA-3, SA-10, SA-11, SA-15).
- [ ] Detect unauthorized changes to deployed software and configuration at least weekly or automatically, and keep every component on a supported version (SI-7, SI-7(1), SA-22).

### Operations and hosting

- [ ] Scan the system and hosted application for vulnerabilities at least monthly and remediate within 15 days (critical), 30 days (high), 60 days (medium) or 90 days (low) (RA-5, SI-2, SI-2(2)).
- [ ] Put public-facing components in a separate subnetwork behind deny-by-default boundary devices, with denial-of-service protection and a limited number of external connections (SC-7, SC-7(3), SC-7(5), SC-5).
- [ ] Run malicious code protection with at least daily scans and real-time scanning, and monitor for attacks and unauthorized connections with near-real-time analysis and alerts (SI-3, SI-4, SI-4(2), SI-4(5)).
- [ ] Keep a baseline configuration with at least one previous version for rollback, a component inventory, only essential functions, and tested, approved, documented changes with records kept two years (CM-2, CM-2(3), CM-3, CM-3(2), CM-7, CM-8).
- [ ] Back up data, system state and documentation, test the backups, keep them at a separated alternate storage site, and be able to recover to a known state with transaction recovery (CP-6, CP-9, CP-9(1), CP-10, CP-10(2)).
- [ ] Report suspected incidents within one hour of discovery through a defined incident handling process, publish a vulnerability reporting channel, and tell the agency within 24 hours when vendor staff with access leave or transfer (IR-4, IR-6, RA-5(11), PS-7).

### Things that are the agency's procedural responsibility

The software should support these but cannot satisfy them.

- [ ] Fingerprint-based record checks and access approval for everyone given access, vendor staff included, before access is granted (PS-3).
- [ ] Signed agreements: user agreements, management control agreements and the CJIS Security Addendum with each private contractor, reviewed at least triennially, and a triennial audit of each external provider (5.1.1, CA-3, SA-9).
- [ ] Security awareness and role-based training before access and annually, with records kept at least three years (AT-2, AT-3, AT-4).
- [ ] Weekly review of audit records and annual review of accounts and privileges, using reports the application provides (AU-6, AC-2, AC-6(7)).
- [ ] Policies, the system security plan, risk assessment, control assessments, the plan of action, physical and media protection, and mobile device management (AC-1, PL-2, RA-3, CA-2, CA-5, PE-3, MP-6, 5.20.2).

## Caveats

- This is a digest of the requirements companion document, not the policy. The companion
  carries the shall statements but not the policy's definitions, discussion, appendices or
  figures. Quote the policy, not this file, in anything contractual.
- CJIS requirements are minimums (1.3). The CSA, state law and the agency can be stricter,
  and the CSA decides what is acceptable in its state. Confirm any design that depends on a
  parameter here with the agency's CSA.
- Version and date: CJIS Security Policy version 6.1; companion dated 06/25/2026. Earlier
  versions differ on passwords, lockout, encryption strength and time limits. Do not mix
  numbers from older versions or from memory into designs based on this file.
- The source is a text extraction of a wide colour-coded table. Anything marked
  `<!-- VERIFY: ... -->` needs checking against the PDF, and so does any cloud matrix value
  a decision depends on, because colour (including aqua TBD cells) did not survive
  extraction.

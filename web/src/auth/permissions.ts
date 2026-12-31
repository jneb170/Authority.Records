// Permission names as the server declares them (Modules.Records.Application/Abstractions/Permissions.cs).
// The UI uses them only to hide what the server would refuse; the server still decides (a 403 is handled anyway).
export const Permissions = {
  recordsRead: 'records.read',
  incidentRead: 'incident.read',
  incidentWrite: 'incident.write',
  incidentDelete: 'incident.delete',
  incidentReopen: 'incident.reopen',
  incidentArchive: 'incident.archive',
  incidentVoid: 'incident.void',
  incidentApprove: 'incident.approve',
  // Records' own check of an approved report (post-MVP item 14), where the agency has it on.
  incidentRecordsCheck: 'incident.records-check',
  incidentClear: 'incident.clear',
  // Correcting a report's incident number, with a reason (owner, 14 Dec): read only on every edit otherwise.
  incidentCorrectNumber: 'incident.correct-number',
  nibrsReport: 'nibrs.report',
  // Sending the agency's NIBRS submissions (roadmap 1.15): restricted access, held agency-wide only.
  nibrsSubmit: 'nibrs.submit',
  caseRead: 'case.read',
  caseWork: 'case.work',
  caseSupervise: 'case.supervise',
  arrestRead: 'arrest.read',
  arrestWrite: 'arrest.write',
  arrestDelete: 'arrest.delete',
  arrestApprove: 'arrest.approve',
  recordsWrite: 'records.write',
  recordsDelete: 'records.delete',
  recordsPrint: 'records.print',
  recordsExport: 'records.export',
  citationRead: 'citation.read',
  citationWrite: 'citation.write',
  citationDelete: 'citation.delete',
  nameRead: 'name.read',
  nameWrite: 'name.write',
  nameDelete: 'name.delete',
  nameMerge: 'name.merge',
  locationRead: 'location.read',
  locationWrite: 'location.write',
  chargeRead: 'charge.read',
  picklistRead: 'picklist.read',
  configRead: 'config.read',
  locationDelete: 'location.delete',
  propertyRead: 'property.read',
  propertyWrite: 'property.write',
  propertyDelete: 'property.delete',
  // Roadmap 1.11: evidence custody. Read takes a scope (own, assigned, unit, division, agency); the server applies it.
  evidenceRead: 'evidence.read',
  evidenceIntake: 'evidence.intake',
  evidenceCustody: 'evidence.custody',
  evidenceApproveDisposition: 'evidence.approve-disposition',
  evidenceHold: 'evidence.hold',
  evidenceAudit: 'evidence.audit',
  evidenceManage: 'evidence.manage',
  // Roadmap 3.3: the court order register. Only an evidence request's basis reads it here (its own screens are not built).
  courtOrderRead: 'court-order.read',
  vehicleRead: 'vehicle.read',
  vehicleWrite: 'vehicle.write',
  vehicleDelete: 'vehicle.delete',
  vehicleSupervise: 'vehicle.supervise',
  protectionOrderRead: 'protection-order.read',
  protectionOrderWrite: 'protection-order.write',
  protectionOrderServe: 'protection-order.serve',
  protectionOrderConfidential: 'protection-order.confidential',
  protectionOrderDelete: 'protection-order.delete',
  warrantRead: 'warrant.read',
  warrantServe: 'warrant.serve',
  warrantRecall: 'warrant.recall',
  warrantWrite: 'warrant.write',
  warrantValidate: 'warrant.validate',
  warrantConfidential: 'warrant.confidential',
  warrantDelete: 'warrant.delete',
  // Field contacts (roadmap 1.17): stops, detentions and other contacts. Moving a link to another name asks for the write.
  fieldContactRead: 'fieldcontact.read',
  fieldContactWrite: 'fieldcontact.write',
  fieldContactReview: 'fieldcontact.review',
  fieldContactDelete: 'fieldcontact.delete',
  /** Holds, the retention queue and disposal. */
  fieldContactManage: 'fieldcontact.manage',
  // The agency's area layers and their boundaries (roadmap 1.12, D27): load, put in force, work reports' areas out again.
  adminGeofile: 'admin.geofile',
  // Reports (roadmap 1.21, D27): run the standard reports and the analytics page; figures per officer or investigator;
  // the builder; and outputs released outside the agency.
  reportsRun: 'reports.run',
  reportsBuild: 'reports.build',
  reportsOfficer: 'reports.officer',
  reportsPublic: 'reports.public',
  // Records release (roadmap 1.19, D23): read the request log, log and work requests, prepare copies, issue them; and,
  // in the core records module, record a victim's pseudonym and its duties.
  releaseRead: 'release.read',
  releaseWrite: 'release.write',
  releasePrepare: 'release.prepare',
  releaseIssue: 'release.issue',
  recordsPseudonym: 'records.pseudonym',
  // Restricted access (roadmap 1.3, PR 4c): mark a record Sensitive or Internal, or set a unit's default restriction
  // (record.restrict, a Supervisor's by default, not the Admin's); and the categories, each needed to set, change or clear
  // that category.
  recordRestrict: 'record.restrict',
  restrictedSensitive: 'restricted.sensitive',
  restrictedInternal: 'restricted.internal',
  // The interface engine (roadmap 1G.0): see the connections and what became of their messages; set one up; turn one on,
  // pause or retire it; make, replace and revoke the keys its system calls in with (PR 11); have a message processed again
  // (PR 9); open what a message (or a mapping's sample) carries.
  interfaceRead: 'interface.read',
  interfaceConfigure: 'interface.configure',
  interfaceActivate: 'interface.activate',
  interfaceKeys: 'interface.keys',
  interfaceReplay: 'interface.replay',
  interfaceContent: 'interface.content',
  // See and print what was sent to other systems and what was held back (PR 14).
  interfaceAudit: 'interface.audit',
  // Work the queue of what other systems suggest, and import a day's file; see dispatch's calls; see a call's caller and
  // remarks (PR 8).
  interfaceReview: 'interface.review',
  callRead: 'call.read',
  callRemarks: 'call.remarks',
  // State and national lookups (roadmap 1G.1): run one; ask for criminal history, once that exists; put an
  // answer on a record and open one; write down who it was passed on to; read the lookup log; keep the operators' records;
  // set the module up.
  lookupRun: 'lookup.run',
  lookupHistory: 'lookup.history',
  lookupFile: 'lookup.file',
  lookupAnswers: 'lookup.answers',
  lookupDisseminate: 'lookup.disseminate',
  lookupAudit: 'lookup.audit',
  lookupOperators: 'lookup.operators',
  lookupConfigure: 'lookup.configure',
  adminPicklists: 'admin.picklists',
  // Loading an official NCIC code table into a picklist (an Admin's by default; a Supervisor keeps the picklists without it).
  adminCodeTables: 'admin.code-tables',
  adminCharges: 'admin.charges',
  chargeSeed: 'charge.seed',
  adminConfig: 'admin.config',
  adminMaintenance: 'admin.maintenance',
  adminAgencies: 'admin.agencies',
  adminUsers: 'admin.users',
  adminRoles: 'admin.roles',
  // The agency's structure (roadmap 1.3): units, shifts and who is assigned where. Modules limited to units stay with
  // admin.roles (1.3R, R23).
  adminOrg: 'admin.org',
  adminNameIndex: 'admin.name-index',
  auditRead: 'audit.read',
  // Jurisdiction-level: held by a jurisdiction admin (Admin with no home agency), never by an agency role.
  agencySetUp: 'jurisdiction.agency-setup',
  jurisdictionSettings: 'jurisdiction.settings',
  superJurisdictions: 'super.jurisdictions',
  superAuditRead: 'super.audit-read',
} as const;

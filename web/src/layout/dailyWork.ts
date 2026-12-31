// The places a person's own job uses, which their menu opens with under "Daily work" (navigation.tsx, `menuGroups`), after
// Home and Search. Permission says what a person may open; this says what they come to the menu for. A role is given wide
// permissions for coverage (a sergeant may work the records unit's queues at night), so a menu that shows every one of them
// alike is two screens long. Everything else they may open stays in its group, one press away, and nothing here opens a
// page: a place the person may not open is not in their menu, so it is not under Daily work either.
//
// The pages the host still serves draw the same menu, from the copy of these lists in Shared/menu.json (hostFrame.test.tsx,
// `npm run menu`), worked out the same way by `HostMenu.DailyPlaces`.
import { Permissions } from '../auth/permissions';

const recordsUnit = [
  '/incidents',
  '/arrests',
  '/names',
  '/incoming',
  '/release',
  '/incidents/records-check',
  '/nibrs/queue',
  '/names/duplicates',
];

/**
 * The places of each standard role (`RoleNames`), the ones it uses most first, by their entry's address. Somebody with
 * several roles gets the places of each, in this order of roles.
 */
export const placesOfRole: Readonly<Record<string, readonly string[]>> = {
  Officer: ['/incidents', '/arrests', '/citations', '/field-contacts', '/calls', '/names', '/vehicles'],
  Supervisor: ['/incidents', '/arrests', '/citations', '/field-contacts', '/calls', '/cases', '/reports'],
  Investigator: ['/cases', '/incidents', '/arrests', '/names', '/vehicles', '/evidence', '/warrants'],
  InvestigationsSupervisor: ['/cases', '/incidents', '/arrests', '/names', '/warrants', '/reports'],
  Records: recordsUnit,
  RecordsSupervisor: recordsUnit,
  // Each held beside a role that reads records, normally Records: its own work has no entry in the menu.
  CustodianOfRecords: [],
  RecordsManagementOfficer: [],
  EvidenceTechnician: ['/evidence', '/property', '/incidents', '/names'],
  Command: ['/reports', '/analytics', '/reports/public', '/incidents', '/cases'],
  Analyst: ['/reports', '/analytics', '/incidents', '/calls', '/field-contacts', '/admin/areas'],
  Admin: [
    '/admin/users',
    '/admin/roles',
    '/admin/personnel',
    '/admin/picklists',
    '/admin/configurations',
    '/admin/interfaces',
    '/admin/logs',
  ],
  Dispatcher: ['/calls', '/names', '/locations', '/vehicles', '/warrants', '/protection-orders'],
  Auditor: ['/admin/logs', '/evidence', '/admin/interfaces'],
  InternalAffairs: ['/incidents', '/arrests', '/names', '/reports'],
};

/**
 * For a role the agency made, which these lists cannot name: the permissions that make a kind of work somebody's job, and
 * its places. They count beside a standard role too, so an officer who also has the agency's "Property room" role gets both.
 */
export const placesOfJob: Readonly<Record<string, readonly string[]>> = {
  [Permissions.caseSupervise]: ['/cases'],
  [Permissions.evidenceCustody]: ['/evidence', '/property'],
  [Permissions.releasePrepare]: ['/release'],
  [Permissions.incidentRecordsCheck]: ['/incidents/records-check'],
  [Permissions.nibrsSubmit]: ['/nibrs/queue', '/nibrs/submissions'],
  [Permissions.adminUsers]: ['/admin/users', '/admin/roles'],
  [Permissions.interfaceConfigure]: ['/admin/interfaces'],
};

/**
 * And what somebody writes or decides, only where none of their roles has places above: many standard roles may write for coverage
 * what is not their daily work, and the permissions are the person's, not each role's.
 */
export const placesOfWriting: Readonly<Record<string, readonly string[]>> = {
  [Permissions.incidentWrite]: ['/incidents'],
  [Permissions.arrestWrite]: ['/arrests'],
  [Permissions.citationWrite]: ['/citations'],
  [Permissions.fieldContactWrite]: ['/field-contacts'],
  [Permissions.caseWork]: ['/cases'],
  [Permissions.nameWrite]: ['/names'],
  [Permissions.warrantWrite]: ['/warrants'],
  [Permissions.interfaceReview]: ['/incoming'],
  [Permissions.nameMerge]: ['/names/duplicates'],
};

/** The addresses of the person's daily places, the first first. The menu shows those it has an entry for. */
export function dailyPlaces(roles: readonly string[], permissions: readonly string[]): string[] {
  const standard = Object.keys(placesOfRole).filter((role) => roles.includes(role));
  const held = (places: Readonly<Record<string, readonly string[]>>) =>
    Object.entries(places).flatMap(([permission, to]) => (permissions.includes(permission) ? to : []));
  const made = roles.filter((role) => !standard.includes(role)).length > 0;
  const theirs = standard.flatMap((role) => placesOfRole[role] ?? []);
  return [
    ...new Set([
      ...theirs,
      // Custodian of records is a standard role with no places: beside it, the agency's own role is still their daily work.
      ...(made && theirs.length === 0 ? held(placesOfWriting) : []),
      ...(made ? held(placesOfJob) : []),
    ]),
  ];
}

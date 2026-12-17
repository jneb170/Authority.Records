// The arrestee code lists as GET /citations/nibrs/code-lists answers them, cut to what the tests use.
import type { ArresteeCodeList, ArresteeCodeLists, ArresteeReport } from './arrestee';

const list = (
  dataElement: string,
  codes: [string, string][],
  maxValues = 1,
  standAlone: string[] = [],
): ArresteeCodeList => ({
  dataElement,
  name: dataElement,
  codes: codes.map(([code, meaning]) => ({ code, meaning })),
  maxValues,
  standAlone,
  exclusions: [],
  default: null,
});

export const arresteeLists: ArresteeCodeLists = {
  typeOfArrest: list('DE 43', [
    ['O', 'On-View Arrest'],
    ['S', 'Summoned/Cited (not taken into custody)'],
    ['T', 'Taken Into Custody'],
    ['X', 'Not reported here: another agency reports this arrest'],
  ]),
  multipleArresteeSegments: list('DE 44', [
    ['C', 'Count Arrestee'],
    ['M', 'Multiple'],
    ['N', 'Not Applicable'],
  ]),
  arrestOffenses: [
    { code: '13B', name: 'Simple Assault', group: 'Group A' },
    { code: '90D', name: 'Driving Under the Influence', group: 'Group B' },
    { code: '90Z', name: 'All Other Offenses', group: 'Group B' },
  ],
  armedWith: list(
    'DE 46',
    [
      ['01', 'Unarmed'],
      ['12', 'Handgun'],
      ['16', 'Lethal Cutting Instrument'],
    ],
    2,
    ['01'],
  ),
  automaticWeapons: ['11', '12', '13', '14', '15'],
  ageCodes: list('DE 47', [
    ['99', 'Over 98 Years Old'],
    ['00', 'Unknown'],
  ]),
  sex: list('DE 48', [
    ['F', 'Female'],
    ['M', 'Male'],
    ['U', 'Unknown'],
  ]),
  race: list('DE 49', [
    ['W', 'White'],
    ['B', 'Black or African American'],
  ]),
  ethnicity: list('DE 50', [
    ['H', 'Hispanic or Latino'],
    ['N', 'Not Hispanic or Latino'],
  ]),
  residentStatus: list('DE 51', [
    ['R', 'Resident'],
    ['N', 'Nonresident'],
    ['U', 'Unknown'],
  ]),
  juvenileDisposition: list('DE 52', [
    ['H', 'Handled Within Department'],
    ['R', 'Referred to Other Authorities'],
  ]),
};

/** A report with nothing in it: a record not reported, with no incidents, findings or status. */
export const emptyReport = (recordId: string): ArresteeReport => ({
  kind: 'Citation',
  recordId,
  details: { armedWith: [] } as ArresteeReport['details'],
  suggestions: {
    typeOfArrest: 'S',
    arrestOffenseCode: null,
    arrestOffenseCandidates: [],
    age: null,
    sex: null,
    race: null,
    ethnicity: null,
  },
  reportKind: 'NotReportedYet',
  onceReportedKind: 'GroupB',
  notReportedReason: null,
  transactionNumber: null,
  arrestDate: null,
  isPrimary: null,
  records: [],
  incidents: [],
  findings: [],
  errorCount: 0,
  warningCount: 0,
  reportStatus: null,
});

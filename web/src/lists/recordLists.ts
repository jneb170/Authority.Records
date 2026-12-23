// The record lists a person may set up for themselves (roadmap 3.11 PR 9b): the columns each may leave out, by the id its screen
// gives them, and the filters it may start with. The server keeps the choices and holds the same sets (`ListSettings`,
// ListSettings.cs, which says what is left out of them and why); RecordListSettingsTests.cs holds the two together, and
// recordLists.test.ts holds these to the screens' own columns.

import { Permissions } from '../auth/permissions';

export interface ListColumn {
  id: string;
  label: string;
  /** The permission the list asks before it shows the column to anybody. */
  needs?: string;
}

export interface ListFilter {
  id: string;
  label: string;
  /** What it puts in the list's address. None for the list's own start. */
  search?: Readonly<Record<string, string | boolean>>;
}

export interface RecordList {
  id: string;
  /** The list's route, by which the menu's entry gives its name and who may open it. */
  to: string;
  columnsKey: string;
  columns: readonly ListColumn[];
  filterKey?: string;
  /** The list's own start first. */
  filters?: readonly ListFilter[];
  /** The filters show more than the list's own start, so there is nothing hidden to say. */
  widens?: true;
}

export const recordLists = [
  {
    id: 'incidents',
    to: '/incidents',
    columnsKey: 'IncidentListColumns',
    columns: [
      { id: 'recordNumber', label: 'ID' },
      { id: 'description', label: 'Description' },
      { id: 'arrests', label: 'Arrests', needs: Permissions.arrestRead },
      { id: 'lock', label: 'Lock' },
      { id: 'reportingOfficer', label: 'Officer' },
      { id: 'created', label: 'Created' },
    ],
    filterKey: 'IncidentListFilter',
    filters: [
      { id: 'All', label: 'Every current report' },
      { id: 'Draft', label: 'Draft', search: { status: 'Draft' } },
      { id: 'Open', label: 'Open', search: { status: 'Open' } },
      { id: 'Closed', label: 'Closed', search: { status: 'Closed' } },
    ],
  },
  {
    id: 'calls',
    to: '/calls',
    columnsKey: 'CallListColumns',
    columns: [
      { id: 'received', label: 'Received' },
      { id: 'type', label: 'Type' },
      { id: 'where', label: 'Address' },
      { id: 'units', label: 'Units' },
    ],
    filterKey: 'CallListFilter',
    filters: [
      { id: 'All', label: 'Every call' },
      { id: 'Mine', label: 'My calls only', search: { mine: true } },
      { id: 'ReportNeeded', label: 'Needs a report, has none', search: { need: 'Needed', hasReport: false } },
    ],
  },
  {
    id: 'arrests',
    to: '/arrests',
    columnsKey: 'ArrestListColumns',
    columns: [
      { id: 'photo', label: 'Photo' },
      { id: 'recordNumber', label: 'Record #' },
      { id: 'arrestNum', label: 'Arrest #' },
      { id: 'arrestedAt', label: 'Arrested at' },
      { id: 'lock', label: 'Lock' },
      { id: 'arrestingOfficer', label: 'Officer' },
    ],
    filterKey: 'ArrestListFilter',
    filters: [
      { id: 'All', label: 'Every arrest' },
      { id: 'Draft', label: 'Draft', search: { status: 'Draft' } },
      { id: 'Open', label: 'Open', search: { status: 'Open' } },
      { id: 'Closed', label: 'Closed', search: { status: 'Closed' } },
    ],
  },
  {
    id: 'citations',
    to: '/citations',
    columnsKey: 'CitationListColumns',
    columns: [
      { id: 'citationNum', label: 'Citation #' },
      { id: 'defendant', label: 'Defendant', needs: Permissions.nameRead },
      { id: 'description', label: 'Description' },
      { id: 'issueDate', label: 'Issue date' },
      { id: 'lock', label: 'Lock' },
    ],
    filterKey: 'CitationListFilter',
    filters: [
      { id: 'All', label: 'Every citation' },
      { id: 'Issued', label: 'Issued', search: { issued: 'issued' } },
      { id: 'Pending', label: 'Pending', search: { issued: 'pending' } },
      { id: 'Correction', label: 'Issued, needs correction', search: { issued: 'correction' } },
    ],
  },
  {
    id: 'field-contacts',
    to: '/field-contacts',
    columnsKey: 'FieldContactListColumns',
    columns: [
      { id: 'when', label: 'When' },
      { id: 'kind', label: 'Kind' },
      { id: 'reason', label: 'Reason' },
      { id: 'person', label: 'Person' },
      { id: 'place', label: 'Place' },
      { id: 'officer', label: 'Officer' },
    ],
    filterKey: 'FieldContactListFilter',
    filters: [
      { id: 'All', label: 'Every contact' },
      { id: 'Mine', label: 'Reported by me', search: { mine: true } },
      { id: 'Waiting', label: 'Waiting for a review', search: { waiting: true } },
      { id: 'Draft', label: 'Draft', search: { status: 'Draft' } },
      { id: 'Submitted', label: 'Submitted', search: { status: 'Submitted' } },
    ],
  },
  {
    id: 'names',
    to: '/names',
    columnsKey: 'NameListColumns',
    columns: [
      { id: 'photo', label: 'Photo' },
      { id: 'middle', label: 'Middle' },
      { id: 'age', label: 'Age' },
      { id: 'recordNumber', label: 'Record #' },
      { id: 'lock', label: 'Lock' },
    ],
  },
  {
    id: 'locations',
    to: '/locations',
    columnsKey: 'LocationListColumns',
    columns: [
      { id: 'recordNumber', label: 'Record #' },
      { id: 'city', label: 'City' },
      { id: 'zip', label: 'ZIP' },
      { id: 'place', label: 'Common place' },
      { id: 'lock', label: 'Lock' },
    ],
  },
  {
    id: 'property',
    to: '/property',
    columnsKey: 'PropertyListColumns',
    columns: [
      { id: 'recordNumber', label: 'Record #' },
      { id: 'make', label: 'Make' },
      { id: 'model', label: 'Model' },
      { id: 'serial', label: 'Serial number' },
      { id: 'lock', label: 'Lock' },
    ],
  },
  {
    id: 'evidence',
    to: '/evidence',
    columnsKey: 'EvidenceListColumns',
    columns: [
      { id: 'category', label: 'Category' },
      { id: 'where', label: 'Where' },
      { id: 'intake', label: 'Intake recorded' },
    ],
  },
  {
    id: 'vehicles',
    to: '/vehicles',
    columnsKey: 'VehicleListColumns',
    columns: [
      { id: 'recordNumber', label: 'Record #' },
      { id: 'year', label: 'Year' },
      { id: 'plate', label: 'Current plate' },
      { id: 'vin', label: 'VIN' },
      { id: 'color', label: 'Color' },
      { id: 'lock', label: 'Lock' },
    ],
  },
  {
    id: 'warrants',
    to: '/warrants',
    columnsKey: 'WarrantListColumns',
    columns: [
      { id: 'warrantNumber', label: 'Warrant #' },
      { id: 'received', label: 'Received' },
      { id: 'validationDue', label: 'Validation due' },
    ],
    filterKey: 'WarrantListFilter',
    filters: [
      { id: 'Active', label: 'Active' },
      { id: 'All', label: 'Every warrant', search: { status: 'All' } },
    ],
    widens: true,
  },
  {
    id: 'protection-orders',
    to: '/protection-orders',
    columnsKey: 'ProtectionOrderListColumns',
    columns: [
      { id: 'type', label: 'Type' },
      { id: 'protected', label: 'Protected' },
      { id: 'issued', label: 'Issued' },
    ],
    filterKey: 'ProtectionOrderListFilter',
    filters: [
      { id: 'All', label: 'Every order' },
      { id: 'InForce', label: 'In force', search: { status: 'InForce' } },
    ],
  },
] as const satisfies readonly RecordList[];

export type RecordListId = (typeof recordLists)[number]['id'];

export const recordList = (id: RecordListId): RecordList => recordLists.find((l) => l.id === id) as RecordList;

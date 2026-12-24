// The matching screens' test data (roadmap 1G.0 PR 7): a mapping of the test bench's item, its sample, its crosswalk and a
// test of it, as the API answers them.
import type { Crosswalk, CrosswalkEntry, Mapping, OurField, Preview, SampleSummary } from './mappingApi';
import { mapping as aVersion } from './testConnection';

const field = (key: string, name: string, change: Partial<OurField> = {}): OurField => ({
  key,
  name,
  kind: 'Text',
  required: false,
  requiredWith: null,
  maxLength: 200,
  minimum: null,
  maximum: null,
  codeListKey: null,
  codes: [],
  changes: ['Copy', 'Combine', 'Split', 'CaseAndSpacing', 'Constant'],
  ...change,
});

const kinds = [
  { value: 'routine', label: 'Routine' },
  { value: 'urgent', label: 'Urgent' },
];

export const ourFields: OurField[] = [
  field('reference', 'Reference', { required: true, maxLength: 40 }),
  field('occurred', 'Occurred', { kind: 'Instant', changes: ['DateTime'] }),
  field('kind', 'Kind', {
    kind: 'Code',
    codeListKey: 'kinds',
    codes: kinds,
    changes: ['Copy', 'CaseAndSpacing', 'Constant', 'Crosswalk'],
  }),
  field('length', 'Length', {
    kind: 'WholeNumber',
    minimum: 0,
    maximum: 1200,
    changes: ['Copy', 'Split', 'Units', 'CaseAndSpacing', 'Constant'],
  }),
  field('title', 'Title'),
  field('note', 'Note', { requiredWith: 'title' }),
];

export const mappingId = '0f0f0f0f-0000-4000-8000-0000000000aa';

export const aSample = (change: Partial<SampleSummary> = {}): SampleSummary => ({
  id: 's1',
  messageTypeKey: 'call-for-service',
  messageTypeVersion: 1,
  sizeBytes: 2048,
  itemCount: 4,
  uploadedBy: 'Ada Admin',
  uploadedUtc: '2026-12-01T15:00:00Z',
  expiresUtc: '2026-12-31T15:00:00Z',
  ...change,
});

export const aMapping = ({
  version,
  ...change
}: { version?: Partial<Mapping['version']> } & Partial<Omit<Mapping, 'version'>> = {}): Mapping => ({
  version: aVersion({ id: mappingId, status: 'Draft', wentLiveBy: null, wentLiveUtc: null, ...version }),
  lines: [],
  beforeLive: ['Reference is required, and no line makes it'],
  secondPersonRequired: false,
  recentRefusal: null,
  fields: ourFields,
  sample: aSample(),
  ...change,
});

export const anEntry = (change: Partial<CrosswalkEntry> = {}): CrosswalkEntry => ({
  id: `entry-${change.theirValue ?? 'hidden'}`,
  theirValue: 'P1',
  valueHidden: false,
  disposition: 'NoneYet',
  ourValue: null,
  ourLabel: null,
  timesHeld: 0,
  firstHeldUtc: null,
  lastHeldUtc: null,
  answeredBy: null,
  answeredUtc: null,
  revision: 1,
  ...change,
});

export const aList = (change: Partial<Crosswalk> = {}): Crosswalk => ({
  listKey: 'kinds',
  name: 'Kind of item',
  ourCodes: kinds,
  answers: ['NoneYet', 'MapTo', 'Unknown', 'NotRecorded', 'SkipMessage'],
  unmatched: 0,
  entries: [],
  ...change,
});

export const aPreview = (change: Partial<Preview> = {}): Preview => ({
  mappingId,
  number: 1,
  outcome: 'Mapped',
  heldCause: null,
  reason: '',
  summary: '',
  itemCount: 1,
  itemsWithProblems: 0,
  itemsSkipped: 0,
  unmatchedCodeCount: 0,
  unmatchedCodes: [],
  items: [],
  ...change,
});

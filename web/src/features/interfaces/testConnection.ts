// The interface screens' test data: three connectors of this release, a connection and a key, as the API answers them.
import type { Acceptance, AcceptanceRule, Connection, ConnectionActivity, Connector, MappingVersion } from './api';
import type { AcceptanceBatch } from './batches';
import type { ConnectionKey } from './connectionKeys';
import type { Rule, Rules, SentType } from './rules';
import type { Sending } from './sending';

export const loopback: Connector = {
  key: 'loopback-practice',
  name: 'Practice connection',
  description: 'Made-up messages that stay inside this server.',
  direction: 'Both',
  systemKind: 'TestBench',
  transport: 'InProcess',
  carries: 'Made-up data only',
  destinationKind: 'ReceivesNothing',
  destinationKindLabel: 'Receives nothing from us',
  needsAgreement: false,
  reachesRealSystem: false,
  canGoLive: true,
  mapped: false,
  takesKeys: true,
  needsKey: true,
  signsRequests: false,
  state: null,
  messageTypes: [
    {
      key: 'loopback-note',
      version: 1,
      name: 'Practice note',
      description: 'A note',
      direction: 'Both',
      sentByRule: false,
    },
  ],
};

/** Needs an agreement, as this release's dispatch file connector does not, so that every step shows. */
export const cadFile: Connector = {
  ...loopback,
  key: 'cad-file-import',
  name: 'Dispatch file import',
  description: 'Calls for service from a file your dispatch center exports.',
  direction: 'Inbound',
  systemKind: 'Dispatch',
  transport: 'FileUpload',
  needsAgreement: true,
  reachesRealSystem: true,
  mapped: true,
  takesKeys: false,
  needsKey: false,
  messageTypes: [
    {
      key: 'call-for-service',
      version: 1,
      name: 'Call for service',
      description: 'A call',
      direction: 'Inbound',
      sentByRule: false,
    },
  ],
};

/** The dispatch system that calls in, on a server that allows real traffic. */
export const cadHttps: Connector = {
  ...cadFile,
  key: 'cad-https',
  name: 'Dispatch system that calls in',
  transport: 'HttpsIn',
  takesKeys: true,
  needsKey: true,
};

/** The simulated jail: we call it, signed, inside this server, and it may call back with a key. */
export const countyJail: Connector = {
  ...loopback,
  key: 'county-jail',
  name: 'County Jail (simulated)',
  description: 'An invented jail that runs inside this server.',
  direction: 'Both',
  systemKind: 'Jail',
  carries: 'An arrest for booking',
  destinationKind: 'Jail',
  destinationKindLabel: 'Jail',
  takesKeys: true,
  needsKey: false,
  signsRequests: true,
  messageTypes: [
    {
      key: 'arrest-for-booking',
      version: 1,
      name: 'Arrest for booking',
      description: 'An arrest',
      direction: 'Outbound',
      sentByRule: true,
    },
    {
      key: 'arrest-cancelled',
      version: 1,
      name: 'Arrest cancelled',
      description: 'A voided arrest',
      direction: 'Outbound',
      sentByRule: false,
    },
    {
      key: 'custody-status',
      version: 1,
      name: 'Booking number and custody status',
      description: 'What the jail says',
      direction: 'Inbound',
      sentByRule: false,
    },
  ],
};

/** A real jail's system, on a server that allows real traffic. */
export const jailHttps: Connector = {
  ...countyJail,
  key: 'jail-https',
  name: 'Jail system over HTTPS',
  transport: 'HttpsOut',
  needsAgreement: true,
  reachesRealSystem: true,
};

export const aSending = (change: Partial<Sending> = {}): Sending => ({
  callsOut: false,
  signs: true,
  address: null,
  hasSecret: true,
  secretStoredUtc: '2026-12-01T15:00:00',
  secretStoredBy: 'Ada Admin',
  secretEndsUtc: '2120-12-01T15:00:00',
  needs: [],
  checkRefusal: null,
  ...change,
});

export const noAgreement: Connection['agreement'] = {
  otherParty: null,
  otherPartyOri: null,
  destinationKind: 'Unspecified',
  kindConfirmedBy: null,
  signedOn: null,
  reviewDue: null,
  vendorCloud: false,
  securityAddendumSigned: false,
  noOtherUseOfData: false,
};

export const signed: Connection['agreement'] = {
  ...noAgreement,
  otherParty: 'Collin County dispatch',
  otherPartyOri: 'TX0430000',
  destinationKind: 'OtherCriminalJusticeAgency',
  kindConfirmedBy: 'City attorney',
  signedOn: '2026-01-05',
  reviewDue: '2028-01-05',
};

export const aConnection = (change: Partial<Connection> = {}): Connection => ({
  id: '0f0f0f0f-0000-4000-8000-000000000001',
  name: 'Practice',
  connectorKey: 'loopback-practice',
  connector: loopback,
  connectorAvailable: true,
  status: 'Setup',
  statusLabel: 'Set-up',
  agreement: noAgreement,
  agreementMissing: [],
  agreementReviewIsDue: false,
  outstandingSteps: [],
  beforeLive: [],
  secondPersonRequired: false,
  version: 1,
  ...change,
});

export const aCadConnection = (change: Partial<Connection> = {}): Connection =>
  aConnection({
    name: 'County dispatch',
    connectorKey: cadFile.key,
    connector: cadFile,
    agreementMissing: ['the other party', 'the date signed'],
    outstandingSteps: ['match the fields of Call for service'],
    beforeLive: ['match the fields of Call for service', 'record the agreement'],
    ...change,
  });

/** The rule of "Draft reports from calls" as the API answers it: nobody set one, so it is off at revision 0. */
export const draftRule = (change: Partial<AcceptanceRule> = {}): AcceptanceRule => ({
  kind: 'report-draft',
  name: 'Draft reports from calls',
  sentence: 'A call that dispatch marks as needing a report starts a draft for the first officer on the call.',
  position: 'Off',
  options: [],
  revision: 0,
  changedBy: null,
  changedAtUtc: null,
  carriedOverFrom: null,
  proposal: null,
  ...change,
});

export const timeOption = (value = 24): AcceptanceRule['options'][number] => ({
  key: 'largest-time-change-hours',
  name: 'Largest change of a time',
  unit: 'hours',
  value,
  default: 24,
  minimum: 1,
  maximum: 72,
});

export const correctionRule = (change: Partial<AcceptanceRule> = {}): AcceptanceRule =>
  draftRule({
    kind: 'report-correction',
    name: 'Dispatch’s corrections to reports',
    sentence: 'A call number or a time received that dispatch corrects goes into the report that took the older value.',
    options: [timeOption()],
    ...change,
  });

/** The limits a connection's acceptance stops itself at, as a new connection has them. */
export const theLimits = (change: Partial<Acceptance['limits']> = {}): Acceptance['limits'] => ({
  hourlyLimit: 30,
  hourlyMinimum: 5,
  hourlyMaximum: 1000,
  hourlyDefault: 30,
  overruledLimit: 3,
  overruledMinimum: 1,
  overruledMaximum: 10,
  overruledDefault: 3,
  overruledOfLatest: 20,
  errorsInARow: 5,
  revision: 0,
  proposal: null,
  ...change,
});

/** How large a file may be unasked, as a new connection has it. */
export const theFileRule = (change: Partial<Acceptance['files']> = {}): Acceptance['files'] => ({
  anySize: false,
  largestUnasked: 30,
  minimum: 1,
  maximum: 1000,
  default: 30,
  revision: 0,
  proposal: null,
  ...change,
});

/** A stop of a connection's acceptance: too many in an hour unless said otherwise. */
export const aStop = (change: Partial<NonNullable<Acceptance['stop']>> = {}): NonNullable<Acceptance['stop']> => ({
  stoppedUtc: '2026-11-03T15:00:00Z',
  reason: 'TooMany',
  agreementDue: false,
  agreementReviewDue: null,
  leftWaiting: 0,
  matchingChangedSince: false,
  resumeReasons: [
    { key: 'CauseFixed', words: 'what caused it was found and fixed' },
    { key: 'VolumeWasRight', words: 'that much data was expected, and what was accepted is right' },
    { key: 'DecisionsChecked', words: 'the latest decisions were read and are right' },
    { key: 'MappingChecked', words: 'the new matching was checked against real messages' },
    { key: 'AgreementReviewed', words: 'the agreement was reviewed and its date changed' },
  ],
  latest: [],
  ...change,
});

/** What a connection accepts without a person; nothing to accept unless kinds are given. */
export const anAcceptance = (change: Partial<Acceptance> = {}): Acceptance => ({
  connectionId: aConnection().id,
  kinds: [],
  secondPersonRequired: false,
  stopped: false,
  stoppedUtc: null,
  retired: false,
  limits: theLimits(),
  files: theFileRule(),
  week: { fromUtc: '2026-12-22T15:00:00Z', accepted: 0, leftToPerson: 0, undone: 0 },
  stop: null,
  ...change,
});

/** A file of 45 records whose count waits for a person, unless said otherwise. */
export const aBatch = (change: Partial<AcceptanceBatch> = {}): AcceptanceBatch => ({
  id: 'bbbbbbbb-0000-4000-8000-000000000001',
  origin: 'File',
  madeBy: 'Clara Clerk',
  madeUtc: '2026-12-29T15:00:00Z',
  size: 45,
  state: 'WaitsForConfirmation',
  reports: 40,
  corrections: 1,
  reportsMade: 0,
  correctionsMade: 0,
  toDo: 0,
  forAPerson: 4,
  letThrough: null,
  letThroughUtc: null,
  confirmedBy: null,
  mayConfirm: true,
  connectionLive: true,
  acceptanceStopped: false,
  ...change,
});

export const traffic = (change: Partial<ConnectionActivity> = {}): ConnectionActivity => ({
  connectionId: aConnection().id,
  testMode: true,
  days: 30,
  lastMessageUtc: null,
  today: 0,
  waiting: 0,
  held: 0,
  failed: 0,
  codesToAnswer: 0,
  recordCallsLeftOut: false,
  keyEndsUtc: null,
  secretEndsUtc: null,
  ...change,
});

export const aKey = (change: Partial<ConnectionKey> = {}): ConnectionKey => ({
  id: 'k1',
  identifier: '0123456789abcdef',
  lastFour: '9f3a',
  mode: 'Test',
  state: 'Working',
  stateLabel: 'Works',
  works: true,
  canReplace: true,
  canRevoke: true,
  madeUtc: '2026-12-01T15:00:00',
  madeBy: 'Ada Admin',
  expiresUtc: '2027-12-01T15:00:00',
  stopsUtc: null,
  lastUsedUtc: null,
  networks: [],
  ...change,
});

export const mapping = (change: Partial<MappingVersion> = {}): MappingVersion => ({
  id: 'm1',
  messageTypeKey: 'call-for-service',
  messageTypeVersion: 1,
  messageTypeName: 'Call for service',
  number: 1,
  revision: 1,
  status: 'Live',
  copiedFromNumber: null,
  lastEditedBy: 'Ada Admin',
  lastEditedUtc: '2026-12-01T15:00:00Z',
  wentLiveBy: 'Ada Admin',
  wentLiveUtc: '2026-12-02T03:00:00Z',
  endedUtc: null,
  ...change,
});

export const jailId = 'aaaaaaaa-0000-4000-8000-000000000001';

/** What a jail is sent, as the API answers it. */
export const arrestForBooking: SentType = {
  key: 'arrest-for-booking',
  version: 1,
  name: 'Arrest for booking',
  description: 'The arrested person and the charges, for the jail that takes the person.',
  triggers: [
    {
      key: 'Recorded',
      name: 'an arrest is recorded with a charge and the person is being taken to the jail',
      note: null,
    },
    { key: 'Approved', name: 'the report of such an arrest is approved', note: 'The jail waits for the approval.' },
  ],
  fields: [
    { key: 'lastName', name: 'Last name', required: true },
    { key: 'dateOfBirth', name: 'Date of birth', required: true },
    { key: 'height', name: 'Height', required: false },
    { key: 'weight', name: 'Weight', required: false },
  ],
  neverSent: [{ reason: 'RestrictedByAgency', label: 'Restricted by your agency' }],
};

export const aRule = (change: Partial<Rule> = {}): Rule => ({
  id: 'r1',
  messageTypeKey: 'arrest-for-booking',
  messageTypeVersion: 1,
  messageTypeName: 'Arrest for booking',
  number: 1,
  status: 'Live',
  trigger: 'Recorded',
  triggerName: 'an arrest is recorded with a charge and the person is being taken to the jail',
  facilityId: null,
  facilityName: null,
  heldBackFields: [],
  lastEditedBy: 'Ada Admin',
  lastEditedUtc: '2026-12-01T15:00:00',
  wentLiveBy: 'Sam Super',
  wentLiveUtc: '2026-12-02T15:00:00',
  endedBy: null,
  endedUtc: null,
  revision: 3,
  ...change,
});

export const aDraftRule = (change: Partial<Rule> = {}): Rule =>
  aRule({ id: 'r2', number: 2, status: 'Draft', wentLiveBy: null, wentLiveUtc: null, revision: 5, ...change });

export const theRules = (...rules: Rule[]): Rules => ({
  secondPersonRequired: false,
  messageTypes: [arrestForBooking],
  rules,
});

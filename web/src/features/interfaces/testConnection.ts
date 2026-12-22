// The interface screens' test data: the two connectors of this release and a connection, as the API answers them.
import type { Connection, ConnectionActivity, Connector, MappingVersion } from './api';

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
  state: null,
  messageTypes: [{ key: 'loopback-note', version: 1, name: 'Practice note', description: 'A note', direction: 'Both' }],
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
  messageTypes: [
    { key: 'call-for-service', version: 1, name: 'Call for service', description: 'A call', direction: 'Inbound' },
  ],
};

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

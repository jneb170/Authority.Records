// The options and contacts the tests share. The state's words are made up, so a test that finds a real state's wording on
// screen has found it written in the client.
import type { FieldContact, FieldContactOptions, StopDataOptions } from './api';

const code = (value: string) => ({ code: value, label: `${value} words` });

export const stopOptions = {
  authority: 'State Code 1.23',
  reasons: [code('LAW'), code('MOVING')],
  placeKinds: [code('CITY'), code('COUNTY')],
  racesOrEthnicities: [code('R1'), code('R2')],
  raceOrEthnicitySources: [code('SAID')],
  genders: [code('G1')],
  searchReasons: [
    { ...code('CONSENT'), isConsent: true, needsTypedBasis: false },
    { ...code('CAUSE'), isConsent: false, needsTypedBasis: true },
  ],
  contrabandKinds: [code('DRUGS')],
  results: [
    { ...code('WARN'), includesCitation: false, includesArrest: false },
    { ...code('CITE'), includesCitation: true, includesArrest: false },
    { ...code('ARREST'), includesCitation: false, includesArrest: true },
  ],
  resultHelp: 'Help from the state.',
  arrestBases: [code('PENAL')],
  injuries: [code('DRIVER')],
} as unknown as StopDataOptions;

export const contactOptions = (stopData: StopDataOptions | null = stopOptions) =>
  ({
    kinds: [
      { value: 'Observation', needsLegalBasis: false, goesToReview: false, goesToReviewWhenNotable: false },
      { value: 'Detention', needsLegalBasis: true, goesToReview: true, goesToReviewWhenNotable: false },
      { value: 'MotorVehicleStop', needsLegalBasis: true, goesToReview: false, goesToReviewWhenNotable: true },
    ],
    reasons: [{ id: 'r1', label: 'Suspicious person' }],
    personRoles: [
      { value: 'Contacted', label: 'Person contacted' },
      { value: 'Companion', label: 'Companion' },
      { value: 'Driver', label: 'Driver' },
      { value: 'Passenger', label: 'Passenger' },
    ],
    actions: [
      { id: 'a1', label: 'Frisk', needsBasis: true },
      { id: 'a2', label: 'Released', needsBasis: false },
    ],
    stopData,
    searchPurposeRequired: false,
  }) as unknown as FieldContactOptions;

export const contact = (change: Partial<FieldContact> = {}): FieldContact =>
  ({
    id: 'c1',
    recordNumber: 70001,
    version: 'v1',
    kind: 'Detention',
    status: 'Draft',
    awaitsReview: false,
    isReviewed: false,
    isDeleted: false,
    isLocked: false,
    lockedByUserId: null,
    reasonId: 'r1',
    reason: 'Suspicious person',
    contactedAt: '2026-11-20T14:05:00-06:00',
    endedAt: null,
    createdAtUtc: '2026-11-20T20:30:00',
    timeZoneId: 'America/Chicago',
    locationId: 'l1',
    locationHidden: false,
    place: '1 Main St',
    locationDetail: null,
    legalBasis: 'Matched a description.',
    narrative: null,
    textWithheld: false,
    persons: [],
    vehicles: [],
    actions: [],
    links: [],
    officers: [],
    missing: [],
    stopData: null,
    steps: { change: { allowed: true, needsReason: false } },
    ...change,
  }) as unknown as FieldContact;

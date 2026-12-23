// A custody record as GET /arrests/{id}/custody answers it, for the tests: Texas, an arrest on Nov 20, 2026 at 08:00 in
// Chicago, with the questions each answer has as the server lists them (ArrestCustodyAnswers).
import type { ArrestCustodyRecord } from './api';
import type { ArrestClock } from './custodyClocks';

export const custodyZone = 'America/Chicago';

/** A time on Chicago's clock in November and December ("2026-11-20T08:00"), six hours behind UTC, as the API writes it. */
export function at(local: string) {
  const utc = new Date(`${local}:00Z`);
  utc.setUTCHours(utc.getUTCHours() + 6);
  return { at: `${local}:00`, zone: 'CST', atUtc: utc.toISOString().slice(0, 19) };
}

/** The instant of a time on Chicago's clock in November and December. */
export const instant = (local: string) => Date.parse(`${at(local).atUtc}Z`);

export const magistrateClock = (over: Partial<ArrestClock> = {}): ArrestClock => ({
  kind: 'magistrate',
  label: 'Magistrate',
  state: 'running',
  startedAt: at('2026-11-20T08:00'),
  fromDayStart: false,
  limitHours: 48,
  dueAt: at('2026-11-22T08:00'),
  warnAt: at('2026-11-22T02:00'),
  endedAt: null,
  law: 'Code of Criminal Procedure, art. 15.17(a): 48 hours',
  ...over,
});

export const releaseClock = (over: Partial<ArrestClock> = {}): ArrestClock =>
  magistrateClock({
    kind: 'release',
    label: 'Release',
    limitHours: 24,
    dueAt: at('2026-11-21T08:00'),
    warnAt: at('2026-11-21T02:00'),
    law: 'Code of Criminal Procedure, art. 17.033(a): 24 hours',
    ...over,
  });

const held = ['magistrate-at', 'magistrate-name', 'probable-cause-at'];

export const custodyRecord = (over: Partial<ArrestCustodyRecord> = {}): ArrestCustodyRecord => ({
  version: null,
  answer: null,
  answers: [
    {
      code: 'Jail',
      label: 'Taken to jail',
      fields: ['facility', 'booked-at', 'medical-release-at', ...held, 'released-at', 'release-method'],
    },
    { code: 'CitedAndReleased', label: 'Cited and released', fields: ['released-at'] },
    { code: 'ReleasedWithoutCharges', label: 'Released without charges', fields: ['released-at'] },
    {
      code: 'Hospital',
      label: 'Held at a hospital',
      fields: ['place', 'medical-release-at', ...held, 'released-at', 'release-method'],
    },
    { code: 'OtherAgency', label: 'Turned over to another agency', fields: ['place', 'released-at'] },
  ],
  alwaysAsked: ['affidavit', 'foreign-national', 'country', 'consular-rights-at', 'consulate-told-at'],
  facilityId: null,
  placeName: null,
  bookedAt: null,
  medicalReleaseAt: null,
  magistrateAt: null,
  magistrateName: null,
  probableCauseAt: null,
  releasedAt: null,
  releaseMethodId: null,
  affidavitWritten: false,
  foreignNational: null,
  countryId: null,
  consularRightsAt: null,
  consulateToldAt: null,
  consularNotice: { text: 'Tell the person that their consulate can be told.', url: 'https://travel.state.gov/cna' },
  timeZoneId: custodyZone,
  atFiling: null,
  clocks: [],
  warning: null,
  ...over,
});

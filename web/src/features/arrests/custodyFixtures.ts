// A custody record as GET /arrests/{id}/custody answers it, for the tests: Texas, an arrest on Nov 20, 2026 at 08:00 in
// Chicago, with the questions each answer has as the server lists them (custodyAnswers.json, and juvenileCustodyAnswers.json for a juvenile's, which ArrestCustodyTests holds to
// ArrestCustodyAnswers).
import type { ArrestCustodyRecord, JuvenileCustody } from './api';
import type { ArrestClock } from './custodyClocks';
import answers from './custodyAnswers.json';
import ofJuvenile from './juvenileCustodyAnswers.json';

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
  limitDays: null,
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

export const custodyRecord = (over: Partial<ArrestCustodyRecord> = {}): ArrestCustodyRecord => ({
  version: null,
  answer: null,
  answers,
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
  juvenile: null,
  ...over,
});

export const processingClock = (over: Partial<ArrestClock> = {}): ArrestClock =>
  magistrateClock({
    kind: 'processing',
    label: 'Out of the juvenile processing office',
    limitHours: 6,
    dueAt: at('2026-11-20T14:00'),
    warnAt: at('2026-11-20T13:00'),
    law: 'Family Code 52.025(d): 6 hours',
    ...over,
  });

export const parentClock = (over: Partial<ArrestClock> = {}): ArrestClock =>
  magistrateClock({
    kind: 'parent-told',
    label: 'Parent or guardian told',
    limitHours: 2,
    dueAt: at('2026-11-20T10:00'),
    warnAt: at('2026-11-20T10:00'),
    law: 'Family Code 52.02(b): promptly',
    ...over,
  });

export const referralClock = (over: Partial<ArrestClock> = {}): ArrestClock =>
  magistrateClock({
    kind: 'referral',
    label: 'Referred to juvenile court, or handled in another way',
    limitHours: null,
    limitDays: 10,
    // The last second of the tenth day.
    dueAt: { ...at('2026-11-30T23:59'), at: '2026-11-30T23:59:59', atUtc: '2026-12-01T05:59:59' },
    warnAt: at('2026-11-27T00:00'),
    law: 'Family Code 58.001(c): 10 days',
    ...over,
  });

const choices = (...pairs: [string, string][]) => pairs.map(([code, label]) => ({ code, label }));

/** The record of a juvenile's arrest, with nothing recorded of the juvenile's own. */
export const juvenileRecord = (
  juvenile: Partial<JuvenileCustody> = {},
  over: Partial<ArrestCustodyRecord> = {},
): ArrestCustodyRecord =>
  custodyRecord({
    ...(juvenile.applies === false ? {} : ofJuvenile),
    juvenile: {
      applies: true,
      processingOfficeId: null,
      processingInAt: null,
      processingOutAt: null,
      parentName: null,
      parentRelation: null,
      parentToldAt: null,
      parentNote: null,
      courtOfficeToldAt: null,
      statementWarnedAt: null,
      statementWarnedBy: null,
      releasedToName: null,
      releasedToRelation: null,
      returnPromised: null,
      facilityId: null,
      caseHandling: null,
      caseHandledAt: null,
      parentRelations: choices(['Parent', 'Parent'], ['Guardian', 'Guardian'], ['Custodian', 'Adult they live with']),
      releaseRelations: choices(
        ['Parent', 'Parent'],
        ['Guardian', 'Guardian'],
        ['Custodian', 'Adult they live with'],
        ['OtherAdult', 'Other responsible adult'],
      ),
      caseHandlings: choices(
        ['Referred', 'Referred to juvenile court'],
        ['LocalCourt', 'Filed with a city or other local court'],
        ['Informal', 'Handled by the agency, not referred'],
        ['FirstOffender', 'First offender program'],
      ),
      clocks: [],
      noticeLaw: 'Family Code 52.02(b)',
      namesWithheld: false,
      victimWithheldIn: [],
      ...juvenile,
    },
    ...over,
  });

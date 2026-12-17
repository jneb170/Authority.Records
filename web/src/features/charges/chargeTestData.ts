// Test data for the Charges screen's tests (chargeForm.test.ts, ChargesScreen.test.tsx): the states answer for a Texas
// and an Oklahoma agency, and a catalog row. Imported by tests only.
import type { Charge, ChargeStates } from './api';

// The server's levels, as GET /api/v1/admin/charges/states gives them: Texas has all ten, other states felony and
// misdemeanor only.
const levels = (
  [
    ['FX', 'Capital felony'],
    ['F1', 'Felony, 1st degree'],
    ['F2', 'Felony, 2nd degree'],
    ['F3', 'Felony, 3rd degree'],
    ['FS', 'State jail felony'],
    ['F*', 'Felony, degree per statute'],
    ['MA', 'Class A misdemeanor'],
    ['MB', 'Class B misdemeanor'],
    ['MC', 'Class C misdemeanor'],
    ['M*', 'Misdemeanor, class per statute'],
  ] as const
).map(([code, label], level) => ({ level, code, label }));

export const texas: ChargeStates = {
  state: 'TX',
  stateName: 'Texas',
  hasDpsOffenseCodeList: true,
  levels,
  states: [
    { code: 'OK', name: 'Oklahoma', levels: [5, 9] },
    { code: 'TX', name: 'Texas', levels: levels.map((l) => l.level) },
  ],
};

export const oklahoma: ChargeStates = { ...texas, state: 'OK', stateName: 'Oklahoma', hasDpsOffenseCodeList: false };

export const charge = (over: Partial<Charge> = {}): Charge => ({
  id: 'c1',
  jurisdictionId: 'j',
  agencyId: 'a',
  offenseName: 'Loud music',
  ucrCategory: '',
  nibrsGroup: '',
  crimeAgainst: '',
  ucrCode: '',
  chargeLevel: 'Misdemeanor',
  stateClass: 'Class C',
  isCitationEligible: true,
  isActive: true,
  offenseLevel: 8,
  levelLabel: 'Class C misdemeanor',
  state: 'TX',
  isAgencyDefined: true,
  statuteCode: 'CO',
  statuteCitation: '12-4',
  ...over,
});

// The Charges screen's rules that need no server (classic retirement B5b): the levels a row's state allows, rows of
// another state, the statute and source as shown, a row's fields for its editor (a legacy row's level read from its old
// text, a level its state does not use cleared), the editor's checks and what Add and Save send.
import { describe, expect, it } from 'vitest';
import {
  bodyOf,
  checkCharge,
  emptyFields,
  fieldsOf,
  isOtherState,
  levelsFor,
  otherStates,
  showDpsColumn,
  sourceOf,
  statuteAsStored,
} from './chargeForm';
import { charge, oklahoma, texas } from './chargeTestData';

describe('levelsFor', () => {
  it("offers a state's own levels, and every level for a state it does not know", () => {
    expect(levelsFor(texas, 'TX').map((l) => l.label)).toHaveLength(10);
    expect(levelsFor(texas, 'OK')).toEqual([
      { id: '5', label: 'Felony, degree per statute' },
      { id: '9', label: 'Misdemeanor, class per statute' },
    ]);
    expect(levelsFor(texas, '')).toHaveLength(10);
  });
});

describe('other states', () => {
  it('marks rows of another state than the agency’s, and none when the agency’s state is unknown', () => {
    const rows = [
      charge(),
      charge({ id: 'c2', state: 'OK' }),
      charge({ id: 'c3', state: 'NM' }),
      charge({ id: 'c4', state: 'OK' }),
    ];
    expect(otherStates(texas, rows)).toEqual(['NM', 'OK']);
    expect(otherStates(oklahoma, rows)).toEqual(['NM', 'TX']);
    expect(isOtherState({ ...texas, state: '' }, charge({ state: 'OK' }))).toBe(false);
  });

  it('shows DPS codes in Texas, and elsewhere only when a row holds one', () => {
    expect(showDpsColumn(texas, [])).toBe(true);
    expect(showDpsColumn(oklahoma, [charge()])).toBe(false);
    expect(showDpsColumn(oklahoma, [charge({ dpsOffenseCode: '13990004' })])).toBe(true);
  });
});

describe('as shown', () => {
  it('keeps the statute as stored, and says where a row comes from', () => {
    expect(statuteAsStored(charge())).toBe('CO 12-4');
    expect(statuteAsStored(charge({ statuteCode: 'X CLASS C', statuteCitation: null }))).toBe('X CLASS C');
    expect(statuteAsStored(charge({ statuteCode: null, statuteCitation: ' ' }))).toBeUndefined();
    expect(sourceOf(charge())).toBe('Agency');
    expect(
      sourceOf(
        charge({ isAgencyDefined: false, dpsListVersion: 19, effectiveFrom: '2023-09-01', effectiveTo: '2025-08-31' }),
      ),
    ).toBe('DPS v19, from 2023-09-01 to 2025-08-31');
  });
});

describe('fieldsOf', () => {
  it("reads a legacy row's level from its old text, as the server does", () => {
    const legacy = (chargeLevel: string, stateClass: string | null) =>
      fieldsOf(texas, charge({ offenseLevel: null, chargeLevel, stateClass })).level;
    expect(legacy('Felony', null)).toBe('5');
    expect(legacy('Misdemeanor', null)).toBe('9');
    expect(legacy('misdemeanor', ' class b ')).toBe('7');
    expect(legacy('Misdemeanor', 'Class D')).toBe('');
    expect(legacy('Infraction', null)).toBe('');
  });

  it('clears a level the row’s state does not use, so the administrator chooses again', () => {
    expect(fieldsOf(texas, charge({ state: 'OK', offenseLevel: 8 })).level).toBe('');
    expect(fieldsOf(texas, charge({ state: 'OK', offenseLevel: 9 })).level).toBe('9');
    expect(fieldsOf(texas, charge()).statuteCitation).toBe('12-4');
  });
});

describe('checkCharge and bodyOf', () => {
  it('asks for a name within its length and a level', () => {
    expect(checkCharge(emptyFields())).toEqual({
      offenseName: 'Enter the offense name.',
      level: 'Choose the level / degree.',
    });
    expect(checkCharge({ ...emptyFields(), offenseName: 'x'.repeat(201), level: '8' }).offenseName).toMatch(/200/);
    expect(checkCharge({ ...emptyFields(), offenseName: 'Loud music', level: '8' })).toEqual({});
  });

  it('sends every field, the NIBRS ones blank and the optional ones null when empty', () => {
    expect(bodyOf({ ...emptyFields(), offenseName: ' Loud music ', level: '8', isCitationEligible: true })).toEqual({
      offenseName: 'Loud music',
      ucrCode: '',
      ucrCategory: '',
      nibrsGroup: '',
      crimeAgainst: '',
      offenseLevel: 8,
      isCitationEligible: true,
      isActive: true,
      statuteCode: null,
      statuteCitation: null,
      dpsOffenseCode: null,
    });
  });
});

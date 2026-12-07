// The NIBRS editors' logic over the server's code lists (testLists.ts, in the API's shape): the columns and boxes end
// where the lists say, a save sends only the fields that apply, and nothing is decided that the lists do not say.
import { describe, expect, it } from 'vitest';
import type { NibrsOffender, NibrsOffense, NibrsVictim } from './api';
import {
  ageHint,
  boxOffered,
  checkSummary,
  newOffenseForm,
  newVictimForm,
  offenseFormFrom,
  offenseLabel,
  personSummary,
  premisesNumber,
  relatableOffenders,
  relationshipsFull,
  setSlot,
  slotCount,
  slotOptions,
  toOffenderDetails,
  toOffenseDetails,
  toVictimDetails,
  toggleValue,
  victimFields,
  victimFormFrom,
  victimTypeOptions,
  withName,
  type OffenseForm,
  type VictimForm,
} from './forms';
import { emptyNibrs, lists } from './testLists';

const ids = (options: { id: string }[]) => options.map((o) => o.id);

const offense = (code: string, crimeAgainst = 'Person', id = `off-${code}`) =>
  ({ id, offenseCode: code, offenseName: code, crimeAgainst, details: {} }) as NibrsOffense;
const offender = (seq: number, isUnknown = false) =>
  ({
    id: `o-${seq}`,
    sequenceNumber: seq,
    sequenceLabel: String(seq).padStart(2, '0'),
    isUnknown,
    nameDisplay: null,
    nameRecordNumber: null,
    details: {},
  }) as NibrsOffender;

describe('a column of selects', () => {
  const bias = lists.biasMotivation;

  it('shows one select to start, one more after each value, and stops at a value that stands alone or the maximum', () => {
    expect(slotCount([], bias)).toBe(1);
    expect(slotCount(['11'], bias)).toBe(2);
    expect(slotCount(['88'], bias)).toBe(1);
    const weapons = lists.weaponForce;
    expect(slotCount(['11', '12', '40'], weapons)).toBe(3);
  });

  it('offers no stand-alone value, and nothing already chosen, in a later select', () => {
    expect(ids(slotOptions(['11'], 1, bias))).toEqual(['', '12']);
    // The first select of one value still offers everything, a stand-alone value included.
    expect(ids(slotOptions(['11'], 0, bias))).toEqual(['', '88', '99', '11', '12']);
    // With more values, the first select still offers a stand-alone value, which then replaces the rest.
    expect(ids(slotOptions(['11', '12'], 0, bias))).toEqual(['', '88', '99', '11']);
    expect(ids(slotOptions(['11', '12'], 1, bias))).toEqual(['', '12']);
    expect(setSlot(['11', '12'], 0, '88', bias)).toEqual(['88']);
  });

  it('keeps a value the offense does not allow on screen when it is the one saved', () => {
    expect(ids(slotOptions(['12'], 0, bias, ['88']))).toEqual(['', '88', '12']);
  });

  it('leaves out a value that cannot go with one chosen (DE 12: N with J or G)', () => {
    const activities = lists.criminalActivity;
    expect(ids(slotOptions(['J'], 1, activities))).not.toContain('N');
    expect(setSlot(['J', 'P'], 0, 'N', activities)).toEqual(['N', 'P']);
  });

  it('replaces the rest with a stand-alone value, and removes a value set to blank', () => {
    expect(setSlot(['11', '12'], 1, '88', bias)).toEqual(['88']);
    expect(setSlot(['11', '12'], 0, '', bias)).toEqual(['12']);
    expect(setSlot(['11'], 1, '12', bias)).toEqual(['11', '12']);
  });
});

describe('a set of boxes', () => {
  const using = lists.offenderSuspectedOfUsing;

  it('clears the rest when a stand-alone value is ticked, and the stand-alone one when another is', () => {
    expect(toggleValue(['A', 'D'], 'N', true, using)).toEqual(['N']);
    expect(toggleValue(['N'], 'A', true, using)).toEqual(['A']);
    expect(toggleValue(['D'], 'A', true, using)).toEqual(['A', 'D']);
    expect(toggleValue(['A', 'D'], 'A', false, using)).toEqual(['D']);
  });

  it('keeps a saved value the list no longer holds, after the listed ones, and sends it back', () => {
    expect(toggleValue(['Z', 'D'], 'A', true, using)).toEqual(['A', 'D', 'Z']);
    const d = toOffenseDetails({ ...newOffenseForm(emptyNibrs(), lists), code: '13A', using: ['Z', 'D'] }, lists);
    expect(d.offenderSuspectedOfUsing).toEqual(['D', 'Z']);
  });

  it('offers no more boxes once the element holds as many values as it takes', () => {
    expect(boxOffered(['A', 'C', 'D'], 'R', using)).toBe(false);
    expect(boxOffered(['A', 'C', 'D'], 'N', using)).toBe(true);
    expect(boxOffered(['A', 'C'], 'R', using)).toBe(true);
  });
});

describe('an offense', () => {
  const form = (over: Partial<OffenseForm>): OffenseForm => ({ ...newOffenseForm(emptyNibrs(), lists), ...over });

  it('starts as completed, the server default for DE 7, and an offense read back keeps what was saved', () => {
    expect(newOffenseForm(emptyNibrs(), lists).attemptedCompleted).toBe('C');
    // A list the server sends without a default starts blank.
    const noDefault = { ...lists, attemptedCompleted: { ...lists.attemptedCompleted, default: null } };
    expect(newOffenseForm(emptyNibrs(), noDefault).attemptedCompleted).toBe('');
    const saved = {
      id: 'off-1',
      offenseCode: '13A',
      offenseName: 'Aggravated Assault',
      crimeAgainst: 'Person',
      details: { attemptedCompleted: null, criminalActivities: [] },
    } as unknown as NibrsOffense;
    expect(offenseFormFrom(saved).attemptedCompleted).toBe('');
  });

  it('starts from the first linked charge not reported yet', () => {
    expect(newOffenseForm(emptyNibrs({ unreportedChargeCodes: ['13A', '120'] }), lists).code).toBe('13A');
    expect(offenseLabel(lists, '13A')).toBe('13A Aggravated Assault');
    expect(offenseLabel(lists, '999')).toBe('999');
  });

  it('sends only the fields the offense uses', () => {
    const typed = form({
      code: '13A',
      locationType: '14',
      premisesEntered: '3',
      methodOfEntry: 'F',
      activities: ['J'],
      weapons: [
        { code: '12', automatic: true },
        { code: '40', automatic: true },
      ],
    });
    const d = toOffenseDetails(typed, lists);
    expect(d.methodOfEntry).toBeNull();
    expect(d.premisesEntered).toBeNull();
    expect(d.criminalActivities).toEqual([]);
    // Only a firearm keeps "automatic" (edit 255).
    expect(d.weapons).toEqual([
      { code: '12', automatic: true },
      { code: '40', automatic: false },
    ]);

    const burglary = toOffenseDetails({ ...typed, code: '220' }, lists);
    expect(burglary.methodOfEntry).toBe('F');
    expect(burglary.premisesEntered).toBe(3);
    expect(burglary.criminalActivities).toEqual(['J']);
    expect(burglary.weapons).toEqual([]);
    // Premises entered only at a hotel or rental storage (the offense's locations).
    expect(toOffenseDetails({ ...typed, code: '220', locationType: '20' }, lists).premisesEntered).toBeNull();
  });

  it('reads DE 10 as a whole number, or says it is not one', () => {
    expect(premisesNumber('')).toBeNull();
    expect(premisesNumber(' 12 ')).toBe(12);
    expect(premisesNumber('1.5')).toBeUndefined();
  });

  it('is edited from what the view holds', () => {
    const o = {
      ...offense('220', 'Property'),
      details: {
        attemptedCompleted: 'C',
        offenderSuspectedOfUsing: ['N'],
        biasMotivations: ['88'],
        locationType: '14',
        premisesEntered: 2,
        methodOfEntry: 'F',
        criminalActivities: ['N'],
        weapons: [],
      },
    } as NibrsOffense;
    const f = offenseFormFrom(o);
    expect(f).toMatchObject({ id: 'off-220', code: '220', premisesEntered: '2', methodOfEntry: 'F', bias: ['88'] });
    expect(toOffenseDetails(f, lists)).toMatchObject({
      premisesEntered: 2,
      methodOfEntry: 'F',
      criminalActivities: ['N'],
    });
  });
});

describe('a victim', () => {
  const victim = (over: Partial<VictimForm>): VictimForm => ({ ...newVictimForm(emptyNibrs(), lists), ...over });

  it('starts as Society/Public when every offense is a crime against society, and connected to the only one', () => {
    const society = newVictimForm(emptyNibrs({ offenses: [offense('35A', 'Society')] }), lists);
    expect(society.type).toBe('S');
    expect(society.offenseCodes).toEqual(['35A']);
    const person = newVictimForm(emptyNibrs({ offenses: [offense('13A'), offense('120', 'Property')] }), lists);
    expect(person.type).toBe('I');
    expect(person.offenseCodes).toEqual([]);
  });

  it('takes the fields of the offenses it is connected to: any of them, or their union', () => {
    const f = victimFields({ type: 'I', offenseCodes: ['13A', '09C'], circumstances: ['20'] }, lists);
    expect(f).toMatchObject({
      isPerson: true,
      isOfficer: false,
      usesInjury: true,
      requiresRelationships: true,
      allowsOfficer: true,
    });
    expect(f.circumstances).toEqual(['01', '02', '10', '20', '21']);
    expect(f.usesJustifiable).toBe(true);
    expect(victimFields({ type: 'B', offenseCodes: ['220'], circumstances: [] }, lists)).toMatchObject({
      isPerson: false,
      usesInjury: false,
      circumstances: [],
    });
  });

  it('offers the officer type only where an offense allows it, or the victim already has it', () => {
    const robbery = victimFields({ type: 'I', offenseCodes: ['120'], circumstances: [] }, lists);
    expect(ids(victimTypeOptions({ type: 'I' }, robbery, lists))).not.toContain('L');
    expect(ids(victimTypeOptions({ type: 'L' }, robbery, lists))).toContain('L');
    const assault = victimFields({ type: 'I', offenseCodes: ['13A'], circumstances: [] }, lists);
    expect(ids(victimTypeOptions({ type: 'I' }, assault, lists))).toContain('L');
  });

  it('sends only what its type and offenses use', () => {
    const nibrs = emptyNibrs({ offenders: [offender(1), offender(2)] });
    const typed = victim({
      type: 'B',
      offenseCodes: ['220'],
      nameId: 'name-1',
      age: '30',
      sex: 'M',
      officerActivity: '01',
      circumstances: ['01'],
      justifiable: 'C',
      injuries: ['M'],
      relationships: { 1: 'ST' },
    });
    expect(toVictimDetails(typed, nibrs, lists)).toMatchObject({
      victimType: 'B',
      nameId: null,
      age: null,
      sex: null,
      officerActivity: null,
      circumstances: [],
      justifiableHomicideCircumstance: null,
      injuries: [],
      relationships: [],
    });

    const officer = toVictimDetails(
      {
        ...typed,
        type: 'L',
        offenseCodes: ['13A'],
        officerOri: 'tx1234500',
        circumstances: ['01'],
        relationships: { 1: 'ST', 3: 'SE' },
      },
      nibrs,
      lists,
    );
    expect(officer).toMatchObject({
      nameId: 'name-1',
      age: '30',
      officerActivity: '01',
      officerOtherOri: 'TX1234500',
      circumstances: ['01'],
      justifiableHomicideCircumstance: null,
      injuries: ['M'],
      // Offender 3 is not on the incident: no relationship to them is sent.
      relationships: [{ offenderSequenceNumber: 1, code: 'ST' }],
    });
  });

  it('is related to any numbered offender, never to 00, and to no more of them than the rules allow', () => {
    const many = emptyNibrs({
      offenders: [offender(0, true), ...Array.from({ length: 12 }, (_, i) => offender(i + 1))],
    });
    const related = relatableOffenders(many);
    expect(related.map((o) => o.sequenceNumber)).toEqual(Array.from({ length: 12 }, (_, i) => i + 1));

    const victim: VictimForm = { ...newVictimForm(many, lists), type: 'I', offenseCodes: [] };
    const ten = Object.fromEntries(Array.from({ length: 10 }, (_, i) => [i + 3, 'ST']));
    expect(relationshipsFull({ ...victim, relationships: ten }, lists)).toBe(true);
    expect(relationshipsFull({ ...victim, relationships: { ...ten, 3: '' } }, lists)).toBe(false);
    // A relationship to offender 12 is sent like any other.
    const sent = toVictimDetails({ ...victim, relationships: { 12: 'AQ' } }, many, lists).relationships;
    expect(sent).toEqual([{ offenderSequenceNumber: 12, code: 'AQ' }]);
  });

  it('is edited from what the view holds, and keeps the name it opened with', () => {
    const v = {
      id: 'v-1',
      sequenceNumber: 1,
      sequenceLabel: '001',
      nameDisplay: 'Lee, Ann',
      nameRecordNumber: 7,
      details: {
        victimType: 'I',
        nameId: 'name-7',
        offenseCodes: ['13A'],
        relationships: [{ offenderSequenceNumber: 1, code: 'SE' }],
      },
    } as NibrsVictim;
    expect(victimFormFrom(v)).toMatchObject({ nameId: 'name-7', openedNameId: 'name-7', relationships: { 1: 'SE' } });
  });
});

describe('people', () => {
  it('clears the descriptors when another person is linked, and keeps them for the same one', () => {
    const f = { nameId: 'a', nameLabel: 'A', openedNameId: 'a', age: '30', sex: 'M', race: 'W', ethnicity: 'N' };
    expect(withName(f, { id: 'b', label: 'B' })).toMatchObject({
      nameId: 'b',
      age: '',
      sex: '',
      race: '',
      ethnicity: '',
    });
    expect(withName(f, { id: 'a', label: 'A' })).toMatchObject({ age: '30' });
    expect(withName(f, null)).toMatchObject({ nameId: null, age: '30' });
    // Unlinking and then linking someone else clears the first person's descriptors too; relinking them keeps them.
    expect(withName(withName(f, null), { id: 'b', label: 'B' })).toMatchObject({ nameId: 'b', age: '', sex: '' });
    expect(withName(withName(f, null), { id: 'a', label: 'A' })).toMatchObject({ nameId: 'a', age: '30' });
    expect(toOffenderDetails({ ...f, id: undefined, age: ' ' })).toEqual({
      nameId: 'a',
      age: null,
      sex: 'M',
      race: 'W',
      ethnicity: 'N',
    });
  });

  it('describes a person from the lists', () => {
    expect(personSummary({ age: '2530', sex: 'M', race: 'W' }, lists)).toBe('age 25–30 · male · White');
    expect(personSummary({ age: '00' }, lists)).toBe('age unknown');
    expect(personSummary({}, lists)).toBe('No description');
  });

  it('names the age forms the save reads, the infant codes for a victim only', () => {
    expect(ageHint(lists, true)).toContain('NN = Under 24 Hours');
    expect(ageHint(lists, false)).not.toContain('NN');
    expect(ageHint(lists, false)).toContain('00 = Unknown');
  });
});

describe('the check', () => {
  it('is summed up in words', () => {
    expect(checkSummary(emptyNibrs())).toBe('No Group A offense');
    expect(checkSummary(emptyNibrs({ offenses: [offense('13A')], errorCount: 2 }))).toBe('2 to fix');
    expect(checkSummary(emptyNibrs({ offenses: [offense('13A')], warningCount: 1 }))).toBe('1 to check');
    expect(checkSummary(emptyNibrs({ offenses: [offense('13A')] }))).toBe('Passes the NIBRS check');
  });
});

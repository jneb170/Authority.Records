// The Texas addendum's forms: what a Segment 9 line's and the drug seizure's saves send, and how stored ones read. The
// commands check every DPS rule: these only shape what was entered.
import { describe, expect, it } from 'vitest';
import type { TexasSexOffenseLineItem } from './api';
import {
  extendedLineText,
  familyViolenceDerivedLabel,
  isEmptySeizure,
  newSexOffenseLineForm,
  seizureFormErrors,
  seizureFormFrom,
  seizureLines,
  sexOffenseLineBlocked,
  sexOffenseLineFormFrom,
  sexOffenseNumbersHelp,
  toSeizure,
  toSexOffenseLine,
  wholeNumber,
} from './texas';
import { emptyNibrs, lists, texasLists } from './testLists';

const victim = (n: number) => ({ id: `v${n}`, sequenceNumber: n, sequenceLabel: String(n).padStart(3, '0') });
const offender = (n: number) => ({ id: `o${n}`, sequenceNumber: n, sequenceLabel: String(n).padStart(2, '0') });
const twoByTwo = () =>
  emptyNibrs({
    victims: [victim(1), victim(2)] as never,
    offenders: [offender(1), offender(2)] as never,
  });
const lineItem = (over: Partial<TexasSexOffenseLineItem['line']> = {}): TexasSexOffenseLineItem => ({
  id: 'line-1',
  label: 'Victim 001 and offender 01',
  line: { victimSequenceNumber: 1, offenderSequenceNumber: 1, codes: ['01'], extended: null, ...over },
});

describe('a Segment 9 line', () => {
  it('starts from the first NIBRS victim and offender without a line, else the first pair, else 1 and 1', () => {
    const nibrs = twoByTwo();
    expect(newSexOffenseLineForm(nibrs, [lineItem()])).toMatchObject({ victim: '1', offender: '2' });
    const all = [1, 2].flatMap((v) =>
      [1, 2].map((o) => lineItem({ victimSequenceNumber: v, offenderSequenceNumber: o })),
    );
    expect(newSexOffenseLineForm(nibrs, all)).toMatchObject({ victim: '1', offender: '1' });
    expect(newSexOffenseLineForm(emptyNibrs(), [])).toMatchObject({ victim: '1', offender: '1', codes: [] });
  });

  it('asks for both numbers, whole, and a code before it is sent: a blank number is not 0', () => {
    const form = { ...newSexOffenseLineForm(twoByTwo(), []), codes: ['01'] };
    expect(sexOffenseLineBlocked({ ...form, offender: '' })).toMatch(/0 for an unknown offender/);
    expect(sexOffenseLineBlocked({ ...form, victim: '1.5' })).toBe('The numbers are whole numbers.');
    expect(sexOffenseLineBlocked({ ...form, codes: [] })).toBe('Tick at least one Texas sex offense.');
    expect(sexOffenseLineBlocked({ ...form, offender: '0' })).toBeUndefined();
  });

  it('is sent with the codes in the list’s order and no extended block without 03, 06 or 08', () => {
    const form = { ...newSexOffenseLineForm(twoByTwo(), []), codes: ['01'], relationship: 'SE' };
    expect(toSexOffenseLine(form, lists, texasLists)).toEqual({
      victimSequenceNumber: 1,
      offenderSequenceNumber: 1,
      codes: ['01'],
      extended: null,
    });
  });

  it('carries its own victim and offender data with 03, 06 or 08, blanks left for the server to fill', () => {
    const form = {
      ...newSexOffenseLineForm(twoByTwo(), []),
      offender: '0',
      codes: ['08', '03'],
      victimPerson: { age: ' 12 ', sex: 'F', race: '', ethnicity: '' },
      weapons: [
        { code: '40', automatic: true },
        { code: '11', automatic: true },
      ],
      injuries: ['M'],
      bias: ['88'],
    };
    const line = toSexOffenseLine(form, lists, texasLists);
    expect(line.codes).toEqual(['03', '08']);
    expect(line.offenderSequenceNumber).toBe(0);
    expect(line.extended).toEqual({
      victimAge: '12',
      victimSex: 'F',
      victimRace: null,
      victimEthnicity: null,
      offenderAge: null,
      offenderSex: null,
      offenderRace: null,
      offenderEthnicity: null,
      relationship: null,
      locationType: null,
      // Only a firearm keeps "automatic".
      weapons: [
        { code: '40', automatic: false },
        { code: '11', automatic: true },
      ],
      injuries: ['M'],
      offenderSuspectedOfUsing: [],
      biasMotivations: ['88'],
    });
  });

  it('opens from a stored line, its extended block included, and is sent back unchanged', () => {
    const stored = lineItem({
      codes: ['06'],
      extended: {
        victimAge: '30',
        victimSex: 'F',
        offenderSex: 'M',
        relationship: 'ST',
        weapons: [{ code: '12', automatic: true }],
        injuries: ['N'],
        offenderSuspectedOfUsing: [],
        biasMotivations: ['88'],
      },
    });
    const form = sexOffenseLineFormFrom(stored);
    expect(form).toMatchObject({ lineId: 'line-1', victim: '1', offender: '1', codes: ['06'], relationship: 'ST' });
    expect(form.victimPerson).toEqual({ age: '30', sex: 'F', race: '', ethnicity: '' });
    expect(toSexOffenseLine(form, lists, texasLists).extended).toMatchObject({
      victimAge: '30',
      offenderSex: 'M',
      weapons: [{ code: '12', automatic: true }],
    });
  });

  it('reads in full without opening the editor', () => {
    expect(
      extendedLineText(
        {
          victimAge: '12',
          victimSex: 'F',
          weapons: [{ code: '12', automatic: true }],
          injuries: ['M'],
          relationship: 'ST',
          offenderSuspectedOfUsing: [],
          biasMotivations: [],
        },
        lists,
      ),
    ).toBe(
      'Victim: age 12 · female; Offender: not described; relationship: Victim Was Stranger; weapons: Handgun (automatic); injuries: Apparent Minor Injury',
    );
  });

  it('says which numbers the incident’s victims and offenders have, and the range of a line’s own', () => {
    expect(sexOffenseNumbersHelp(twoByTwo(), texasLists)).toBe(
      "Use a NIBRS victim's and offender's numbers when the line is about them (victims: Victim 001, Victim 002; offenders: Offender 01, Offender 02). " +
        'Otherwise give the line its own numbers: victim 1 to 999, offender 1 to 99, or 0 for an unknown offender.',
    );
    expect(sexOffenseNumbersHelp(emptyNibrs(), texasLists)).toMatch(/victims: none; offenders: none/);
  });
});

describe('the family violence override', () => {
  it('names what "as the relationships say" reports, or that clearing the override removes Segment 8', () => {
    const indicator = { applies: true, derived: null, override: null, reason: '', needsChoice: true };
    expect(familyViolenceDerivedLabel({ ...indicator, derived: true })).toBe('As the relationships say (Y)');
    expect(familyViolenceDerivedLabel({ ...indicator, derived: false })).toBe('As the relationships say (N)');
    expect(familyViolenceDerivedLabel(indicator)).toBe('As the relationships say (a choice is needed)');
    expect(familyViolenceDerivedLabel({ ...indicator, override: true })).toBe('Clear the override');
  });
});

describe('the drug seizure', () => {
  const stored = {
    marijuanaFieldType: 3,
    marijuanaFieldCount: 2,
    methamphetamineLabs: 1,
    otherLabs: 4,
    precursors: [{ quantity: 1200, measurement: 'GM' }],
  };

  it('opens from the stored seizure, each lab count under its drug type', () => {
    const form = seizureFormFrom(stored, texasLists);
    expect(form.fieldType).toBe('3');
    expect(form.fieldCount).toBe('2');
    expect(form.labs).toEqual({ '1': '1', '2': '', '3': '', '4': '', '5': '', '6': '4' });
    expect(form.precursors).toEqual([{ quantity: '1200', measurement: 'GM' }]);
  });

  it('is sent as the command takes it: a blank row dropped, a half-filled one sent for the server to refuse', () => {
    const form = {
      ...seizureFormFrom(stored, texasLists),
      precursors: [
        { quantity: '1200', measurement: 'GM' },
        { quantity: '', measurement: '' },
        { quantity: '', measurement: 'LT' },
      ],
    };
    expect(toSeizure(form, texasLists)).toEqual({
      marijuanaFieldType: 3,
      marijuanaFieldCount: 2,
      methamphetamineLabs: 1,
      amphetamineLabs: null,
      p2pLabs: null,
      pcpLabs: null,
      crackCocaineLabs: null,
      otherLabs: 4,
      precursors: [
        { quantity: 1200, measurement: 'GM' },
        { quantity: 0, measurement: 'LT' },
      ],
    });
  });

  it('with nothing entered is a clear', () => {
    const empty = toSeizure(seizureFormFrom(null, texasLists), texasLists);
    expect(isEmptySeizure(empty)).toBe(true);
    expect(isEmptySeizure(toSeizure(seizureFormFrom(stored, texasLists), texasLists))).toBe(false);
  });

  it('marks a number that is not whole', () => {
    const form = {
      ...seizureFormFrom(null, texasLists),
      fieldCount: 'two',
      precursors: [{ quantity: '1.5', measurement: 'GM' }],
    };
    form.labs['2'] = '-1';
    expect(seizureFormErrors(form)).toEqual({
      'field-count': 'Enter a whole number.',
      'labs-2': 'Enter a whole number.',
      'precursor-0-quantity': 'Enter a whole number.',
    });
    expect(wholeNumber(' 7 ')).toBe(7);
    expect(wholeNumber('')).toBeNull();
  });

  it('reads a line per part', () => {
    expect(seizureLines(stored, texasLists)).toEqual([
      'Marijuana fields and gardens: 2 Cultivated Fields',
      'Clandestine labs: Methamphetamine 1, Other (Controlled Substances) 4',
      'Precursor chemicals: 1,200 Gram',
    ]);
  });
});

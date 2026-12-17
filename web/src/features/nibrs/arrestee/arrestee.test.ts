// What the arrestee section says and sends, from the server's report and lists alone (arrestee.ts).
import { describe, expect, it } from 'vitest';
import {
  arresteeFormFrom,
  codeOptions,
  codeText,
  offenseOptions,
  offersSecondWeapon,
  personText,
  reportKindText,
  toArresteeDetails,
  type ArresteeReport,
} from './arrestee';
import { arresteeLists as lists, emptyReport } from './testLists';

const report = (over: Partial<ArresteeReport>): ArresteeReport => ({ ...emptyReport('c1'), ...over });

describe('how the record is reported', () => {
  it('says each kind in the classic section’s words', () => {
    expect(reportKindText(report({ reportKind: 'GroupB' }), 'Citation')).toBe(
      'Reported as a Group B Arrest Report of its own.',
    );
    expect(reportKindText(report({ reportKind: 'NotReportedYet', onceReportedKind: 'GroupB' }), 'Citation')).toBe(
      'Not reported yet: the citation is reported once it is issued, as a Group B Arrest Report.',
    );
    expect(reportKindText(report({ reportKind: 'NotReportedYet', onceReportedKind: null }), 'Arrest')).toBe(
      'Not reported yet: the arrest is reported once it is opened.',
    );
    expect(
      reportKindText(
        report({ reportKind: 'NotReportable', notReportedReason: 'Another agency reports it..' }),
        'Citation',
      ),
    ).toBe('Not reported to NIBRS: Another agency reports it.');
    expect(reportKindText(report({ reportKind: 'NotReportable', notReportedReason: null }), 'Citation')).toBe(
      'Not reported to NIBRS.',
    );
  });
});

describe('values and suggestions', () => {
  it('shows the stored value, else the suggestion a blank takes, else a dash', () => {
    expect(codeText(lists.sex, 'F')).toBe('F = Female');
    expect(codeText(lists.sex, null, 'M')).toBe('— (suggested: M = Male)');
    expect(codeText(lists.sex, null)).toBe('—');
    // A code the list no longer holds stays shown as it is.
    expect(codeText(lists.sex, 'Q')).toBe('Q');
  });

  it('shows DE 47 to 50 as stored, or the suggestion only when every one is blank', () => {
    const suggestions = { ...emptyReport('c1').suggestions, age: '40', sex: 'M' };
    expect(personText(lists, { age: '34', race: 'W' }, suggestions)).toBe('age 34 · White');
    expect(personText(lists, {}, suggestions)).toBe('— (suggested: age 40 · male)');
    expect(personText(lists, {}, emptyReport('c1').suggestions)).toBe('—');
  });

  it('offers the charges’ offenses first, then every other with its group, and keeps a value the list lacks', () => {
    const options = offenseOptions(lists, ['90Z'], '23H', '90Z');
    expect(options.map((o) => o.label)).toEqual([
      'Not set (suggested: 90Z All Other Offenses)',
      '90Z All Other Offenses (from the charges)',
      '13B Simple Assault (Group A)',
      '90D Driving Under the Influence (Group B)',
      '23H',
    ]);
    expect(codeOptions(lists.race, '', 'W')[0]).toEqual({ id: '', label: 'Not set (suggested: White)' });
  });
});

describe('the form', () => {
  it('sends blanks as null, no type of arrest for a citation, and automatic only for a firearm', () => {
    const form = arresteeFormFrom({ typeOfArrest: 'S', armedWith: [{ code: '16', automatic: false }] });
    form.armed[0] = { code: '16', automatic: true };
    form.armed[1] = { code: '12', automatic: true };
    form.age = ' 34 ';
    expect(toArresteeDetails(form, 'Citation', lists)).toEqual({
      typeOfArrest: null,
      arrestOffenseCode: null,
      armedWith: [
        { code: '16', automatic: false },
        { code: '12', automatic: true },
      ],
      age: '34',
      sex: null,
      race: null,
      ethnicity: null,
      residentStatus: null,
      juvenileDisposition: null,
    });
    expect(toArresteeDetails(form, 'Arrest', lists).typeOfArrest).toBe('S');
  });

  it('offers a second weapon after a first that does not stand alone, or when one is stored', () => {
    const form = arresteeFormFrom({ armedWith: [] });
    expect(offersSecondWeapon(lists, form)).toBe(false);
    form.armed[0] = { code: '01', automatic: false };
    expect(offersSecondWeapon(lists, form)).toBe(false);
    form.armed[0] = { code: '12', automatic: false };
    expect(offersSecondWeapon(lists, form)).toBe(true);
    const stored = arresteeFormFrom({
      armedWith: [
        { code: '01', automatic: false },
        { code: '16', automatic: false },
      ],
    });
    expect(offersSecondWeapon(lists, stored)).toBe(true);
  });
});

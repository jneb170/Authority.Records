// What the unit, default restriction and shift forms check before sending, what they send, and where a server's
// validation refusal lands.
import { ApiProblem } from '../../api/problems';
import type { OrgUnit, Shift } from './api';
import {
  checkRestriction,
  checkShift,
  checkUnit,
  crossesMidnight,
  hhmm,
  serverErrors,
  shiftValues,
  toCreateShift,
  toCreateUnit,
  toDefaultRestriction,
  toUpdateShift,
  toUpdateUnit,
  TOP,
  unitValues,
} from './structureForms';

const orgUnit: OrgUnit = {
  id: 'u1',
  parentId: 'p1',
  name: 'North',
  code: 'N',
  kind: 0,
  typeLabel: 'District',
  isActive: true,
  depth: 1,
  version: 7,
  defaultRestriction: null,
};

describe('the unit form', () => {
  it('asks for a name and keeps to the columns', () => {
    expect(checkUnit({ name: '  ', code: '', kind: '0', typeLabel: '', parent: TOP })).toEqual({ name: 'Enter a name.' });
    expect(checkUnit({ name: 'x'.repeat(101), code: 'c'.repeat(41), kind: '0', typeLabel: 't'.repeat(41), parent: TOP })).toEqual({
      name: 'Must be 100 characters or fewer.',
      code: 'Must be 40 characters or fewer.',
      typeLabel: 'Must be 40 characters or fewer.',
    });
    expect(checkUnit({ name: 'North', code: '', kind: '1', typeLabel: '', parent: TOP })).toEqual({});
  });

  it('sends a new unit trimmed, blanks as null, at the top as a null parent', () => {
    expect(toCreateUnit({ name: ' Traffic ', code: ' ', kind: '1', typeLabel: '', parent: TOP })).toEqual({
      name: 'Traffic',
      code: null,
      kind: 1,
      typeLabel: null,
      parentId: null,
    });
    expect(toCreateUnit({ name: 'Squad', code: 'S1', kind: '0', typeLabel: 'Squad', parent: 'p9' }).parentId).toBe('p9');
  });

  it('sends every field of a change and the version the edit began with', () => {
    const values = unitValues(orgUnit);
    expect(values).toEqual({ name: 'North', code: 'N', kind: '0', typeLabel: 'District', parent: 'p1' });
    expect(toUpdateUnit({ ...values, parent: TOP }, orgUnit)).toEqual({
      name: 'North',
      code: 'N',
      kind: 0,
      typeLabel: 'District',
      parentId: null,
      expectedVersion: 7,
    });
  });
});

describe('the default restriction form', () => {
  it('asks for a reason whether it sets or clears', () => {
    expect(checkRestriction({ category: 'Sensitive', reason: ' ' })).toEqual({ reason: 'Give the reason.' });
    expect(checkRestriction({ category: '', reason: '' })).toEqual({ reason: 'Give the reason.' });
    expect(checkRestriction({ category: 'Internal', reason: 'r'.repeat(301) })).toEqual({ reason: 'Must be 300 characters or fewer.' });
  });

  it('sends a cleared restriction as null', () => {
    expect(toDefaultRestriction({ category: '', reason: ' Unit disbanded ' })).toEqual({ category: null, reason: 'Unit disbanded' });
    expect(toDefaultRestriction({ category: 'Internal', reason: 'IA' })).toEqual({ category: 'Internal', reason: 'IA' });
  });
});

describe('the shift form', () => {
  const shift: Shift = { id: 's1', name: 'Nights', startsAt: '22:00:00', endsAt: '06:00:00', crossesMidnight: true, isActive: true, version: 3 };

  it('takes times on the 24-hour clock, and refuses a shift that ends when it starts', () => {
    expect(checkShift({ name: 'Days', startsAt: '7:00', endsAt: '15:00' })).toEqual({});
    expect(checkShift({ name: '', startsAt: '24:00', endsAt: '7pm' })).toEqual({
      name: 'Enter a name.',
      startsAt: 'Enter a time as HH:mm, 00:00 to 23:59.',
      endsAt: 'Enter a time as HH:mm, 00:00 to 23:59.',
    });
    expect(checkShift({ name: 'Odd', startsAt: '07:00', endsAt: '7:00' })).toEqual({
      endsAt: 'A shift ends at a different time than it starts.',
    });
  });

  it('crosses midnight when it ends before it starts', () => {
    expect(crossesMidnight('22:00', '06:00')).toBe(true);
    expect(crossesMidnight('06:00', '14:00')).toBe(false);
    expect(crossesMidnight('', '06:00')).toBe(false);
  });

  it('reads the API’s times as HH:mm and sends them so, with the version the edit began with', () => {
    expect(hhmm('07:00:00')).toBe('07:00');
    expect(hhmm('7:05')).toBe('07:05');
    expect(shiftValues(shift)).toEqual({ name: 'Nights', startsAt: '22:00', endsAt: '06:00' });
    expect(toCreateShift({ name: ' Days ', startsAt: '7:00', endsAt: '15:00' })).toEqual({ name: 'Days', startsAt: '07:00', endsAt: '15:00' });
    expect(toUpdateShift(shiftValues(shift), shift)).toEqual({ name: 'Nights', startsAt: '22:00', endsAt: '06:00', expectedVersion: 3 });
  });
});

describe('serverErrors', () => {
  const validation = (errors: Record<string, string[]>) =>
    new ApiProblem(400, { title: 'Validation', status: 400, code: 'validation', errors });

  it('puts each message on its field, matching the server’s names without case, and keeps the rest', () => {
    const found = serverErrors(validation({ Name: ['Taken.'], startsAt: ['Give startsAt.'], ExpectedVersion: ['Too low.'] }), {
      name: 'name',
      startsAt: 'start',
    });
    expect(found).toEqual({ fields: { name: 'Taken.', start: 'Give startsAt.' }, other: ['Too low.'] });
  });

  it('leaves any other problem, and a validation refusal naming no field, to the problem message', () => {
    expect(serverErrors(new ApiProblem(403, { title: 'Forbidden', status: 403, code: 'forbidden' }), {})).toBeUndefined();
    expect(serverErrors(validation({}), { name: 'name' })).toBeUndefined();
    expect(serverErrors(new Error('offline'), {})).toBeUndefined();
  });
});

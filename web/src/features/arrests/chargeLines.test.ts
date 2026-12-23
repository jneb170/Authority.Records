import { expect, it } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { RecordCharge } from './api';
import {
  addAgain,
  addCharge,
  changeLine,
  fromRead,
  lineErrors,
  moveLine,
  placeOf,
  removeLine,
  sameLines,
  takeLineErrors,
  toChargeInputs,
  undoRemove,
} from './chargeLines';

const theft = { id: 'c2', offenseName: 'Theft', isActive: true, isCitationEligible: false };
const read = (lineId: string, chargeId: string, line: object = {}) =>
  ({
    chargeId,
    offenseName: chargeId,
    linkedAtUtc: '2026-11-20T20:31:00',
    arrestLine: { lineId, sequence: 1, counts: 1, offenseDate: null, familyViolence: null, ...line },
  }) as unknown as RecordCharge;
const saved = () => fromRead([read('l1', 'c1'), read('l2', 'c2', { counts: 2, offenseDate: '2026-11-01' })]);

it('sends the whole list in the order shown, with each line’s answers', () => {
  let lines = saved();
  const added = addCharge(lines, theft, '');
  expect(added.did).toBe('added');
  lines = moveLine(added.lines, added.key, -1);
  lines = moveLine(lines, added.key, -1);
  lines = changeLine(lines, 'l1', { counts: ' 3 ', familyViolence: 'yes' });
  lines = removeLine(lines, 'l2');
  expect(toChargeInputs(lines)).toEqual([
    { chargeId: 'c2', lineId: null, counts: 1, offenseDate: null, familyViolence: null },
    { chargeId: 'c1', lineId: 'l1', counts: 3, offenseDate: null, familyViolence: true },
  ]);
  expect(sameLines(lines, saved())).toBe(false);
});

it('holds one charge on two lines, for offenses on two dates, and tells them apart', () => {
  const again = addAgain(saved(), 'l2');
  expect(again.lines.map((l) => l.charge.id)).toEqual(['c1', 'c2', 'c2']);
  const lines = changeLine(again.lines, again.key, { offenseDate: '2026-11-02' });
  expect(lines.map((l) => l.offenseDate)).toEqual(['', '2026-11-01', '2026-11-02']);
  expect(toChargeInputs(removeLine(lines, 'l2')).map((l) => l.offenseDate)).toEqual([null, '2026-11-02']);
});

it('does not add a charge twice with the same offense date, and keeps one that was being taken off', () => {
  expect(addCharge(saved(), theft, '2026-11-01')).toMatchObject({ did: 'already', key: 'l2' });
  const removed = removeLine(saved(), 'l2');
  const kept = addCharge(removed, theft, '2026-11-01');
  expect(kept).toMatchObject({ did: 'kept', key: 'l2' });
  expect(sameLines(kept.lines, saved())).toBe(true);
  expect(sameLines(undoRemove(removed, 'l2'), saved())).toBe(true);
});

it('moves a line past one that is being taken off, and never past the ends', () => {
  const three = fromRead([read('l1', 'c1'), read('l2', 'c2'), read('l3', 'c3')]);
  const lines = moveLine(removeLine(three, 'l2'), 'l3', -1);
  expect(toChargeInputs(lines).map((l) => l.lineId)).toEqual(['l3', 'l1']);
  expect([placeOf(lines, 'l3'), placeOf(lines, 'l2'), placeOf(lines, 'l1')]).toEqual([1, undefined, 2]);
  expect(moveLine(lines, 'l3', -1)).toBe(lines);
  expect(moveLine(three, 'l3', 1)).toBe(three);
});

it('finds what the server would refuse: the counts, a date after the arrest, and the same charge said twice', () => {
  const at = (lines: ReturnType<typeof saved>) => lineErrors(lines, '2026-11-20').map((e) => [e.key, e.field]);
  expect(at(saved())).toEqual([]);
  for (const counts of ['', '0', '1.5', 'x'])
    expect(at(changeLine(saved(), 'l1', { counts }))).toEqual([['l1', 'counts']]);
  expect(at(changeLine(saved(), 'l2', { offenseDate: '2026-11-21' }))).toEqual([['l2', 'offenseDate']]);
  expect(at(changeLine(saved(), 'l2', { offenseDate: '2026-11-20' }))).toEqual([]);
  const twice = addAgain(fromRead([read('l1', 'c1')]), 'l1');
  expect(at(twice.lines)).toEqual([[twice.key, 'offenseDate']]);
  expect(at(changeLine(twice.lines, twice.key, { familyViolence: 'yes' }))).toEqual([]);
  // A line being taken off is not sent, so nothing about it stops the save.
  expect(at(removeLine(changeLine(saved(), 'l1', { counts: '0' }), 'l1'))).toEqual([]);
});

it('puts a refused save’s errors on the lines it sent, counting past one being taken off', () => {
  const sent = removeLine(saved(), 'l1');
  const problem = new ApiProblem(400, {
    code: 'validation',
    detail: 'Too many.',
    errors: {
      'Charges[0].Counts': ['Too many.'],
      'Charges[7].Counts': ['Which?'],
      Charges: ['At most 100.'],
      ArrestNum: ['Taken.'],
    },
  });
  const { errors, rest } = takeLineErrors(problem, sent);
  expect(errors).toEqual([{ key: 'l2', field: 'counts', message: 'Too many.' }]);
  expect((rest as ApiProblem).problem.errors).toEqual({
    'Charges[7].Counts': ['Which?'],
    Charges: ['At most 100.'],
    ArrestNum: ['Taken.'],
  });
  const other = new ApiProblem(409, { code: 'concurrency' });
  expect(takeLineErrors(other, sent)).toEqual({ errors: [], rest: other });
});

// A unit assignment as typed: checked as the server checks it, sent as agency-local dates, and where one stands on the
// agency's today (what can still be ended or cancelled).
import type { UnitAssignment } from './api';
import {
  assignmentDates,
  assignmentState,
  assignmentValues,
  canCancel,
  canEnd,
  checkAssignment,
  checkEnd,
  inHistoryOrder,
  NO_SHIFT,
  toAssignUser,
  toEndAssignment,
  type AssignmentValues,
} from './assignmentForm';

const today = '2026-12-09';
const valid = (over: Partial<AssignmentValues> = {}): AssignmentValues => ({
  ...assignmentValues(today),
  unit: 'u1',
  ...over,
});

const assignment = (over: Partial<UnitAssignment> = {}): UnitAssignment => ({
  id: 'a1',
  userId: 'p1',
  unitId: 'u1',
  unitName: 'Patrol',
  position: 0,
  kind: 0,
  shiftId: null,
  shiftName: null,
  startsOn: '2026-11-01',
  endsOn: null,
  isCancelled: false,
  isCurrent: true,
  version: 4,
  ...over,
});

describe('a new unit assignment', () => {
  it('starts as a primary member from the agency’s today, with no shift and no end', () => {
    expect(assignmentValues(today)).toEqual({
      unit: '',
      position: '0',
      kind: '0',
      shift: NO_SHIFT,
      startsOn: today,
      endsOn: '',
    });
  });

  it('needs a unit and a real start day, and an end on or after the start', () => {
    expect(checkAssignment(valid())).toEqual({});
    expect(checkAssignment(valid({ unit: '' }))).toEqual({ unit: 'Choose a unit.' });
    expect(checkAssignment(valid({ startsOn: '' })).startsOn).toBe('Enter the day the assignment starts.');
    expect(checkAssignment(valid({ startsOn: '2026-02-30' })).startsOn).toBe('Enter the day the assignment starts.');
    expect(checkAssignment(valid({ endsOn: '2026-13-01' })).endsOn).toBe(
      'Enter the last day of the assignment, or leave it empty.',
    );
    expect(checkAssignment(valid({ endsOn: '2026-12-08' })).endsOn).toBe(
      'An assignment ends on or after the day it starts.',
    );
    // One day long: it ends on the day it starts, its last day.
    expect(checkAssignment(valid({ endsOn: today }))).toEqual({});
  });

  it('is sent with numbers for the position and kind, null for no shift or no end, and the dates as typed', () => {
    expect(toAssignUser(valid())).toEqual({
      unitId: 'u1',
      position: 0,
      kind: 0,
      shiftId: null,
      startsOn: today,
      endsOn: null,
    });
    expect(
      toAssignUser(valid({ position: '1', kind: '1', shift: 's1', startsOn: '2026-12-31', endsOn: '2027-01-31' })),
    ).toEqual({
      unitId: 'u1',
      position: 1,
      kind: 1,
      shiftId: 's1',
      startsOn: '2026-12-31',
      endsOn: '2027-01-31',
    });
  });
});

describe('ending an assignment', () => {
  it('takes a real day on or after its start, a past one too', () => {
    const a = assignment({ startsOn: '2026-11-01' });
    expect(checkEnd({ endsOn: '2026-11-01' }, a)).toEqual({});
    expect(checkEnd({ endsOn: '2026-11-15' }, a)).toEqual({});
    expect(checkEnd({ endsOn: '' }, a)).toEqual({ endsOn: 'Enter the last day of the assignment.' });
    expect(checkEnd({ endsOn: '2026-10-31' }, a)).toEqual({
      endsOn: 'It starts on Nov 1, 2026: end it on that day or later.',
    });
    expect(toEndAssignment({ endsOn: '2026-11-15' }, a)).toEqual({ endsOn: '2026-11-15', expectedVersion: 4 });
  });
});

describe('where an assignment stands on the agency’s today', () => {
  it('is current through its last day, ended after it, still to start before its first, and cancelled whatever its dates', () => {
    expect(assignmentState(assignment({ endsOn: today }), today)).toBe('current');
    expect(assignmentState(assignment({ endsOn: '2026-12-08' }), today)).toBe('ended');
    expect(assignmentState(assignment({ startsOn: '2026-12-10' }), today)).toBe('future');
    expect(assignmentState(assignment({ startsOn: today }), today)).toBe('current');
    expect(assignmentState(assignment({ startsOn: '2026-12-10', isCancelled: true }), today)).toBe('cancelled');
  });

  it('can be ended until it is over, and cancelled only from the day it starts, as Personnel.End and Cancel allow', () => {
    expect(canEnd(assignment(), today)).toBe(true);
    expect(canEnd(assignment({ endsOn: today }), today)).toBe(true);
    expect(canEnd(assignment({ endsOn: '2026-12-08' }), today)).toBe(false);
    expect(canEnd(assignment({ isCancelled: true }), today)).toBe(false);
    expect(canEnd(assignment({ startsOn: '2027-01-01' }), today)).toBe(true);

    expect(canCancel(assignment({ startsOn: today }), today)).toBe(true);
    expect(canCancel(assignment({ startsOn: '2027-01-01' }), today)).toBe(true);
    expect(canCancel(assignment({ startsOn: '2026-12-08' }), today)).toBe(false);
    expect(canCancel(assignment({ startsOn: today, isCancelled: true }), today)).toBe(false);
  });

  it('reads its dates as calendar days', () => {
    expect(assignmentDates(assignment())).toBe('From Nov 1, 2026');
    expect(assignmentDates(assignment({ endsOn: '2026-12-31' }))).toBe('Nov 1, 2026 to Dec 31, 2026');
  });
});

describe('the history', () => {
  it('comes newest first, primary before temporary on one day, then by unit name and id, whatever order it came in', () => {
    const rows = [
      assignment({ id: 'old', startsOn: '2025-01-01' }),
      assignment({ id: 't2', startsOn: '2026-12-01', kind: 1, unitName: 'Traffic' }),
      assignment({ id: 'p', startsOn: '2026-12-01', kind: 0, unitName: 'Patrol' }),
      assignment({ id: 't1', startsOn: '2026-12-01', kind: 1, unitName: 'Burglary' }),
      assignment({ id: 'b', startsOn: '2026-12-01', kind: 1, unitName: 'Traffic' }),
    ];
    const expected = ['p', 't1', 'b', 't2', 'old'];
    expect(inHistoryOrder(rows).map((a) => a.id)).toEqual(expected);
    expect(inHistoryOrder([...rows].reverse()).map((a) => a.id)).toEqual(expected);
  });
});

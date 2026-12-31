// The roles of the person screen in order and in words, and the last days marked as near (roadmap 1.3R, PR 7).
import type { RoleAssignment } from './api';
import { dayAfter, daysUntil, endingOn, endingWords, endsSoon, heldDays } from './dates';
import {
  affiliationName,
  canCancelRole,
  canRevoke,
  canSetLastDay,
  checkGiveRole,
  checkLastDay,
  daysInWords,
  lastChange,
  rolesInOrder,
  sameRoleOn,
  toAssignRole,
} from './roleAssignment';

const given = (id: string, over: Partial<RoleAssignment> = {}): RoleAssignment => ({
  id,
  role: id,
  displayName: id,
  isInactive: false,
  startsOn: '2026-12-01',
  endsOn: null,
  state: 'Current',
  assignedBy: null,
  assignedAtUtc: '2026-12-01T15:00:00',
  changedBy: null,
  changedAtUtc: null,
  version: 1,
  ...over,
});

describe('rolesInOrder', () => {
  it('puts what is held now before what is to come, the nearest first, and what is over apart, latest first', () => {
    const { held, over } = rolesInOrder([
      given('Ended', { state: 'Ended', startsOn: '2026-01-01', endsOn: '2026-02-01' }),
      given('Next month', { state: 'Upcoming', startsOn: '2027-01-15' }),
      given('Now'),
      given('Revoked', { state: 'Revoked', startsOn: '2026-11-01' }),
      given('Next week', { state: 'Upcoming', startsOn: '2026-12-15' }),
      given('Cancelled', { state: 'Cancelled', startsOn: '2026-12-09' }),
    ]);
    expect(held.map((a) => a.id)).toEqual(['Now', 'Next week', 'Next month']);
    expect(over.map((a) => a.id)).toEqual(['Cancelled', 'Revoked', 'Ended']);
  });

  it('keeps two of the same days in one order, whatever order they come in', () => {
    const two = [given('b', { displayName: 'Clerk' }), given('a', { displayName: 'Clerk' })];
    expect(rolesInOrder(two).held.map((a) => a.id)).toEqual(['a', 'b']);
    expect(rolesInOrder([...two].reverse()).held.map((a) => a.id)).toEqual(['a', 'b']);
  });
});

describe('lastChange', () => {
  it.each([
    ['Revoked', 'Revoked'],
    ['Cancelled', 'Cancelled'],
    ['Current', 'Last day set'],
    ['Ended', 'Last day set'],
  ] as const)('of one that is %s is "%s"', (state, words) => {
    expect(lastChange({ state, changedAtUtc: '2026-12-02T15:00:00' })).toBe(words);
  });
  it('is nothing where nobody changed it', () => {
    expect(lastChange({ state: 'Ended', changedAtUtc: null })).toBeUndefined();
  });
});

describe('last days', () => {
  it('count calendar days, over a change of the clocks too', () => {
    expect(daysUntil('2026-12-09', '2026-12-09')).toBe(0);
    expect(daysUntil('2026-03-07', '2026-03-09')).toBe(2);
    expect(daysUntil('2026-10-31', '2026-11-02')).toBe(2);
  });

  it('are marked from today to the last of the agency’s days, and never where it gives 0', () => {
    expect(endsSoon('2026-12-09', '2026-12-09', 14)).toBe(true);
    expect(endsSoon('2026-12-23', '2026-12-09', 14)).toBe(true);
    expect(endsSoon('2026-12-24', '2026-12-09', 14)).toBe(false);
    expect(endsSoon('2026-12-08', '2026-12-09', 14)).toBe(false);
    expect(endsSoon('2026-12-09', '2026-12-09', 0)).toBe(false);
    expect(endsSoon(null, '2026-12-09', 14)).toBe(false);
  });

  it('are said in words', () => {
    expect(endingWords('2026-12-09', '2026-12-09')).toBe('ends today');
    expect(endingWords('2026-12-10', '2026-12-09')).toBe('ends tomorrow');
    expect(endingWords('2027-01-04', '2026-12-28')).toBe('ends in 7 days');
    // With the day where it stands nowhere else; today and tomorrow need none.
    expect(endingOn('2027-01-04', '2026-12-28')).toBe('ends in 7 days, on Jan 4, 2027');
    expect(endingOn('2026-12-10', '2026-12-09')).toBe('ends tomorrow');
    expect(heldDays({ startsOn: null, endsOn: null })).toBe('For good');
    expect(heldDays({ startsOn: '2026-12-09', endsOn: null })).toBe('From Dec 9, 2026');
    expect(heldDays({ startsOn: '2026-12-09', endsOn: '2027-01-04' })).toBe('Dec 9, 2026 to Jan 4, 2027');
    expect(heldDays({ startsOn: '2026-12-09', endsOn: '2026-12-09' })).toBe('Dec 9, 2026');
  });
});

it('says whether somebody is agency personnel, or that nobody has said', () => {
  expect([affiliationName('Agency'), affiliationName('NonAgency'), affiliationName(null)]).toEqual([
    'Agency personnel',
    'Not agency personnel',
    'Not said yet',
  ]);
});

describe('dayAfter', () => {
  it('crosses a month, a year and a change of the clocks', () => {
    expect(dayAfter('2026-12-31')).toBe('2027-01-01');
    expect(dayAfter('2028-02-28')).toBe('2028-02-29');
    expect(dayAfter('2026-11-01')).toBe('2026-11-02');
  });
});

describe('daysInWords', () => {
  it('reads inside a sentence', () => {
    expect(daysInWords({ startsOn: '2026-12-01', endsOn: '2026-12-15' })).toBe('from Dec 1, 2026 to Dec 15, 2026');
    expect(daysInWords({ startsOn: '2026-12-09', endsOn: '2026-12-09' })).toBe('on Dec 9, 2026');
    expect(daysInWords({ startsOn: '2026-12-01', endsOn: null })).toBe('from Dec 1, 2026 with no last day');
  });
});

describe('giving a role', () => {
  const today = '2026-12-09';
  const has = [
    given('now', { role: 'Clerk', endsOn: '2026-12-15' }),
    given('later', { role: 'Clerk', state: 'Upcoming', startsOn: '2027-01-04', endsOn: '2027-01-08' }),
    given('stopped', { role: 'Clerk', state: 'Revoked', startsOn: '2026-12-09', endsOn: '2026-12-09' }),
    given('other', { role: 'Officer' }),
  ];
  const give = (startsOn: string, endsOn = '', role = 'Clerk') => ({ role, startsOn, endsOn });

  it('finds the first assignment of the same role on any of the days, and none that is over', () => {
    expect(sameRoleOn(give('2026-12-15'), has)?.id).toBe('now');
    expect(sameRoleOn(give('2026-12-09', '2027-01-31'), has)?.id).toBe('now');
    expect(sameRoleOn(give('2026-12-16'), has)?.id).toBe('later');
    expect(sameRoleOn(give('2026-12-16', '2027-01-03'), has)).toBeUndefined();
    expect(sameRoleOn(give('2027-01-09'), has)).toBeUndefined();
    expect(sameRoleOn(give('2027-01-09', '', 'Officer'), has)?.id).toBe('other');
  });

  it('says what to enter instead', () => {
    expect(checkGiveRole(give('2026-12-16', '2027-01-03'), today, has)).toEqual({});
    expect(checkGiveRole(give('2027-01-09', '', 'Officer'), today, has)).toEqual({
      role: 'They have this role from Dec 1, 2026 with no last day: set its last day first.',
    });
    expect(checkGiveRole(give('', '2026-02-30', ''), today, has)).toEqual({
      role: 'Choose a role.',
      startsOn: 'Enter the first day.',
      endsOn: 'Enter the last day, or leave it empty.',
    });
  });

  it('sends no last day as none', () => {
    expect(toAssignRole(give('2026-12-16'))).toEqual({ role: 'Clerk', startsOn: '2026-12-16', endsOn: null });
  });
});

describe('what can still be changed', () => {
  const today = '2026-12-09';

  it('is a last day that can come nearer, a role that has started, and one that has not or starts today', () => {
    const can = (over: Partial<RoleAssignment>) => {
      const a = given('a', over);
      return [canSetLastDay(a, today), canRevoke(a), canCancelRole(a, today)];
    };
    expect(can({})).toEqual([true, true, false]);
    expect(can({ endsOn: '2026-12-09' })).toEqual([false, true, false]);
    expect(can({ startsOn: '2026-12-09' })).toEqual([true, true, true]);
    expect(can({ startsOn: '2026-12-10', state: 'Upcoming' })).toEqual([true, false, true]);
    expect(can({ startsOn: '2026-12-10', endsOn: '2026-12-10', state: 'Upcoming' })).toEqual([false, false, true]);
    for (const state of ['Ended', 'Revoked', 'Cancelled'] as const)
      expect(can({ startsOn: '2026-12-09', endsOn: '2026-12-31', state })).toEqual([false, false, false]);
  });

  it('is a last day from the nearest one to the day before the one it has', () => {
    const a = { startsOn: '2026-12-01', endsOn: '2026-12-15' };
    expect(checkLastDay('2026-12-09', a, today)).toBeUndefined();
    expect(checkLastDay('2026-12-14', a, today)).toBeUndefined();
    expect(checkLastDay('2026-12-15', a, today)).toBe('That is its last day already.');
    expect(checkLastDay('2040-01-01', { ...a, endsOn: null }, today)).toBeUndefined();
  });
});

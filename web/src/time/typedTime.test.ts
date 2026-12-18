import { describe, expect, it } from 'vitest';
import { isPartialDateTime, joinDateTime, parseTypedTime, splitDateTime } from './typedTime';

describe('parseTypedTime', () => {
  it.each([
    ['1430', '14:30'],
    ['0930', '09:30'],
    ['930', '09:30'],
    ['14:30', '14:30'],
    ['9:05', '09:05'],
    ['9.30', '09:30'],
    ['14', '14:00'],
    ['0', '00:00'],
    ['0000', '00:00'],
    ['2359', '23:59'],
    [' 14 30 ', '14:30'],
    ['2:30p', '14:30'],
    ['2:30 PM', '14:30'],
    ['230pm', '14:30'],
    ['2p', '14:00'],
    ['2 p.m.', '14:00'],
    ['11:59a', '11:59'],
    ['12a', '00:00'],
    ['12:15am', '00:15'],
    ['12p', '12:00'],
    ['12:45 pm', '12:45'],
  ])('reads %s as %s', (typed, time) => {
    expect(parseTypedTime(typed)).toBe(time);
  });

  it.each([
    '',
    '  ',
    '2400',
    '24',
    '1260',
    '14:3',
    '14:300',
    '12345',
    '0p',
    '13p',
    '14:30p',
    'noon',
    '2:30x',
    '1:2:3',
    '-1',
  ])('refuses %j', (typed) => {
    expect(parseTypedTime(typed)).toBeUndefined();
  });
});

describe('joinDateTime', () => {
  it('joins a whole date and time as a datetime-local input gives it', () => {
    expect(joinDateTime('2026-11-26', '2:30p')).toBe('2026-11-26T14:30');
  });

  it('is empty when nothing is entered', () => {
    expect(joinDateTime('', '  ')).toBe('');
  });

  it('keeps a half-entered value as typed, never as blank', () => {
    expect(joinDateTime('2026-11-26', '')).toBe('2026-11-26T');
    expect(joinDateTime('', '1430')).toBe('T1430');
    expect(joinDateTime('2026-11-26', '25')).toBe('2026-11-26T25');
    expect(joinDateTime('', '', true)).toBe('?T');
    expect(joinDateTime('', '1430', true)).toBe('?T1430');
  });
});

describe('splitDateTime', () => {
  it('splits a whole value, a date alone and a half-entered one', () => {
    expect(splitDateTime('2026-11-26T14:30')).toEqual({ date: '2026-11-26', time: '14:30' });
    expect(splitDateTime('2026-11-26')).toEqual({ date: '2026-11-26', time: '' });
    expect(splitDateTime('T1430')).toEqual({ date: '', time: '1430' });
    expect(splitDateTime('?T2:3')).toEqual({ date: '', time: '2:3' });
    expect(splitDateTime('')).toEqual({ date: '', time: '' });
    expect(splitDateTime(undefined)).toEqual({ date: '', time: '' });
  });
});

describe('isPartialDateTime', () => {
  it('is true only for a value with something entered that is not a whole date and time', () => {
    expect(isPartialDateTime('')).toBe(false);
    expect(isPartialDateTime(undefined)).toBe(false);
    expect(isPartialDateTime('2026-11-26T14:30')).toBe(false);
    expect(isPartialDateTime('2026-11-26T')).toBe(true);
    expect(isPartialDateTime('T14:30')).toBe(true);
    expect(isPartialDateTime('?T')).toBe(true);
    expect(isPartialDateTime('2026-11-26')).toBe(true);
  });
});

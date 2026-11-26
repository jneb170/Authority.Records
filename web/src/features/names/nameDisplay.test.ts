import { describe, expect, it } from 'vitest';
import { addYears, ageOn, calendarDate, dateOfBirthRange, displayName, formatHeight, todayIn } from './nameDisplay';

describe('calendarDate', () => {
  it('reads the date part only, whatever the browser zone', () => {
    expect(calendarDate('1985-03-12T00:00:00')).toBe('1985-03-12');
    expect(calendarDate(null)).toBeUndefined();
  });
});

describe('todayIn', () => {
  it("uses the agency's zone, not UTC, near midnight", () => {
    // 2026-11-27 03:30 UTC is still 26 November in Chicago.
    const instant = Date.UTC(2026, 10, 27, 3, 30);
    expect(todayIn('America/Chicago', instant)).toBe('2026-11-26');
    expect(todayIn('UTC', instant)).toBe('2026-11-27');
  });
});

describe('ageOn', () => {
  it('counts whole years, the birthday itself included', () => {
    expect(ageOn('1990-11-26', '2026-11-26')).toBe(36);
    expect(ageOn('1990-11-27', '2026-11-26')).toBe(35);
    expect(ageOn(undefined, '2026-11-26')).toBeUndefined();
    expect(ageOn('2030-01-01', '2026-11-26')).toBeUndefined();
  });

  it('counts a 29 February birthday on 28 February in a year without one, as .NET AddYears', () => {
    expect(ageOn('2000-02-29', '2023-02-28')).toBe(23);
    expect(ageOn('2000-02-29', '2023-02-27')).toBe(22);
    expect(ageOn('2000-02-29', '2024-02-28')).toBe(23);
    expect(ageOn('2000-02-29', '2024-02-29')).toBe(24);
  });
});

describe('dateOfBirthRange', () => {
  it('turns ages into dates as the Blazor list does', () => {
    expect(dateOfBirthRange({ ageMin: 18, ageMax: 30 }, '2026-11-26')).toEqual({
      from: '1995-11-27',
      to: '2008-11-26',
    });
  });

  it('lets an age replace a typed bound on its side only', () => {
    expect(dateOfBirthRange({ dobFrom: '1980-01-01', dobTo: '2000-01-01', ageMin: 30 }, '2026-11-26')).toEqual({
      from: '1980-01-01',
      to: '1996-11-26',
    });
  });

  it('keeps 29 February as .NET AddYears does', () => {
    expect(addYears('2028-02-29', -1)).toBe('2027-02-28');
  });

  it('sends typed dates unchanged while the agency date is unknown', () => {
    expect(dateOfBirthRange({ dobFrom: '1980-01-01', ageMin: 30 }, undefined)).toEqual({
      from: '1980-01-01',
      to: undefined,
    });
  });
});

describe('displayName', () => {
  it('writes a person last name first and a business as entered', () => {
    expect(
      displayName({ nameType: 'Person', lastOrBusinessName: 'Garza', firstName: 'Ana', middleName: 'L' }, 'Jr'),
    ).toBe('Garza Jr, Ana L');
    expect(displayName({ nameType: 'Business', lastOrBusinessName: 'Quick Stop, LLC', firstName: 'x' })).toBe(
      'Quick Stop, LLC',
    );
  });
});

describe('formatHeight', () => {
  it('shows feet and inches', () => {
    expect(formatHeight(71)).toBe('5′ 11″');
    expect(formatHeight(null)).toBeUndefined();
  });
});

import { describe, expect, it } from 'vitest';
import {
  heightError,
  heightInches,
  heightNotUnderstood,
  heightOutOfRange,
  heightText,
  parseHeight,
  shownHeight,
} from './typedHeight';

describe('parseHeight', () => {
  it.each([
    // NCIC's shape: feet, then two digits of inches.
    ['510', 70],
    ['506', 66],
    ['600', 72],
    ['411', 59],
    // A leading 0: inches, as a licence's barcode encodes them.
    ['070', 70],
    ['072', 72],
    // Two digits are inches; one digit is feet.
    ['70', 70],
    ['66', 66],
    ['5', 60],
    // Feet and inches with a mark or a gap.
    ['5-10', 70],
    ['5 10', 70],
    ['5/10', 70],
    ['5\'10"', 70],
    ["5'10", 70],
    ['5\' 10"', 70],
    ["5'10''", 70],
    ['5′10″', 70],
    ['5’10”', 70],
    ['5ft10in', 70],
    ['5 ft 10 in', 70],
    ['5 ft. 10 in.', 70],
    ['5 feet 10 inches', 70],
    ['5 FT 10', 70],
    ['6-0', 72],
    ['5-03', 63],
    ['  5-10  ', 70],
    // One number with its mark.
    ["6'", 72],
    ['6 ft', 72],
    ['70"', 70],
    ['70 in', 70],
    ['70 inches', 70],
  ])('reads %s as %i inches', (typed, inches) => {
    expect(parseHeight(typed)).toBe(inches);
  });

  it.each(['', ' ', '5.10', '5,10', '5-12', '512', '5 12', '5100', 'tall', '5 x', "5'10'5", '5in10', '-5', '5-'])(
    'does not read %j',
    (typed) => {
      expect(parseHeight(typed)).toBeUndefined();
    },
  );
});

describe('heightError', () => {
  it('accepts a blank height and one within 1 inch to 10 feet', () => {
    expect(heightError('')).toBeUndefined();
    expect(heightError('  ')).toBeUndefined();
    expect(heightError('01')).toBeUndefined();
    expect(heightError('10-0')).toBeUndefined();
  });

  it('says what it could not read, and what is out of range', () => {
    expect(heightError('5.10')).toBe(heightNotUnderstood);
    expect(heightError('0')).toBe(heightOutOfRange);
    expect(heightError('10-1')).toBe(heightOutOfRange);
    expect(heightError('121"')).toBe(heightOutOfRange);
  });
});

describe('heightText and shownHeight', () => {
  it('shows a stored height as feet and inches, and nothing for none', () => {
    expect(heightText(70)).toBe('5\'10"');
    expect(heightText(72)).toBe('6\'0"');
    expect(heightText(null)).toBe('');
    expect(heightText(undefined)).toBe('');
  });

  it('shows back what was understood, and keeps the rest as typed', () => {
    expect(shownHeight('70')).toBe('5\'10"');
    expect(shownHeight('510')).toBe('5\'10"');
    expect(shownHeight('5.10')).toBe('5.10');
    expect(shownHeight('')).toBe('');
  });

  it('reads back what it shows', () => {
    for (let inches = 1; inches <= 120; inches++) expect(parseHeight(heightText(inches))).toBe(inches);
  });

  it('sends null for a blank height', () => {
    expect(heightInches('')).toBeNull();
    expect(heightInches('5-10')).toBe(70);
  });
});

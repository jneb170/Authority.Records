import { describe, expect, it } from 'vitest';
import { addressSearchTerms, mergeById } from './addressSearch';

describe('the searches for a typed address', () => {
  it.each([
    ['909 E 14th St', ['909 E 14th St', '909 14th', '909 E 14th']],
    ['909 14th', ['909 14th']],
    ['  1200 Main St ', ['1200 Main St', '1200 Main']],
    ['Main Street', ['Main Street', 'Main']],
    ['North Ave', ['North Ave', 'North']],
    ['Riverside Plaza', ['Riverside Plaza']],
    ['12B Elm', ['12B Elm']],
    ['14th St', ['14th St', '14th']],
    ['12-14 Elm St', ['12-14 Elm St', '12-14 Elm']],
    ['9', []],
  ])('%s', (typed, expected) => {
    expect(addressSearchTerms(typed)).toEqual(expected);
  });

  it('never asks for more than the index accepts', () => {
    const terms = addressSearchTerms(`1 ${'a'.repeat(300)} St`);
    expect(terms.every((t) => t.length <= 200)).toBe(true);
  });
});

describe('the lists joined', () => {
  it('keeps the first list first and each location once', () => {
    expect(
      mergeById([
        [{ id: 'a' }, { id: 'b' }],
        [{ id: 'b' }, { id: 'c' }],
      ]).map((l) => l.id),
    ).toEqual(['a', 'b', 'c']);
  });
});

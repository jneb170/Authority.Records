// The typed search kept in the history entry's state: what a list's navigation keeps, replaces and leaves alone.
import { sameBurst, typedSearchState } from './typedSearch';

const prev = {
  key: 'k',
  __TSR_index: 0,
  typedSearch: { names: { q: 'Carter' }, arrests: { q: 'Reyes' } },
  nameDeleted: 10001,
} as const;

describe('typedSearchState', () => {
  it('replaces one list’s typed search and keeps the others and the rest of the state', () => {
    expect(typedSearchState('arrests', { q: 'Diaz' })(prev)).toEqual({
      ...prev,
      typedSearch: { names: { q: 'Carter' }, arrests: { q: 'Diaz' } },
    });
  });

  it('keeps the list’s typed search when the change has none (a sort or a page)', () => {
    expect(typedSearchState('arrests')(prev).typedSearch?.arrests).toEqual({ q: 'Reyes' });
  });

  it('clears it with an empty search', () => {
    expect(typedSearchState('arrests', {})(prev).typedSearch?.arrests).toEqual({});
  });
});

describe('sameBurst', () => {
  it('takes a pause soon after another pause as the same burst of typing, and nothing else', () => {
    expect(sameBurst({ byPause: true, at: 1_000 }, 2_500)).toBe(true);
    expect(sameBurst({ byPause: true, at: 1_000 }, 3_500)).toBe(false);
    expect(sameBurst({ byPause: false, at: 1_000 }, 1_100)).toBe(false);
  });
});

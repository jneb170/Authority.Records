import { mergeSearch } from './duplicatesSearch';

describe('mergeSearch', () => {
  it('reads the two record numbers, and digits the router left as text', () => {
    expect(mergeSearch.parse({ first: 10005, second: 10001 })).toEqual({ first: 10005, second: 10001 });
    // A classic bookmark's "?first=010005" reaches the route as text: the Blazor page read it as 10005.
    expect(mergeSearch.parse({ first: '010005', second: '10001' })).toEqual({ first: 10005, second: 10001 });
  });

  it('drops anything else', () => {
    expect(mergeSearch.parse({ first: 'abc', second: 0 })).toEqual({});
    expect(mergeSearch.parse({ first: -3, second: 1.5 })).toEqual({});
    expect(mergeSearch.parse({ first: '1e5' })).toEqual({});
  });
});

import type { Query } from '@tanstack/react-query';
import { duplicatePageQuery, type DuplicatePage } from './duplicatesApi';

const shown = { items: [], totalCount: 30, openCount: 30 } as unknown as DuplicatePage;
const before = (status: string, page: number) =>
  ({ queryKey: ['names', 'duplicates', status, page] }) as unknown as Query<DuplicatePage, Error, DuplicatePage>;

describe('duplicatePageQuery placeholder', () => {
  const placeholder = (status: 'Open' | 'Merged', page: number) => {
    const options = duplicatePageQuery(status, page);
    return options.placeholderData as (
      previous: DuplicatePage | undefined,
      previousQuery: Query<DuplicatePage, Error, DuplicatePage> | undefined,
    ) => DuplicatePage | undefined;
  };

  it('keeps the last page shown while another page of the same tab loads', () => {
    expect(placeholder('Open', 2)(shown, before('Open', 1))).toBe(shown);
  });

  it("never shows another tab's pairs while a tab loads", () => {
    expect(placeholder('Merged', 1)(shown, before('Open', 1))).toBeUndefined();
    expect(placeholder('Merged', 1)(undefined, undefined)).toBeUndefined();
  });
});

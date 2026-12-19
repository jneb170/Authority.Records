import { filterOptions, prepareOptions } from './optionFilter';

const makes = prepareOptions([
  { id: 'AAA', label: 'AAA · AAA MOBILE HOME MFG CO' },
  { id: 'FONT', label: 'FONT · FONTAINE TRUCK EQUIPMENT CO' },
  { id: 'FORD', label: 'FORD · FORD' },
  { id: 'FORT', label: 'FORT · FORT GARRY INDUSTRIES' },
  { id: 'MBH', label: 'MBH · MOBILE HOMES BY FORD-STYLE' },
  { id: 'XYZ', label: 'XYZ · CLIFFORD TRAILERS' },
]);

const ids = (query: string, limit?: number) => filterOptions(makes, query, limit).shown.map((o) => o.id);

describe('filterOptions', () => {
  it('puts the code typed in full first, then labels starting with it, word starts, then anywhere', () => {
    expect(ids('ford')).toEqual(['FORD', 'MBH', 'XYZ']);
    expect(ids('fo')).toEqual(['FONT', 'FORD', 'FORT', 'MBH', 'XYZ']);
  });

  it('matches a word of the name, ignoring case and surrounding spaces', () => {
    expect(ids('  Mobile ')).toEqual(['AAA', 'MBH']);
  });

  it('shows the list in order when nothing is typed', () => {
    expect(ids('')).toEqual(['AAA', 'FONT', 'FORD', 'FORT', 'MBH', 'XYZ']);
  });

  it('shows at most the limit, and counts every match', () => {
    expect(filterOptions(makes, 'f', 2)).toEqual({
      shown: [expect.objectContaining({ id: 'FONT' }), expect.objectContaining({ id: 'FORD' })],
      total: 6,
    });
  });

  it('finds nothing for text in no option', () => {
    expect(filterOptions(makes, 'zzz')).toEqual({ shown: [], total: 0 });
  });
});

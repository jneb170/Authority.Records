import { fileNameOf } from './download';

describe('the name a downloaded file is saved under', () => {
  it('takes the encoded name first, as ASP.NET sends both', () => {
    expect(fileNameOf(`attachment; filename=incident-2026-000001.pdf; filename*=UTF-8''incident-2026-000001.pdf`)).toBe(
      'incident-2026-000001.pdf',
    );
    expect(fileNameOf(`attachment; filename="a b.csv"; filename*=UTF-8''r%C3%A9sum%C3%A9%20list.csv`)).toBe(
      'résumé list.csv',
    );
  });

  it('falls back to the plain name, quoted or not', () => {
    expect(fileNameOf('attachment; filename="incidents 2026.csv"')).toBe('incidents 2026.csv');
    expect(fileNameOf('attachment; filename=incidents.csv')).toBe('incidents.csv');
  });

  it('gives nothing without a name, so the caller names it', () => {
    expect(fileNameOf(null)).toBeUndefined();
    expect(fileNameOf('attachment')).toBeUndefined();
  });
});

import { safeReturnPath } from './returnPath';

const origin = 'https://records.example';

describe('safeReturnPath', () => {
  it.each([
    ['/app/incidents/42', '/app/incidents/42'],
    ['/app/incidents?page=2#top', '/app/incidents?page=2#top'],
    ['/app/', '/app/'],
  ])('keeps a path inside the app: %s', (input, expected) => {
    expect(safeReturnPath(input, origin)).toBe(expected);
  });

  it.each([
    null,
    '',
    '//evil.example/app/',
    '/\\evil.example/app/',
    'https://evil.example/app/',
    'javascript:alert(1)',
    '/app/..%2fadmin',
    '/app/../admin',
    '/admin/users',
    '/apple',
    '/app',
    '%',
  ])('sends anything else to the app home: %s', (input) => {
    expect(safeReturnPath(input, origin)).toBe('/app/');
  });
});

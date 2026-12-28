import { safeReturnPath, signInTarget } from './returnPath';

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

describe('signInTarget', () => {
  it.each([undefined, null, '', '/app/', '//evil.example/app/', '/admin/users'])(
    'starts a sign-in that asked for no page of the app where the user starts: %s',
    (input) => {
      expect(signInTarget(input)).toBe('/app/start');
    },
  );

  it('keeps the page asked for, the home page with something to show included', () => {
    expect(signInTarget('/app/incidents?page=2')).toBe('/app/incidents?page=2');
    expect(signInTarget('/app/?notice=1')).toBe('/app/?notice=1');
  });
});

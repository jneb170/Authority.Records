// The names routes' guards (guards.ts): a user who cannot read names gets "Page not found" (requireRead throws notFound()),
// except on the new-name form for a role that may create names without reading them.
import { isNotFound } from '@tanstack/react-router';
import type { CurrentUser } from '../../auth/session';
import { creatable, readable } from './guards';

const as = (...permissions: string[]) => ({
  context: { user: { userId: 'u', permissions, roles: [] } as unknown as CurrentUser },
});
const notFound = (guard: () => void) => {
  try {
    guard();
    return false;
  } catch (e) {
    return isNotFound(e);
  }
};

describe('the names routes', () => {
  it('open the search and the profile only to a user who can read names', () => {
    expect(notFound(() => readable(as('name.read')))).toBe(false);
    expect(notFound(() => readable(as('name.write')))).toBe(true);
    expect(notFound(() => readable(as()))).toBe(true);
  });

  it('open the new-name form to a user who can read or create names', () => {
    expect(notFound(() => creatable(as('name.read')))).toBe(false);
    expect(notFound(() => creatable(as('name.write')))).toBe(false);
    expect(notFound(() => creatable(as('location.read')))).toBe(true);
  });
});

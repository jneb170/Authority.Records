// The user form's checks and mapping (classic B1b), which carry the classic Users page's field checks (it required a first
// and a last name, an e-mail address, a primary agency and a role) and now name the server's (UserAccountInputRules).
import { ApiProblem } from '../../api/problems';
import type { ManagedUser, UserAgencyOption } from './api';
import {
  checkUser,
  hasChanges,
  looksLikeEmail,
  serverErrors,
  toCreateUser,
  toUpdateUser,
  userValues,
  type UserValues,
} from './userForm';

const agency = (id: string, canGrant = true): UserAgencyOption => ({
  id,
  name: id,
  code: id,
  isActive: true,
  canGrant,
});

const filled: UserValues = {
  firstName: ' Dana ',
  lastName: ' Rivera ',
  email: ' dana@agency.example ',
  primaryAgencyId: 'a1',
  agencyIds: [],
  roles: ['Officer'],
  isActive: true,
};

const user: ManagedUser = {
  id: 'u1',
  email: 'dana@agency.example',
  firstName: 'Dana',
  lastName: 'Rivera',
  fullName: 'Dana Rivera',
  isActive: true,
  primaryAgencyId: 'a1',
  roles: ['Officer'],
  agencyIds: ['a2', 'outside'],
  isLockedOut: false,
  mfaEnabled: true,
};

describe('the user form', () => {
  it('requires the names, the e-mail address, the primary agency and a role, as the classic page did', () => {
    expect(
      checkUser({
        firstName: ' ',
        lastName: '',
        email: '',
        primaryAgencyId: '',
        agencyIds: [],
        roles: [],
        isActive: true,
      }),
    ).toEqual({
      firstName: 'Enter the first name.',
      lastName: 'Enter the last name.',
      email: 'Enter the e-mail address.',
      primaryAgencyId: 'Choose the primary agency.',
      roles: 'At least one role is required.',
    });
    expect(checkUser(filled)).toEqual({});
  });

  it("checks the e-mail address and the lengths as the server's rules do", () => {
    expect(checkUser({ ...filled, email: 'no-at-sign' }).email).toBe('Enter a valid e-mail address.');
    expect(checkUser({ ...filled, firstName: 'x'.repeat(101) }).firstName).toBe(
      'The first name can be at most 100 characters.',
    );
    expect(checkUser({ ...filled, email: `${'x'.repeat(250)}@a.example` }).email).toBe(
      'The e-mail address can be at most 256 characters.',
    );
    expect(['a@b', 'a b@c', '@b', 'a@', 'a@@b'].map(looksLikeEmail)).toEqual([true, false, false, false, false]);
  });

  it('starts a new user empty, with the one agency the administrator may grant chosen', () => {
    expect(userValues(undefined, [agency('a1')]).primaryAgencyId).toBe('a1');
    expect(userValues(undefined, [agency('a1'), agency('a2')]).primaryAgencyId).toBe('');
  });

  it("ticks only the user's agencies the administrator may grant", () => {
    expect(userValues(user, [agency('a1'), agency('a2')]).agencyIds).toEqual(['a2']);
  });

  it('counts a change as the page did, the lists as sets', () => {
    const original = userValues(user, [agency('a1'), agency('a2')]);
    expect(hasChanges({ ...original, roles: [...original.roles] }, original)).toBe(false);
    expect(hasChanges({ ...original, firstName: 'Dan' }, original)).toBe(true);
    expect(hasChanges({ ...original, roles: ['Officer', 'Records'] }, original)).toBe(true);
    expect(hasChanges({ ...original, isActive: false }, original)).toBe(true);
  });

  it("sends the values trimmed, and sends back the agencies outside the administrator's as they were read", () => {
    expect(toCreateUser(filled)).toEqual({
      firstName: 'Dana',
      lastName: 'Rivera',
      email: 'dana@agency.example',
      primaryAgencyId: 'a1',
      roles: ['Officer'],
      agencyIds: [],
    });
    expect(toUpdateUser({ ...filled, agencyIds: ['a2'], isActive: false }, user, [agency('a1'), agency('a2')])).toEqual(
      {
        firstName: 'Dana',
        lastName: 'Rivera',
        email: 'dana@agency.example',
        isActive: false,
        primaryAgencyId: 'a1',
        roles: ['Officer'],
        agencyIds: ['a2', 'outside'],
      },
    );
  });

  it("puts the server's validation messages on their fields, keeps the rest, and leaves any other problem whole", () => {
    const problem = new ApiProblem(400, {
      code: 'validation',
      errors: { Email: ['Username is already taken.'], Roles: ['Unknown role.'], Other: ['Something else.'] },
    });
    expect(serverErrors(problem)).toEqual({
      fields: { email: 'Username is already taken.', roles: 'Unknown role.' },
      other: ['Something else.'],
    });
    expect(serverErrors(new ApiProblem(403, { code: 'forbidden', detail: 'No.' }))).toBeUndefined();
    expect(serverErrors(new ApiProblem(400, { code: 'validation', errors: {} }))).toBeUndefined();
  });
});

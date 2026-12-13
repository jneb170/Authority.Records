// What an administrator types for a user, checked as the server checks it (UserAccountInputRules: a first and a last name,
// an e-mail address, a primary agency and a role, as the classic Users page required them), and turned into the request.
// The schema checks only what needs no server; the server stays the authority on every rule, and a refusal it words is
// shown as it words it (on its field for a 400 `validation`, else a ProblemMessage).
import { z } from 'zod';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type { CreateUserRequest, ManagedUser, UpdateUserRequest, UserAgencyOption } from './api';

/** UserAccountInputRules.MaxNameLength and MaxEmailLength. */
export const limits = { name: 100, email: 256 } as const;

export interface UserValues {
  firstName: string;
  lastName: string;
  email: string;
  /** An agency's id, or '' while none is chosen. */
  primaryAgencyId: string;
  /** The agencies ticked under "Additional agencies": only those the administrator may grant are shown. */
  agencyIds: string[];
  roles: string[];
  isActive: boolean;
}

export type UserField = keyof UserValues;
export type FieldErrors = Partial<Record<UserField, string>>;

/** One `@`, neither first nor last, and no white space (UserAccountInputRules.LooksLikeEmail). */
export function looksLikeEmail(email: string): boolean {
  const at = email.indexOf('@');
  return at > 0 && at < email.length - 1 && at === email.lastIndexOf('@') && !/\s/.test(email);
}

const userSchema = z.object({
  firstName: z
    .string()
    .trim()
    .min(1, 'Enter the first name.')
    .max(limits.name, `The first name can be at most ${limits.name} characters.`),
  lastName: z
    .string()
    .trim()
    .min(1, 'Enter the last name.')
    .max(limits.name, `The last name can be at most ${limits.name} characters.`),
  email: z
    .string()
    .trim()
    .min(1, 'Enter the e-mail address.')
    .max(limits.email, `The e-mail address can be at most ${limits.email} characters.`)
    .refine(looksLikeEmail, 'Enter a valid e-mail address.'),
  primaryAgencyId: z.string().min(1, 'Choose the primary agency.'),
  roles: z.array(z.string()).min(1, 'At least one role is required.'),
});

/** The form's errors, the first per field. Empty when it may be sent. */
export function checkUser(values: UserValues): FieldErrors {
  const result = userSchema.safeParse(values);
  const errors: FieldErrors = {};
  if (result.success) return errors;
  for (const issue of result.error.issues) {
    const field = String(issue.path[0]) as UserField;
    errors[field] ??= issue.message;
  }
  return errors;
}

/** A user's values for the form, as the list read them; a new user's are empty, with the one agency chosen when there is one. */
export function userValues(user: ManagedUser | undefined, grantable: readonly UserAgencyOption[]): UserValues {
  if (!user)
    return {
      firstName: '',
      lastName: '',
      email: '',
      primaryAgencyId: grantable.length === 1 ? (grantable[0]?.id ?? '') : '',
      agencyIds: [],
      roles: [],
      isActive: true,
    };
  const mine = new Set(grantable.map((a) => a.id));
  return {
    firstName: user.firstName,
    lastName: user.lastName,
    email: user.email,
    primaryAgencyId: isNoAgency(user.primaryAgencyId) ? '' : user.primaryAgencyId,
    agencyIds: user.agencyIds.filter((id) => mine.has(id)),
    roles: [...user.roles],
    isActive: user.isActive,
  };
}

const sameSet = (a: readonly string[], b: readonly string[]) =>
  a.length === b.length && a.every((x) => b.includes(x)) && b.every((x) => a.includes(x));

/** Whether the form differs from what it began with: the classic page's HasUnsavedChanges, the lists compared as sets. */
export function hasChanges(values: UserValues, original: UserValues): boolean {
  return (
    values.firstName !== original.firstName ||
    values.lastName !== original.lastName ||
    values.email !== original.email ||
    values.primaryAgencyId !== original.primaryAgencyId ||
    values.isActive !== original.isActive ||
    !sameSet(values.roles, original.roles) ||
    !sameSet(values.agencyIds, original.agencyIds)
  );
}

export function toCreateUser(v: UserValues): CreateUserRequest {
  return {
    firstName: v.firstName.trim(),
    lastName: v.lastName.trim(),
    email: v.email.trim(),
    primaryAgencyId: v.primaryAgencyId,
    roles: [...v.roles],
    agencyIds: [...v.agencyIds],
  };
}

/**
 * Every field, as the server's update wants it. The agencies outside the administrator's that the user is in are sent back
 * as they were read (the server keeps them as they are, sent back or left out alike), so a save never names one the user
 * was not already in; the primary agency is sent as read when it is outside them, and the server keeps that too.
 */
export function toUpdateUser(
  v: UserValues,
  user: ManagedUser,
  grantable: readonly UserAgencyOption[],
): UpdateUserRequest {
  const mine = new Set(grantable.map((a) => a.id));
  return {
    firstName: v.firstName.trim(),
    lastName: v.lastName.trim(),
    email: v.email.trim(),
    isActive: v.isActive,
    primaryAgencyId: v.primaryAgencyId,
    roles: [...v.roles],
    agencyIds: [...v.agencyIds, ...user.agencyIds.filter((id) => !mine.has(id))],
  };
}

/** The empty GUID a user with no home agency carries (a jurisdiction administrator). */
export const noAgency = '00000000-0000-0000-0000-000000000000';
export const isNoAgency = (id: string | null | undefined) => !id || id === noAgency;

// The validator's property names to the form's fields, compared without case.
const serverFields: Record<string, UserField> = {
  firstname: 'firstName',
  lastname: 'lastName',
  email: 'email',
  primaryagencyid: 'primaryAgencyId',
  roles: 'roles',
  agencyids: 'agencyIds',
};

/**
 * A 400 `validation`'s messages by field (an address already in use on `email`, an unknown role on `roles`). What maps to
 * no field is returned under `other`, to show in the dialog: nothing the server says is dropped. Undefined for any other
 * problem, which the dialog shows whole.
 */
export function serverErrors(problem: unknown): { fields: FieldErrors; other: string[] } | undefined {
  if (!(problem instanceof ApiProblem) || problem.problem.code !== ProblemCodes.validation) return undefined;
  const entries = Object.entries(problem.problem.errors ?? {}).filter(([, messages]) => messages.length > 0);
  if (entries.length === 0) return undefined;
  const fields: FieldErrors = {};
  const other: string[] = [];
  for (const [name, messages] of entries) {
    const field = serverFields[name.toLowerCase()];
    const message = messages[0] ?? '';
    if (field && !fields[field]) fields[field] = message;
    else other.push(message);
  }
  return { fields, other };
}

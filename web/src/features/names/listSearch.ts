// The name search's parameters. Every one is optional (a bare /names is valid) and a bad value falls back to its
// default. Only codes (type and the picklists), the sort and the page are URL parameters; what is typed (part of a
// name, dates of birth, ages, heights, weights) is kept in the history entry's state and sent in a POST body
// (components/typedSearch.ts), because the URL is kept in browser history and proxy logs. No identifier (SSN,
// licence) is ever a parameter of either kind.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { NameSort, type NameListParams } from './api';
import { looksLikeIdentifier } from './nameDisplay';

const isoDate = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);
const guid = z.string().uuid().optional().catch(undefined);
// Ages as on the Blazor list (0 to 120); heights in inches and weights in pounds as the API takes them.
const age = z.number().int().min(0).max(120).optional().catch(undefined);
// Up to four digits, as the search form takes them, so a typed value is never dropped from the URL unseen.
const measure = z.number().int().min(0).max(9999).optional().catch(undefined);

/** The list's key in the history entry's typed search. */
export const typedNameList = 'names';

/** What is typed, from the history entry's state: checked as the URL is, as state can come from an older version. */
export const nameTypedSearch = z.object({
  // A name kept as "66" may read back as a number; it is still text to search for. The form refuses an identifier
  // before it is kept (NameListScreen, looksLikeIdentifier).
  q: z.union([z.string(), z.number()]).transform(String).optional().catch(undefined),
  dobFrom: isoDate,
  dobTo: isoDate,
  ageMin: age,
  ageMax: age,
  heightMin: measure,
  heightMax: measure,
  weightMin: measure,
  weightMax: measure,
});
export type NameTypedSearch = z.infer<typeof nameTypedSearch>;
export const nameTypedKeys = Object.keys(nameTypedSearch.shape) as (keyof NameTypedSearch)[];

/** The typed search kept in a history entry, read back; none when there is none. */
export const readNameTyped = (state: unknown): NameTypedSearch => nameTypedSearch.catch({}).parse(state ?? {});

// Every URL parameter is optional (a bare /names is valid); a bad value falls back to its default.
export const nameListSearch = z.object({
  type: z.enum(['Person', 'Business']).optional().catch(undefined),
  // An organization type's code, or `none` (type not recorded): a short word, as the server's codes are. An unknown code
  // is the server's to refuse (400), shown as the search's error. Read only with the organization type (api.ts).
  org: z
    .string()
    .regex(/^[A-Za-z]{1,40}$/)
    .optional()
    .catch(undefined),
  sex: guid,
  race: guid,
  hair: guid,
  eye: guid,
  sort: z
    .enum(Object.values(NameSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type NameListSearch = z.infer<typeof nameListSearch>;

/** The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), as on the classic list. */
export function withDefaults(s: z.infer<typeof nameListSearch> & NameTypedSearch): NameListParams {
  return { ...s, sort: s.sort ?? NameSort.recordNumber, desc: s.desc ?? true, page: s.page ?? 1, size: s.size ?? 50 };
}

/**
 * What a search carries into a new name (NameCreateScreen's seed), never an identifier: the codes in the URL, the
 * typed last name and date of birth in the history entry's state (`newNameTypedSearch`, under `typedNewName`).
 */
export const newNameSearch = z.object({
  type: z.enum(['Person', 'Business']).optional().catch(undefined),
  sex: guid,
  race: guid,
});

/** The new-name form's key in the history entry's typed search. */
export const typedNewName = 'newName';

export const newNameTypedSearch = z.object({
  // An SSN-shaped "name" seeds nothing (the list refuses it too).
  last: z
    .string()
    .max(250)
    .refine((v) => !looksLikeIdentifier(v))
    .optional()
    .catch(undefined),
  dob: isoDate,
});

export const newNameTypedKeys = Object.keys(newNameTypedSearch.shape);

/** The typed seed kept in a history entry, read back; none when there is none. */
export const readNewNameTyped = (state: unknown) => newNameTypedSearch.catch({}).parse(state ?? {});

/**
 * The last name search the signed-in user was shown, so the profile's breadcrumb returns to it: its URL parameters and
 * its typed search, which the breadcrumb puts back in the history entry's state, never the URL. Kept in memory only
 * (never browser storage), and only for the user who made it: after a sign-out or a change of user on a shared
 * terminal, the next user's breadcrumb opens a bare search.
 */
export interface RememberedNameSearch {
  search: z.infer<typeof nameListSearch>;
  typed: NameTypedSearch;
}
let lastSearch: ({ userId: string } & RememberedNameSearch) | undefined;
export const rememberNameSearch = (userId: string, remembered: RememberedNameSearch) => {
  lastSearch = { userId, ...remembered };
};
export const lastNameSearch = (userId: string): RememberedNameSearch =>
  lastSearch?.userId === userId ? { search: lastSearch.search, typed: lastSearch.typed } : { search: {}, typed: {} };

/**
 * The last name a person search carries into a new name: "Smith, John" seeds "Smith", the part a person's last name
 * holds. A business name keeps its comma ("Quick Stop, LLC").
 */
export function seedLastName(q: string, type: string | undefined) {
  return type === 'Business' ? q.trim() : (q.split(',')[0] ?? '').trim() || undefined;
}

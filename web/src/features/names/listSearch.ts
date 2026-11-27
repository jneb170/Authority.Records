// The name search's URL parameters. Every one is optional (a bare /names is valid) and a bad value falls back to its
// default. No identifier (SSN, licence) is ever one of them: the URL is kept in browser history and proxy logs.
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

// Every parameter is optional in the URL (a bare /names is valid); a bad value falls back to its default.
export const nameListSearch = z.object({
  // A typed or bookmarked ?q=1234 arrives as a number; it is still text to search for.
  // A typed or bookmarked ?q=66 arrives as a number; it is still text to search for. The form refuses an identifier
  // before it reaches the address (NameListScreen, looksLikeIdentifier).
  q: z.union([z.string(), z.number()]).transform(String).optional().catch(undefined),
  type: z.enum(['Person', 'Business']).optional().catch(undefined),
  sex: guid,
  race: guid,
  hair: guid,
  eye: guid,
  dobFrom: isoDate,
  dobTo: isoDate,
  ageMin: age,
  ageMax: age,
  heightMin: measure,
  heightMax: measure,
  weightMin: measure,
  weightMax: measure,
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
export function withDefaults(s: z.infer<typeof nameListSearch>): NameListParams {
  return { ...s, sort: s.sort ?? NameSort.recordNumber, desc: s.desc ?? true, page: s.page ?? 1, size: s.size ?? 50 };
}

/** What a search carries into a new name (NameCreateScreen's seed). A name fragment and descriptors, never an identifier. */
export const newNameSearch = z.object({
  // A hand-typed address with an SSN-shaped "name" seeds nothing (the list refuses it too).
  last: z
    .string()
    .max(250)
    .refine((v) => !looksLikeIdentifier(v))
    .optional()
    .catch(undefined),
  type: z.enum(['Person', 'Business']).optional().catch(undefined),
  sex: guid,
  race: guid,
  dob: isoDate,
});

/**
 * The last name search the signed-in user was shown, so the profile's breadcrumb returns to it. Kept in memory only
 * (never browser storage), only what the URL already held, and only for the user who made it: after a sign-out or a
 * change of user on a shared terminal, the next user's breadcrumb opens a bare search.
 */
let lastSearch: { userId: string; search: z.infer<typeof nameListSearch> } | undefined;
export const rememberNameSearch = (userId: string, search: z.infer<typeof nameListSearch>) => {
  lastSearch = { userId, search };
};
export const lastNameSearch = (userId: string) => (lastSearch?.userId === userId ? lastSearch.search : {});

/**
 * The last name a person search carries into a new name: "Smith, John" seeds "Smith", the part a person's last name
 * holds. A business name keeps its comma ("Quick Stop, LLC").
 */
export function seedLastName(q: string, type: string | undefined) {
  return type === 'Business' ? q.trim() : (q.split(',')[0] ?? '').trim() || undefined;
}

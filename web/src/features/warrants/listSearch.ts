// The warrant lists' search parameters: validated, every one optional, a bad value falling back to its default. Codes
// (a status, a picklist id, who enters it), a name id, the sort and the page are in the URL; a warrant, court case or
// record number is not: it is kept in the history entry's state and sent in a POST body (components/typedSearch.ts,
// #342), so a number never travels in an address.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { WarrantSort, type NeedsChoice, type StatusChoice, type WarrantListParams } from './api';
import { owners, statuses, type StateFileOwner } from './labels';
import { everythingParam } from '../../lists/listSettings';

/** The list's key in the history entry's typed search (the number, `q`). */
export const typedWarrantList = 'warrants';

/**
 * The typed search, from the history entry's state: checked as the URL is, as state can come from an older version or
 * a link (GetWarrantsPageQueryValidator: at most the warrant number's width, 50; longer would be a 400, so no filter).
 */
export const warrantTypedSearch = z.object({
  q: z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(50)).optional().catch(undefined),
});
export const warrantTypedKeys = Object.keys(warrantTypedSearch.shape);
export const readWarrantTyped = (state: unknown) => warrantTypedSearch.catch({}).parse(state ?? {});

export const needsChoices: { id: NeedsChoice; label: string }[] = [
  { id: 'attention', label: 'Needs attention' },
  { id: 'check', label: 'Entry not yet checked' },
  { id: 'expiry', label: 'Past stated expiry' },
  { id: 'clear', label: 'State file clear or cancel pending' },
];

const optionalEnum = <T extends string>(values: readonly T[]) =>
  z
    .enum(values as unknown as [T, ...T[]])
    .optional()
    .catch(undefined);

const sort = z
  .enum(Object.values(WarrantSort) as [string, ...string[]])
  .optional()
  .catch(undefined);
const page = z.number().int().min(1).optional().catch(undefined);
const size = z
  .number()
  .refine((n) => (pageSizes as readonly number[]).includes(n))
  .optional()
  .catch(undefined);

export const warrantListSearch = z.object({
  ...everythingParam,
  status: optionalEnum<StatusChoice>([...statuses, 'All']),
  needs: optionalEnum<NeedsChoice>(needsChoices.map((n) => n.id)),
  typeId: z.string().uuid().optional().catch(undefined),
  owner: optionalEnum<StateFileOwner>(owners),
  nameId: z.string().uuid().optional().catch(undefined),
  sort,
  desc: z.boolean().optional().catch(undefined),
  page,
  size,
});

export type WarrantListSearch = z.infer<typeof warrantListSearch>;

/** The list's defaults: active warrants (the spec's "active by default"), newest received first, 50 a page. */
export function withDefaults(s: WarrantListSearch): WarrantListParams {
  return {
    status: s.status ?? 'Active',
    needs: s.needs,
    typeId: s.typeId,
    owner: s.owner,
    nameId: s.nameId,
    sort: s.sort ?? WarrantSort.received,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

/**
 * The validation worklist's windows (D18): overdue or due today, or due within so many days. The server takes 0 to
 * 365 days (GetWarrantsPageQueryValidator); 30 is the spec's default.
 */
export const windows = [0, 30, 60, 90] as const;

export const worklistSearch = z.object({
  within: z
    .number()
    .refine((n) => (windows as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
  page,
  size,
});

export type WorklistSearch = z.infer<typeof worklistSearch>;

/**
 * The worklist as list parameters: active warrants this agency enters whose validation falls due within the window
 * (the server's filter decides which; status "All" so no status filter narrows it further), the oldest received first.
 */
export function worklistParams(s: WorklistSearch): WarrantListParams {
  return {
    status: 'All',
    dueWithin: s.within ?? 30,
    sort: WarrantSort.received,
    desc: false,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

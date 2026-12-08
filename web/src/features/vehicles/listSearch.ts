// The vehicle list's search parameters: validated, every one optional, a bad value falling back to its default. The
// codes (make, style, colour, type), the model years, the sort and the page are in the address. The model is typed
// text, kept in the history entry's state instead (components/typedSearch.ts, #342). No VIN, plate or owner-applied
// number is ever either: they are searched with a POST (VehicleSearch.tsx), D21.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { VehicleSort, type VehicleListParams } from './api';

/** Codes are short (Vehicle.CodeMaxLength); a typed ?make=12 arrives as a number and is still the code "12". */
const code = z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(10)).optional().catch(undefined);
/** The model years a filter may name (Vehicle.EarliestModelYear to a bound far ahead): the form and the URL alike. */
export const listYears = { min: 1900, max: 2200 } as const;
/** A model year (Vehicle.EarliestModelYear to a few years ahead); anything else is no filter. */
const year = z.number().int().min(listYears.min).max(listYears.max).optional().catch(undefined);

export const vehicleListSearch = z.object({
  make: code,
  style: code,
  color: code,
  type: z.string().max(30).optional().catch(undefined),
  yearFrom: year,
  yearTo: year,
  all: z.boolean().optional().catch(undefined),
  sort: z
    .enum(Object.values(VehicleSort) as [string, ...string[]])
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

export type VehicleListSearch = z.infer<typeof vehicleListSearch>;

/** The list's typed search, in the history entry's state under this key. */
export const typedVehicleList = 'vehicles';

/** What is typed, from the history entry's state: checked as the URL is, as state can come from an older version. */
export const vehicleTypedSearch = z.object({
  // GetVehiclesPageQueryValidator: Vehicle.ModelMaxLength.
  model: z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(50)).optional().catch(undefined),
});
export type VehicleTypedSearch = z.infer<typeof vehicleTypedSearch>;
export const vehicleTypedKeys = Object.keys(vehicleTypedSearch.shape) as (keyof VehicleTypedSearch)[];

/** The typed search kept in a history entry, read back; none when there is none. */
export const readVehicleTyped = (state: unknown): VehicleTypedSearch => vehicleTypedSearch.catch({}).parse(state ?? {});

/** The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), identified vehicles only. */
export function withDefaults(s: VehicleListSearch & VehicleTypedSearch): VehicleListParams {
  return {
    ...s,
    sort: s.sort ?? VehicleSort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

export type VehicleFilters = Pick<
  VehicleListParams,
  'make' | 'style' | 'color' | 'type' | 'yearFrom' | 'yearTo' | 'all' | 'model'
>;

export const noFilters: VehicleFilters = {
  make: undefined,
  style: undefined,
  color: undefined,
  type: undefined,
  yearFrom: undefined,
  yearTo: undefined,
  all: undefined,
  model: undefined,
};

export function hasFilters(p: VehicleFilters): boolean {
  return Boolean(
    p.make || p.style || p.color || p.type || p.yearFrom !== undefined || p.yearTo !== undefined || p.all || p.model,
  );
}

/**
 * The filters as the list takes them: blank text is no filter, spaces around a value are no part of it (the server
 * trims them too), and the identified-only default (true) is left out rather than written as `all=false`.
 */
export function cleanFilters(f: VehicleFilters): VehicleFilters {
  const clean = (s: string | undefined) => (s && s.trim() ? s.trim() : undefined);
  return {
    make: clean(f.make),
    style: clean(f.style),
    color: clean(f.color),
    type: clean(f.type),
    yearFrom: f.yearFrom,
    yearTo: f.yearTo,
    all: f.all ? true : undefined,
    model: clean(f.model),
  };
}

/**
 * A model year as typed: a whole year the address keeps (`listYears`), or undefined (blank or not such a year), so a
 * year the URL would drop is refused on the form rather than lost silently.
 */
export function yearOf(text: string): number | undefined {
  const t = text.trim();
  if (!/^\d{4}$/.test(t)) return undefined;
  const n = Number(t);
  return n >= listYears.min && n <= listYears.max ? n : undefined;
}

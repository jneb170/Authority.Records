// The property list's search parameters: validated, every one optional, a bad value falling back to its default.
// No serial or owner-applied number is ever one of them: the URL is kept in browser history and proxy logs, so a
// number is searched with a POST (SerialSearch.tsx), never through these.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { PropertySort, type PropertyListParams } from './api';

// A typed or bookmarked ?make=3 arrives as a number; it is still text to search for. Longer than
// GetPropertyItemsPageQueryValidator allows would be a 400, so it falls back to no filter instead.
const text = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);

// Codes are short (PropertyItem.CodeMaxLength). The NIBRS description codes are two digits (DE 15), so a hand-typed
// ?code=7 arrives as the number 7 and means "07"; the router writes the codes it sets as text, which stays as it is.
const descriptionCode = z
  .union([z.string(), z.number().int().min(0).max(99)])
  .transform((c) => (typeof c === 'number' ? String(c).padStart(2, '0') : c))
  .pipe(z.string().max(10))
  .optional()
  .catch(undefined);
const ncicCode = z.string().max(10).optional().catch(undefined);

export const propertyListSearch = z.object({
  code: descriptionCode,
  article: ncicCode,
  make: text(50),
  model: text(50),
  q: text(200),
  all: z.boolean().optional().catch(undefined),
  sort: z
    .enum(Object.values(PropertySort) as [string, ...string[]])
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

export type PropertyListSearch = z.infer<typeof propertyListSearch>;

/** The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), identifiable items only. */
export function withDefaults(s: PropertyListSearch): PropertyListParams {
  return {
    ...s,
    sort: s.sort ?? PropertySort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

export type PropertyFilters = Pick<PropertyListParams, 'code' | 'article' | 'make' | 'model' | 'q' | 'all'>;

export const noFilters: PropertyFilters = {
  code: undefined,
  article: undefined,
  make: undefined,
  model: undefined,
  q: undefined,
  all: undefined,
};

export function hasFilters(p: PropertyFilters): boolean {
  return Boolean(p.code || p.article || p.make || p.model || p.q || p.all);
}

/**
 * The filters as the URL takes them: blank text is no filter, spaces around a value are no part of it (the server
 * trims them too), and the identifiable-only default (true) is left out rather than written as `all=false`.
 */
export function cleanFilters(f: PropertyFilters): PropertyFilters {
  const clean = (s: string | undefined) => (s && s.trim() ? s.trim() : undefined);
  return {
    code: clean(f.code),
    article: clean(f.article),
    make: clean(f.make),
    model: clean(f.model),
    q: clean(f.q),
    all: f.all ? true : undefined,
  };
}

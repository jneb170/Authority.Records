// The contact search's state (roadmap 1.17 PR 8b; the search itself is PR 4c's): who, what or where a contact was about.
// All of it is typed, so all of it is in the history entry's state and the request's body, never a URL (#342,
// components/typedSearch.ts); only the page is in the address. Every search is written to the audit log by itself, so one is
// sent only when the user asks (the form, the pager): Back shows the results still in memory, or offers to search again.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { api, unwrap } from '../../api/client';
import { pageSizes } from '../../components/Pager';
import { fieldContactKeys } from './api';

/** The search's key in the history entry's typed search. */
export const typedContactSearch = 'fieldContactSearch';

/** The longest texts the server takes (SearchTermReader.MaxLength, VehiclePlateSearch.PatternMaxLength, PurposeMaxLength). */
export const searchLimits = { name: 100, plate: 20, plateState: 10, address: 100, purpose: 200 };

const words = (max: number) =>
  z.union([z.string(), z.number()]).transform(String).pipe(z.string().max(max)).optional().catch(undefined);
const isoDate = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);

/** Checked when it is read back, as an address is: an entry's state can come from an older version. */
export const contactTyped = z.object({
  name: words(searchLimits.name),
  dateOfBirth: isoDate,
  plate: words(searchLimits.plate),
  plateState: words(searchLimits.plateState),
  address: words(searchLimits.address),
  from: isoDate,
  to: isoDate,
  purpose: words(searchLimits.purpose),
});
export type ContactCriteria = z.infer<typeof contactTyped>;
export const contactTypedKeys = Object.keys(contactTyped.shape) as (keyof ContactCriteria)[];

export const readContactTyped = (state: unknown): ContactCriteria => contactTyped.catch({}).parse(state ?? {});

/** The address holds the page alone. */
export const contactSearchUrl = z.object({
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

export type ContactSearchUrl = z.infer<typeof contactSearchUrl>;

export interface ContactSearchParams {
  criteria: ContactCriteria;
  page: number;
  size: number;
}

/** Whether there is a person, a plate or a place to look for: days alone are the list's filter, and the server refuses them. */
export const asksForSomething = (c: ContactCriteria) => Boolean(c.name || c.dateOfBirth || c.plate || c.address);

export const contactSearchQuery = ({ criteria: c, page, size }: ContactSearchParams) =>
  queryOptions({
    // Every criterion by its place: the same search, however it was made, is the same results.
    queryKey: [...fieldContactKeys.searches, contactTypedKeys.map((k) => c[k] ?? null), page, size] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/field-contacts/search', {
          signal,
          body: {
            name: c.name ?? null,
            dateOfBirth: c.dateOfBirth ?? null,
            platePattern: c.plate ?? null,
            plateStateCode: c.plateState ?? null,
            addressContains: c.address ?? null,
            from: c.from ?? null,
            to: c.to ?? null,
            purpose: c.purpose ?? null,
            pageNumber: page,
            pageSize: size,
          },
        }),
      ),
    // While the next page of the same search is fetched, this one stays, with its pager. Never another search's.
    placeholderData: (previous, query) =>
      JSON.stringify(query?.queryKey[2]) === JSON.stringify(contactTypedKeys.map((k) => c[k] ?? null))
        ? previous
        : undefined,
    // Never by itself: the screen reads what `runContactSearch` fetched.
    enabled: false,
    staleTime: Infinity,
    retry: false,
    refetchOnMount: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });

/** Sends the search the user asked for, also one whose results are in memory. */
export const runContactSearch = (client: QueryClient, params: ContactSearchParams) =>
  client.fetchQuery({ ...contactSearchQuery(params), staleTime: 0 });

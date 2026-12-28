// The search across the indices (roadmap 1.14) over POST /api/v1/search (Modules.Records.UI/Api/SearchApiEndpoints.cs).
// A POST because the term is typed text (#342). Every search is an audit row naming every record it returned (D16), so
// this query never fetches by itself (A7): no fetch on mount, focus or reconnect, no retry, never stale. Only
// `runSearch`, called when the user asks (the form, "More", the pager, the palette item), sends one; Back shows what is
// still in memory. Nothing else keeps a result: a change of agency or user clears the cache (auth/activeAgency.ts), and
// the results go with it.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { organizationTypeNotRecorded } from '../names/api';

export type SearchResult = components['schemas']['SearchAllResult'];
export type SearchGroup = components['schemas']['SearchResultGroupDto'];
export type SearchItem = components['schemas']['SearchResultItemDto'];

/** The kinds, in the order the server shows them for a term that is not a number (SearchKinds.All, D2). */
export const SearchKinds = [
  'Person',
  'Organization',
  'Location',
  'Vehicle',
  'Property',
  'Incident',
  'Arrest',
  'Citation',
  'FieldContact',
  'Case',
] as const;
export type SearchKind = (typeof SearchKinds)[number];

/** A search as the screen sends it: the term, and with a kind its page. */
export interface SearchParams {
  term: string;
  kind?: SearchKind | undefined;
  page: number;
  size: number;
  /**
   * The organizations' type filter (1.14 PR 6, roadmap 1.13): a type's code, or `none` for those whose type is not
   * recorded (`organizationTypeNotRecorded`, as the Names list writes it). Sent with the organizations' kind only.
   */
  org?: string | undefined;
}

/** The type filter as the search takes it: a type's code or "not recorded", with the organizations' kind only. */
export function organizationTypeFilter(p: Pick<SearchParams, 'kind' | 'org'>) {
  if (p.kind !== 'Organization' || !p.org) return {};
  return p.org === organizationTypeNotRecorded ? { organizationTypeNotRecorded: true } : { organizationType: p.org };
}

export const searchKeys = {
  all: ['search'] as const,
  // Without a kind the page is not sent, so it is not part of the key; nor is the type filter with another kind.
  run: (p: SearchParams) =>
    p.kind
      ? (['search', p.term, p.kind, p.page, p.size, (p.kind === 'Organization' && p.org) || ''] as const)
      : (['search', p.term] as const),
};

export const searchQuery = (p: SearchParams) =>
  queryOptions({
    queryKey: searchKeys.run(p),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/search', {
          signal,
          body: p.kind
            ? { term: p.term, kind: p.kind, page: p.page, pageSize: p.size, ...organizationTypeFilter(p) }
            : { term: p.term },
        }),
      ),
    // Never by itself (A7): the screen reads what `runSearch` fetched.
    enabled: false,
    staleTime: Infinity,
    retry: false,
    refetchOnMount: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });

/**
 * Send the search the user asked for. A search already in memory is sent again (pressing Search asks for it now), and
 * one already on its way is not sent twice.
 */
export const runSearch = (client: QueryClient, p: SearchParams) =>
  client.fetchQuery({ ...searchQuery(p), staleTime: 0 });

/** Each kind's group heading, and the word "More …" uses. */
export const kindLabels: Record<SearchKind, string> = {
  Person: 'Persons',
  // Roadmap 1.13 (owner decision 6): a business is stored as "Business", and the screens say "Organization".
  Organization: 'Organizations',
  Location: 'Locations',
  Vehicle: 'Vehicles',
  Property: 'Property',
  Incident: 'Incidents',
  Arrest: 'Arrests',
  Citation: 'Citations',
  FieldContact: 'Field contacts',
  Case: 'Cases',
};

export const kindLabel = (kind: string) => kindLabels[kind as SearchKind] ?? kind;

/** Each kind's React screen area: every kind has one (vehicles since roadmap 1.9, A9). */
const areas: Record<SearchKind, string> = {
  Person: 'names',
  Organization: 'names',
  Location: 'locations',
  Vehicle: 'vehicles',
  Property: 'property',
  Incident: 'incidents',
  Arrest: 'arrests',
  Citation: 'citations',
  FieldContact: 'field-contacts',
  Case: 'cases',
};

/** The record's screen, by its id. */
export function searchItemHref(item: Pick<SearchItem, 'kind' | 'recordId'>): string | undefined {
  const area = areas[item.kind as SearchKind];
  return area ? `/app/${area}/${item.recordId}` : undefined;
}

/** The kinds searched, in words, for "nothing found": "persons, organizations and locations". */
export function kindList(kinds: readonly string[]): string {
  const words = kinds.map((k) => kindLabel(k).toLowerCase());
  if (words.length <= 1) return words.join('');
  return `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;
}

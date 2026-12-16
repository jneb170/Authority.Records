// Typed search text (a name, an address, a date of birth) never travels in a web address, where browser history,
// proxy logs and the server's request logs keep it. The API takes it in a POST body (#342, `POST /…/search`), and a
// list keeps it in its history entry's state instead of the URL, so Back and Forward still restore it, as the citation
// list does (#365). Filters that are codes, the sort and the page stay in the URL.
import { redirect, useMatch, useRouterState, type ParsedLocation } from '@tanstack/react-router';
import type { z } from 'zod';

/** One list's typed search fields (the list checks them again when it reads them back, as it does its URL). */
export type TypedSearch = Readonly<Record<string, string | number | undefined>>;

declare module '@tanstack/history' {
  interface HistoryState {
    /** Each list's typed search, by list, kept in the history entry rather than the URL. */
    typedSearch?: Readonly<Record<string, TypedSearch | undefined>>;
  }
}

/**
 * Pauses in typing this close together are one burst, whose search replaces the history entry the burst's first pause
 * added; a longer gap (the user read the results) starts a new burst with its own entry, so Back returns to it (#365).
 */
export const burstGapMs = 2_000;

/** Whether a pause at `now` continues the burst of an earlier pause (`last`), so its search replaces that entry. */
export const sameBurst = (last: { byPause: boolean; at: number }, now: number) =>
  last.byPause && now - last.at < burstGapMs;

/**
 * The list's typed search in the history entry the page reading it belongs to; undefined when there is none. While a
 * navigation away is pending, the page is still on screen but `location` is already the next entry, whose state holds
 * no search, so the list would search (and remember) nothing for a moment: then the resolved location is the page's.
 * A page just navigated to is rendered before the resolved location catches up, so for it (its match is at the
 * location's path) `location` is the page's.
 */
export function useTypedSearch<T extends TypedSearch>(list: string): Partial<T> | undefined {
  return useOwnEntry((entry) => entry.state.typedSearch?.[list]) as Partial<T> | undefined;
}

/**
 * The raw search parameters of the history entry `useTypedSearch` reads. A route's own `useSearch` is its match's, which
 * catches up with a navigation on the same path a moment after the entry's state does: a page that acts on the two
 * together (the search screen sends a search from its term and its kind) reads both from the one entry.
 */
export function useEntrySearch(): Record<string, unknown> {
  return useOwnEntry((entry) => entry.search) as Record<string, unknown>;
}

function useOwnEntry<T>(pick: (entry: ParsedLocation) => T): T {
  const matchPath = useMatch({ strict: false, shouldThrow: false, select: (m) => m.pathname });
  return useRouterState({
    select: (s: { location: ParsedLocation; resolvedLocation?: ParsedLocation | undefined }): unknown =>
      pick(
        matchPath === undefined || matchPath === s.location.pathname || !s.resolvedLocation
          ? s.location
          : s.resolvedLocation,
      ),
  }) as T;
}

type State = ParsedLocation['state'];

/**
 * The `state` for a navigation of the list: its typed search replaced by `values` when given, else kept as it is (a
 * sort or page change keeps the search). Other lists' searches and the rest of the state are kept.
 */
export const typedSearchState =
  (list: string, values?: TypedSearch) =>
  (prev: State): State => ({
    ...prev,
    typedSearch: { ...prev.typedSearch, [list]: values === undefined ? prev.typedSearch?.[list] : values },
  });

/**
 * A list route's `validateSearch`: its URL schema, with each typed field forced to undefined. The router merges what
 * `validateSearch` returns into the address's raw search rather than replacing it, so a field the schema merely leaves
 * out would still be read from an old bookmark or a hand-made link, unchecked, and carried into every later address.
 */
export const urlSearchWithout =
  <S extends z.ZodType>(schema: S, typedKeys: readonly string[]) =>
  (raw: Record<string, unknown>): z.infer<S> =>
    ({
      ...(schema.parse(raw) as object),
      ...Object.fromEntries(typedKeys.map((k) => [k, undefined])),
    }) as z.infer<S>;

/**
 * For a list route's `beforeLoad`: an address that carries a typed field (an old bookmark, a hand-made link) is
 * replaced by the same page without it, so the text leaves the address bar and the history entry at once and is never
 * searched. What was typed is not kept: it came from a URL, which is exactly where it must not be.
 */
export function dropTypedFromAddress(
  location: { pathname: string; search: object } | undefined,
  typedKeys: readonly string[],
) {
  if (!location) return;
  const raw = location.search as Record<string, unknown>;
  if (!typedKeys.some((k) => k in raw)) return;
  const rest = Object.fromEntries(Object.entries(raw).filter(([k]) => !typedKeys.includes(k)));
  // The page's own path, so its type is not one route's; the search is what the page already validates.
  throw redirect({ to: location.pathname as never, search: rest as never, replace: true });
}

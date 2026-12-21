// The search screen's state (roadmap 1.14, Screens): the kind and the page are URL parameters, so a single-kind view
// can be restored with Back; the term is typed text, kept in the history entry's state and sent in the POST body, never
// a URL (#342, components/typedSearch.ts). `run` is the entry's one-shot request to search: the form, "More", the pager
// and the palette set it, and the screen sends the search and takes it off the entry (A7), so Back, Forward and a reload
// never search again on their own.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { searchAll, searchMaxLength } from '../../layout/commandPalette';
import { SearchKinds, type SearchKind, type SearchParams } from './api';

/** The search's key in the history entry's typed search (the palette's search item writes it too). */
export const typedSearchList = searchAll.list;

/** The longest term the server accepts (SearchTermReader.MaxLength): longer is a 400, so it falls back to none. */
export const maxTermLength = searchMaxLength;

/** What is typed, from the history entry's state: checked as the URL is, as state can come from an older version. */
export const searchTyped = z.object({
  term: z
    .union([z.string(), z.number()])
    .transform(String)
    .pipe(z.string().max(maxTermLength))
    .optional()
    .catch(undefined),
  run: z.literal(1).optional().catch(undefined),
});
export type SearchTyped = z.infer<typeof searchTyped>;
export const searchTypedKeys = Object.keys(searchTyped.shape) as (keyof SearchTyped)[];

/** The typed search kept in a history entry, read back; none when there is none. */
export const readSearchTyped = (state: unknown): SearchTyped => searchTyped.catch({}).parse(state ?? {});

// Every URL parameter is optional (a bare /search is valid); a bad value falls back to its default.
export const searchUrl = z.object({
  kind: z
    .enum(SearchKinds as unknown as [SearchKind, ...SearchKind[]])
    .optional()
    .catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
  // The organizations' type filter (1.14 PR 6): a type's code or `none`, a short word as the Names list's `org` is. An
  // unknown code is the server's to refuse (400). Read only with the organizations' kind (withDefaults).
  org: z
    .string()
    .regex(/^[A-Za-z]{1,40}$/)
    .optional()
    .catch(undefined),
});
export type SearchUrl = z.infer<typeof searchUrl>;

/** The screen's props: the term and its request to run from the entry's state, the rest from the URL. */
export interface SearchScreenParams extends SearchParams {
  /** The entry asks for the search to be sent (and the screen takes the request off it). */
  run: boolean;
}

/** The defaults: the first page of 50 (ListPaging.DefaultPageSize, as the API's) in the single-kind view. */
export function withDefaults(s: SearchUrl & SearchTyped): SearchScreenParams {
  return {
    term: s.term?.trim() ?? '',
    kind: s.kind,
    page: s.kind ? (s.page ?? 1) : 1,
    size: s.kind ? (s.size ?? 50) : 50,
    org: s.kind === 'Organization' ? s.org : undefined,
    run: s.run === 1,
  };
}

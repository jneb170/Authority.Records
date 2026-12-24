// Requests to dispose of evidence, or to keep it (roadmap 1.11, D14 to D18; PR 10b; /api/v1/evidence-dispositions): the queue, one
// request with what each item still needs, and each step on it. Every step names the version of the terms its author read. Kept
// beside api.ts, whose key factory they share, so a step refreshes the items it is about as well.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { evidenceKeys, maxPageSize, type EvidenceListItem, type Seen } from './api';
import type { DispositionKind, DispositionStatus } from './labels';

type ItemOnTheWire = components['schemas']['EvidenceDispositionItemDto'];

/** An item on the request that the user sees. */
export type DispositionItem = Seen<ItemOnTheWire, 'categoryCode' | 'retentionClass' | 'status'>;
/** One still on it that they are told of by its tag alone (api.ts, `TagOnlyItem`): no step is theirs to take on it. */
export type TagOnlyDispositionItem = Pick<ItemOnTheWire, 'itemId' | 'tagNumber' | 'locationPath'> & { tagOnly: true };
export type Disposition = Omit<components['schemas']['EvidenceDispositionDto'], 'items'> & {
  items: (DispositionItem | TagOnlyDispositionItem)[];
};

/** The items on the request that the user sees: the others are told by their tag alone. */
export const seenItems = (d: Pick<Disposition, 'items'>) => d.items.filter((i): i is DispositionItem => !i.tagOnly);
export type DispositionTerms = components['schemas']['EvidenceDispositionTermsDto'];
export type DispositionListItem = components['schemas']['EvidenceDispositionListItemDto'];
export type TermsRequest = components['schemas']['EvidenceDispositionTermsRequest'];
export type StateTerms = components['schemas']['EvidenceStateTerms'];
export type SignOffRequest = components['schemas']['SignOffEvidenceDispositionRequest'];
export type CarryOutRequest = components['schemas']['CarryOutEvidenceDispositionRequest'];
/** An item that may go: never one told by its tag alone, which a legal hold keeps. */
export type EligibleItem = Omit<components['schemas']['EligibleEvidenceDto'], 'item'> & { item: EvidenceListItem };
export type RecipientName = components['schemas']['NameDto'];

/** The most items one act carries out (CarryOutEvidenceDispositionCommand.MaxItems). */
export const maxCarriedOut = 200;

/** The refusal of a step on terms that were changed since they were read (409). */
export const termsChangedCode = 'evidence.disposition.terms-changed';

/** The agency's list of ways to destroy evidence. */
export const destructionMethods = 'EvidenceDestructionMethod';

/** The kinds that can rest on a court's order (EvidenceDispositionRules.TakesAnOrder). */
export const takesAnOrder = (kind: DispositionKind) => !['Retain', 'KeptByParty', 'WriteOff'].includes(kind);

export interface DispositionListParams {
  status?: DispositionStatus | undefined;
  kind?: DispositionKind | undefined;
  /** Those still open with an item that needs the user's sign-off as its case officer. */
  mySignOff: boolean;
  /** An item's id: the requests it is or was on. */
  item?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

export const dispositionKeys = {
  all: [...evidenceKeys.all, 'dispositions'] as const,
  list: (params: DispositionListParams) => [...evidenceKeys.all, 'dispositions', 'list', params] as const,
  detail: (id: string) => [...evidenceKeys.all, 'dispositions', 'detail', id] as const,
};

export const dispositionListQuery = (params: DispositionListParams) =>
  queryOptions({
    queryKey: dispositionKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence-dispositions', {
          signal,
          params: {
            query: {
              Status: params.status,
              Kind: params.kind,
              ItemId: params.item,
              AwaitingMySignOff: params.mySignOff ? true : undefined,
              Sort: params.sort,
              Descending: params.desc,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** The requests an item is or was on, the newest first. */
export const itemDispositionsQuery = (item: string) =>
  dispositionListQuery({ item, mySignOff: false, sort: 'requested', desc: true, page: 1, size: maxPageSize });

export const dispositionQuery = (id: string) =>
  queryOptions({
    queryKey: dispositionKeys.detail(id),
    queryFn: async ({ signal }) =>
      (await unwrap(() =>
        api.GET('/api/v1/evidence-dispositions/{id}', { signal, params: { path: { id } } }),
      )) as Disposition,
  });

/** The items whose time to be kept has run, with why (D13): the earliest intake first. It takes no filter. */
export const eligibleQuery = (page: number, pageSize: number) =>
  queryOptions({
    queryKey: [...evidenceKeys.all, 'eligible', page, pageSize],
    queryFn: async ({ signal }) => {
      const found = await unwrap(() =>
        api.GET('/api/v1/evidence/eligible', { signal, params: { query: { page, pageSize } } }),
      );
      return { ...found, items: found.items as EligibleItem[] };
    },
    placeholderData: keepPreviousData,
  });

/** People and organizations of the name index, for whom a return goes back to. In the body: a name never travels in a URL. */
export const recipientSearchQuery = (term: string) =>
  queryOptions({
    queryKey: ['names', 'search', 'recipient', term],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/names/search', {
          signal,
          body: { nameContains: term, sort: 'lastname', descending: false, pageSize: 10 },
        }),
      ),
    enabled: term.length >= 2,
    staleTime: 30_000,
  });

/** The record a return now points at, where a merge moved it since the terms were set. */
export const recipientQuery = (id: string) =>
  queryOptions({
    queryKey: ['names', 'recipient', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/names/{id}', { signal, params: { path: { id } } })),
  });

/** The orders of the court order register, for the few who work on evidence and may read it. */
export const registerOrdersQuery = queryOptions({
  queryKey: ['court-orders', 'evidence-basis'],
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/court-orders', { signal, params: { query: { PageSize: maxPageSize } } })),
});

export const requestDisposition = (kind: DispositionKind, tags: string[], terms: TermsRequest) =>
  unwrap(() => api.POST('/api/v1/evidence-dispositions', { body: { kind, tags, itemIds: null, terms } }));

export const changeDisposition = (id: string, termsVersion: number, terms: TermsRequest, addTags: string[]) =>
  unwrap(() =>
    api.PUT('/api/v1/evidence-dispositions/{id}', {
      params: { path: { id } },
      body: { termsVersion, terms, addTags, addItemIds: null },
    }),
  );

export const removeFromDisposition = (id: string, itemIds: string[]) =>
  unwrap(() =>
    api.POST('/api/v1/evidence-dispositions/{id}/items/remove', { params: { path: { id } }, body: { itemIds } }),
  );

export const signOffDisposition = (id: string, body: SignOffRequest) =>
  unwrap(() => api.POST('/api/v1/evidence-dispositions/{id}/sign-offs', { params: { path: { id } }, body }));

export const decideDisposition = (
  id: string,
  termsVersion: number,
  approve: boolean,
  itemIds: string[],
  note: string | null,
) =>
  unwrap(() =>
    api.POST('/api/v1/evidence-dispositions/{id}/decisions', {
      params: { path: { id } },
      body: { termsVersion, approve, itemIds, note },
    }),
  );

export const carryOutDisposition = (id: string, body: CarryOutRequest) =>
  unwrap(() => api.POST('/api/v1/evidence-dispositions/{id}/carry-out', { params: { path: { id } }, body }));

export const cancelDisposition = (id: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/evidence-dispositions/{id}/cancel', { params: { path: { id } }, body: { reason } }));

/** The disposition record; `recipient` is who the copy is for, if said. */
export const printDisposition = (id: string, recipient: string | null) => () =>
  api.POST('/api/v1/evidence-dispositions/{id}/print', {
    params: { path: { id } },
    body: { recipient },
    parseAs: 'blob',
  });

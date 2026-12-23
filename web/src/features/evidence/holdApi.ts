// Holds on evidence (roadmap 1.11, D11; PR 10b): those over an item, with how long it is kept (D12), and those a report gives. Placed,
// lifted and released here; the server decides who may, and tells each reader only what they may know of a hold (D24).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { evidenceKeys } from './api';
import type { HoldReason } from './labels';

export type Hold = components['schemas']['EvidenceHoldDto'];
export type HoldRelease = components['schemas']['EvidenceHoldReleaseDto'];
export type Retention = components['schemas']['EvidenceRetentionDto'];
export type ReleaseRequest = components['schemas']['ReleaseEvidenceHoldRequest'];
export type LiftRequest = components['schemas']['LiftEvidenceHoldRequest'];

/** What is held: one item, or whatever is taken in from one report, now and later. */
export type HoldTarget = { itemId: string } | { ownerType: string; ownerId: string };

export const holdKeys = {
  item: (id: string) => [...evidenceKeys.detail(id), 'holds'] as const,
  report: (ownerType: string, ownerId: string) => [...evidenceKeys.all, 'holds', ownerType, ownerId] as const,
};

/** The holds without the ended ones stay shown while those are read too, of the same item or report only. */
const sameHolds =
  (key: readonly unknown[]) =>
  <T>(previous: T | undefined, query: { queryKey: readonly unknown[] } | undefined): T | undefined =>
    query && key.every((part, i) => query.queryKey[i] === part) ? previous : undefined;

export const itemHoldsQuery = (id: string, includeLifted: boolean) =>
  queryOptions({
    queryKey: [...holdKeys.item(id), { includeLifted }],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence/{id}/holds', { signal, params: { path: { id }, query: { includeLifted } } }),
      ),
    placeholderData: sameHolds(holdKeys.item(id)),
  });

export const reportHoldsQuery = (ownerType: string, ownerId: string, includeLifted: boolean) =>
  queryOptions({
    queryKey: [...holdKeys.report(ownerType, ownerId), { includeLifted }],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence-holds', { signal, params: { query: { ownerType, ownerId, includeLifted } } }),
      ),
    placeholderData: sameHolds(holdKeys.report(ownerType, ownerId)),
  });

export interface PlacedHold {
  reason: HoldReason;
  court: string | null;
  orderNumber: string | null;
  note: string | null;
}

export const placeHold = (target: HoldTarget, body: PlacedHold) =>
  'itemId' in target
    ? unwrap(() => api.POST('/api/v1/evidence/{id}/holds', { params: { path: { id: target.itemId } }, body }))
    : unwrap(() => api.POST('/api/v1/evidence-holds', { body: { ...target, ...body } }));

export const liftHold = (id: string, body: LiftRequest) =>
  unwrap(() => api.POST('/api/v1/evidence-holds/{id}/lift', { params: { path: { id } }, body }));

/** Lets go of what a voided report holds, or records that a prosecution is over: neither hold ends by itself. */
export const releaseHold = (body: ReleaseRequest) => unwrap(() => api.POST('/api/v1/evidence-hold-releases', { body }));

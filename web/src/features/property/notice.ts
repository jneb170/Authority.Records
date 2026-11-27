// What one property screen tells the next through the history entry's state (never the URL): from the new-item form,
// the item just created with the cross-references it found (D8); from the item page, the item just deleted, so the
// list can offer to restore it.
import type { PropertyMatchCandidate } from './api';

export type PropertyNotice = { kind: 'created'; crossReferences: PropertyMatchCandidate[] } | { kind: 'restored' };

export interface PropertyDeleted {
  id: string;
  recordNumber: number;
}

declare module '@tanstack/history' {
  interface HistoryState {
    propertyNotice?: PropertyNotice;
    propertyDeleted?: PropertyDeleted;
  }
}

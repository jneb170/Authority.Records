// What one vehicle screen tells the next through the history entry's state (never the URL): from the new-vehicle form,
// the vehicle just created with the cross-references it found (D11); from the vehicle page, the vehicle just deleted,
// so the list can offer to restore it.
import type { VehicleMatchCandidate } from './api';

export type VehicleNotice = { kind: 'created'; crossReferences: VehicleMatchCandidate[] } | { kind: 'restored' };

export interface VehicleDeleted {
  id: string;
  recordNumber: number;
}

declare module '@tanstack/history' {
  interface HistoryState {
    vehicleNotice?: VehicleNotice;
    vehicleDeleted?: VehicleDeleted;
  }
}

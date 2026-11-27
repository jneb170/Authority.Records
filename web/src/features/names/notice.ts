// What one Names screen tells the next through the history entry's state (never the URL): from the new-name form,
// created, or an existing record used by the agency's automatic linking with the details proposed as updates to it;
// from the profile, the record number of a name just deleted.
export type NameNotice = { kind: 'created' } | { kind: 'linked'; detailsProposed: string[] };

declare module '@tanstack/history' {
  interface HistoryState {
    nameNotice?: NameNotice;
    nameDeleted?: number;
  }
}

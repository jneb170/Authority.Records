// What one Names screen tells the next through the history entry's state (never the URL).
declare module '@tanstack/history' {
  interface HistoryState {
    /** The record number of a name just deleted, for the search to say so. */
    nameDeleted?: number;
  }
}

export {};

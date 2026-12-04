// What a reports screen tells the next through the history entry's state (never the URL): a report just saved or
// deleted, said once on the screen it lands on.
declare module '@tanstack/history' {
  interface HistoryState {
    reportNotice?: string;
  }
}

export {};

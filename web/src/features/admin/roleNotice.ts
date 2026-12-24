// What the new-role screen tells the role's own screen through the history entry's state: the role was just made, said once.
declare module '@tanstack/history' {
  interface HistoryState {
    roleNotice?: string;
  }
}

export {};

// Whether the Recent panel is open (roadmap 5.1), for the header's button, the panel, and any screen that opens it. Kept in
// memory only: a page load starts with it shut. It is the shell's, so it stays open from page to page. The forms' fields that
// take a record will be told here too when records can be dragged onto them.
import { createContext, useContext, useMemo, useState, type ReactNode } from 'react';

export interface RecentPanelState {
  isOpen: boolean;
  open: () => void;
  close: () => void;
}

/** The ids of the header's button and of the panel, which name each other and hand the focus over. */
export const recentButtonId = 'recent-button';
export const recentPanelId = 'recent-panel';

const RecentContext = createContext<RecentPanelState | null>(null);

export function RecentProvider({ children }: { children: ReactNode }) {
  const [isOpen, setOpen] = useState(false);
  const state = useMemo(() => ({ isOpen, open: () => setOpen(true), close: () => setOpen(false) }), [isOpen]);
  return <RecentContext value={state}>{children}</RecentContext>;
}

/** The Recent panel's state, or null outside the shell. Whether the user may have the list is `AppShell`'s to say (`recent`). */
export const useRecentPanel = () => useContext(RecentContext);

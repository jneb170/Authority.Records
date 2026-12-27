// Whether the Recent panel is open (roadmap 5.1), for the header's button, the panel, and any screen that opens it. Kept in
// memory only: a page load starts with it shut. It is the shell's, so it stays open from page to page. The fields of the form
// on the page that take a record from the panel are kept here too (recordFields.tsx).
import { createContext, useContext, useMemo, useState, type ReactNode } from 'react';
import { RecordFieldsContext, TakesPeopleContext, createRecordFields } from './recordFields';

export interface RecentPanelState {
  isOpen: boolean;
  open: () => void;
  close: () => void;
}

/** The ids of the header's button and of the panel, which name each other and hand the focus over. */
export const recentButtonId = 'recent-button';
export const recentPanelId = 'recent-panel';

const RecentContext = createContext<RecentPanelState | null>(null);

interface RecentProviderProps {
  /** Whether this user has the list at all (`AppShell` says). Without it no form's field waits for a record from it. */
  hasPanel: boolean;
  /** Whether people go from the list into a form, by the user's role (`TakesPeopleContext` says why). */
  takesPeople: boolean;
  children: ReactNode;
}

export function RecentProvider({ hasPanel, takesPeople, children }: RecentProviderProps) {
  const [isOpen, setOpen] = useState(false);
  const state = useMemo(() => ({ isOpen, open: () => setOpen(true), close: () => setOpen(false) }), [isOpen]);
  const [fields] = useState(createRecordFields);
  return (
    <RecentContext value={state}>
      <RecordFieldsContext value={hasPanel ? fields : null}>
        <TakesPeopleContext value={takesPeople}>{children}</TakesPeopleContext>
      </RecordFieldsContext>
    </RecentContext>
  );
}

/** The Recent panel's state, or null outside the shell. Whether the user may have the list is `AppShell`'s to say (`recent`). */
export const useRecentPanel = () => useContext(RecentContext);

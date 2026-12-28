// Whether the Recent panel is open (roadmap 5.1), for what opens it, the panel, and any screen that asks. It is the shell's, so
// it stays as it is from page to page. Where it has a column beside the page it starts open if the lists keep their tables
// beside it, and after that as the person left it on this device; anywhere else it covers the page, so it starts shut. The
// fields of the form on the page that take a record from the panel are kept here too (recordFields.tsx).
import { createContext, useContext, useMemo, useState, type ReactNode } from 'react';
import { DRAWER_QUERY, useMediaQuery } from '../../layout/AppFrame';
import { deviceChoice } from '../../layout/deviceChoice';
import { RecordFieldsContext, TakesPeopleContext, createRecordFields } from './recordFields';

/**
 * Where the panel has a column of its own: the menu (15 rem) and the panel (22 rem) leave the page more than the 37 rem it has
 * beside the menu at the narrowest desk layout (52 rem). The screens lay themselves out by the page's room, not the window's
 * (`container: page`, AppFrame.module.css), so beside the panel they are as in that narrower window.
 */
export const RECENT_COLUMN_QUERY = '(min-width: 76rem)';

/**
 * Where the panel starts open: the lists of incidents, arrests, citations and names still have room for their tables beside it
 * (60 rem, a scroll bar and the page's padding). In a narrower window it would turn them into cards, two records to a screen
 * instead of nine, before anybody asked for it.
 */
export const RECENT_OPEN_QUERY = '(min-width: 102rem)';

/** A column beside the page, over the page's right edge, or a sheet that slides in on a phone. */
export type RecentPlace = 'column' | 'over' | 'sheet';

export interface RecentPanelState {
  place: RecentPlace;
  isOpen: boolean;
  /** Opened by the person on this page, not standing open since it loaded: only then does it take the focus and slide in. */
  byHand: boolean;
  open: () => void;
  close: () => void;
}

/** The ids of what opens the panel and of the panel, which name each other and hand the focus over. */
export const recentButtonId = 'recent-button';
export const recentPanelId = 'recent-panel';

/** 'open' or 'shut', as the person last left the column. */
const column = deviceChoice('ar.recent.');

const RecentContext = createContext<RecentPanelState | null>(null);

interface RecentProviderProps {
  userId: string;
  /** Whether this user has the list at all (`AppShell` says). Without it no form's field waits for a record from it. */
  hasPanel: boolean;
  /** Whether people go from the list into a form, by the user's role (`TakesPeopleContext` says why). */
  takesPeople: boolean;
  children: ReactNode;
}

export function RecentProvider({ userId, hasPanel, takesPeople, children }: RecentProviderProps) {
  const isSheet = useMediaQuery(DRAWER_QUERY);
  const hasColumn = useMediaQuery(RECENT_COLUMN_QUERY);
  const startsOpen = useMediaQuery(RECENT_OPEN_QUERY);
  const choice = column.useChoice(userId);
  const place: RecentPlace = isSheet ? 'sheet' : hasColumn ? 'column' : 'over';
  const [covering, setCovering] = useState(false);
  const [byHand, setByHand] = useState(false);
  const [wasPlace, setWasPlace] = useState(place);
  if (wasPlace !== place) {
    // The window changed size: a panel over the page does not come back by itself.
    setWasPlace(place);
    setCovering(false);
    setByHand(false);
  }
  const isOpen = hasPanel && (place === 'column' ? choice === 'open' || (choice !== 'shut' && startsOpen) : covering);
  const [wasOpen, setWasOpen] = useState(isOpen);
  if (wasOpen !== isOpen) {
    // Shut from another tab too: when that tab opens it again, this one keeps the focus where the person has it.
    setWasOpen(isOpen);
    if (!isOpen) setByHand(false);
  }
  const state = useMemo(() => {
    const set = (open: boolean) => {
      setByHand(open);
      if (place === 'column') column.write(userId, open ? 'open' : 'shut');
      else setCovering(open);
    };
    return { place, isOpen, byHand, open: () => set(true), close: () => set(false) };
  }, [place, isOpen, byHand, userId]);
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

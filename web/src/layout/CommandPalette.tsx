// The command palette (roadmap 2.5): the "Go to" box in the middle of the header, and Ctrl+K, or Cmd+K on a Mac. It looks like the
// field it opens: a combobox in a modal that drops down in the box's own place, wide open under it (on a phone, where the header
// has room for its icon alone, a sheet at the top edge). Type to filter the screens
// the navigation offers, or type a record number to open a record of a type with a by-number route (`byNumberTypes`)
// (the by-number routes; no endpoint of its own), or search all records for what is typed (roadmap 1.14: the search
// screen, with the term in the history entry's state and its request to run), or go to a section of the record that is
// open, under "On this screen" (roadmap 1.23 D18). Before anything is typed, the records the user opened lately come first
// (roadmap 5.1), but the one on the screen now: Ctrl+K and Enter go back to the record before it. Arrow keys move through
// the list, Enter opens, Escape closes.
import {
  Fragment,
  useEffect,
  useEffectEvent,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type CSSProperties,
  type RefObject,
} from 'react';
import { useNavigate, useRouterState } from '@tanstack/react-router';
import { useQuery } from '@tanstack/react-query';
import { Search } from 'lucide-react';
import { Dialog, Heading, Input, Label, Modal, TextField } from 'react-aria-components';
import { ModalOverlay } from './actionSlot';
import { useAgencySettings } from '../api/agency';
import { Button } from '../components/Button';
import { typedSearchState } from '../components/typedSearch';
import { recordRoute } from '../features/pins/api';
import { latestRecentQuery } from '../features/recent/api';
import { recentDetail, recentTitle } from '../features/recent/recentList';
import {
  isMac,
  isPaletteKey,
  paletteHint,
  paletteItems,
  searchAll,
  type PaletteItem,
  type PaletteRecent,
} from './paletteItems';
import { goToSection, sectionsOnScreen } from './screenSections';
import { leftToControl, matchesBinding } from './shortcuts';
import type { NavSection } from './navigation';
import styles from './CommandPalette.module.css';

/** How many recent records the palette offers. */
const recentShown = 8;

export interface CommandPaletteProps {
  sections: readonly NavSection[];
  /** Whether the session works in an agency, whose hotkeys the palette leaves alone; in none it reads none. */
  inAgency: boolean;
  /** Whether the user has a list of recent records. */
  recent: boolean;
  /** Whether the user may start an incident report. */
  startsReports: boolean;
}

export function CommandPalette({ sections, inAgency, recent, startsReports }: CommandPaletteProps) {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLButtonElement>(null);
  const place = usePlaceOf(box, open);
  const { data: settings } = useAgencySettings({ enabled: inAgency });
  const hotkeys = settings?.hotkeys;
  const hint = paletteHint(isMac());

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.repeat || event.isComposing || event.keyCode === 229) return;
      if (!isPaletteKey(event)) return;
      // Another dialog or picker has the focus: leave the key to it (the palette's own dialog may close itself).
      if (leftToControl(event) && !(event.target instanceof Element && event.target.closest('[data-palette]'))) return;
      // The agency's own hotkeys win: Ctrl+K stays theirs if they bound it.
      if (hotkeys && Object.values(hotkeys).some((b) => matchesBinding(event, b))) return;
      event.preventDefault();
      setOpen((o) => !o);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [hotkeys]);

  return (
    <>
      <Button
        ref={box}
        className={styles.trigger ?? ''}
        onPress={() => setOpen(true)}
        aria-haspopup="dialog"
        aria-keyshortcuts="Control+K Meta+K"
      >
        <Search aria-hidden="true" />
        <span className={styles.triggerText}>Go to a record or screen</span>
        <kbd className={styles.kbd}>{hint}</kbd>
      </Button>
      <ModalOverlay isOpen={open} onOpenChange={setOpen} isDismissable className={styles.overlay}>
        <Modal className={styles.modal} style={place}>
          <Dialog className={styles.dialog} data-palette aria-label="Go to">
            <PaletteBody
              sections={sections}
              recent={recent}
              startsReports={startsReports}
              onClose={() => setOpen(false)}
              hint={hint}
            />
          </Dialog>
        </Modal>
      </ModalOverlay>
    </>
  );
}

/**
 * Where the header's box is in the window while the palette is open, as the custom properties its stylesheet drops it down by;
 * nothing on a phone, where they are not used.
 */
function usePlaceOf(box: RefObject<HTMLElement | null>, open: boolean): CSSProperties | undefined {
  const [place, setPlace] = useState<CSSProperties>();
  useLayoutEffect(() => {
    if (!open) return;
    const measure = () => {
      const at = box.current?.getBoundingClientRect();
      if (at)
        setPlace({
          '--box-top': `${at.top}px`,
          '--box-middle': `${at.left + at.width / 2}px`,
          '--box-width': `${at.width}px`,
          '--box-height': `${at.height}px`,
        } as CSSProperties);
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    // Not the window's own event, which comes before the frame has its menu or its drawer again.
    const observer = new ResizeObserver(measure);
    observer.observe(document.documentElement);
    if (box.current) observer.observe(box.current);
    return () => observer.disconnect();
  }, [box, open]);
  return place;
}

/** The latest records but the one that is open; asked for when the palette opens, and whether they still are. */
function useLatestRecords(enabled: boolean): { records: PaletteRecent[]; asking: boolean } {
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const { data, isFetching } = useQuery({ ...latestRecentQuery(recentShown + 1), enabled });
  const records = (data?.items ?? [])
    .flatMap((item): PaletteRecent[] => {
      const to = recordRoute(item);
      return to && to !== pathname
        ? [{ key: `recent:${to}`, label: recentTitle(item), note: recentDetail(item), to, kind: 'recent' }]
        : [];
    })
    .slice(0, recentShown);
  return { records, asking: isFetching };
}

/** The heading a choice stands under; none for a record by its number and the search. */
const groupTitles: Partial<Record<PaletteItem['kind'], string>> = {
  recent: 'Recently opened',
  screen: 'Screens',
  section: 'On this screen',
};

function PaletteBody({
  sections,
  recent,
  startsReports,
  onClose,
  hint,
}: {
  sections: readonly NavSection[];
  recent: boolean;
  startsReports: boolean;
  onClose: () => void;
  hint: string;
}) {
  const [text, setText] = useState('');
  // The choice the user moved to, by its key: the recent records arrive a moment after the rest and go above it. Until the
  // user has moved, the first one.
  const [active, setActive] = useState<string>();
  const navigate = useNavigate();
  const listId = useId();
  // The open screen's sections as they are now: the palette covers it, so they stay.
  const [onThisScreen] = useState(sectionsOnScreen);
  const { records, asking } = useLatestRecords(recent);
  const items = paletteItems(sections, text, onThisScreen, records, startsReports);
  const current = Math.max(
    items.findIndex((i) => i.key === active),
    0,
  );
  // Ctrl+K and Enter in one go, before the server has said which record is the latest: Enter waits for it. A second Enter
  // does not.
  const [entered, setEntered] = useState(false);
  const optionId = (i: number) => `${listId}-${i}`;
  const listRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    listRef.current?.querySelectorAll('[role="option"]')[current]?.scrollIntoView?.({ block: 'nearest' });
  }, [current]);

  const go = (i: number) => {
    const item = items[i];
    if (!item) return;
    onClose();
    if (item.kind === 'section') goToSection(item.sectionId);
    else if (item.kind === 'search' && item.term !== undefined)
      // The term in the entry's state, never the URL (#342); `run` asks the search screen to send it (A7).
      void navigate({
        to: item.to,
        search: {},
        state: typedSearchState(searchAll.list, { term: item.term, run: 1 }),
      });
    else void navigate({ to: item.to });
  };

  const goToLatest = useEffectEvent(() => go(0));
  useEffect(() => {
    if (entered && !asking) goToLatest();
  }, [entered, asking]);

  const onKeyDown = (event: React.KeyboardEvent) => {
    // A key that belongs to an input method's composition (the Enter that commits it, an arrow in its candidates).
    if (event.nativeEvent.isComposing || event.keyCode === 229) return;
    const move = (to: number) => {
      setEntered(false);
      setActive(items[(to + items.length) % items.length]?.key);
    };
    if (event.key === 'ArrowDown' && items.length) move(current + 1);
    else if (event.key === 'ArrowUp' && items.length) move(current - 1);
    else if (event.key === 'Enter' && asking && !entered && !active && !text.trim()) setEntered(true);
    else if (event.key === 'Enter') go(current);
    else return;
    event.preventDefault();
  };

  const option = (item: PaletteItem, i: number) => (
    // The input keeps focus (aria-activedescendant), as the combobox pattern has it; Enter opens.
    // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/interactive-supports-focus
    <div
      key={item.key}
      id={optionId(i)}
      role="option"
      aria-selected={i === current}
      data-active={i === current || undefined}
      className={styles.option}
      onClick={() => go(i)}
      onMouseMove={() => setActive(item.key)}
    >
      {item.label}
      {item.kind === 'record' && <span className={styles.note}>by number</span>}
      {item.kind === 'recent' && <span className={styles.note}>{item.note}</span>}
    </div>
  );

  // The choices in their order, those of one kind that has a heading together under it.
  const groups: { title?: string | undefined; from: number; items: PaletteItem[] }[] = [];
  items.forEach((item, i) => {
    const title = groupTitles[item.kind];
    const last = groups.at(-1);
    if (last && last.title === title) last.items.push(item);
    else groups.push({ title, from: i, items: [item] });
  });

  return (
    <>
      <Heading slot="title" className="sr-only">
        Go to
      </Heading>
      <TextField
        className={styles.field}
        value={text}
        onChange={(v) => {
          setText(v);
          setActive(undefined);
          setEntered(false);
        }}
        aria-label="Go to a screen, or type a record number"
      >
        <Label className="sr-only">Go to a screen, or type a record number</Label>
        {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
        <Search aria-hidden="true" />
        <Input
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          role="combobox"
          aria-expanded={items.length > 0}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={items.length ? optionId(current) : undefined}
          placeholder="Record number, screen or words"
          className={styles.input}
          onKeyDown={onKeyDown}
        />
      </TextField>
      <div id={listId} ref={listRef} role="listbox" aria-label="Choices" className={styles.list}>
        {groups.map((group) => {
          const options = group.items.map((item, i) => option(item, group.from + i));
          if (!group.title) return <Fragment key={group.from}>{options}</Fragment>;
          const titleId = `${listId}-group-${group.from}`;
          return (
            <div key={group.title} role="group" aria-labelledby={titleId}>
              <div id={titleId} role="presentation" className={styles.groupTitle}>
                {group.title}
              </div>
              {options}
            </div>
          );
        })}
      </div>
      {/* Always mounted, so a screen reader announces the text when it appears. */}
      <p role="status" className={items.length === 0 ? styles.empty : 'sr-only'}>
        {items.length === 0
          ? 'Nothing matches. Type part of a screen name, or a record number.'
          : `${items.length} ${items.length === 1 ? 'choice' : 'choices'}`}
      </p>
      <p className={styles.help}>
        <kbd className={styles.kbd}>{hint}</kbd> opens this anywhere. Up and Down choose, Enter opens, Escape closes.
      </p>
    </>
  );
}

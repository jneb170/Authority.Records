// The Recent panel (roadmap 5.1): the records the user opened lately, the pinned ones first, each one press from its page. Where
// there is room it is a column of the frame beside the page, which makes room for it and covers nothing; where the page would
// get too narrow it lies over its right edge; on a phone it is a sheet over the whole screen. Beside a page it is no dialog: it
// stays open, from page to page, until the button, its Close or Escape inside it shuts it. On a phone it shuts when a record is
// opened or the user goes Back, since the page would otherwise be behind it.
import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useLocation } from '@tanstack/react-router';
import { X } from 'lucide-react';
import { Dialog, Modal, ToggleButton, ToggleButtonGroup } from 'react-aria-components';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ModalOverlay } from '../../layout/actionSlot';
import { DRAWER_QUERY, useMediaQuery } from '../../layout/AppFrame';
import { clearRecent, forgetRecent, recentPanelQuery, removeRecent, withoutRecent, type RecentRecord } from './api';
import { recentFilters, recentGroups, recentTitle, zoneName, type RecentFilter } from './recentList';
import { recentButtonId, recentPanelId, useRecentPanel } from './RecentProvider';
import { RecentRow } from './RecentRow';
import styles from './recent.module.css';

const button = () => document.getElementById(recentButtonId);
const panelElement = () => document.getElementById(recentPanelId);

/**
 * Where the panel has a column of its own: the menu (15 rem) and the panel (24 rem) leave the page at least the 37 rem it has
 * beside the menu at the narrowest desk layout (52 rem). The screens lay themselves out by the page's room, not the window's
 * (`container: page`, AppFrame.module.css), so beside the panel they are as in that narrower window.
 */
export const RECENT_COLUMN_QUERY = '(min-width: 76rem)';

export function RecentPanel() {
  const panel = useRecentPanel();
  const sheet = useMediaQuery(DRAWER_QUERY);
  const column = useMediaQuery(RECENT_COLUMN_QUERY);
  if (!panel?.isOpen) return null;
  return sheet ? <Sheet close={panel.close} /> : <SidePanel column={column} close={panel.close} />;
}

/** Over the whole screen, so it shuts when the page behind it changes: a record opened, or the phone's Back. */
function Sheet({ close }: { close: () => void }) {
  const path = useLocation({ select: (location) => location.pathname });
  const openedAt = useRef(path);
  useEffect(() => {
    if (path !== openedAt.current) close();
  }, [path, close]);
  // React Aria gives the focus back to what had it, which is the page itself where a tap does not focus a button (Safari).
  const dismiss = () => {
    close();
    focusAfterDialog(button);
  };
  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && dismiss()} className={styles.sheetOverlay}>
      <Modal className={styles.sheet}>
        <Dialog id={recentPanelId} className={styles.panel} aria-labelledby="recent-title">
          <PanelBody onClose={dismiss} onOpenRecord={close} />
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

/**
 * Beside the page, or over its right edge. Over the page it covers what is there, so it shuts as soon as the user goes on in
 * the page or the banners above it (a press or a Tab into them, or the page a record opened), and nothing with the focus is
 * ever under it.
 */
function SidePanel({ column, close }: { column: boolean; close: () => void }) {
  // The keyboard goes on in the panel, which comes after the whole page in the document.
  useEffect(() => panelElement()?.focus(), []);
  useEffect(() => {
    if (column) return;
    const onFocus = (event: FocusEvent) => {
      if (event.target instanceof Element && event.target.closest('[data-page]')) close();
    };
    document.addEventListener('focusin', onFocus);
    return () => document.removeEventListener('focusin', onFocus);
  }, [column, close]);
  const dismiss = () => {
    close();
    button()?.focus();
  };
  return (
    // Not a control: the keys act on the links inside it.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
    <aside
      id={recentPanelId}
      tabIndex={-1}
      aria-labelledby="recent-title"
      className={`${styles.panel} ${column ? styles.column : styles.over}`}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || event.defaultPrevented || !event.currentTarget.contains(event.target as Node))
          return;
        event.preventDefault();
        dismiss();
      }}
    >
      <PanelBody onClose={dismiss} />
    </aside>
  );
}

function PanelBody({ onClose, onOpenRecord }: { onClose: () => void; onOpenRecord?: () => void }) {
  const queryClient = useQueryClient();
  const list = useQuery(recentPanelQuery);
  // An open panel goes along from page to page. What it shows is asked for again on the way when it is a minute old, so that a
  // record the user may no longer see does not stay on it.
  const path = useLocation({ select: (location) => location.pathname });
  useEffect(() => {
    void queryClient.refetchQueries({ queryKey: recentPanelQuery.queryKey, stale: true }, { cancelRefetch: false });
  }, [path, queryClient]);
  const agency = useAgencySettings();
  const settings = agency.data;
  const [filter, setFilter] = useState<RecentFilter>('all');
  const [clearing, setClearing] = useState(false);
  const scroller = useRef<HTMLDivElement>(null);
  const remove = useMutation({
    mutationFn: (item: RecentRecord) => removeRecent(item.recordType, item.recordId),
    onMutate: (item) =>
      void queryClient.setQueryData(recentPanelQuery.queryKey, (data) => data && withoutRecent(data, item)),
    onSuccess: (_, item) => forgetRecent(queryClient, item),
    onError: () => queryClient.invalidateQueries({ queryKey: recentPanelQuery.queryKey }),
  });
  const clear = useMutation({ mutationFn: clearRecent, onSuccess: () => forgetRecent(queryClient) });

  const timeZone = settings?.timeZoneId;
  const clock = settings?.timeDisplayFormat ?? '24h';
  const groups = list.data && timeZone ? recentGroups(list.data, filter, { timeZone, clock }) : undefined;

  // Up and Down move from record to record, as the hint in the footer of a list of links; Tab still visits everything.
  const onArrow = (event: React.KeyboardEvent) => {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    const links = [...(scroller.current?.querySelectorAll<HTMLElement>('[data-recent-link]') ?? [])];
    if (links.length === 0) return;
    const at = links.indexOf(document.activeElement as HTMLElement);
    const next = event.key === 'ArrowDown' ? at + 1 : at < 0 ? links.length - 1 : at - 1;
    event.preventDefault();
    links[Math.min(Math.max(next, 0), links.length - 1)]?.focus();
  };

  return (
    <>
      <div className={styles.head}>
        <h2 id="recent-title" className={styles.title}>
          Recent
        </h2>
        <Button variant="quiet" aria-label="Close Recent" onPress={onClose}>
          <X aria-hidden="true" />
        </Button>
      </div>
      <p className={styles.hint}>
        Newest first.{timeZone && ` Times in ${zoneName(timeZone)}.`} Choose a record to open it.
      </p>
      <ToggleButtonGroup
        aria-label="Show"
        className={styles.filters ?? ''}
        selectionMode="single"
        disallowEmptySelection
        selectedKeys={[filter]}
        onSelectionChange={(keys) => setFilter([...keys][0] as RecentFilter)}
      >
        {recentFilters.map((f) => (
          <ToggleButton key={f.id} id={f.id} className={styles.filter ?? ''}>
            {f.label}
          </ToggleButton>
        ))}
      </ToggleButtonGroup>
      {/* The arrow keys are a way through its links, which are controls of their own. */}
      {/* eslint-disable-next-line jsx-a11y/no-static-element-interactions */}
      <div ref={scroller} className={styles.scroller} onKeyDown={onArrow}>
        {(list.error ?? agency.error) && (
          <ProblemMessage error={list.error ?? agency.error} action="Could not load your recent records" />
        )}
        {!groups && !list.error && !agency.error && (
          <p role="status" className={styles.empty}>
            Loading your recent records…
          </p>
        )}
        {remove.error && <ProblemMessage error={remove.error} action="Could not take the record off your list" />}
        {clear.error && <ProblemMessage error={clear.error} action="Could not clear your list" />}
        {groups?.map((group, i) => (
          <section key={group.label} aria-labelledby={`recent-group-${i}`}>
            <h3 id={`recent-group-${i}`} className={styles.group}>
              {group.label}
            </h3>
            <ul className={styles.rows}>
              {group.rows.map(({ item, when }) => (
                <li key={`${item.recordType}:${item.recordId}`}>
                  <PanelRow
                    item={item}
                    when={when}
                    {...(onOpenRecord && { onOpen: onOpenRecord })}
                    onRemove={() => {
                      // The row goes, and the button with it: the keyboard stays in the panel.
                      panelElement()?.focus();
                      remove.mutate(item);
                    }}
                  />
                </li>
              ))}
            </ul>
          </section>
        ))}
        {groups?.length === 0 && (
          <p className={styles.empty}>
            {filter === 'all'
              ? 'Nothing here yet. A record shows up as soon as you open it.'
              : 'None of these lately. A record shows up as soon as you open it.'}
          </p>
        )}
      </div>
      <div className={styles.foot}>
        <span>
          Only you see this list.{list.data && ` Kept ${days(list.data.keptDays)}.`} A record you may no longer see
          drops off.
        </span>
        {(list.data?.items.length ?? 0) > 0 && (
          <Button variant="quiet" onPress={() => setClearing(true)}>
            Clear list
          </Button>
        )}
      </div>
      <ConfirmDialog
        isOpen={clearing}
        title="Clear your recent records?"
        confirmLabel="Clear list"
        onCancel={() => setClearing(false)}
        onConfirm={() => {
          setClearing(false);
          clear.mutate();
          focusAfterDialog(panelElement);
        }}
      >
        <p>The records themselves and your pinned records stay as they are.</p>
      </ConfirmDialog>
    </>
  );
}

/**
 * A row with the button that takes it off the list. The button stands in the place of the time only while a mouse or a pen
 * points at the row, or the keyboard is on it: a finger on the time, on a computer whose screen can be touched too, opens the
 * record like the rest of the row (`:hover` cannot tell a finger from a mouse there).
 */
function PanelRow({
  item,
  when,
  onOpen,
  onRemove,
}: {
  item: RecentRecord;
  when: string;
  onOpen?: () => void;
  onRemove: () => void;
}) {
  const [pointedAt, setPointedAt] = useState(false);
  return (
    <RecentRow
      item={item}
      when={when}
      {...(onOpen && { onOpen })}
      data-pointed-at={pointedAt || undefined}
      onPointerEnter={(event) => setPointedAt(event.pointerType !== 'touch')}
      onPointerLeave={() => setPointedAt(false)}
      end={
        !item.pinned && (
          <Button
            variant="quiet"
            className={styles.remove ?? ''}
            aria-label={`Take ${recentTitle(item)} off the list`}
            onPress={onRemove}
          >
            <X aria-hidden="true" />
          </Button>
        )
      }
    />
  );
}

const days = (n: number) => (n === 1 ? '1 day' : `${n} days`);

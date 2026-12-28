// The Recent panel (roadmap 5.1): the records the user opened lately, the pinned ones first, each one press from its page. It
// slides out of the right edge, where its tab is (RecentButton.tsx). Where there is room it is a column of the frame beside the
// page, which makes room for it and covers nothing; where the page would get too narrow it lies over its right edge; on a phone
// it is a sheet from the right, with a strip of the page left beside it, as the menu is from the left. Beside a page it is no
// dialog: it stays open, from page to page, until its Close or Escape inside it shuts it. On a phone it shuts when a record is
// opened, the strip is pressed or the user goes Back, since the page would otherwise be behind it.
// While a form is edited (PR 2) it is where the form's people, places and vehicles come from: its rows of a kind the form has a
// field for are dragged there, or put there with "Use" (PanelRow.tsx, recordFields.tsx).
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useLocation } from '@tanstack/react-router';
import { ChevronsRight, X } from 'lucide-react';
import { Dialog, Modal, ToggleButton, ToggleButtonGroup } from 'react-aria-components';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { afterDialog, focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ModalOverlay } from '../../layout/actionSlot';
import { clearRecent, forgetRecent, recentPanelQuery, removeRecent, withoutRecent, type RecentRecord } from './api';
import { recentFilters, recentGroups, zoneName, type RecentFilter } from './recentList';
import { RecentTab } from './RecentButton';
import { recentButtonId, recentPanelId, useRecentPanel } from './RecentProvider';
import { PanelRow } from './PanelRow';
import { recordKind, useRecordFields, type RecordKind } from './recordFields';
import styles from './recent.module.css';

const button = () => document.getElementById(recentButtonId);
const panelElement = () => document.getElementById(recentPanelId);

/** What stands at the frame's right edge: the panel's tab, or the panel. */
export function RecentPanel() {
  const panel = useRecentPanel();
  if (!panel) return null;
  if (panel.place === 'sheet') return panel.isOpen && <Sheet close={panel.close} />;
  return (
    <>
      <RecentTab />
      {panel.isOpen && (
        <SidePanel
          // Not one panel that moves: beside the page and over it are told apart by how it came to be open.
          key={panel.place}
          column={panel.place === 'column'}
          byHand={panel.byHand}
          close={panel.close}
        />
      )}
    </>
  );
}

/** Over the page, so it shuts when the page behind it changes: a record opened, or the phone's Back. */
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
    <ModalOverlay isOpen isDismissable onOpenChange={(open) => !open && dismiss()} className={styles.sheetOverlay}>
      <Modal className={styles.sheet}>
        <Dialog id={recentPanelId} className={styles.panel} aria-labelledby="recent-title">
          <PanelBody
            onClose={dismiss}
            onOpenRecord={close}
            canDrag={false}
            // The form is behind the sheet: it is given the record once the sheet has gone.
            use={(put) => {
              close();
              afterDialog(put);
            }}
          />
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
function SidePanel({ column, byHand, close }: { column: boolean; byHand: boolean; close: () => void }) {
  // The keyboard goes on in the panel, which comes after the whole page in the document; not in one that was open when the page
  // loaded, which takes nothing from the page.
  const [opened] = useState(byHand);
  useEffect(() => {
    if (opened) panelElement()?.focus();
  }, [opened]);
  // Gone without being closed here (the window made narrower, or shut from another tab), it leaves the focus to its tab, not to
  // nothing: the focus was in it, or in the question it was asking.
  useLayoutEffect(
    () => () => {
      if (document.activeElement === document.body) return;
      requestAnimationFrame(() => {
        if (document.activeElement === document.body) button()?.focus();
      });
    },
    [],
  );
  const { state } = useRecordFields();
  const dragging = state.drag !== undefined;
  useEffect(() => {
    // A drag by keyboard goes from field to field in the page: the row it began on stays until it ends.
    if (column || dragging) return;
    const closeFor = (focused: EventTarget | null) => {
      if (focused instanceof Element && focused.closest('[data-page]')) close();
    };
    // Where such a drag ended.
    closeFor(document.activeElement);
    const onFocus = (event: FocusEvent) => closeFor(event.target);
    document.addEventListener('focusin', onFocus);
    return () => document.removeEventListener('focusin', onFocus);
  }, [column, dragging, close]);
  const dismiss = () => {
    // The tab is back once the panel has gone: at once, for what the form may ask next to give the focus back to.
    flushSync(close);
    button()?.focus();
  };
  const panel = (
    // Not a control: the keys act on the links inside it.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
    <aside
      id={recentPanelId}
      tabIndex={-1}
      aria-labelledby="recent-title"
      className={`${styles.panel} ${column ? styles.column : styles.over}`}
      // Over the page it would hide what a row can be dropped on.
      data-dragging={dragging || undefined}
      data-slides={opened || undefined}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || event.defaultPrevented || !event.currentTarget.contains(event.target as Node))
          return;
        event.preventDefault();
        dismiss();
      }}
    >
      <PanelBody
        onClose={dismiss}
        beside
        canDrag
        use={(put) => {
          // The pressed "Use" goes with the panel: a question the form asks first gives the focus back to what opened it.
          if (!column) dismiss();
          put();
        }}
      />
    </aside>
  );
  return column ? <div className={styles.columnRoom}>{panel}</div> : panel;
}

interface PanelBodyProps {
  onClose: () => void;
  /** At the page's right edge, where it goes back to its tab; not a dialog, which is closed. */
  beside?: boolean;
  onOpenRecord?: () => void;
  canDrag: boolean;
  /** Puts a record in the form, with the panel out of the way first where it covers the form. */
  use: (put: () => void) => void;
}

function PanelBody({ onClose, beside, onOpenRecord, canDrag, use }: PanelBodyProps) {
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

  // What the form on the page takes, in words, and each row's fields. None while no form is edited: plain links.
  const { fields, state } = useRecordFields();
  const kinds = kindsInOrder.filter((kind) => state.fields.some((field) => field.kind === kind));
  const takes = eitherOf.format(kinds.map((kind) => kindName[kind]));
  const fieldsOf = (item: RecentRecord) => {
    const kind = recordKind(item);
    return (kind && fields?.fieldsFor(kind)) || [];
  };

  // Up and Down move from record to record, as the hint in the footer of a list of links; Tab still visits everything.
  const onArrow = (event: React.KeyboardEvent) => {
    if ((event.key !== 'ArrowDown' && event.key !== 'ArrowUp') || event.defaultPrevented) return;
    const links = [...(scroller.current?.querySelectorAll<HTMLElement>('[data-recent-link]') ?? [])];
    if (links.length === 0) return;
    // From any control of a row, so also from its grip or its "Use".
    const row = document.activeElement?.closest('li');
    const at = links.findIndex((link) => row?.contains(link));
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
          {beside ? <ChevronsRight aria-hidden="true" /> : <X aria-hidden="true" />}
        </Button>
      </div>
      <p className={styles.hint}>
        {kinds.length > 0 &&
          (canDrag ? `Drag ${takes} onto the form, or press Use. ` : `Press Use to put ${takes} in the form. `)}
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
      <div
        ref={scroller}
        className={[styles.scroller, canDrag && kinds.length > 0 && styles.withGrips].filter(Boolean).join(' ')}
        onKeyDown={onArrow}
      >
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
                    fields={fieldsOf(item)}
                    canDrag={canDrag}
                    onOpen={onOpenRecord}
                    onUse={(fieldId) => use(() => fields?.put(fieldId, item))}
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

const kindsInOrder: readonly RecordKind[] = ['person', 'place', 'vehicle'];
const kindName: Record<RecordKind, string> = { person: 'a person', place: 'a place', vehicle: 'a vehicle' };
const eitherOf = new Intl.ListFormat('en-US', { type: 'disjunction' });

const days = (n: number) => (n === 1 ? '1 day' : `${n} days`);

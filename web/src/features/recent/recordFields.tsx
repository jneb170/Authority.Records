// The fields of the form on the page that take a record from the Recent panel (roadmap 5.1, PR 2). A form says which of its
// fields take a person, a place or a vehicle (`useRecordField`); while it does, the panel's rows of those kinds can be dragged
// onto them or put there with "Use" (RecentPanel.tsx). A drop and a "Use" both end in the field's own `take`, which does what
// a choice in the field's search does: the same request, refused in the same words.
//
// Which fields light up, and whether a row can be dragged at all, goes by the KIND of record alone. Never by whether this
// record is on the form already or may be put there: a field that stayed dark would tell the user that a person whose name is
// kept from them is on the report. The drag carries the record's type and id, never what it is called.
import {
  createContext,
  useContext,
  useEffect,
  useEffectEvent,
  useId,
  useRef,
  useState,
  useSyncExternalStore,
  type HTMLAttributes,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { X } from 'lucide-react';
import { useDrop } from 'react-aria-components';
import { useQueryClient } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { afterDialog, focusAfterDialog } from '../../components/focusAfterDialog';
import { NoticeSlot } from '../../layout/actionSlot';
import { DRAWER_QUERY, useMediaQuery } from '../../layout/AppFrame';
import type { PinRecordType } from '../pins/api';
import { noteRecent, type RecentRecord } from './api';
import styles from './recordFields.module.css';

export type RecordKind = 'person' | 'place' | 'vehicle';

/** The kind of field a record goes in; none for a report, a piece of property, or a business, which is no person. */
export function recordKind({ recordType, nameType }: Pick<RecentRecord, 'recordType' | 'nameType'>) {
  if (recordType === 'Name') return nameType === 'Business' ? undefined : 'person';
  if (recordType === 'Location') return 'place';
  return recordType === 'Vehicle' ? 'vehicle' : undefined;
}

/** What a field did with a record it was given. */
export interface Taken {
  /** What there is now, in words: "Location set to 100 Main St." Read out, and shown beside the field with Undo. */
  text: string;
  /** Puts the field back as it was. Left out where nothing changed. */
  undo?: (() => void) | undefined;
  /** The field's own control that takes it back is on the page: no second one is shown there. */
  hasOwnUndo?: boolean | undefined;
  /** Where the user goes on: the field itself, or the control that has to be answered next. */
  next?: (() => HTMLElement | null) | undefined;
}

export interface RecordField {
  id: string;
  kind: RecordKind;
  /** What the field is called on the form: in the "Use" menu, and in what a wrong drop says. */
  label: string;
  element: () => HTMLElement | null;
  /** The field's own choice of a record; nothing where it went on in a dialog or asks a question first. */
  take: (record: RecentRecord) => Taken | undefined;
}

interface FieldsState {
  fields: readonly RecordField[];
  drag?: { record: RecentRecord; kind: RecordKind; byKeyboard: boolean } | undefined;
  /** The last record put in a field, while its way back is offered. */
  taken?: (Taken & { fieldId: string; recordId: string }) | undefined;
  /** What a field says that is as it was: it takes no record of that kind, or has that one already. */
  unchanged?: { fieldId: string; text: string } | undefined;
  /** For screen readers; `count` makes the same words twice a change (see useAnnouncement). Goes with the field it is about. */
  said: { text: string; count: number; fieldId?: string | undefined };
}

const aKind: Record<RecordKind, string> = { person: 'A person', place: 'A place', vehicle: 'A vehicle' };
const eitherOf = new Intl.ListFormat('en-US', { type: 'disjunction' });
const inPageOrder = (a: RecordField, b: RecordField) => {
  const [first, second] = [a.element(), b.element()];
  if (!first || !second) return 0;
  return first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1;
};

/** The registry and what goes on in it. One for the shell, kept in memory only, so it is empty after a page load. */
export function createRecordFields() {
  let state: FieldsState = { fields: [], said: { text: '', count: 0 } };
  const listeners = new Set<() => void>();
  const set = (change: Partial<FieldsState>) => {
    state = { ...state, ...change };
    for (const changed of listeners) changed();
  };
  /** About a field: not said once its form has gone, whose words would stay on the next page. */
  const say = (text: string, fieldId?: string) => {
    if (fieldId && !state.fields.some(({ id }) => id === fieldId)) return;
    set({ said: { text, count: state.said.count + 1, fieldId } });
  };
  const fieldsFor = (kind: RecordKind) => state.fields.filter((field) => field.kind === kind).sort(inPageOrder);

  /** Gives the record to the field, as a choice in its search does, and takes the user there. */
  const put = (fieldId: string, record: RecentRecord) => {
    const field = state.fields.find(({ id }) => id === fieldId);
    if (!field) return;
    const { taken: before } = state;
    set({ unchanged: undefined });
    const answer = field.take(record);
    // It went on in a dialog, or asks first: what was put in a form before may still be undone.
    if (!answer) return;
    // The same record again, as a double press of "Use" gives it: the way back is still to what was there before the first.
    const isAgain = before?.undo !== undefined && before.fieldId === fieldId && before.recordId === record.recordId;
    const taken = isAgain ? before : answer;
    set({
      taken: { ...taken, fieldId, recordId: record.recordId },
      unchanged: taken.undo ? undefined : { fieldId, text: taken.text },
    });
    // Once a drag by keyboard, a menu or the phone's sheet has let go of the focus and of the page around the field.
    afterDialog(() => say(taken.text, fieldId));
    focusAfterDialog(taken.next ?? field.element);
  };

  return {
    get: () => state,
    subscribe: (changed: () => void) => {
      listeners.add(changed);
      return () => listeners.delete(changed);
    },
    register: (field: RecordField) => {
      set({ fields: [...state.fields, field] });
      return () =>
        set({
          fields: state.fields.filter((other) => other !== field),
          ...(state.taken?.fieldId === field.id && { taken: undefined }),
          ...(state.unchanged?.fieldId === field.id && { unchanged: undefined }),
          ...(state.said.fieldId === field.id && { said: { text: '', count: state.said.count } }),
        });
    },
    fieldsFor,
    put,
    startDrag: (record: RecentRecord, byKeyboard: boolean) => {
      const kind = recordKind(record);
      if (!kind) return;
      set({ drag: { record, kind, byKeyboard }, unchanged: undefined });
      // Something to drop on must be in sight: the nearest field is brought there when none is.
      const elements = fieldsFor(kind).flatMap((field) => field.element() ?? []);
      if (!byKeyboard && !elements.some(isInSight)) elements[0]?.scrollIntoView?.({ block: 'center' });
    },
    endDrag: () => set({ drag: undefined }),
    /** What is being dragged was let go on this field. */
    drop: (fieldId: string) => {
      const field = state.fields.find(({ id }) => id === fieldId);
      const { drag } = state;
      if (!field || !drag) return;
      set({ drag: undefined });
      if (field.kind === drag.kind) return put(fieldId, drag.record);
      const where = eitherOf.format(fieldsFor(drag.kind).map(({ label }) => label));
      const text = `${aKind[drag.kind]} can't go in ${field.label}. Drop it on ${where}.`;
      set({ unchanged: { fieldId, text } });
      say(text, fieldId);
    },
    undo: () => {
      const { taken } = state;
      if (!taken?.undo) return;
      const field = state.fields.find(({ id }) => id === taken.fieldId);
      set({ taken: undefined });
      taken.undo();
      afterDialog(() => say('Undone.'));
      // The button pressed is gone.
      if (field) focusAfterDialog(field.element);
    },
    forgetTaken: () => set({ taken: undefined }),
    /** The phone's line was sent away, and the button pressed with it: the focus goes to the field, and the page stays where it is. */
    dismissTaken: () => {
      const field = state.fields.find(({ id }) => id === state.taken?.fieldId);
      set({ taken: undefined });
      if (field) afterDialog(() => field.element()?.focus({ preventScroll: true }));
    },
    forgetUnchanged: () => set({ unchanged: undefined }),
  };
}

export type RecordFields = ReturnType<typeof createRecordFields>;

/** Clear of what the header and the bar at the bottom of the screen cover, by enough of it to aim at. */
function isInSight(element: HTMLElement) {
  const { top, bottom } = element.getBoundingClientRect();
  const covered = 96;
  return bottom > covered && top < window.innerHeight - covered;
}

/** Null outside the shell, and for a user who has no Recent panel: no field takes anything then. */
export const RecordFieldsContext = createContext<RecordFields | null>(null);

/**
 * Whether people go from the panel into a form at all, for this user (`RecentProvider`). The name search leaves out a victim whose
 * name is kept from the user, while the panel has one whose own record the user opened; put on a report, or on an arrest or a
 * citation of it, they would be told apart by what the report then says. Only "New name…", with its possible matches, finds such a
 * person without the panel: so it goes by that permission (name.write) in every form. By the user's role, never by the person,
 * which would tell.
 */
export const TakesPeopleContext = createContext(true);

const nothing: FieldsState = { fields: [], said: { text: '', count: 0 } };
const never = () => () => {};
const getNothing = () => nothing;

/** The registry and what is in it now, or null outside the shell (a component test, a page on its own). */
export function useRecordFields(): { fields: RecordFields | null; state: FieldsState } {
  const fields = useContext(RecordFieldsContext);
  return { fields, state: useSyncExternalStore(fields?.subscribe ?? never, fields?.get ?? getNothing) };
}

export interface RecordFieldOptions {
  kind: RecordKind;
  /** What the field is called on the form. */
  label: string;
  /** What a drop does, while a record of the kind is dragged: "Drop here to make this the location." None where a button in it says so. */
  hint?: string | undefined;
  /** Whether the field takes a record now: only while the form is being edited. Never a matter of which record. */
  enabled: boolean;
  /** The record the field holds, so that Undo goes once it holds another. */
  value: string | null | undefined;
  /**
   * Where a record is only staged in the field: the one saved. Once a save, or a newer version, changes that, what was said of the
   * staged one is no longer so, and there is nothing to take back.
   */
  saved?: string | null | undefined;
  take: (record: RecentRecord) => Taken | undefined;
  /** The element has a role and a name of its own: a section under its heading. */
  named?: boolean;
  /** A folded part of the form, which opens and gives the record on to its own field: that one notes that it was used. */
  passesOn?: boolean;
}

export interface RecordFieldView<E extends HTMLElement> {
  /** For the element that is the field: the place to drop on. `className` goes beside the element's own. */
  fieldProps: HTMLAttributes<HTMLElement> & { ref: RefObject<E | null>; className: string };
  /** What a drop does and why one did nothing: at the end of that element. */
  note: ReactNode;
  /** What the field was given, with Undo: beside the entry. */
  taken: ReactNode;
  /** Gives the field a record as "Use" does, for a part of the form that opens with one. */
  put: (record: RecentRecord) => void;
  /** How many records it was given: a name search beside it lets go of what was typed, as after a choice of its own. */
  given: number;
}

/** Makes a part of a form a field that takes records from the Recent panel. Without the shell it does nothing. */
export function useRecordField<E extends HTMLElement = HTMLDivElement>({
  kind,
  label,
  hint,
  enabled: isEdited,
  value,
  saved,
  take,
  named = false,
  passesOn = false,
}: RecordFieldOptions): RecordFieldView<E> {
  const { fields, state } = useRecordFields();
  const id = useId();
  const ref = useRef<E>(null);
  const noteUsed = useNoteUsed();
  const takesPeople = useContext(TakesPeopleContext);
  const enabled = isEdited && (kind !== 'person' || takesPeople);
  const [given, setGiven] = useState(0);
  const takeRecord = useEffectEvent((record: RecentRecord) => {
    if (!passesOn) noteUsed(record.recordType as PinRecordType, record.recordId);
    setGiven((n) => n + 1);
    return take(record);
  });
  useEffect(
    () =>
      enabled
        ? fields?.register({ id, kind, label, element: () => ref.current, take: (record) => takeRecord(record) })
        : undefined,
    [fields, enabled, id, kind, label],
  );

  const { drag } = state;
  // Only while a record of ours is dragged: a target takes over every drag that crosses it, a piece of text's too.
  const listening = enabled && drag !== undefined;
  const { dropProps, isDropTarget } = useDrop({
    ref,
    isDisabled: !listening,
    // With the mouse a field of another kind takes the drop to say why it does not go there. The keyboard never gets to one.
    getDropOperation: () => (drag?.byKeyboard && drag.kind !== kind ? 'cancel' : 'copy'),
    onDrop: () => fields?.drop(id),
  });

  const mine = state.taken?.fieldId === id ? state.taken : undefined;
  const held = mine !== undefined && mine.recordId === value;
  const before = useRef({ held, saved });
  useEffect(() => {
    // The next change of the field ends the offer to undo, and so does a save of what is staged in it.
    if (mine && ((before.current.held && !held) || before.current.saved !== saved)) fields?.forgetTaken();
    before.current = { held, saved };
  }, [fields, mine, held, saved]);

  const lit = listening && drag.kind === kind;
  return {
    fieldProps: {
      ...(listening ? dropProps : {}),
      ref,
      tabIndex: -1,
      // Named only while it is a target or has just been given a record: otherwise the control inside it has the name.
      ...(!named && (lit || mine) && { role: 'group', 'aria-label': label }),
      className: [
        styles.field,
        lit && styles.lit,
        lit && isDropTarget && styles.over,
        listening && !lit && styles.other,
      ]
        .filter(Boolean)
        .join(' '),
    },
    note: (
      <>
        {lit && hint && (
          <span className={styles.hint} aria-hidden="true">
            {hint}
          </span>
        )}
        {fields && state.unchanged?.fieldId === id && <UnchangedNote fields={fields} text={state.unchanged.text} />}
      </>
    ),
    taken: fields && held && mine.undo && !mine.hasOwnUndo && <TakenNote fields={fields} text={mine.text} />,
    put: (record) => fields?.put(id, record),
    given,
  };
}

/**
 * Puts a record at the top of the user's recent list because they put it into a form: for the other ways a field that takes
 * records from the panel gets one, its search and a new record. What comes from the panel is noted by the field itself.
 */
export function useNoteUsed() {
  const queryClient = useQueryClient();
  const hasPanel = useContext(RecordFieldsContext) !== null;
  return (recordType: PinRecordType, recordId: string) => {
    if (hasPanel) void noteRecent(queryClient, recordType, recordId, 'Used');
  };
}

/** Beside the field, on a wide screen; on a phone it stands at the bottom of the screen (UsedRecordLine). */
function TakenNote({ fields, text }: { fields: RecordFields; text: string }) {
  const phone = useMediaQuery(DRAWER_QUERY);
  if (phone) return null;
  return (
    <p className={styles.taken}>
      <span>{text}</span>
      <Button variant="quiet" onPress={fields.undo}>
        Undo
      </Button>
    </p>
  );
}

/** Why the field is as it was, until the user goes on: the next press or key anywhere. On a phone UsedRecordLine says it. */
function UnchangedNote({ fields, text }: { fields: RecordFields; text: string }) {
  const phone = useMediaQuery(DRAWER_QUERY);
  useEffect(() => {
    const goOn = () => fields.forgetUnchanged();
    document.addEventListener('pointerdown', goOn, true);
    document.addEventListener('keydown', goOn, true);
    return () => {
      document.removeEventListener('pointerdown', goOn, true);
      document.removeEventListener('keydown', goOn, true);
    };
  }, [fields]);
  return phone ? null : <p className={styles.unchanged}>{text}</p>;
}

/**
 * What the shell says of a record put into a form: read out for everybody, and on a phone, whose sheet has just closed over
 * another part of the page, a line in the bar at the bottom of the screen, with Undo.
 */
export function UsedRecordLine() {
  const { fields, state } = useRecordFields();
  const phone = useMediaQuery(DRAWER_QUERY);
  const slot = useContext(NoticeSlot);
  const { said, taken } = state;
  return (
    <>
      <p role="status" className="sr-only">
        {said.text && (said.count % 2 === 0 ? said.text : `${said.text}\u00a0`)}
      </p>
      {fields &&
        phone &&
        slot &&
        taken &&
        createPortal(
          <div className={styles.usedLine}>
            <span>{taken.text}</span>
            {taken.undo && (
              <Button variant="quiet" onPress={fields.undo}>
                Undo
              </Button>
            )}
            <Button variant="quiet" aria-label="Dismiss" onPress={fields.dismissTaken}>
              <X aria-hidden="true" />
            </Button>
          </div>,
          slot,
        )}
    </>
  );
}

/** Starts and ends the drag of a row for the fields, by whether React Aria has one going. */
export function useDragForFields(record: RecentRecord, isDragging: boolean, byKeyboard: RefObject<boolean>) {
  const { fields } = useRecordFields();
  const start = useEffectEvent(() => fields?.startDrag(record, byKeyboard.current));
  useEffect(() => {
    if (!isDragging) return;
    start();
    return () => fields?.endDrag();
  }, [isDragging, fields]);
}

/** A record as a drag carries it: which one, and nothing it is called by, so that nothing is left in another program. */
export const recordDragType = 'application/x-authority-record';
export const recordDragItems = ({ recordType, recordId }: RecentRecord) => [
  { [recordDragType]: JSON.stringify({ recordType, recordId }) },
];

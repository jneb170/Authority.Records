// A record's narratives, shared by every record that has them (the incident report; arrests, citations and cases
// next), over the owner's /{owner}/{id}/narratives routes and /api/v1/narratives/{id}. The owner passes what differs
// (NarrativeOwner): its list and add routes, who may write, whether it is being edited, what else a change makes
// stale, and its own lock's activity. A narrative is added at once, as the classic pages do, and edited under its own
// lock (narrativeLockTimeoutSeconds), so two people can write different narratives of one record. Who may write is the
// server's (IncidentNarrativeGuard and the owners' commands): the section offers what the owner says it may, and shows
// any refusal as the server words it. Lost text is the worst failure (rms-data-entry): on any refusal, a lapsed lock or
// a failed refresh of the list the text stays in the box, a narrative being added stays on screen when the record
// leaves edit mode, a newer version saved meanwhile is pointed out before a save would replace it, and leaving with
// unsaved text asks first. Nothing goes to browser storage. The record's hotkeys do not reach through a narrative: Save
// there saves the narrative, and Release (Escape by default) does nothing.
import { PseudonymCorrection, textWithheldHint } from './PseudonymNote';
import { useEffect, useEffectEvent, useRef, useState, type FormEvent, type ReactNode, type Ref } from 'react';
import {
  useQuery,
  useQueryClient,
  type QueryClient,
  type QueryFunctionContext,
  type QueryKey,
} from '@tanstack/react-query';
import { useUnsavedGuard } from './useUnsavedGuard';
import { Pencil, Plus, Save, Trash2, X } from 'lucide-react';
import type { AgencySettings } from '../api/agency';
import { deleteNarrative, narrativeLockRoutes, readNarrative, saveNarrative, type Narrative } from '../api/narratives';
import { ApiProblem, ProblemCodes, type LockHolder } from '../api/problems';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { Button } from './Button';
import { ConfirmDialog } from './ConfirmDialog';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import { TextField, type TextFieldProps } from './fields';
import { NarrativeTemplatePicker } from './NarrativeTemplatePicker';
import {
  NarrativeKindField,
  kindIdByValue,
  useNarrativeKinds,
  writtenLine,
  type NarrativeKindItem,
} from './NarrativeKind';
import { serverFieldKey } from './form';
import { matchesBinding } from '../layout/shortcuts';
import { NewestReadNotSeen, TakeOverDialog } from '../locks/TakeOverDialog';
import { useRecordLock } from '../locks/useRecordLock';
import { focusAfterDialog, focusWhenPresent } from './focusAfterDialog';
import { formatInstant, utcInstant } from '../time/zonedTime';
import styles from './NarrativesSection.module.css';

/** Narrative.MaxTitleLength and MaxContentLength (CreateNarrativeValidator, UpdateNarrativeContentValidator). */
export const narrativeLimits = { title: 200, content: 1_000_000 } as const;

export interface NarrativeValues {
  title: string;
  content: string;
}

/** What the validators check without the server: a title, and both within their lengths. */
export function checkNarrative(v: NarrativeValues): Partial<Record<keyof NarrativeValues, string>> {
  const errors: Partial<Record<keyof NarrativeValues, string>> = {};
  if (!v.title.trim()) errors.title = 'Enter a title.';
  else if (v.title.trim().length > narrativeLimits.title)
    errors.title = `Must be ${narrativeLimits.title} characters or fewer.`;
  if (v.content.length > narrativeLimits.content)
    errors.content = `Must be ${narrativeLimits.content.toLocaleString('en-US')} characters or fewer.`;
  return errors;
}

/**
 * Whether two texts of a narrative are the same (its versions may differ without anything having changed). The server
 * stores the title trimmed (Narrative.UpdateContent) and the text as sent, so the titles are compared trimmed.
 */
function sameText(a: NarrativeValues, b: NarrativeValues) {
  return a.title.trim() === b.title.trim() && a.content === b.content;
}

/** A narrative as the server has it: its text, and the kind that is saved with it (post-MVP item 12; '' for none). */
interface StoredNarrative extends NarrativeValues {
  kindId: string;
  /** What the agency's list calls the kind, for one that is no longer offered. */
  kind?: string | null | undefined;
}

const storedNarrative = (n: Narrative): StoredNarrative => ({
  title: n.title,
  content: n.content,
  kindId: n.kindId ?? '',
  kind: n.kind,
});

const sameStored = (a: StoredNarrative, b: StoredNarrative) => sameText(a, b) && a.kindId === b.kindId;

/**
 * A supplement whose review holds its text (roadmap 1.1 PR 6): while it waits for review nobody changes or deletes it
 * (`supplement.review.pending`), and once approved it is fixed (`incident.supplement.approved`). The list's state is
 * a copy, so the server still decides; this only keeps Edit and Delete from a refusal the list already foretells.
 */
export function reviewHoldsText(n: Pick<Narrative, 'isSupplement' | 'supplementReviewStatus'>): boolean {
  return n.isSupplement && (n.supplementReviewStatus === 'Pending' || n.supplementReviewStatus === 'Approved');
}

/** The narrative is no longer there (404): the owner's list is read again, and the editor's "deleted" banner says so. */
class NarrativeGone extends Error {}

/** The fields of a narrative form that can hold an error: its text, and its kind (post-MVP item 12). */
type NarrativeErrors = Partial<Record<keyof NarrativeValues | 'kindId', string>>;

/** A server validation error on its field (`Title`, `Content`, `KindId`); anything else stays a problem message. */
function placeErrors(error: unknown): NarrativeErrors | undefined {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation) return undefined;
  const placed: NarrativeErrors = {};
  for (const [name, messages] of Object.entries(error.problem.errors ?? {})) {
    const key = serverFieldKey(name);
    if (key === 'title' || key === 'content') placed[key] = messages.join(' ');
    // serverFieldKey lower-cases the server's `KindId`.
    else if (key === 'kindid') placed.kindId = messages.join(' ');
  }
  return Object.keys(placed).length ? placed : undefined;
}

/**
 * The owner's narratives in display order (GET /{owner}/{id}/narratives): its query options, as the owner's area
 * builds them with `queryOptions`. `queryFn` is a method so a key-specific fetch fits (methods are checked bivariantly).
 */
export interface NarrativeList {
  queryKey: QueryKey;
  queryFn?(context: QueryFunctionContext): Narrative[] | Promise<Narrative[]>;
}

/** What a record that has narratives gives the section: everything that differs from one owner to another. */
export interface NarrativeOwner {
  list: NarrativeList;
  /**
   * Adds a narrative to the owner (POST /{owner}/{id}/narratives), saved at once. `kindId` is the kind chosen on the
   * form, null for none.
   */
  add: (title: string, content: string, kindId: string | null) => Promise<unknown>;
  /**
   * The value of the kind a new narrative starts as (post-MVP item 12): "Report" on an incident, "Arrest narrative" on an
   * arrest, "Follow-up" for a supplement, while the agency has that item switched on. Left out, none (a citation).
   */
  startKind?: string;
  /** Other queries a narrative change makes stale, such as the incident's readiness list. */
  alsoInvalidates?: readonly QueryKey[];
  /** The owner's write permission with records.write: add and edit. */
  mayWrite: boolean;
  /** The owner's write permission with records.delete: delete. */
  mayDelete: boolean;
  /**
   * Add, edit and delete are offered now: this user is editing the owner (its lock held) and its state lets its
   * narratives change.
   */
  isEditing: boolean;
  /** Typing in a narrative renews the owner's own lock too, so a long narrative does not let it lapse. */
  onActivity: () => void;
  /** What the owner is called in the section's words: "report", "arrest". */
  noun: string;
  /**
   * The owner's own gate on reading its narratives, asked when a fetch is decided (as `unlessDeleted` is): false once
   * the owner is deleted, so its list is not read again. The section's own gate (records.read) applies as well.
   */
  enabled?: () => boolean;
  /**
   * The owner's Modify is on offer and would open its narratives (its state lets this user change it, the button is
   * shown, and it is not being edited now). The empty list then says to press it, and only where `mayWrite` holds too,
   * since Modify would otherwise open no Add. Defaults to true, so the hint follows `mayWrite` alone.
   */
  offersModify?: boolean;
  /**
   * Whether the user may edit this narrative, while they may write at all. Left out, any narrative. The case page
   * allows only one's own, and on a closed report only one's own supplements (IncidentNarrativeRules); the incident's
   * supplements only one's own supplements.
   */
  canEditItem?: (narrative: Narrative) => boolean;
  /** The add form's title and button: "Write supplement" for supplements (the case page, the incident). Left out, "Add a narrative". */
  addLabel?: string;
  /** What the add form's title starts as: "Follow-up supplement" on the case page, "Supplement" on the incident. Left out, empty. */
  defaultTitle?: string;
  /**
   * What the owner shows under a narrative while it is not being edited: the case page's supplement review. `editing`
   * says another narrative's editor is open, so a step that freezes text (Submit) can wait for it. Left out, nothing.
   */
  renderReview?: (narrative: Narrative, editing: boolean) => ReactNode;
  /**
   * The offense codes of the report (NIBRS codes), which offers the agency's narrative templates for them on a new
   * narrative (roadmap 2.4). Left out, no templates are offered; an empty list offers those for every report.
   */
  offenseCodes?: readonly string[];
  /**
   * Told when "Add a narrative" starts or stops holding typed text. A screen that gives the card another owner while it
   * is on screen (the incident: its report narratives in Modify, its supplements outside it) keeps the owner the text
   * was typed under until it is added or discarded, so the text is never filed as the other kind.
   */
  onAddHasText?: (hasText: boolean) => void;
}

/** Text a new narrative may start from, made from what the record already says. */
export interface NarrativeStart {
  /** The button's words. */
  label: string;
  /** The title the narrative gets where none is typed. */
  title: string;
  text: string;
  /** Why the text alone is not saved as a narrative: what the writer has to add to it. */
  alone: string;
}

export interface NarrativesSectionProps {
  owner: NarrativeOwner;
  user: CurrentUser;
  settings: AgencySettings;
  /** The add form's title field id, for a link to it (the incident's readiness list). */
  addTitleId: string;
  /** The section heading's id: the focus goes there after a narrative is deleted. */
  headingId: string;
  /**
   * The add form waits behind a button with this label until it is asked for (the incident's, roadmap 4.13 D4 and D6): an
   * empty form takes no room on a report. A form that holds text is never folded. Left out, the form stands open whenever it may be used.
   */
  foldAddLabel?: string | undefined;
  /** Opens with the add form showing, though it would be folded: its button on another part of the page was pressed. */
  startAdding?: boolean | undefined;
  /** Offered on the record's first narrative while its box is empty (4.13, entry by type, E18, rules 7 and 8). */
  start?: NarrativeStart | undefined;
}

/** What the editor of one narrative needs of its owner. */
export type NarrativeEditorOwner = Pick<NarrativeOwner, 'list' | 'alsoInvalidates' | 'noun' | 'offenseCodes'>;

/** After a narrative changes: the owner's list, and what else the owner says the change makes stale. */
async function refreshAfterChange(queryClient: QueryClient, owner: NarrativeEditorOwner) {
  await queryClient.invalidateQueries({ queryKey: owner.list.queryKey });
  for (const queryKey of owner.alsoInvalidates ?? []) await queryClient.invalidateQueries({ queryKey });
}

export function NarrativesSection({
  owner,
  user,
  settings,
  addTitleId,
  headingId,
  foldAddLabel,
  startAdding = false,
  start,
}: NarrativesSectionProps) {
  const { isEditing, mayWrite, mayDelete, onActivity, noun } = owner;
  // GetNarrativesByOwnerQuery needs records.read; without it the card says so rather than show a refusal.
  const mayRead = hasPermission(user, Permissions.recordsRead);
  // Evaluated when a fetch is decided, so the owner's gate sees the cache as it is then.
  const ownerEnabled = owner.enabled;
  const { data, error } = useQuery({
    ...owner.list,
    enabled: ownerEnabled ? () => mayRead && ownerEnabled() : mayRead,
  });
  const offersModify = mayWrite && (owner.offersModify ?? true);
  // The narrative being edited, as it was when Edit was pressed: the editor stays on screen with the user's text even if
  // a refresh of the list no longer has it (another user deleted it).
  const [editing, setEditing] = useState<Narrative>();
  const editingId = editing?.id;
  // After the editor closes, its row's Edit button takes the focus back.
  const [focusRow, setFocusRow] = useState<string>();
  // Text typed into "Add a narrative": while there is some, the form stays when the owner leaves edit mode (a Save,
  // Release or a lapsed lock), because adding needs the permission, not the owner's lock (the server's narrative guard
  // for every owner type).
  const [addHasText, setAddHasText] = useState(false);
  const tellAddHasText = useEffectEvent((hasText: boolean) => owner.onAddHasText?.(hasText));
  useEffect(() => tellAddHasText(addHasText), [addHasText]);
  // The folded add form (`foldAddLabel`) asked for, by its label: one kind of narrative's form does not open another's. It
  // stays until it is cancelled or nothing can be written any more, and never goes while it holds text.
  const [addOpen, setAddOpen] = useState(startAdding ? foldAddLabel : undefined);
  const [askedToStart, setAskedToStart] = useState(startAdding);
  if (startAdding !== askedToStart) {
    setAskedToStart(startAdding);
    if (startAdding) setAddOpen(foldAddLabel);
  }
  if (addOpen !== undefined && !isEditing && !addHasText) setAddOpen(undefined);
  const foldButton = useRef<HTMLButtonElement>(null);
  const addFolded = foldAddLabel !== undefined && addOpen !== foldAddLabel && !addHasText;
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

  if (!mayRead) return <p className={styles.muted}>Your role cannot read narratives.</p>;
  if (!data)
    return error ? (
      <ProblemMessage error={error} action="Could not load the narratives" />
    ) : (
      <p aria-busy="true" className={styles.muted}>
        Loading the narratives…
      </p>
    );
  // A failed refresh keeps the list it had, and the forms with what was typed in them.
  const gone = editing !== undefined && !data.some((n) => n.id === editing.id);
  const shown = gone ? [...data, editing] : data;

  return (
    <>
      {error && <ProblemMessage error={error} action="Could not refresh the narratives; showing the last list read" />}
      {shown.length === 0 ? (
        <p className={styles.muted}>
          No narratives on this {noun} yet.{!isEditing && offersModify ? ' Press Modify to add one.' : ''}
        </p>
      ) : (
        <ol className={styles.narrativeList} aria-label="Narratives">
          {shown.map((n) =>
            editingId === n.id ? (
              <li key={n.id}>
                <NarrativeEditor
                  narrative={n}
                  gone={gone}
                  owner={owner}
                  timeoutSeconds={settings.narrativeLockTimeoutSeconds}
                  hotkeys={settings.hotkeys}
                  user={user}
                  onActivity={onActivity}
                  onDone={() => {
                    setEditing(undefined);
                    setFocusRow(n.id);
                  }}
                />
              </li>
            ) : (
              <li key={n.id}>
                <NarrativeView
                  narrative={n}
                  written={when(n.createdAtUtc)}
                  updated={n.updatedAtUtc !== n.createdAtUtc ? when(n.updatedAtUtc) : undefined}
                  canEdit={
                    isEditing &&
                    mayWrite &&
                    editingId === undefined &&
                    !reviewHoldsText(n) &&
                    !n.textWithheld &&
                    (owner.canEditItem?.(n) ?? true)
                  }
                  canDelete={isEditing && mayDelete && editingId === undefined && !reviewHoldsText(n)}
                  owner={owner}
                  heldByOther={n.isLocked && n.lockedByUserId !== user.userId}
                  editing={editingId !== undefined}
                  onEdit={() => setEditing(n)}
                  takeFocus={focusRow === n.id}
                  onFocusTaken={() => setFocusRow(undefined)}
                  onDeleted={() => focusAfterDialog(() => document.getElementById(headingId))}
                />
              </li>
            ),
          )}
        </ol>
      )}
      {(isEditing || addHasText) && mayWrite && addFolded && (
        <div className={styles.formActions}>
          <Button
            ref={foldButton}
            onPress={() => {
              setAddOpen(foldAddLabel);
              focusWhenPresent(() => document.getElementById(addTitleId));
            }}
          >
            <Plus aria-hidden="true" />
            {foldAddLabel}
          </Button>
        </div>
      )}
      {(isEditing || addHasText) && mayWrite && !addFolded && (
        <AddNarrative
          // A new form when the owner gives another kind of narrative (the incident's supplements outside Modify, its own
          // narratives in it), so the form starts from that kind's title; typed text keeps its owner (`onAddHasText`).
          key={owner.addLabel ?? ''}
          owner={owner}
          titleId={addTitleId}
          onActivity={onActivity}
          isEditing={isEditing}
          onHasText={setAddHasText}
          hotkeys={settings.hotkeys}
          user={user}
          start={data?.length === 0 ? start : undefined}
          onClose={
            foldAddLabel !== undefined
              ? () => {
                  setAddOpen(undefined);
                  focusWhenPresent(() => foldButton.current);
                }
              : undefined
          }
        />
      )}
    </>
  );
}

function NarrativeView({
  narrative,
  written,
  updated,
  canEdit,
  canDelete,
  heldByOther,
  editing,
  owner,
  onEdit,
  takeFocus,
  onFocusTaken,
  onDeleted,
}: {
  narrative: Narrative;
  written: string;
  updated: string | undefined;
  canEdit: boolean;
  canDelete: boolean;
  /** The list's last word on the narrative's lock, which can be stale (an expired lock stays marked until the sweep). */
  heldByOther: boolean;
  /** A narrative's editor is open in the section. */
  editing: boolean;
  owner: NarrativeOwner;
  onEdit: () => void;
  /** The editor of this narrative just closed: its Edit button (or its heading) takes the focus back. */
  takeFocus: boolean;
  onFocusTaken: () => void;
  onDeleted: () => void;
}) {
  const queryClient = useQueryClient();
  const editRef = useRef<HTMLButtonElement>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (!takeFocus) return;
    (editRef.current ?? headingRef.current)?.focus();
    onFocusTaken();
  }, [takeFocus, onFocusTaken]);
  const [confirming, setConfirming] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const remove = async () => {
    setConfirming(false);
    setProblem(undefined);
    try {
      await deleteNarrative(narrative.id);
      // The row goes with the refresh: the section heading takes the focus rather than the page.
      onDeleted();
      await refreshAfterChange(queryClient, owner);
    } catch (e) {
      setProblem(e);
    }
  };
  const headingId = `narrative-${narrative.id}`;
  return (
    <article aria-labelledby={headingId} className={styles.narrative}>
      <header className={styles.narrativeHeader}>
        <h3 id={headingId} ref={headingRef} tabIndex={-1} className={styles.narrativeTitle}>
          {narrative.title || 'Untitled'}
          {narrative.isSupplement && <span className={styles.tag}>Supplement</span>}
          {/* What the narrative is (post-MVP item 12): after "Supplement", which is about the report, not the text. */}
          {narrative.kind && <span className={styles.tag}>{narrative.kind}</span>}
          {heldByOther && <span className={styles.tag}>Being edited</span>}
        </h3>
        <p className={styles.muted}>{writtenLine(narrative, written, updated)}</p>
        {/* On the title's line (roadmap 4.13, D4): below it there is only the text. */}
        {(canEdit || canDelete) && (
          <div className={styles.narrativeActions}>
            {canEdit && (
              // Not disabled by the list's lock flag: taking the lock decides, and its refusal says who holds it.
              <Button ref={editRef} onPress={onEdit}>
                <Pencil aria-hidden="true" />
                Edit <span className="sr-only">{narrative.title}</span>
              </Button>
            )}
            {canDelete && (
              // The server's delete does not check the narrative's lock, so the screen keeps a writer's text safe here.
              <Button variant="quiet" onPress={() => setConfirming(true)} isDisabled={heldByOther}>
                <Trash2 aria-hidden="true" />
                Delete <span className="sr-only">{narrative.title}</span>
              </Button>
            )}
          </div>
        )}
      </header>
      <p className={styles.narrativeText}>{narrative.content || '(no text)'}</p>
      {/* Roadmap 1.27: the server refuses a change to text it showed with a victim's details replaced. */}
      {narrative.textWithheld && <p className={styles.muted}>{textWithheldHint}</p>}
      {/* For a user who may see the victim's name: the text names one, and editing it offers the correction. */}
      <PseudonymCorrection
        corrected={narrative.contentWithPseudonym}
        editing={false}
        changed={false}
        onApply={() => {}}
      />
      {owner.renderReview?.(narrative, editing)}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not delete the narrative"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <ConfirmDialog
        isOpen={confirming}
        title="Delete this narrative?"
        confirmLabel="Delete narrative"
        onCancel={() => setConfirming(false)}
        onConfirm={() => void remove()}
      >
        “{narrative.title}” is removed from the {owner.noun}. A records administrator can restore it.
      </ConfirmDialog>
    </article>
  );
}

function AddNarrative({
  owner,
  titleId,
  onActivity,
  isEditing,
  onHasText,
  hotkeys,
  user,
  start,
  onClose,
}: {
  start?: NarrativeStart | undefined;
  /** The form can be put away again (it was opened from a button): Cancel is offered, and asks first when text is typed. */
  onClose?: (() => void) | undefined;
  user: CurrentUser;
  owner: NarrativeOwner;
  titleId: string;
  onActivity: () => void;
  /** The owner is in edit mode; when it is not, the form is here only to keep text typed before it left. */
  isEditing: boolean;
  onHasText: (hasText: boolean) => void;
  hotkeys: Hotkeys;
}) {
  const queryClient = useQueryClient();
  const defaultTitle = owner.defaultTitle ?? '';
  const [values, setValues] = useState<NarrativeValues>({ title: defaultTitle, content: '' });
  const [errors, setErrors] = useState<NarrativeErrors>({});
  // The kind (post-MVP item 12). Until the writer chooses, the form starts as the owner's kind (`startKind`) where the
  // agency has that item switched on, and a template that names a kind sets it; a kind the writer chose is never
  // replaced.
  const kinds = useNarrativeKinds(user);
  const [kindChoice, setKindChoice] = useState<string>();
  const [templateKind, setTemplateKind] = useState<string>();
  const kindId = kindChoice ?? (kindIdByValue(kinds, templateKind) || kindIdByValue(kinds, owner.startKind));
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [added, setAdded] = useState<string>();
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  // What "Start from …" put in the box: alone it is no narrative, whatever the record says by the time it is sent.
  const [started, setStarted] = useState<{ text: string; alone: string }>();
  const formRef = useRef<HTMLFormElement>(null);
  const contentRef = useRef<HTMLTextAreaElement>(null);
  // The default title alone is nothing typed.
  const dirty = Boolean(values.content || (values.title && values.title !== defaultTitle));
  useEffect(() => onHasText(dirty), [dirty, onHasText]);

  const set = (field: keyof NarrativeValues) => (value: string) => {
    onActivity();
    setValues((v) => ({ ...v, [field]: value }));
    setErrors((e) => ({ ...e, [field]: undefined }));
    setAdded(undefined);
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const found = checkNarrative(values);
    if (!found.content && started && values.content.trim() === started.text.trim()) found.content = started.alone;
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await owner.add(values.title.trim(), values.content, kindId || null);
      setAdded(values.title.trim());
      setValues({ title: defaultTitle, content: '' });
      setKindChoice(undefined);
      setTemplateKind(undefined);
      await refreshAfterChange(queryClient, owner);
    } catch (e) {
      // The text stays in the box: nothing typed is lost to a refusal.
      const placed = placeErrors(e);
      if (placed) setErrors(placed);
      else setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  return (
    // Not inside the owner's form: a narrative is saved by itself (the section's Add), not with the owner's Save.
    <form
      ref={formRef}
      onSubmit={(e) => void submit(e)}
      noValidate
      aria-label={owner.addLabel ?? 'Add a narrative'}
      className={styles.narrativeForm}
    >
      <h3 className={styles.subTitle}>{owner.addLabel ?? 'Add a narrative'}</h3>
      <LeaveGuard dirty={dirty} />
      {added && (
        <StatusMessage kind="success" dismissible onDismiss={() => setAdded(undefined)}>
          Narrative “{added}” added.
        </StatusMessage>
      )}
      {!isEditing && (
        <StatusMessage kind="info">
          The {owner.noun} left edit mode; your narrative is still here. Add it, or discard it.
        </StatusMessage>
      )}
      <NarrativeTemplatePicker
        user={user}
        offenseCodes={owner.offenseCodes}
        contentRef={contentRef}
        content={values.content}
        onInsert={(content, caret, kind) => {
          set('content')(content);
          // A template that names a kind the agency offers gives the form that kind where it has none or still has the
          // one it started as; a kind the writer chose stays. While the list is still on its way the kind is kept until it is here.
          if (!kindChoice && kind && (!kinds || kindIdByValue(kinds, kind))) {
            setTemplateKind(kind);
            setKindChoice(undefined);
          }
          // After React has put the text in the box, the cursor goes to the end of what was inserted.
          requestAnimationFrame(() => {
            contentRef.current?.focus();
            contentRef.current?.setSelectionRange(caret, caret);
          });
        }}
      />
      {start && !values.content && (
        <div className={styles.formActions}>
          <Button
            onPress={() => {
              set('content')(start.text);
              if (!values.title.trim()) set('title')(start.title);
              setStarted({ text: start.text, alone: start.alone });
              // After React has put the text in the box, the cursor stands after it, where the writer goes on.
              requestAnimationFrame(() => {
                contentRef.current?.focus();
                contentRef.current?.setSelectionRange(start.text.length, start.text.length);
              });
            }}
          >
            {start.label}
          </Button>
        </div>
      )}
      {started && values.content.trim() === started.text.trim() && (
        <p className={styles.muted}>Started from what is on the report. {started.alone}</p>
      )}
      <NarrativeFields
        idPrefix="new-narrative"
        contentRef={contentRef}
        titleId={titleId}
        values={values}
        errors={errors}
        set={set}
        kinds={kinds}
        kindId={kindId}
        setKind={(id) => {
          onActivity();
          setKindChoice(id);
          setErrors((e) => ({ ...e, kindId: undefined }));
        }}
        hotkeys={hotkeys}
        onSaveKey={() => formRef.current?.requestSubmit()}
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not add the narrative" onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={busy}>
          <Plus aria-hidden="true" />
          {busy ? 'Adding…' : (owner.addLabel ?? 'Add narrative')}
        </Button>
        {!isEditing && (
          <Button variant="quiet" onPress={() => setConfirmDiscard(true)} isDisabled={busy}>
            <X aria-hidden="true" />
            Discard
          </Button>
        )}
        {isEditing && onClose && (
          <Button variant="quiet" onPress={() => (dirty ? setConfirmDiscard(true) : onClose())} isDisabled={busy}>
            <X aria-hidden="true" />
            Cancel
          </Button>
        )}
      </div>
      <ConfirmDialog
        isOpen={confirmDiscard}
        title="Discard this narrative?"
        confirmLabel="Discard"
        onCancel={() => setConfirmDiscard(false)}
        onConfirm={() => {
          setConfirmDiscard(false);
          setValues({ title: defaultTitle, content: '' });
          setKindChoice(undefined);
          setTemplateKind(undefined);
          if (isEditing) onClose?.();
        }}
      >
        The narrative you typed is not saved and is lost.
      </ConfirmDialog>
    </form>
  );
}

/**
 * Edits one narrative under its own lock. The section above opens it from a narrative's Edit; an arrest's affidavit
 * (features/arrests/AffidavitSection.tsx) opens it for the statement alone (`textLabel`).
 */
export function NarrativeEditor({
  narrative,
  gone,
  owner,
  timeoutSeconds,
  hotkeys,
  user,
  onActivity,
  onDone,
  textLabel,
}: {
  /**
   * Only the text is asked, under this label: a document whose title and kind are not the writer's (an affidavit's
   * statement). The owner's templates are then offered here, since no Add form comes before it.
   */
  textLabel?: string | undefined;
  narrative: Narrative;
  /** The list no longer has this narrative (deleted meanwhile): the text stays, to be copied. */
  gone: boolean;
  owner: NarrativeEditorOwner;
  timeoutSeconds: number;
  hotkeys: Hotkeys;
  user: CurrentUser;
  onActivity: () => void;
  onDone: () => void;
}) {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: owner.list.queryKey });
  const lock = useRecordLock(`narrative:${narrative.id}`, timeoutSeconds, narrativeLockRoutes(narrative.id), refresh);
  const [values, setValues] = useState<NarrativeValues>({ title: narrative.title, content: narrative.content });
  const [saved, setSaved] = useState<StoredNarrative>(() => storedNarrative(narrative));
  const [errors, setErrors] = useState<NarrativeErrors>({});
  // The kind (post-MVP item 12), beside the text and saved with it: sent only when it was changed here, so a save of the
  // text never undoes a kind somebody else gave the narrative meanwhile. `storedKind` is the one the narrative has, kept as
  // a choice though it was switched off since. `kindNow` is what the form shows, for the reads that answer later.
  const kinds = useNarrativeKinds(user);
  const [kindId, setKindId] = useState(narrative.kindId ?? '');
  const kindNow = useRef(kindId);
  const showKind = (id: string) => {
    kindNow.current = id;
    setKindId(id);
  };
  const [storedKind, setStoredKind] = useState({ id: narrative.kindId ?? '', label: narrative.kind });
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [keptMessage, setKeptMessage] = useState(false);
  // A save refused as stale whose narrative, read again, still has the text the typing began from: said, and saved again
  // by the user, with the text kept.
  // `kind`: somebody gave it another kind meanwhile, which the form took over, since the user had not chosen one.
  const [notYetSaved, setNotYetSaved] = useState<'text' | 'kind'>();
  // The narrative's own read answered 404: deleted meanwhile, said here even before the owner's list shows it gone.
  const [deletedHere, setDeletedHere] = useState(false);
  // Roadmap 1.27: for a user who may see a victim's name, the server's correction of the text the editor began from (the
  // victim's details replaced by the pseudonym), and that text, so it is offered only while the text is unchanged.
  const [correction, setCorrection] = useState<{ corrected: NarrativeValues; from: NarrativeValues }>();
  const dirty = values.title !== saved.title || values.content !== saved.content || kindId !== saved.kindId;
  // Whether the user has typed here: until then a fresh read may replace what the editor shows.
  const typed = useRef(false);
  // A version someone saved since this editor's text began (another user while this one's lock had lapsed, or this
  // user in another tab), found when the lock was taken again or when a save was refused as stale: pointed out,
  // because a save replaces the whole text.
  const [newer, setNewer] = useState<StoredNarrative & { version: string | undefined }>();
  // The version the editor's text began from (#278), sent with each save: a save over a version someone else saved
  // meanwhile is refused with `concurrency` rather than replacing their text. The list's version stands only until the
  // narrative's own read answers (`begin`): the list may have been read before someone saved, or from a copy of the
  // narrative that had not yet caught up with its last save, which hands out a version that matches nothing.
  const baseVersion = useRef(narrative.version);
  // The text and the kind the editor's base version goes with: what a newer read is compared with. Two reads of the same text can
  // carry different versions (a copy not yet caught up gets a new one on every read), so a version that differs is
  // never by itself taken for someone else's save.
  const baseText = useRef<StoredNarrative>(storedNarrative(narrative));
  // The texts this editor's own saves replaced: a read that shows one of them is a copy of the narrative that has not
  // caught up with this editor's last save, not someone else's newer one.
  const replacedByOwnSaves = useRef<StoredNarrative[]>([]);
  // The version of the last such read: a copy not caught up gets a new one on every read, so the same one read twice is
  // the narrative as it stands, given back by somebody else to what this editor had replaced.
  const lastBehind = useRef<string>(undefined);
  /**
   * What a read of the narrative is, against the text on screen began from: `same` (that text and kind: nobody's change
   * to keep), `behind` (what this editor's own save replaced: a copy not yet caught up), `kind` (that text under another
   * kind, and the user chose none here: theirs is taken over, and what was typed stays), or `newer` (someone else's).
   */
  // The newer version on offer, for the reads that answer after it was set (the state an async step began with may be
  // older).
  const newerOnOffer = useRef(newer);
  useEffect(() => {
    newerOnOffer.current = newer;
  }, [newer]);
  const compareRead = (read: StoredNarrative, version: string | undefined): 'same' | 'kind' | 'behind' | 'newer' => {
    if (sameStored(read, baseText.current)) return 'same';
    if (replacedByOwnSaves.current.some((t) => sameStored(read, t))) {
      const settled = version !== undefined && version === lastBehind.current;
      lastBehind.current = version;
      if (!settled) return 'behind';
    }
    return sameText(read, baseText.current) && kindNow.current === baseText.current.kindId ? 'kind' : 'newer';
  };
  /** The version of a read whose text is the one the typing began from, and its kind where that is another. */
  const takeVersion = (fresh: Narrative) => {
    baseVersion.current = fresh.version;
    const { kindId: theirs, kind } = storedNarrative(fresh);
    if (theirs === baseText.current.kindId) return;
    baseText.current = { ...baseText.current, kindId: theirs, kind };
    showKind(theirs);
    setStoredKind({ id: theirs, label: kind });
    setSaved((v) => ({ ...v, kindId: theirs, kind }));
  };
  const messageId = (which: 'newer' | 'not-saved' | 'gone') => `narrative-${narrative.id}-${which}`;
  const firstFieldId = `narrative-${narrative.id}-${textLabel ? 'content' : 'title'}`;
  useEffect(() => {
    document.getElementById(firstFieldId)?.focus();
  }, [firstFieldId]);
  const contentRef = useRef<HTMLTextAreaElement>(null);

  // Take the narrative's lock, then read the narrative again: the list may predate another user's save, and saving
  // that older text would undo it (as NarrativesSection.BeginEditAsync reloads on the classic page). The refusal
  // (another writer) is shown, and the text stays.
  // The newest version, read once the lock is this editor's: the narrative's own read, whose version is settled
  // against the narrative itself (readNarrative), not the owner's list.
  const readNewest = async () => {
    try {
      return await readNarrative(narrative.id);
    } catch (e) {
      if (!(e instanceof ApiProblem && e.code === ProblemCodes.notFound)) throw e;
      // Deleted meanwhile: the list is read again, which shows it gone (the editor's "no longer on the" banner).
      refresh();
      throw new NarrativeGone('This narrative was deleted. Cancel to return to the list.');
    }
  };
  /** The form shows this text and this kind, and saves over this version. */
  const startFromStored = (latest: StoredNarrative, version: string | undefined) => {
    setValues({ title: latest.title, content: latest.content });
    showKind(latest.kindId);
    setStoredKind({ id: latest.kindId, label: latest.kind });
    setSaved(latest);
    baseVersion.current = version;
    baseText.current = latest;
    replacedByOwnSaves.current = [];
  };
  /** Starts the editor's text, and the version it goes with, from a read. */
  const startFrom = (fresh: Narrative) => {
    const latest = storedNarrative(fresh);
    setCorrection(
      fresh.titleWithPseudonym != null || fresh.contentWithPseudonym != null
        ? {
            corrected: {
              title: fresh.titleWithPseudonym ?? fresh.title,
              content: fresh.contentWithPseudonym ?? fresh.content,
            },
            from: latest,
          }
        : undefined,
    );
    startFromStored(latest, fresh.version);
    setNotYetSaved(undefined);
  };
  // After a take-over, the text starts from the newest version: the previous holder may have saved just before.
  const startFromNewest = async () => {
    // The take-over went through, but without the newest version there is nothing safe to edit: the hook lets the lock
    // go again, and the dialog says so (not that the take-over was refused).
    const fresh = await readNewest().catch(() => {
      throw new NewestReadNotSeen();
    });
    typed.current = false;
    startFrom(fresh);
    setNewer(undefined);
  };
  // Take-over (#265), offered as the server's refusal allows it (`canTakeOver`, from the agency's LockTakeoverRoles),
  // and only from a refused Edit, before anything was typed: the take-over then edits from the newest version.
  const [takeOverFrom, setTakeOverFrom] = useState<LockHolder>();
  const lockMessageRef = useRef<HTMLDivElement>(null);

  const begin = async () => {
    if (!(await lock.startEditing())) return;
    try {
      const fresh = await readNewest();
      const latest = storedNarrative(fresh);
      const read = compareRead(latest, fresh.version);
      if (!typed.current) {
        startFrom(fresh);
      } else if (read === 'newer') {
        // Someone saved other text, or another kind than the one chosen here, since the text on screen began: it stays,
        // and the save would be refused until the user starts from the newest one.
        setNewer({ ...latest, version: fresh.version });
        setSaved(latest);
        setNotYetSaved(undefined);
      } else if (read !== 'behind' && !newerOnOffer.current) {
        // The same text the typing began from: nobody's change to keep. The version is the narrative's own read's,
        // which the list's may not have been. Not while a newer version is on offer: this read is then a copy not
        // caught up, and the offer stands.
        takeVersion(fresh);
      }
      // `behind`: a copy from before this editor's own last save, whose version matches nothing; the editor keeps the
      // version its save answered with.
      // The owner's list too, as the editor's opening always read it: it shows a narrative deleted meanwhile.
      refresh();
    } catch (e) {
      // Deleted meanwhile: the banner says so, not a failed request.
      if (e instanceof NarrativeGone) setDeletedHere(true);
      else setProblem(e);
    }
  };
  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- state changes only once the lock request answers
    void begin();
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once, when the editor opens
  }, []);

  const set = (field: keyof NarrativeValues) => (value: string) => {
    typed.current = true;
    lock.noteActivity();
    onActivity();
    setValues((v) => ({ ...v, [field]: value }));
    setErrors((e) => ({ ...e, [field]: undefined }));
    setKeptMessage(false);
  };

  const save = async (keepEditing: boolean) => {
    if (busy) return;
    const found = checkNarrative(values);
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setProblem(undefined);
    setNotYetSaved(undefined);
    setKeptMessage(false);
    try {
      const updated = await saveNarrative(narrative.id, {
        title: values.title.trim(),
        content: values.content,
        expectedVersion: baseVersion.current,
        kindId: kindId || null,
        changeKind: kindId !== baseText.current.kindId,
      });
      if (updated && typeof updated === 'object' && 'version' in updated) baseVersion.current = updated.version;
      // As the server stores it: the title trimmed. The text it replaced is this editor's own, not someone's newer one.
      const before = baseText.current;
      const kind = kindId === before.kindId ? before.kind : kinds?.find((k) => k.id === kindId)?.label;
      const now = { title: values.title.trim(), content: values.content, kindId, kind };
      if (!sameStored(before, now)) replacedByOwnSaves.current = [...replacedByOwnSaves.current, before].slice(-10);
      baseText.current = now;
      setSaved({ ...values, kindId, kind });
      // One that is switched off and was replaced is not a choice any more.
      setStoredKind({ id: kindId, label: kind });
      setNewer(undefined);
      // The correction was made from the text this save replaced.
      setCorrection(undefined);
      // The owner's list, and what it says an edit makes stale (the incident's readiness counts narratives with text).
      await refreshAfterChange(queryClient, owner);
      if (keepEditing) {
        setKeptMessage(true);
      } else {
        await lock.stopEditing().catch(() => undefined);
        onDone();
      }
    } catch (e) {
      const placed = placeErrors(e);
      if (placed) setErrors(placed);
      else if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) await showRefusedAsStale(e);
      else setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  // A save refused as stale (409 `concurrency`): someone saved since the text on screen began, or the version it
  // began with came from a copy of the narrative that had not caught up with its last save. The narrative is read
  // again and offered as "Show the newest version"; the text on screen stays until the user takes it. Without that
  // read the refusal is shown as it came.
  const showRefusedAsStale = async (refusal: unknown) => {
    let fresh: Narrative;
    try {
      fresh = await readNewest();
    } catch (e) {
      // Deleted meanwhile: said, and focused (Save was pressed). Otherwise the refusal is shown as it came.
      if (e instanceof NarrativeGone) {
        setDeletedHere(true);
        focusWhenPresent(() => document.getElementById(messageId('gone')));
      } else setProblem(refusal);
      return;
    }
    // The owner's list too, which may show the narrative as it is now.
    refresh();
    const latest = storedNarrative(fresh);
    const read = compareRead(latest, fresh.version);
    if (read !== 'newer' && newerOnOffer.current) {
      // A newer version is already on offer and this read is older than it (a copy not caught up): the offer stands,
      // with its version, and says again why the save was refused.
      focusWhenPresent(() => document.getElementById(messageId('newer')));
      return;
    }
    if (read !== 'newer') {
      // The version moved on but the text read back is the one the typing began from (a save of the same text, or a
      // read taken before the narrative's copy caught up with its last save), or one this editor's own save replaced
      // (a copy not caught up with that save). Nothing newer to show: the typed text stays and is saved again, with
      // the version just read where the text is the same (with its own save's otherwise). Never "Show the newest
      // version", which would throw the typed text away for older text, or for another kind alone.
      if (read !== 'behind') takeVersion(fresh);
      setNotYetSaved(read === 'kind' ? 'kind' : 'text');
      focusWhenPresent(() => document.getElementById(messageId('not-saved')));
      return;
    }
    setNotYetSaved(undefined);
    setNewer({ ...latest, version: fresh.version });
    setSaved(latest);
    focusWhenPresent(() => document.getElementById(messageId('newer')));
  };

  const cancel = async () => {
    setConfirmCancel(false);
    // Release only a lock this editor holds: in any other mode the lock is not ours (lapsed, taken over, refused), and
    // a release could clear another user's lock for a role allowed to override locks.
    if (lock.mode === 'editing') await lock.stopEditing().catch(() => undefined);
    else lock.markReleased();
    onDone();
  };

  const editing = lock.mode === 'editing';
  const takeOver = lock.takeOver;
  const lostLock = lock.mode === 'lapsed' || lock.mode === 'lost' || (lock.mode === 'view' && lock.problem);
  const offerFrom =
    lock.takeOver && lock.mode === 'view' && !dirty && lock.problem?.problem.canTakeOver === true
      ? (lock.problem.problem.lockedBy ?? undefined)
      : undefined;
  return (
    <>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          // A dialog's form (the take-over) submits through the React tree too: only this form's own submit saves.
          if (e.target === e.currentTarget) void save(false);
        }}
        noValidate
        aria-label={`Edit the narrative ${narrative.title}`}
        className={styles.narrativeForm}
      >
        <h3 className={styles.subTitle}>
          {textLabel ? `${narrative.title}: ${textLabel.toLowerCase()}` : `Edit “${narrative.title || 'Untitled'}”`}
        </h3>
        <LeaveGuard dirty={dirty} />
        {lock.mode === 'acquiring' && <p aria-busy="true">Taking the narrative's lock…</p>}
        {(gone || deletedHere) && (
          <div id={messageId('gone')} tabIndex={-1} className={styles.anchorTarget}>
            <StatusMessage kind="warning" title={`This narrative is no longer on the ${owner.noun}`}>
              Someone deleted it while you were editing. Copy anything you need from the text below, then Cancel.
            </StatusMessage>
          </div>
        )}
        {newer && (
          // Focusable: a refused save moves the focus here, since Save was pressed and the text stays as it was.
          <div id={messageId('newer')} tabIndex={-1} className={styles.anchorTarget}>
            <StatusMessage
              kind="warning"
              title="Someone saved this narrative meanwhile"
              actions={
                <Button
                  onPress={() => {
                    typed.current = false;
                    const { version, ...latest } = newer;
                    startFromStored(latest, version);
                    setNewer(undefined);
                    setKeptMessage(false);
                  }}
                >
                  Show the newest version
                </Button>
              }
            >
              It was saved after your text began (by another user while your lock had lapsed, or by you somewhere else),
              so saving your text is refused. Copy anything of yours you need, then show the newest version and work
              from it.
            </StatusMessage>
          </div>
        )}
        {lostLock && (
          // Focusable, so a refused take-over can put the focus on the message that says why.
          <div ref={lockMessageRef} tabIndex={-1} className={styles.anchorTarget}>
            <StatusMessage
              kind="warning"
              title="You are not holding this narrative's lock"
              // After a take-over, editing again starts only from the newest version: Cancel, then Edit.
              actions={
                lock.takenOver ? undefined : (
                  <>
                    <Button onPress={() => void begin()}>Try to edit again</Button>
                    {offerFrom && <Button onPress={() => setTakeOverFrom(offerFrom)}>Take over the lock</Button>}
                  </>
                )
              }
            >
              {lock.problem?.problem.detail ??
                'The lock lapsed or another user holds it. Your text is still here; save it once you hold the lock again.'}
            </StatusMessage>
          </div>
        )}
        {editing && lock.expiring && (
          <StatusMessage kind="warning" actions={<Button onPress={() => void lock.keepEditing()}>Keep editing</Button>}>
            The narrative's lock lapses in {lock.secondsLeft} seconds without input.
          </StatusMessage>
        )}
        {keptMessage && (
          <StatusMessage kind="success" dismissible onDismiss={() => setKeptMessage(false)}>
            Saved. You are still editing.
          </StatusMessage>
        )}
        {editing && (
          <PseudonymCorrection
            corrected={correction?.corrected.content}
            editing
            changed={correction === undefined || !sameText(values, correction.from)}
            onApply={() => {
              if (!correction) return;
              // As typing it would: the lock is kept, and the save sends it as the user's own text.
              typed.current = true;
              lock.noteActivity();
              onActivity();
              setValues(correction.corrected);
              setErrors({});
              setKeptMessage(false);
            }}
          />
        )}
        {textLabel && editing && (
          <NarrativeTemplatePicker
            user={user}
            offenseCodes={owner.offenseCodes}
            contentRef={contentRef}
            content={values.content}
            onInsert={(content, caret) => {
              set('content')(content);
              requestAnimationFrame(() => {
                contentRef.current?.focus();
                contentRef.current?.setSelectionRange(caret, caret);
              });
            }}
          />
        )}
        <NarrativeFields
          idPrefix={`narrative-${narrative.id}`}
          textLabel={textLabel}
          contentRef={contentRef}
          values={values}
          errors={errors}
          set={set}
          kinds={kinds}
          kindId={kindId}
          storedKind={storedKind}
          setKind={(id) => {
            typed.current = true;
            lock.noteActivity();
            onActivity();
            showKind(id);
            setErrors((e) => ({ ...e, kindId: undefined }));
            setKeptMessage(false);
          }}
          isReadOnly={!editing}
          hotkeys={hotkeys}
          onSaveKey={() => editing && void save(true)}
        />
        {problem !== undefined && (
          <ProblemMessage
            error={problem}
            action="Could not save the narrative"
            onDismiss={() => setProblem(undefined)}
          />
        )}
        {notYetSaved && (
          <div id={messageId('not-saved')} tabIndex={-1} className={styles.anchorTarget}>
            <StatusMessage
              kind="warning"
              title="Your text is not saved yet"
              dismissible
              onDismiss={() => {
                setNotYetSaved(undefined);
                // The message had the focus: it goes back to the text, which is still to be saved.
                focusWhenPresent(() => document.getElementById(`narrative-${narrative.id}-content`));
              }}
            >
              {notYetSaved === 'kind'
                ? 'Someone gave this narrative another kind after your text began, and the form now shows it. The text itself is the one yours began from. Your text is still here: save it again.'
                : "The save was refused because the narrative's version moved on, but the narrative read back still has the text yours began from, so there is no newer text to show. The server may not have finished recording its last save. Your text is still here: save it again, and if it is refused again, wait a moment first."}
            </StatusMessage>
          </div>
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isDisabled={!editing || busy}>
            <Save aria-hidden="true" />
            Save
          </Button>
          <Button onPress={() => void save(true)} isDisabled={!editing || busy}>
            Save and keep editing
          </Button>
          {/* Not while the lock is being taken: a release sent before the acquire lands would leave the lock held. */}
          <Button
            variant="quiet"
            onPress={() => (dirty ? setConfirmCancel(true) : void cancel())}
            isDisabled={busy || lock.mode === 'acquiring'}
          >
            <X aria-hidden="true" />
            Cancel
          </Button>
        </div>
        <ConfirmDialog
          isOpen={confirmCancel}
          title="Discard your changes to this narrative?"
          confirmLabel="Discard"
          onCancel={() => setConfirmCancel(false)}
          onConfirm={() => void cancel()}
        >
          The text you changed since the last save is lost.
        </ConfirmDialog>
      </form>
      {takeOver && (
        <TakeOverDialog
          holder={takeOverFrom}
          onCancel={() => setTakeOverFrom(undefined)}
          onConfirm={(reason, holderId) => takeOver(reason, holderId, startFromNewest)}
          onDone={() => {
            setTakeOverFrom(undefined);
            focusAfterDialog(() => document.getElementById(firstFieldId));
          }}
          onRefused={() => {
            // The offer goes with the refusal: the focus goes to the message that says why, as in LockBanner.
            setTakeOverFrom(undefined);
            focusAfterDialog(() => lockMessageRef.current);
          }}
        />
      )}
    </>
  );
}

function NarrativeFields({
  idPrefix,
  titleId,
  values,
  errors,
  set,
  isReadOnly,
  hotkeys,
  onSaveKey,
  contentRef,
  kinds,
  kindId,
  storedKind,
  setKind,
  textLabel,
}: {
  /** Only the text is asked, under this label: neither a title nor a kind (NarrativeEditor). */
  textLabel?: string | undefined;
  /** The agency's kinds; undefined where the reader may not read picklists or the read failed: no kind is asked for then, and the one it has is shown. */
  kinds: readonly NarrativeKindItem[] | undefined;
  kindId: string;
  storedKind?: { id: string; label: string | null | undefined };
  setKind: (id: string) => void;
  hotkeys: Hotkeys;
  /** What the Save hotkey does in any of the fields. */
  onSaveKey: () => void;
  /** The narrative box, for a template's insertion at its cursor. */
  contentRef?: Ref<HTMLTextAreaElement>;
  idPrefix: string;
  titleId?: string;
  values: NarrativeValues;
  errors: NarrativeErrors;
  set: (field: keyof NarrativeValues) => (value: string) => void;
  isReadOnly?: boolean;
}) {
  const onKey: NonNullable<TextFieldProps['onKeyDown']> = (e) => keepHotkeys(e, hotkeys, onSaveKey);
  return (
    <>
      {!textLabel && (
        <TextField
          id={titleId ?? `${idPrefix}-title`}
          label="Title"
          isRequired
          value={values.title}
          onChange={set('title')}
          error={errors.title}
          maxLength={narrativeLimits.title}
          isReadOnly={isReadOnly}
          onKeyDown={onKey}
        />
      )}
      {/* Offered where the list was read, or the narrative has a kind to show; a refusal of the kind is always said. */}
      {!textLabel && (kinds !== undefined || storedKind?.id || errors.kindId) && (
        <NarrativeKindField
          id={`${idPrefix}-kind`}
          items={kinds}
          value={kindId}
          onChange={setKind}
          stored={storedKind}
          isReadOnly={isReadOnly || kinds === undefined}
          error={errors.kindId}
          hotkeys={hotkeys}
          onSaveKey={onSaveKey}
        />
      )}
      <TextField
        id={`${idPrefix}-content`}
        label={textLabel ?? 'Narrative'}
        inputRef={contentRef as TextFieldProps['inputRef']}
        multiline
        rows={12}
        value={values.content}
        onChange={set('content')}
        error={errors.content}
        description={`${values.content.length.toLocaleString('en-US')} characters`}
        isReadOnly={isReadOnly}
        onKeyDown={onKey}
      />
    </>
  );
}

/** Leaving the screen (a link in the app, closing the tab) with unsaved narrative text asks first. */
function LeaveGuard({ dirty }: { dirty: boolean }) {
  const blocker = useUnsavedGuard(dirty);
  return (
    <ConfirmDialog
      isOpen={blocker.status === 'blocked'}
      title="Leave without saving the narrative?"
      confirmLabel="Leave"
      onCancel={() => blocker.reset?.()}
      onConfirm={() => blocker.proceed?.()}
    >
      The narrative text you have not saved is lost.
    </ConfirmDialog>
  );
}

type Hotkeys = AgencySettings['hotkeys'];

/**
 * The owner's hotkeys stop at a narrative form: Save there saves the narrative (`save`), and Release does nothing,
 * so a key pressed while writing never saves or releases the record around it.
 */
function keepHotkeys(
  event: Parameters<NonNullable<TextFieldProps['onKeyDown']>>[0],
  hotkeys: Hotkeys,
  save: () => void,
) {
  if (matchesBinding(event, hotkeys.save)) {
    event.preventDefault();
    save();
  } else if (!(matchesBinding(event, hotkeys.release) || matchesBinding(event, hotkeys.new))) {
    // Any other key goes on as usual; the owner's Release and New stop here (React Aria stops the event by default).
    event.continuePropagation();
  }
}

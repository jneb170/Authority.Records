// The report's narratives (NarrativesSection on the Blazor page), over /api/v1/incidents/{id}/narratives and
// /api/v1/narratives/{id}. A narrative is added at once, as the page does, and edited under its own lock
// (narrativeLockTimeoutSeconds), so two people can write different narratives of one report. Supplements are the
// case page's: shown here, never edited or deleted. Who may write is the server's (IncidentNarrativeGuard): the
// screen offers add and edit for incident.write with records.write, delete for incident.write with records.delete,
// and shows any refusal as the server words it. Lost text is the worst failure (rms-data-entry): on any refusal or a
// lapsed lock the text stays in the box, a narrative being added stays on screen when the report leaves edit mode, and
// leaving with unsaved text asks first. Nothing goes to browser storage.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useBlocker } from '@tanstack/react-router';
import { Pencil, Plus, Save, Trash2, X } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { useRecordLock } from '../../locks/useRecordLock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  addNarrative,
  deleteNarrative,
  incidentKeys,
  narrativeKeys,
  narrativeLockRoutes,
  narrativesQuery,
  saveNarrative,
  type Narrative,
} from './api';
import styles from './incidents.module.css';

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

/** A server validation error on its field (`Title`, `Content`); anything else stays a problem message. */
function placeErrors(error: unknown): Partial<Record<keyof NarrativeValues, string>> | undefined {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation) return undefined;
  const placed: Partial<Record<keyof NarrativeValues, string>> = {};
  for (const [name, messages] of Object.entries(error.problem.errors ?? {})) {
    const key = serverFieldKey(name);
    if (key === 'title' || key === 'content') placed[key] = messages.join(' ');
  }
  return Object.keys(placed).length ? placed : undefined;
}

export interface NarrativesSectionProps {
  incidentId: string;
  user: CurrentUser;
  settings: AgencySettings;
  /** The report is being edited by this user (incident lock held) and its narratives can change. */
  isEditing: boolean;
  /** Typing here renews the incident's lock too, so a long narrative does not let the report's lock lapse. */
  onActivity: () => void;
  /** The add form's title field id, for the readiness list's link. */
  addTitleId: string;
}

export function NarrativesSection({
  incidentId,
  user,
  settings,
  isEditing,
  onActivity,
  addTitleId,
}: NarrativesSectionProps) {
  // GetNarrativesByOwnerQuery needs records.read; without it the card says so rather than show a refusal.
  const mayRead = hasPermission(user, Permissions.recordsRead);
  const { data, error } = useQuery({ ...narrativesQuery(incidentId), enabled: mayRead });
  const mayWrite = hasPermission(user, Permissions.incidentWrite) && hasPermission(user, Permissions.recordsWrite);
  const mayDelete = hasPermission(user, Permissions.incidentWrite) && hasPermission(user, Permissions.recordsDelete);
  const [editingId, setEditingId] = useState<string>();
  // Text typed into "Add a narrative": while there is some, the form stays when the report leaves edit mode (a Save,
  // Release or a lapsed lock), because adding needs the permission, not the report's lock (IncidentNarrativeGuard).
  const [addHasText, setAddHasText] = useState(false);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

  if (!mayRead) return <p className={styles.muted}>Your role cannot read narratives.</p>;
  if (error) return <ProblemMessage error={error} action="Could not load the narratives" />;
  if (!data)
    return (
      <p aria-busy="true" className={styles.muted}>
        Loading the narratives…
      </p>
    );

  return (
    <>
      {data.length === 0 ? (
        <p className={styles.muted}>
          No narratives on this report yet.{!isEditing && mayWrite ? ' Press Modify to add one.' : ''}
        </p>
      ) : (
        <ol className={styles.narrativeList} aria-label="Narratives">
          {data.map((n) =>
            editingId === n.id ? (
              <li key={n.id}>
                <NarrativeEditor
                  narrative={n}
                  incidentId={incidentId}
                  timeoutSeconds={settings.narrativeLockTimeoutSeconds}
                  onActivity={onActivity}
                  onDone={() => setEditingId(undefined)}
                />
              </li>
            ) : (
              <li key={n.id}>
                <NarrativeView
                  narrative={n}
                  written={when(n.createdAtUtc)}
                  updated={n.updatedAtUtc !== n.createdAtUtc ? when(n.updatedAtUtc) : undefined}
                  canEdit={isEditing && mayWrite && !n.isSupplement && editingId === undefined}
                  canDelete={isEditing && mayDelete && !n.isSupplement && editingId === undefined}
                  incidentId={incidentId}
                  heldByOther={n.isLocked && n.lockedByUserId !== user.userId}
                  onEdit={() => setEditingId(n.id)}
                />
              </li>
            ),
          )}
        </ol>
      )}
      {(isEditing || addHasText) && mayWrite && (
        <AddNarrative
          incidentId={incidentId}
          titleId={addTitleId}
          onActivity={onActivity}
          isEditing={isEditing}
          onHasText={setAddHasText}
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
  incidentId,
  onEdit,
}: {
  narrative: Narrative;
  written: string;
  updated: string | undefined;
  canEdit: boolean;
  canDelete: boolean;
  /** The list's last word on the narrative's lock, which can be stale (an expired lock stays marked until the sweep). */
  heldByOther: boolean;
  incidentId: string;
  onEdit: () => void;
}) {
  const queryClient = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const remove = async () => {
    setConfirming(false);
    setProblem(undefined);
    try {
      await deleteNarrative(narrative.id);
      await queryClient.invalidateQueries({ queryKey: narrativeKeys.list(incidentId) });
      await queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(incidentId) });
    } catch (e) {
      setProblem(e);
    }
  };
  const headingId = `narrative-${narrative.id}`;
  return (
    <article aria-labelledby={headingId} className={styles.narrative}>
      <header className={styles.narrativeHeader}>
        <h3 id={headingId} className={styles.narrativeTitle}>
          {narrative.title || 'Untitled'}
          {narrative.isSupplement && <span className={styles.tag}>Supplement</span>}
          {heldByOther && <span className={styles.tag}>Being edited</span>}
        </h3>
        <p className={styles.muted}>
          Written {written}
          {updated ? ` · changed ${updated}` : ''}
        </p>
      </header>
      <p className={styles.narrativeText}>{narrative.content || '(no text)'}</p>
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not delete the narrative"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {(canEdit || canDelete) && (
        <div className={styles.formActions}>
          {canEdit && (
            // Not disabled by the list's lock flag: taking the lock decides, and its refusal says who holds it.
            <Button onPress={onEdit}>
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
      <ConfirmDialog
        isOpen={confirming}
        title="Delete this narrative?"
        confirmLabel="Delete narrative"
        onCancel={() => setConfirming(false)}
        onConfirm={() => void remove()}
      >
        “{narrative.title}” is removed from the report. A records administrator can restore it.
      </ConfirmDialog>
    </article>
  );
}

function AddNarrative({
  incidentId,
  titleId,
  onActivity,
  isEditing,
  onHasText,
}: {
  incidentId: string;
  titleId: string;
  onActivity: () => void;
  /** The report is in edit mode; when it is not, the form is here only to keep text typed before it left. */
  isEditing: boolean;
  onHasText: (hasText: boolean) => void;
}) {
  const queryClient = useQueryClient();
  const [values, setValues] = useState<NarrativeValues>({ title: '', content: '' });
  const [errors, setErrors] = useState<Partial<Record<keyof NarrativeValues, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [added, setAdded] = useState<string>();
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const dirty = Boolean(values.title || values.content);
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
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await addNarrative(incidentId, values.title.trim(), values.content);
      setAdded(values.title.trim());
      setValues({ title: '', content: '' });
      await queryClient.invalidateQueries({ queryKey: narrativeKeys.list(incidentId) });
      await queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(incidentId) });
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
    // Not inside the report's form: a narrative is saved by itself (the page's Add), not with the report's Save.
    <form onSubmit={(e) => void submit(e)} noValidate aria-label="Add a narrative" className={styles.narrativeForm}>
      <h3 className={styles.subTitle}>Add a narrative</h3>
      <LeaveGuard dirty={dirty} />
      {added && (
        <StatusMessage kind="success" dismissible onDismiss={() => setAdded(undefined)}>
          Narrative “{added}” added.
        </StatusMessage>
      )}
      {!isEditing && (
        <StatusMessage kind="info">
          The report left edit mode; your narrative is still here. Add it, or discard it.
        </StatusMessage>
      )}
      <NarrativeFields idPrefix="new-narrative" titleId={titleId} values={values} errors={errors} set={set} />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not add the narrative" onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={busy}>
          <Plus aria-hidden="true" />
          {busy ? 'Adding…' : 'Add narrative'}
        </Button>
        {!isEditing && (
          <Button variant="quiet" onPress={() => setConfirmDiscard(true)} isDisabled={busy}>
            <X aria-hidden="true" />
            Discard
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
          setValues({ title: '', content: '' });
        }}
      >
        The narrative you typed is not saved and is lost.
      </ConfirmDialog>
    </form>
  );
}

function NarrativeEditor({
  narrative,
  incidentId,
  timeoutSeconds,
  onActivity,
  onDone,
}: {
  narrative: Narrative;
  incidentId: string;
  timeoutSeconds: number;
  onActivity: () => void;
  onDone: () => void;
}) {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: narrativeKeys.list(incidentId) });
  const lock = useRecordLock(`narrative:${narrative.id}`, timeoutSeconds, narrativeLockRoutes(narrative.id), refresh);
  const [values, setValues] = useState<NarrativeValues>({ title: narrative.title, content: narrative.content });
  const [saved, setSaved] = useState<NarrativeValues>({ title: narrative.title, content: narrative.content });
  const [errors, setErrors] = useState<Partial<Record<keyof NarrativeValues, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [keptMessage, setKeptMessage] = useState(false);
  const dirty = values.title !== saved.title || values.content !== saved.content;
  // Whether the user has typed here: until then a fresh read may replace what the editor shows.
  const typed = useRef(false);

  // Take the narrative's lock, then read the narrative again: the list may predate another user's save, and saving
  // that older text would undo it (as NarrativesSection.BeginEditAsync reloads on the classic page). The refusal
  // (another writer) is shown, and the text stays.
  const begin = async () => {
    if (!(await lock.startEditing())) return;
    try {
      const list = await queryClient.fetchQuery({ ...narrativesQuery(incidentId), staleTime: 0 });
      const fresh = list.find((n) => n.id === narrative.id);
      if (!fresh) {
        setProblem(new Error('This narrative was deleted. Cancel to return to the list.'));
        return;
      }
      if (!typed.current) {
        setValues({ title: fresh.title, content: fresh.content });
        setSaved({ title: fresh.title, content: fresh.content });
      }
    } catch (e) {
      setProblem(e);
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
    try {
      await saveNarrative(narrative.id, { title: values.title.trim(), content: values.content });
      setSaved(values);
      await queryClient.invalidateQueries({ queryKey: narrativeKeys.list(incidentId) });
      // The readiness list counts narratives with text, so an edit can change it.
      await queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(incidentId) });
      if (keepEditing) {
        setKeptMessage(true);
      } else {
        await lock.stopEditing().catch(() => undefined);
        onDone();
      }
    } catch (e) {
      const placed = placeErrors(e);
      if (placed) setErrors(placed);
      else setProblem(e);
    } finally {
      setBusy(false);
    }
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
  const lostLock = lock.mode === 'lapsed' || lock.mode === 'lost' || (lock.mode === 'view' && lock.problem);
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        e.stopPropagation();
        void save(false);
      }}
      noValidate
      aria-label={`Edit the narrative ${narrative.title}`}
      className={styles.narrativeForm}
    >
      <h3 className={styles.subTitle}>Edit “{narrative.title || 'Untitled'}”</h3>
      <LeaveGuard dirty={dirty} />
      {lock.mode === 'acquiring' && <p aria-busy="true">Taking the narrative's lock…</p>}
      {lostLock && (
        <StatusMessage
          kind="warning"
          title="You are not holding this narrative's lock"
          actions={<Button onPress={() => void begin()}>Try to edit again</Button>}
        >
          {lock.problem?.problem.detail ??
            'The lock lapsed or another user holds it. Your text is still here; save it once you hold the lock again.'}
        </StatusMessage>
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
      <NarrativeFields
        idPrefix={`narrative-${narrative.id}`}
        values={values}
        errors={errors}
        set={set}
        isReadOnly={!editing}
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not save the narrative" onDismiss={() => setProblem(undefined)} />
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
  );
}

function NarrativeFields({
  idPrefix,
  titleId,
  values,
  errors,
  set,
  isReadOnly,
}: {
  idPrefix: string;
  titleId?: string;
  values: NarrativeValues;
  errors: Partial<Record<keyof NarrativeValues, string>>;
  set: (field: keyof NarrativeValues) => (value: string) => void;
  isReadOnly?: boolean;
}) {
  return (
    <>
      <TextField
        id={titleId ?? `${idPrefix}-title`}
        label="Title"
        isRequired
        value={values.title}
        onChange={set('title')}
        error={errors.title}
        maxLength={narrativeLimits.title}
        isReadOnly={isReadOnly}
      />
      <TextField
        id={`${idPrefix}-content`}
        label="Narrative"
        multiline
        rows={12}
        value={values.content}
        onChange={set('content')}
        error={errors.content}
        description={`${values.content.length.toLocaleString('en-US')} characters`}
        isReadOnly={isReadOnly}
      />
    </>
  );
}

/** Leaving the screen (a link in the app, closing the tab) with unsaved narrative text asks first. */
function LeaveGuard({ dirty }: { dirty: boolean }) {
  const blocker = useBlocker({ shouldBlockFn: () => dirty, enableBeforeUnload: () => dirty, withResolver: true });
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

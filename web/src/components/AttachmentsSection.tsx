// A record's files (roadmap 1.8, PR 6), shared by every record that takes them: incidents, arrests, citations and cases,
// the index's names, locations, property items and vehicles (PR 6b), and later evidence items and bookings through their
// own owner adapters.
// The owner passes what differs (AttachmentOwner): its routes, who may add and remove, whether it is being edited, and
// what else a change makes stale. Who may do what is the server's (AttachmentOwnerRules, D10, D12): the section offers
// what the owner and the session say it may, and shows any refusal as the server words it. The list, preview and
// download are always there for a reader; a withheld file is listed as withheld, never left out (D12, 1.27),
// except on a name, where the server leaves a protected victim's files out and nothing here may hint at them (the owner's
// ruling of 21 December 2026). A holder of records.pseudonym clears a report's file that names no victim (D13).
import { useEffect, useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react';
import { keepPreviousData, useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { Download, Eye, EyeOff, Pencil, Plus, RotateCcw, ShieldCheck, Trash2 } from 'lucide-react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import type { AgencySettings } from '../api/agency';
import {
  attachmentKeys,
  attachmentsQuery,
  clearAttachment,
  downloadAttachment,
  previewableTypes,
  readAttachmentContent,
  removeAttachment,
  restoreAttachment,
  unclearAttachment,
  type Attachment,
} from '../api/attachments';
import { saveFile } from '../api/download';
import { ApiProblem, ProblemCodes, isProblem } from '../api/problems';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { ModalOverlay } from '../layout/actionSlot';
import { formatInstant, utcInstant } from '../time/zonedTime';
import { attachmentLimits, formatSize } from './attachmentForm';
import {
  AttachmentDetailsDialog,
  AttachmentUploadDialog,
  useAttachmentTypes,
  type AttachmentTarget,
} from './AttachmentUploadDialog';
import { Button } from './Button';
import { CheckboxField, TextField } from './fields';
import { focusAfterDialog, focusIfDialogLostIt } from './focusAfterDialog';
import { FormDialog } from './FormDialog';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import styles from './AttachmentsSection.module.css';
import { Dd } from './Value';

/** What a record that takes files gives the section: everything that differs from one owner to another. */
export interface AttachmentOwner extends AttachmentTarget {
  /** The owner's write permission (as the server asks it, D6) with records.write: add a file, edit its details. */
  mayAdd: boolean;
  /** The owner's write permission with records.delete: remove a file, restore one (D8). */
  mayRemove: boolean;
  /**
   * Add, edit, remove and restore are offered now (A12): the incident, arrest and citation in Modify (the lock held, an
   * approved report's amendment open); the case when this session may work it; an index record while no other user holds
   * its lock (D6: its files need no lock). The server decides either way.
   */
  isEditing: boolean;
  /**
   * The owner's Modify is on offer and would let its files change: the empty list says to press it, where `mayAdd`
   * holds too. Left out, false (the case has no Modify).
   */
  offersModify?: boolean;
  /** The list's gate, asked when a fetch is decided: false once the owner is deleted here (`unlessDeleted`). */
  enabled?: () => boolean;
  /**
   * The server leaves files out of this owner's list without saying so (a name that stands for a protected victim, D12 b):
   * an upload is reported in the same words whatever became of the file, so the screen never tells that one was left out.
   */
  leavesFilesOut?: boolean;
  /** An upload or an edit is activity on the owner's lock, so a long one does not let it lapse. */
  onActivity?: () => void;
  /** Other queries a change to the files makes stale. */
  alsoInvalidates?: readonly QueryKey[];
}

export interface AttachmentsSectionProps {
  owner: AttachmentOwner;
  user: CurrentUser;
  settings: AgencySettings;
  /** The section heading's id: the focus goes there when the file it was on leaves the list. */
  headingId: string;
  /** Opens with its Add form showing: the part was folded, and its button on the card pressed (components/EmptyParts). */
  startAdding?: boolean | undefined;
}

/** How a file's scan status reads (D18; question 12: "Not scanned" on each file while no scanner is configured). */
export function scanWords(status: string | null | undefined): string {
  switch (status) {
    case 'Clean':
      return 'Scanned, clean';
    case 'Pending':
      return 'Waiting for a scan';
    case 'Failed':
      return 'Scan failed';
    case 'Infected':
      return 'Infected';
    default:
      return 'Not scanned';
  }
}

const typeWords: Record<string, string> = {
  'image/jpeg': 'JPEG image',
  'image/png': 'PNG image',
  'image/webp': 'WebP image',
  'image/gif': 'GIF image',
  'image/tiff': 'TIFF image',
  'image/heic': 'HEIC image',
  'image/heif': 'HEIF image',
  'application/pdf': 'PDF',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document': 'Word document',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': 'Excel workbook',
  'text/plain': 'Text file',
  'audio/mpeg': 'MP3 recording',
  'audio/wav': 'WAV recording',
  'audio/mp4': 'M4A recording',
};

/** The file's kind as read from its bytes: "JPEG image", "PDF". */
export function kindWords(a: Pick<Attachment, 'contentType' | 'fileKind'>): string {
  return (a.contentType && typeWords[a.contentType]) || a.fileKind || 'File';
}

/**
 * What a user may do with one file, from the owner's word, the session and the file's state. Clearing and withdrawing a
 * clearance (D13) change who may see the file, not the report, so they are offered outside Modify too, on the files the
 * server says can be cleared (`pseudonymsRecordedUpToUtc`: an incident's or a case's).
 */
export function attachmentActions(a: Attachment, owner: AttachmentOwner, user: CurrentUser) {
  const open = !a.withheld;
  const clears = open && !a.isRemoved && hasPermission(user, Permissions.recordsPseudonym);
  const awaitsClearing = Boolean(a.mayNameProtectedVictim);
  return {
    preview: open && Boolean(a.contentType && previewableTypes.includes(a.contentType)),
    download: open,
    edit: open && !a.isRemoved && owner.isEditing && owner.mayAdd,
    remove: open && !a.isRemoved && owner.isEditing && owner.mayRemove,
    restore: open && a.isRemoved && owner.isEditing && owner.mayRemove,
    clear: clears && awaitsClearing && Boolean(a.pseudonymsRecordedUpToUtc),
    unclear: clears && !awaitsClearing && Boolean(a.clearedAtUtc),
  };
}

/**
 * What an empty list says. A list the server leaves files out of claims only what it shows, in the same words for every
 * reader; an index record's names the agency, since another agency's files on it are never listed (D11).
 */
function emptyWords(owner: AttachmentOwner, includeRemoved: boolean): string {
  if (owner.leavesFilesOut) return `No files to show on this ${owner.noun}.`;
  const from = owner.sharedIndex ? ' from your agency' : '';
  return includeRemoved
    ? `No files${from} on this ${owner.noun}, removed or not.`
    : owner.sharedIndex
      ? `No files${from} on this ${owner.noun}.`
      : `No files attached to this ${owner.noun}.`;
}

export function AttachmentsSection({ owner, user, settings, headingId, startAdding = false }: AttachmentsSectionProps) {
  const queryClient = useQueryClient();
  // GetAttachmentsByOwnerQuery needs records.read; the screens leave the card out without it.
  const mayRead = hasPermission(user, Permissions.recordsRead);
  // Removed files are listed only to holders of records.delete (D8); the server ignores the ask for anyone else.
  const maySeeRemoved = hasPermission(user, Permissions.recordsDelete);
  const [showRemoved, setShowRemoved] = useState(false);
  const includeRemoved = maySeeRemoved && showRemoved;
  const ownerEnabled = owner.enabled;
  const { data, error } = useQuery({
    ...attachmentsQuery(owner.route, owner.id, includeRemoved),
    enabled: ownerEnabled ? () => mayRead && ownerEnabled() : mayRead,
    // "Show removed files" changes the key: the last list stays on screen (and the box keeps the focus) until the new
    // one comes. Only this record's list stays: another record's files are never shown under this one.
    placeholderData: (previous, previousQuery) =>
      previousQuery?.queryKey[1] === owner.route && previousQuery.queryKey[2] === owner.id
        ? keepPreviousData(previous)
        : undefined,
  });
  const types = useAttachmentTypes(user);
  const [adding, setAdding] = useState(startAdding);
  const [editing, setEditing] = useState<Attachment>();
  const [done, setDone] = useState<string>();
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  const typeLabel = (code: string | null | undefined) =>
    code ? (types.data?.find((t) => t.value === code)?.label ?? code) : 'No type';

  // The button that opened the dialog is gone when it stood on the card of what is not on the record.
  const closeAdd = () => {
    setAdding(false);
    focusIfDialogLostIt(() => document.getElementById(headingId));
  };

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: attachmentKeys.owner(owner.route, owner.id) });
    for (const queryKey of owner.alsoInvalidates ?? []) await queryClient.invalidateQueries({ queryKey });
  };

  if (!mayRead) return <p className={styles.muted}>Your role cannot read attachments.</p>;
  // Nothing read yet. A failed read still draws the section below, so the box that asked for it can be unticked.
  if (!data && !error)
    return (
      <p aria-busy="true" className={styles.muted}>
        Loading the attachments…
      </p>
    );

  const items = data?.items;
  // Adding waits for the list, which says whether a new file would be withheld from this user (D12).
  const mayAddNow = owner.isEditing && owner.mayAdd && data !== undefined;
  return (
    <div className={styles.stack}>
      {error && (
        <ProblemMessage
          error={error}
          action={
            data ? 'Could not refresh the attachments; showing the last list read' : 'Could not load the attachments'
          }
        />
      )}
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {owner.sharedIndex && (
        <p className={styles.muted}>Files added here are your agency’s own. Other agencies do not see them.</p>
      )}
      {(mayAddNow || maySeeRemoved) && (
        <div className={styles.toolbar}>
          {mayAddNow && (
            <Button onPress={() => setAdding(true)}>
              <Plus aria-hidden="true" />
              Add a file
            </Button>
          )}
          {maySeeRemoved && (
            <CheckboxField label="Show removed files" isSelected={showRemoved} onChange={setShowRemoved} />
          )}
        </div>
      )}
      {!items ? null : items.length === 0 ? (
        <p className={styles.muted}>
          {emptyWords(owner, includeRemoved)}
          {!owner.isEditing && owner.mayAdd && owner.offersModify ? ' Press Modify to add one.' : ''}
        </p>
      ) : (
        <ul className={styles.entries} aria-labelledby={headingId}>
          {items.map((a) => (
            <AttachmentEntry
              key={a.id}
              attachment={a}
              owner={owner}
              user={user}
              typeLabel={typeLabel(a.typeCode)}
              when={when}
              onEdit={() => setEditing(a)}
              showingRemoved={includeRemoved}
              onStale={() => void refresh()}
              onChanged={async (text, leftList) => {
                setDone(text);
                // The file's own heading keeps the focus while it is still listed; once it leaves, the section's.
                focusAfterDialog(() => document.getElementById(leftList ? headingId : `attachment-${a.id}`));
                await refresh();
              }}
            />
          ))}
        </ul>
      )}
      <AttachmentUploadDialog
        isOpen={adding}
        target={owner}
        settings={settings}
        user={user}
        newFilesWithheld={data?.newFilesWithheld ?? false}
        onActivity={owner.onActivity}
        onCancel={closeAdd}
        onAdded={(added, title) => {
          closeAdd();
          setDone(
            owner.leavesFilesOut
              ? // The same words for every file, from what was typed alone: neither the answer nor its number is told apart.
                `“${title}” added.`
              : added.withheld
                ? `File ${added.reference} added. It is withheld from you because a victim on this ${owner.noun} has a pseudonym.`
                : `File ${added.reference}, “${added.title ?? ''}”, added.`,
          );
          void refresh();
        }}
      />
      <AttachmentDetailsDialog
        attachment={editing}
        settings={settings}
        user={user}
        onActivity={owner.onActivity}
        onCancel={() => {
          setEditing(undefined);
          // A save refused as stale is closed to show the newest details.
          void refresh();
        }}
        onSaved={(saved) => {
          setEditing(undefined);
          setDone(
            saved.withheld
              ? `The details of ${saved.reference} were saved. It is withheld from you again, because a victim on this ${owner.noun} has a pseudonym.`
              : `The details of ${saved.reference} were saved.`,
          );
          void refresh();
        }}
      />
    </div>
  );
}

function AttachmentEntry({
  attachment: a,
  owner,
  user,
  typeLabel,
  when,
  onEdit,
  onChanged,
  onStale,
  showingRemoved,
}: {
  attachment: Attachment;
  owner: AttachmentOwner;
  user: CurrentUser;
  typeLabel: string;
  when: (utc: string) => string;
  onEdit: () => void;
  /** The file is not as it was shown: the list is read again. */
  onStale: () => void;
  /** Removed files are listed: a file removed now stays in the list. */
  showingRemoved: boolean;
  /** After a removal, a restore, a clearing or its withdrawal: what to say, and whether the file has left the list as shown (the focus moves). */
  onChanged: (text: string, leftList: boolean) => Promise<void>;
}) {
  const can = attachmentActions(a, owner, user);
  const mayClear = hasPermission(user, Permissions.recordsPseudonym);
  const [removing, setRemoving] = useState(false);
  // The file as it stood when Clear was pressed: a list read again behind the dialog must not change what is confirmed.
  const [clearing, setClearing] = useState<Attachment>();
  const [unclearing, setUnclearing] = useState(false);
  const [previewing, setPreviewing] = useState(false);
  const [busy, setBusy] = useState<'download' | 'restore'>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const headingId = `attachment-${a.id}`;
  const name = a.withheld ? a.reference : `${a.reference} ${a.title ?? ''}`.trim();

  const download = async () => {
    setBusy('download');
    setProblem(undefined);
    try {
      saveFile(await downloadAttachment(a.id, a.reference));
    } catch (e) {
      setProblem({ error: e, action: 'Could not download the file' });
    } finally {
      setBusy(undefined);
    }
  };
  const restore = async () => {
    setBusy('restore');
    setProblem(undefined);
    try {
      await restoreAttachment(a.id);
      await onChanged(`File ${a.reference} restored.`, false);
    } catch (e) {
      setProblem({
        error: e,
        action: isProblem(e, 'attachment-limit-reached')
          ? `This ${owner.noun} has as many files as it may hold`
          : 'Could not restore the file',
      });
    } finally {
      setBusy(undefined);
    }
  };

  return (
    <li className={styles.entry}>
      <article aria-labelledby={headingId}>
        <header className={styles.entryHead}>
          <h3 id={headingId} tabIndex={-1} className={styles.entryTitle}>
            <span className={styles.reference}>{a.reference}</span> {a.withheld ? 'Withheld' : a.title || 'Untitled'}
          </h3>
          {a.isRemoved && <span className={styles.tag}>Removed</span>}
        </header>
        {a.withheld ? (
          <>
            <dl className={styles.facts}>
              <dt>Type</dt>
              <Dd>{typeLabel}</Dd>
              <dt>Added</dt>
              <Dd>{when(a.addedAtUtc)}</Dd>
            </dl>
            <p className={styles.muted}>
              Withheld: this file may name or show a protected victim. Only a user who may see the victim’s name can
              open it.
            </p>
          </>
        ) : (
          <>
            <dl className={styles.facts}>
              <dt>Type</dt>
              <Dd>{typeLabel}</Dd>
              <dt>File</dt>
              <Dd>
                {kindWords(a)}
                {a.sizeBytes != null ? `, ${formatSize(a.sizeBytes)}` : ''}
              </Dd>
              {a.originalFileName && (
                <>
                  <dt>Name when added</dt>
                  <Dd className={styles.fileName}>{a.originalFileName}</Dd>
                </>
              )}
              {a.takenAtUtc && (
                <>
                  <dt>Taken or signed</dt>
                  <Dd>{when(a.takenAtUtc)}</Dd>
                </>
              )}
              <dt>Added</dt>
              <Dd>
                {when(a.addedAtUtc)}
                {a.addedByName ? ` by ${a.addedByName}` : ''}
              </Dd>
              {/* For holders only, and the server sends it to agency-wide ones alone: on a name, a jump in the numbers could
                  tell others that files are left out (D12 b). */}
              {mayClear && a.previousReference && (
                <>
                  <dt>Earlier reference</dt>
                  <Dd className={styles.fileName}>{a.previousReference}</Dd>
                </>
              )}
              {mayClear && a.clearedAtUtc && (
                <>
                  <dt>Cleared</dt>
                  <Dd>
                    {when(a.clearedAtUtc)}
                    {a.clearedByName ? ` by ${a.clearedByName}` : ''}
                    {a.mayNameProtectedVictim ? ', before the latest pseudonym on the report' : ''}
                  </Dd>
                </>
              )}
              <dt>Malware scan</dt>
              <Dd>{scanWords(a.scanStatus)}</Dd>
              {a.isRemoved && (
                <>
                  <dt>Removed</dt>
                  <Dd>
                    {a.removedAtUtc ? when(a.removedAtUtc) : ''}
                    {a.removedByName ? ` by ${a.removedByName}` : ''}
                    {a.removedReason ? `: ${a.removedReason}` : ''}
                  </Dd>
                </>
              )}
            </dl>
            {a.description && <p className={styles.description}>{a.description}</p>}
            {a.mayNameProtectedVictim && (
              <p className={styles.muted}>
                {owner.leavesFilesOut
                  ? `This ${owner.noun} stands for a victim who has a pseudonym: users who may not see the victim’s name are not shown this file.`
                  : 'A victim on the report has a pseudonym: this file is withheld from users who may not see the victim’s name.'}
              </p>
            )}
          </>
        )}
        {problem && (
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        )}
        {Object.values(can).some(Boolean) && (
          <div className={styles.actions}>
            {can.preview && (
              <Button onPress={() => setPreviewing(true)}>
                <Eye aria-hidden="true" />
                Preview <span className="sr-only">{name}</span>
              </Button>
            )}
            {can.download && (
              <Button onPress={() => void download()} isPending={busy === 'download'}>
                <Download aria-hidden="true" />
                {busy === 'download' ? 'Downloading…' : 'Download'} <span className="sr-only">{name}</span>
              </Button>
            )}
            {can.edit && (
              <Button variant="quiet" onPress={onEdit}>
                <Pencil aria-hidden="true" />
                Edit details <span className="sr-only">of {name}</span>
              </Button>
            )}
            {can.remove && (
              <Button variant="quiet" onPress={() => setRemoving(true)}>
                <Trash2 aria-hidden="true" />
                Remove <span className="sr-only">{name}</span>
              </Button>
            )}
            {can.restore && (
              <Button variant="quiet" onPress={() => void restore()} isPending={busy === 'restore'}>
                <RotateCcw aria-hidden="true" />
                Restore <span className="sr-only">{name}</span>
              </Button>
            )}
            {can.clear && (
              <Button variant="quiet" onPress={() => setClearing(a)}>
                <ShieldCheck aria-hidden="true" />
                Clear <span className="sr-only">{name} of protected names</span>
              </Button>
            )}
            {can.unclear && (
              <Button variant="quiet" onPress={() => setUnclearing(true)}>
                <EyeOff aria-hidden="true" />
                Withdraw clearance <span className="sr-only">of {name}</span>
              </Button>
            )}
          </div>
        )}
      </article>
      <ReasonDialog
        isOpen={removing}
        title={`Remove ${a.reference}?`}
        note={`“${a.title || a.reference}” is taken off the ${owner.noun}. The file and its record stay, and a user who may delete records can restore it.`}
        placeholder="Attached to the wrong report"
        tooShort={`Say why the file is being removed, in at least ${attachmentLimits.reasonMin} characters.`}
        confirm={{ label: 'Remove file', busy: 'Removing…', icon: <Trash2 aria-hidden="true" /> }}
        failed="Could not remove the file"
        run={(reason) => removeAttachment(a.id, reason)}
        onCancel={() => setRemoving(false)}
        onDone={async () => {
          setRemoving(false);
          await onChanged(`File ${a.reference} removed.`, !showingRemoved);
        }}
      />
      <ClearDialog
        attachment={clearing}
        changed={clearing !== undefined && clearing.version !== a.version}
        onCancel={() => setClearing(undefined)}
        onStale={onStale}
        onCleared={async () => {
          setClearing(undefined);
          await onChanged(
            `File ${a.reference} cleared. Everyone who may read this ${owner.noun} can now open it.`,
            false,
          );
        }}
      />
      <ReasonDialog
        isOpen={unclearing}
        title={`Withdraw the clearance of ${a.reference}?`}
        note={`“${a.title || a.reference}” is withheld again from users who may not see a victim’s name, while a victim on the report has a pseudonym.`}
        placeholder="The second page names the victim"
        tooShort={`Say why the clearance is being withdrawn, in at least ${attachmentLimits.reasonMin} characters.`}
        confirm={{ label: 'Withdraw clearance', busy: 'Withdrawing…', icon: <EyeOff aria-hidden="true" /> }}
        failed="Could not withdraw the clearance"
        run={(reason) => unclearAttachment(a.id, reason)}
        onCancel={() => setUnclearing(false)}
        onDone={async () => {
          setUnclearing(false);
          await onChanged(`The clearance of ${a.reference} was withdrawn.`, false);
        }}
      />
      {previewing && <PreviewDialog attachment={a} name={name} onClose={() => setPreviewing(false)} />}
    </li>
  );
}

interface ReasonDialogProps {
  isOpen: boolean;
  title: string;
  /** What the step does, said above the reason. */
  note: string;
  placeholder: string;
  /** What a reason under the server's least length is told. */
  tooShort: string;
  confirm: { label: string; busy: string; icon: ReactNode };
  /** The title of a refusal that is about no field. */
  failed: string;
  run: (reason: string) => Promise<unknown>;
  onCancel: () => void;
  onDone: () => Promise<void>;
}

/** A step that needs a reason (5 to 500 characters, kept in the audit log): removing a file (D8), withdrawing a clearance (D13). */
function ReasonDialog({ isOpen, title, onCancel, ...form }: ReasonDialogProps) {
  return (
    <FormDialog isOpen={isOpen} title={title} onCancel={onCancel}>
      {/* Mounted only while open, so each opening starts empty. */}
      <ReasonForm {...form} onCancel={onCancel} />
    </FormDialog>
  );
}

function ReasonForm({
  note,
  placeholder,
  tooShort,
  confirm,
  failed,
  run,
  onCancel,
  onDone,
}: Omit<ReasonDialogProps, 'isOpen' | 'title'>) {
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const text = reason.trim();
    if (text.length < attachmentLimits.reasonMin) {
      setError(tooShort);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      await run(text);
      await onDone();
    } catch (e) {
      const messages = isProblem(e, ProblemCodes.validation) ? Object.values(e.problem.errors ?? {}).flat() : [];
      if (messages.length) setError(messages.join(' '));
      else setProblem(e);
      setBusy(false);
    }
  };
  return (
    <form noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p className={styles.note}>{note}</p>
      <TextField
        label="Reason"
        isRequired
        multiline
        rows={3}
        value={reason}
        onChange={(v) => {
          setReason(v);
          setError(undefined);
        }}
        error={error}
        maxLength={attachmentLimits.reasonMax}
        placeholder={placeholder}
        // The dialog pattern: the one field takes the focus when the dialog opens.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action={failed} onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel}>Cancel</Button>
        <Button type="submit" variant="danger" isDisabled={busy}>
          {confirm.icon}
          {busy ? confirm.busy : confirm.label}
        </Button>
      </div>
    </form>
  );
}

/**
 * Clearing a file (D13): a holder of records.pseudonym confirms that it neither names nor shows a protected victim. The
 * pseudonyms weighed are those the file showed when Clear was pressed; one recorded since refuses it, as does a change to
 * the file, and the holder looks again before confirming anew.
 */
function ClearDialog({
  attachment,
  changed,
  onCancel,
  onStale,
  onCleared,
}: {
  attachment: Attachment | undefined;
  /** The list, read again since Clear was pressed, shows a newer version of the file (a new title, say). */
  changed: boolean;
  onCancel: () => void;
  onStale: () => void;
  onCleared: () => Promise<void>;
}) {
  // Once the clearing is sent it cannot be taken back here: Escape and a press outside do nothing until it is answered.
  const sent = useRef(false);
  return (
    <FormDialog
      isOpen={attachment !== undefined}
      title={attachment ? `Clear ${attachment.reference} of protected names?` : 'Clear the file?'}
      onCancel={() => {
        if (!sent.current) onCancel();
      }}
    >
      {attachment && (
        <ClearForm
          attachment={attachment}
          changed={changed}
          sentRef={sent}
          onCancel={onCancel}
          onStale={onStale}
          onCleared={onCleared}
        />
      )}
    </FormDialog>
  );
}

function ClearForm({
  attachment,
  changed,
  sentRef,
  onCancel,
  onStale,
  onCleared,
}: {
  attachment: Attachment;
  changed: boolean;
  sentRef: RefObject<boolean>;
  onCancel: () => void;
  onStale: () => void;
  onCleared: () => Promise<void>;
}) {
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  // A file changed since Clear was pressed is not the one confirmed here: the list read again shows it, or the server
  // refuses the version sent.
  const refusedAsChanged = isProblem(problem, ProblemCodes.concurrency);
  const changedSince = refusedAsChanged || (changed && !busy);
  // Refused because the report or the file moved on: this confirmation is spent, so only Close is left.
  const spent = changedSince || (problem instanceof ApiProblem && (problem.code?.startsWith('attachment.') ?? false));
  const clear = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy || spent) return;
    sentRef.current = true;
    setBusy(true);
    setProblem(undefined);
    try {
      await clearAttachment(attachment.id, attachment.pseudonymsRecordedUpToUtc ?? '', attachment.version);
      sentRef.current = false;
      await onCleared();
    } catch (e) {
      sentRef.current = false;
      setProblem(e);
      setBusy(false);
      if (isProblem(e, ProblemCodes.concurrency) || (e instanceof ApiProblem && e.code?.startsWith('attachment.')))
        onStale();
    }
  };
  return (
    // A form, as the other dialogs: its button row stays in view on a short screen (dialog.module.css).
    <form noValidate onSubmit={(e) => void clear(e)} className={styles.dialogForm}>
      <p className={styles.note}>
        You confirm that “{attachment.title || attachment.reference}”, with its title and description, does not name or
        show a protected victim. Open the file and check it first: no program can read a name in a scan or a photo.
      </p>
      <p className={styles.note}>
        Users who may not see the victim’s name can then open it, until another pseudonym is recorded on the report or
        its title or description changes. Your confirmation is recorded in the audit log.
      </p>
      {changedSince && (refusedAsChanged || problem === undefined) && (
        <StatusMessage kind="warning" title="This file changed after you looked at it">
          Close this dialog and look at the file, its title and its description again before clearing it.
        </StatusMessage>
      )}
      {problem !== undefined && !refusedAsChanged && (
        <ProblemMessage error={problem} action="Could not clear the file" />
      )}
      <div className={styles.dialogActions}>
        {/* The dialog pattern: the safe choice takes the focus. */}
        {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
        <Button autoFocus onPress={onCancel} isDisabled={busy}>
          {spent ? 'Close' : 'Cancel'}
        </Button>
        {!spent && (
          <Button type="submit" variant="danger" isDisabled={busy}>
            <ShieldCheck aria-hidden="true" />
            {busy ? 'Clearing…' : 'Clear file'}
          </Button>
        )}
      </div>
    </form>
  );
}

/**
 * An image shown in a dialog (D17: JPEG, PNG, WebP and GIF are served inline; anything else is downloaded). Read
 * through the client and shown from a blob URL that is revoked when the dialog closes; nothing is kept.
 */
function PreviewDialog({ attachment, name, onClose }: { attachment: Attachment; name: string; onClose: () => void }) {
  const content = useQuery({
    queryKey: ['attachments', 'content', attachment.id],
    queryFn: ({ signal }) => readAttachmentContent(attachment.id, signal),
    // Read once per opening (each view is an audit row), never kept once the dialog closes.
    gcTime: 0,
    staleTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
  });
  const blob = content.data;
  const [url, setUrl] = useState<string>();
  useEffect(() => {
    if (!blob) return;
    // The blob URL is made and revoked with the effect, so StrictMode's second run gets a live one of its own.
    const made = URL.createObjectURL(blob);
    // eslint-disable-next-line react-hooks/set-state-in-effect -- the URL is an outside resource made here, once per blob
    setUrl(made);
    return () => {
      URL.revokeObjectURL(made);
      setUrl(undefined);
    };
  }, [blob]);
  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onClose()} isDismissable className={styles.overlay}>
      <Modal className={styles.previewModal}>
        <Dialog className={styles.dialog}>
          <Heading slot="title" className={styles.dialogTitle}>
            Preview of {name}
          </Heading>
          {url ? (
            <img className={styles.previewImage} src={url} alt={attachment.description || attachment.title || name} />
          ) : content.error ? (
            <ProblemMessage error={content.error} action="Could not show the file" />
          ) : (
            <p aria-busy="true" className={styles.muted}>
              Loading the image…
            </p>
          )}
          <div className={styles.dialogActions}>
            {/* The dialog pattern: the safe choice takes the focus. */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button autoFocus onPress={onClose}>
              Close
            </Button>
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

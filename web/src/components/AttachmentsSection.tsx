// A record's files (roadmap 1.8, PR 6), shared by every record that takes them: incidents, arrests, citations and cases
// in the first half (A1), and later the index records, evidence items and bookings through their own owner adapters.
// The owner passes what differs (AttachmentOwner): its routes, who may add and remove, whether it is being edited, and
// what else a change makes stale. Who may do what is the server's (AttachmentOwnerRules, D10, D12): the section offers
// what the owner and the session say it may, and shows any refusal as the server words it. The list, preview and
// download are always there for a reader; a withheld file is listed as withheld, never left out (D12, 1.27).
import { useEffect, useState, type FormEvent } from 'react';
import { keepPreviousData, useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { Download, Eye, Pencil, Plus, RotateCcw, Trash2 } from 'lucide-react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import type { AgencySettings } from '../api/agency';
import {
  attachmentKeys,
  attachmentsQuery,
  downloadAttachment,
  previewableTypes,
  readAttachmentContent,
  removeAttachment,
  restoreAttachment,
  type Attachment,
} from '../api/attachments';
import { saveFile } from '../api/download';
import { ProblemCodes, isProblem } from '../api/problems';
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
import { focusAfterDialog } from './focusAfterDialog';
import { FormDialog } from './FormDialog';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import styles from './AttachmentsSection.module.css';

/** What a record that takes files gives the section: everything that differs from one owner to another. */
export interface AttachmentOwner extends AttachmentTarget {
  /** The owner's write permission (as the server asks it, D6) with records.write: add a file, edit its details. */
  mayAdd: boolean;
  /** The owner's write permission with records.delete: remove a file, restore one (D8). */
  mayRemove: boolean;
  /**
   * Add, edit, remove and restore are offered now (A12): the incident, arrest and citation in Modify (the lock held, an
   * approved report's amendment open); the case when this session may work it. The server decides either way.
   */
  isEditing: boolean;
  /**
   * The owner's Modify is on offer and would let its files change: the empty list says to press it, where `mayAdd`
   * holds too. Left out, false (the case has no Modify).
   */
  offersModify?: boolean;
  /** The list's gate, asked when a fetch is decided: false once the owner is deleted here (`unlessDeleted`). */
  enabled?: () => boolean;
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
};

/** The file's kind as read from its bytes: "JPEG image", "PDF". */
export function kindWords(a: Pick<Attachment, 'contentType' | 'fileKind'>): string {
  return (a.contentType && typeWords[a.contentType]) || a.fileKind || 'File';
}

/** What a user may do with one file, from the owner's word, the session and the file's state. */
export function attachmentActions(a: Attachment, owner: AttachmentOwner) {
  const open = !a.withheld;
  return {
    preview: open && Boolean(a.contentType && previewableTypes.includes(a.contentType)),
    download: open,
    edit: open && !a.isRemoved && owner.isEditing && owner.mayAdd,
    remove: open && !a.isRemoved && owner.isEditing && owner.mayRemove,
    restore: open && a.isRemoved && owner.isEditing && owner.mayRemove,
  };
}

export function AttachmentsSection({ owner, user, settings, headingId }: AttachmentsSectionProps) {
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
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<Attachment>();
  const [done, setDone] = useState<string>();
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  const typeLabel = (code: string | null | undefined) =>
    code ? (types.data?.find((t) => t.value === code)?.label ?? code) : 'No type';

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
          {includeRemoved
            ? `No files on this ${owner.noun}, removed or not.`
            : `No files attached to this ${owner.noun}.`}
          {!owner.isEditing && owner.mayAdd && owner.offersModify ? ' Press Modify to add one.' : ''}
        </p>
      ) : (
        <ul className={styles.entries} aria-labelledby={headingId}>
          {items.map((a) => (
            <AttachmentEntry
              key={a.id}
              attachment={a}
              owner={owner}
              typeLabel={typeLabel(a.typeCode)}
              when={when}
              onEdit={() => setEditing(a)}
              showingRemoved={includeRemoved}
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
        onCancel={() => setAdding(false)}
        onAdded={(added) => {
          setAdding(false);
          setDone(
            added.withheld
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
          setDone(`The details of ${saved.reference} were saved.`);
          void refresh();
        }}
      />
    </div>
  );
}

function AttachmentEntry({
  attachment: a,
  owner,
  typeLabel,
  when,
  onEdit,
  onChanged,
  showingRemoved,
}: {
  attachment: Attachment;
  owner: AttachmentOwner;
  typeLabel: string;
  when: (utc: string) => string;
  onEdit: () => void;
  /** Removed files are listed: a file removed now stays in the list. */
  showingRemoved: boolean;
  /** After a removal or restore: what to say, and whether the file has left the list as shown (the focus moves). */
  onChanged: (text: string, leftList: boolean) => Promise<void>;
}) {
  const can = attachmentActions(a, owner);
  const [removing, setRemoving] = useState(false);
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
              <dd>{typeLabel}</dd>
              <dt>Added</dt>
              <dd>{when(a.addedAtUtc)}</dd>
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
              <dd>{typeLabel}</dd>
              <dt>File</dt>
              <dd>
                {kindWords(a)}
                {a.sizeBytes != null ? `, ${formatSize(a.sizeBytes)}` : ''}
              </dd>
              {a.originalFileName && (
                <>
                  <dt>Name when added</dt>
                  <dd className={styles.fileName}>{a.originalFileName}</dd>
                </>
              )}
              {a.takenAtUtc && (
                <>
                  <dt>Taken or signed</dt>
                  <dd>{when(a.takenAtUtc)}</dd>
                </>
              )}
              <dt>Added</dt>
              <dd>
                {when(a.addedAtUtc)}
                {a.addedByName ? ` by ${a.addedByName}` : ''}
              </dd>
              <dt>Malware scan</dt>
              <dd>{scanWords(a.scanStatus)}</dd>
              {a.isRemoved && (
                <>
                  <dt>Removed</dt>
                  <dd>
                    {a.removedAtUtc ? when(a.removedAtUtc) : ''}
                    {a.removedByName ? ` by ${a.removedByName}` : ''}
                    {a.removedReason ? `: ${a.removedReason}` : ''}
                  </dd>
                </>
              )}
            </dl>
            {a.description && <p className={styles.description}>{a.description}</p>}
          </>
        )}
        {problem && (
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        )}
        {(can.preview || can.download || can.edit || can.remove || can.restore) && (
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
          </div>
        )}
      </article>
      <RemoveDialog
        attachment={removing ? a : undefined}
        noun={owner.noun}
        onCancel={() => setRemoving(false)}
        onRemoved={async () => {
          setRemoving(false);
          await onChanged(`File ${a.reference} removed.`, !showingRemoved);
        }}
      />
      {previewing && <PreviewDialog attachment={a} name={name} onClose={() => setPreviewing(false)} />}
    </li>
  );
}

/** Removing a file needs a reason (D8: 5 to 500 characters), kept with the file; a holder of records.delete can undo it. */
function RemoveDialog({
  attachment,
  noun,
  onCancel,
  onRemoved,
}: {
  attachment: Attachment | undefined;
  noun: string;
  onCancel: () => void;
  onRemoved: () => Promise<void>;
}) {
  return (
    <FormDialog
      isOpen={attachment !== undefined}
      title={attachment ? `Remove ${attachment.reference}?` : 'Remove the file?'}
      onCancel={onCancel}
    >
      {attachment && <RemoveForm attachment={attachment} noun={noun} onCancel={onCancel} onRemoved={onRemoved} />}
    </FormDialog>
  );
}

function RemoveForm({
  attachment,
  noun,
  onCancel,
  onRemoved,
}: {
  attachment: Attachment;
  noun: string;
  onCancel: () => void;
  onRemoved: () => Promise<void>;
}) {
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
      setError(`Say why the file is being removed, in at least ${attachmentLimits.reasonMin} characters.`);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      await removeAttachment(attachment.id, text);
      await onRemoved();
    } catch (e) {
      const messages = isProblem(e, ProblemCodes.validation) ? Object.values(e.problem.errors ?? {}).flat() : [];
      if (messages.length) setError(messages.join(' '));
      else setProblem(e);
      setBusy(false);
    }
  };
  return (
    <form noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p className={styles.note}>
        “{attachment.title || attachment.reference}” is taken off the {noun}. The file and its record stay, and a user
        who may delete records can restore it.
      </p>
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
        description="For example: attached to the wrong report."
        // The dialog pattern: the one field takes the focus when the dialog opens.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not remove the file" onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel}>Cancel</Button>
        <Button type="submit" variant="danger" isDisabled={busy}>
          <Trash2 aria-hidden="true" />
          {busy ? 'Removing…' : 'Remove file'}
        </Button>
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

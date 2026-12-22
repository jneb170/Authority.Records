// Adding a file to a record (roadmap 1.8, PR 6) and editing a file's label: the two dialogs of the attachments section
// (AttachmentsSection.tsx). The upload sends the file with its label in one multipart request, through
// XMLHttpRequest so its progress can be shown and heard (fetch reports none). The browser checks the size and the
// kind as a hint only (A6); the server reads the kind from the bytes and refuses what it must, and its words land on
// the field they are about. What is typed stays on any refusal.
import { useEffect, useId, useRef, useState, type FormEvent, type RefObject } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Save, Upload, X } from 'lucide-react';
import type { AgencySettings } from '../api/agency';
import {
  pickerTypes,
  updateAttachment,
  uploadAttachment,
  type Attachment,
  type AttachmentOwnerRoute,
} from '../api/attachments';
import { picklistQuery } from '../api/lookups';
import { ProblemCodes, isProblem } from '../api/problems';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { DateTimeField } from './DateTimeField';
import {
  attachmentLimits,
  checkDetails,
  checkFile,
  detailsOf,
  emptyDetails,
  formatSize,
  kindsInWords,
  needsOccurrence,
  placeServerErrors,
  takenAtIso,
  titleFromFileName,
  type AttachmentDetailValues,
  type AttachmentErrors,
} from './attachmentForm';
import { Button } from './Button';
import { FileField, SelectField, TextField } from './fields';
import { focusWhenPresent } from './focusAfterDialog';
import { FormDialog } from './FormDialog';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import styles from './AttachmentsSection.module.css';

/** The record a file goes on, as the dialog needs it. */
export interface AttachmentTarget {
  route: AttachmentOwnerRoute;
  id: string;
  /** What the record is called in the dialog's words: "report", "arrest", "citation", "case", "name", "property item". */
  noun: string;
  /**
   * A record of the index the jurisdiction's agencies share (a name, location, property item or vehicle): its files are
   * this agency's own, never another's (D11), and the section and the dialog say so.
   */
  sharedIndex?: boolean;
}

/** The agency's attachment types (the AttachmentType picklist, seeded on its first read, A11), for the select and labels. */
export function useAttachmentTypes(user: CurrentUser) {
  return useQuery({ ...picklistQuery('AttachmentType'), enabled: hasPermission(user, Permissions.picklistRead) });
}

/** The fields of a file's label, shared by the upload and the details dialogs. */
function DetailFields({
  idPrefix,
  values,
  errors,
  set,
  settings,
  user,
  isDisabled,
  storedTakenAt,
  focusTitle,
}: {
  /** The title takes the focus when the dialog opens (the edit's first field to change). */
  focusTitle?: boolean;
  /** On an edit, the time as stored: unchanged, it is sent back as it is and no occurrence is asked. */
  storedTakenAt?: string;
  idPrefix: string;
  values: AttachmentDetailValues;
  errors: AttachmentErrors;
  set: <K extends keyof AttachmentDetailValues>(field: K) => (value: AttachmentDetailValues[K]) => void;
  settings: AgencySettings;
  user: CurrentUser;
  isDisabled: boolean;
}) {
  const types = useAttachmentTypes(user);
  const canReadTypes = hasPermission(user, Permissions.picklistRead);
  const typeOptions = [
    { id: '', label: 'Not set' },
    ...(types.data ?? []).map((t) => ({ id: t.value, label: t.label })),
  ];
  // A stored type the agency has since retired is shown as it is, but the server takes only a current one
  // (AttachmentDetailRules.CheckTypeAsync): saving the label asks for another, on this field.
  if (values.typeCode && !typeOptions.some((o) => o.id === values.typeCode))
    typeOptions.push({ id: values.typeCode, label: `${values.typeCode} (no longer in your agency's list)` });
  const zone = settings.timeZoneId;
  const asks = values.takenAt !== storedTakenAt && needsOccurrence(values.takenAt, zone, settings);
  return (
    <>
      <SelectField
        id={`${idPrefix}-type`}
        label="Type"
        isRequired={settings.attachmentTypeRequired}
        options={typeOptions}
        selectedKey={values.typeCode}
        onSelectionChange={(key) => set('typeCode')(key)}
        isDisabled={isDisabled || !canReadTypes}
        error={errors.typeCode}
        description={
          !canReadTypes
            ? 'Your role cannot read the list of types.'
            : types.error
              ? 'The list of types could not be loaded.'
              : undefined
        }
      />
      <TextField
        id={`${idPrefix}-title`}
        label="Title"
        isRequired
        value={values.title}
        onChange={set('title')}
        error={errors.title}
        maxLength={attachmentLimits.title}
        isReadOnly={isDisabled}
        // The dialog pattern: the field the user came to change takes the focus when the dialog opens.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus={focusTitle}
      />
      <TextField
        id={`${idPrefix}-description`}
        label="Description"
        multiline
        rows={3}
        value={values.description}
        onChange={set('description')}
        error={errors.description}
        maxLength={attachmentLimits.description}
        isReadOnly={isDisabled}
      />
      <DateTimeField
        id={`${idPrefix}-taken`}
        label="Taken or signed at"
        timeZone={zone}
        value={values.takenAt}
        onChange={(v) => {
          set('takenAt')(v);
          set('occurrence')('');
        }}
        error={errors.takenAt}
        description={`In ${zone} time.`}
        help="When the photo was taken or the paper signed, if known."
        isReadOnly={isDisabled}
      />
      {asks && (
        <SelectField
          id={`${idPrefix}-occurrence`}
          label="Which of the two times?"
          isRequired
          options={[
            { id: 'earlier', label: 'The first, before the clocks went back' },
            { id: 'later', label: 'The second, after the clocks went back' },
          ]}
          selectedKey={values.occurrence || undefined}
          onSelectionChange={(key) => set('occurrence')(key === 'later' ? 'later' : 'earlier')}
          error={errors.occurrence}
          isDisabled={isDisabled}
        />
      )}
    </>
  );
}

/**
 * The first field in error takes the focus once it is drawn as invalid, as an error summary's link would send it: a text
 * field's input (`aria-invalid`), or the control of a select or the file field, whose wrapper carries `data-invalid`
 * (the file field marks its Choose button `data-error-focus`, since its drop zone puts a hidden button first).
 */
function focusFirstError(formId: string) {
  const form = `#${CSS.escape(formId)}`;
  focusWhenPresent(() => {
    const first = document.querySelector<HTMLElement>(`${form} [aria-invalid="true"], ${form} [data-invalid]`);
    if (!first || first.matches('[aria-invalid="true"]')) return first;
    return (
      first.querySelector<HTMLElement>('[aria-invalid="true"], [data-error-focus]') ??
      first.querySelector<HTMLElement>('button:not([data-info-tip])')
    );
  });
}

/** Upload progress in words, at most every quarter, so a screen reader is told without being flooded. */
export function progressWords(sent: number, total: number): string {
  if (total <= 0) return 'Uploading…';
  const quarter = Math.min(4, Math.floor((sent / total) * 4));
  if (quarter >= 4) return 'Uploaded. Checking the file…';
  return `Uploading… ${quarter * 25}% sent.`;
}

export interface AttachmentUploadDialogProps {
  isOpen: boolean;
  target: AttachmentTarget;
  settings: AgencySettings;
  user: CurrentUser;
  /** A file added here now is withheld from this user at once (the list's `newFilesWithheld`, D12, A1). */
  newFilesWithheld: boolean;
  /** Each keystroke and each part sent is activity on the record's lock, so a long upload does not let it lapse. */
  onActivity?: () => void;
  onCancel: () => void;
  /** The file as added, and the title typed for it (a file withheld at once comes back without its title). */
  onAdded: (attachment: Attachment, title: string) => void;
}

export function AttachmentUploadDialog({ isOpen, ...props }: AttachmentUploadDialogProps) {
  // The upload under way, if any: Escape and a press outside do not cancel it (its own button does).
  const abortRef = useRef<AbortController>(undefined);
  return (
    <FormDialog
      isOpen={isOpen}
      title={`Add a file to this ${props.target.noun}`}
      onCancel={() => {
        if (!abortRef.current) props.onCancel();
      }}
    >
      {/* Mounted only while open, so each opening starts empty. */}
      <UploadForm {...props} abortRef={abortRef} />
    </FormDialog>
  );
}

function UploadForm({
  target,
  settings,
  user,
  newFilesWithheld,
  onActivity,
  onCancel,
  onAdded,
  abortRef,
}: Omit<AttachmentUploadDialogProps, 'isOpen'> & { abortRef: RefObject<AbortController | undefined> }) {
  const formId = useId();
  const [file, setFile] = useState<File>();
  // The title last taken from a file's name, while the user has not typed their own.
  const [autoTitle, setAutoTitle] = useState('');
  const [values, setValues] = useState<AttachmentDetailValues>(emptyDetails);
  const [errors, setErrors] = useState<AttachmentErrors>({});
  const [problem, setProblem] = useState<unknown>();
  const [progress, setProgress] = useState<{ sent: number; total: number }>();
  const uploading = progress !== undefined;
  const kinds = settings.attachmentFileKinds;
  const maxMegabytes = settings.attachmentMaxFileMegabytes;

  // Closing the dialog while a file is going stops it.
  useEffect(() => () => abortRef.current?.abort(), [abortRef]);

  const set =
    <K extends keyof AttachmentDetailValues>(field: K) =>
    (value: AttachmentDetailValues[K]) => {
      onActivity?.();
      setValues((v) => ({ ...v, [field]: value }));
      setErrors((e) => ({ ...e, [field]: undefined }));
    };

  const choose = (chosen: File) => {
    onActivity?.();
    setFile(chosen);
    setProblem(undefined);
    setErrors((e) => ({ ...e, file: checkFile(chosen, kinds, maxMegabytes) }));
    // A title from the file's name, until the user types one: one taken from an earlier file's name follows the new one.
    const next = titleFromFileName(chosen.name);
    setValues((v) => (!v.title.trim() || v.title === autoTitle ? { ...v, title: next } : v));
    setAutoTitle(next);
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (uploading) return;
    const found: AttachmentErrors = {
      ...checkDetails(values, settings),
      file: file ? checkFile(file, kinds, maxMegabytes) : 'Choose a file to attach.',
    };
    if (!found.file) delete found.file;
    setErrors(found);
    if (Object.keys(found).length || !file) {
      focusFirstError(formId);
      return;
    }
    const controller = new AbortController();
    abortRef.current = controller;
    setProblem(undefined);
    setProgress({ sent: 0, total: file.size });
    try {
      const added = await uploadAttachment(
        target.route,
        target.id,
        {
          file,
          typeCode: values.typeCode,
          title: values.title.trim(),
          description: values.description.trim(),
          takenAt: takenAtIso(values, settings.timeZoneId, settings),
        },
        {
          signal: controller.signal,
          onProgress: (sent, total) => {
            onActivity?.();
            setProgress({ sent, total });
          },
        },
      );
      abortRef.current = undefined;
      onAdded(added, values.title.trim());
    } catch (e) {
      abortRef.current = undefined;
      setProgress(undefined);
      if (e instanceof DOMException && e.name === 'AbortError') {
        setProblem(undefined);
        return;
      }
      const placed = placeServerErrors(e);
      if (placed) {
        setErrors((current) => ({ ...current, ...placed.placed }));
        // The server's refusal of a field (a type retired since the form opened, say) takes the focus there too.
        focusFirstError(formId);
      }
      if (!placed || placed.rest) setProblem(e);
    }
  };

  const percent = progress && progress.total > 0 ? Math.round((progress.sent / progress.total) * 100) : 0;
  return (
    <form id={formId} noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p className={styles.note}>
        {target.sharedIndex
          ? `An attachment is your agency’s own paper about this ${target.noun}: other agencies that share the ${target.noun} do not see it.`
          : `An attachment is part of the ${target.noun}, as a narrative is.`}{' '}
        It is not an evidence item: it has no tag number and no chain of custody. Enter evidence on the property and
        evidence screens; a file here may be a working copy.
      </p>
      <p className={styles.note}>
        The file is kept exactly as it is, with any location, camera or author details it holds. Files are not scanned
        for malware yet.
      </p>
      {newFilesWithheld && (
        <StatusMessage kind="warning" title="You will not be able to open this file">
          A victim on this {target.noun} has a pseudonym, so its files are withheld from users who may not see the
          victim’s name. Once added, this file is hidden from you. Only a user who may see the name can open it, and
          remove it if it was a mistake.
        </StatusMessage>
      )}
      <FileField
        id={`${formId}-file`}
        label="File"
        isRequired
        file={file}
        onChange={choose}
        acceptedFileTypes={pickerTypes(kinds)}
        isDisabled={uploading}
        error={errors.file}
        describeFile={(f) => `${f.name}, ${formatSize(f.size)}`}
        focusOnOpen
        description={
          kinds.length
            ? `This agency takes ${kindsInWords(kinds)}${maxMegabytes > 0 ? `, up to ${maxMegabytes} MB each` : ''}.`
            : undefined
        }
      />
      <DetailFields
        idPrefix={formId}
        values={values}
        errors={errors}
        set={set}
        settings={settings}
        user={user}
        isDisabled={uploading}
      />
      <div className={styles.progress} hidden={!uploading}>
        <label htmlFor={`${formId}-progress`} className={styles.progressLabel}>
          Upload progress
        </label>
        <progress id={`${formId}-progress`} max={100} value={percent} className={styles.progressBar}>
          {percent}%
        </progress>
      </div>
      {/* Always rendered: a live region added together with its text is often not announced. */}
      <p role="status" className={styles.progressWords}>
        {progress ? progressWords(progress.sent, progress.total) : ''}
      </p>
      {problem !== undefined && (
        <UploadProblem error={problem} noun={target.noun} onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.dialogActions}>
        {uploading ? (
          <Button onPress={() => abortRef.current?.abort()}>
            <X aria-hidden="true" />
            Cancel upload
          </Button>
        ) : (
          <Button onPress={onCancel}>Cancel</Button>
        )}
        <Button type="submit" variant="primary" isDisabled={uploading}>
          <Upload aria-hidden="true" />
          {uploading ? 'Adding…' : 'Add file'}
        </Button>
      </div>
    </form>
  );
}

/** A refused upload in the server's words, with a title that says what to do for the transport's own refusals (PR 5). */
function UploadProblem({ error, noun, onDismiss }: { error: unknown; noun: string; onDismiss: () => void }) {
  const action = isProblem(error, 'upload-busy')
    ? 'Too many uploads at once'
    : isProblem(error, 'upload-timeout')
      ? 'The upload took too long'
      : isProblem(error, 'attachment-limit-reached')
        ? `This ${noun} has as many files as it may hold`
        : isProblem(error, ProblemCodes.notFound)
          ? `This ${noun} was not found`
          : 'Could not add the file';
  return <ProblemMessage error={error} action={action} onDismiss={onDismiss} />;
}

export interface AttachmentDetailsDialogProps {
  attachment: Attachment | undefined;
  settings: AgencySettings;
  user: CurrentUser;
  onActivity?: () => void;
  onCancel: () => void;
  onSaved: (attachment: Attachment) => void;
}

/** Editing a file's label (D7): its type, title, description and time, sent with the version it was opened at. */
export function AttachmentDetailsDialog({ attachment, ...props }: AttachmentDetailsDialogProps) {
  return (
    <FormDialog
      isOpen={attachment !== undefined}
      title={attachment ? `Edit the details of ${attachment.reference}` : 'Edit the details'}
      onCancel={props.onCancel}
    >
      {attachment && <DetailsForm attachment={attachment} {...props} />}
    </FormDialog>
  );
}

function DetailsForm({
  attachment,
  settings,
  user,
  onActivity,
  onCancel,
  onSaved,
}: Omit<AttachmentDetailsDialogProps, 'attachment'> & { attachment: Attachment }) {
  const formId = useId();
  // The label as opened: the values start from it, and an unchanged time goes back as stored.
  const [stored] = useState(() => detailsOf(attachment, settings.timeZoneId));
  const [values, setValues] = useState(stored);
  const [errors, setErrors] = useState<AttachmentErrors>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const set =
    <K extends keyof AttachmentDetailValues>(field: K) =>
    (value: AttachmentDetailValues[K]) => {
      onActivity?.();
      setValues((v) => ({ ...v, [field]: value }));
      setErrors((e) => ({ ...e, [field]: undefined }));
    };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const found = checkDetails(values, settings, Date.now(), stored.takenAt);
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstError(formId);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      const saved = await updateAttachment(attachment.id, {
        typeCode: values.typeCode || null,
        title: values.title.trim(),
        description: values.description.trim() || null,
        // An unchanged time goes back as stored, to the second (the field holds minutes).
        takenAt:
          values.takenAt === stored.takenAt
            ? attachment.takenAtUtc
              ? `${attachment.takenAtUtc.replace(/Z$/, '')}Z`
              : null
            : takenAtIso(values, settings.timeZoneId, settings) || null,
        // The version the edit began with (#278): a save over someone else's is refused, the text kept.
        expectedVersion: attachment.version,
      });
      onSaved(saved);
    } catch (e) {
      const placed = placeServerErrors(e);
      if (placed) {
        setErrors((current) => ({ ...current, ...placed.placed }));
        // The server's refusal of a field (a type retired since the form opened, say) takes the focus there too.
        focusFirstError(formId);
      }
      if (!placed || placed.rest) setProblem(e);
      setBusy(false);
    }
  };

  // The server withdraws a clearance with a new title or description (D13): said before the save, to whoever makes it.
  const losesClearance =
    Boolean(attachment.clearedAtUtc) &&
    (values.title.trim() !== stored.title.trim() || values.description.trim() !== stored.description.trim());
  return (
    <form id={formId} noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      {losesClearance && (
        <StatusMessage kind="warning" title="Saving withdraws this file’s clearance">
          The file was cleared as it read before. With a new title or description, it is withheld again while a victim
          on the report has a pseudonym: only users who may see the victim’s name can open it
          {hasPermission(user, Permissions.recordsPseudonym) ? ', until it is cleared again.' : ', which you may not.'}
        </StatusMessage>
      )}
      <DetailFields
        storedTakenAt={stored.takenAt}
        focusTitle
        idPrefix={formId}
        values={values}
        errors={errors}
        set={set}
        settings={settings}
        user={user}
        isDisabled={busy}
      />
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not save the details"
          onDismiss={() => setProblem(undefined)}
          actions={
            isProblem(problem, ProblemCodes.concurrency) ? (
              <span>Close this dialog to see the newest details, then edit them again.</span>
            ) : undefined
          }
        />
      )}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel}>Cancel</Button>
        <Button type="submit" variant="primary" isDisabled={busy}>
          <Save aria-hidden="true" />
          {busy ? 'Saving…' : 'Save details'}
        </Button>
      </div>
    </form>
  );
}

// Print and Export (roadmap 1.7) for any record or list in the app: a record's report as a PDF, a list as CSV, both
// from the server's output routes (api/download.ts), which log every file under its output number. A button shows
// only where the server would hand the file out: records.print or records.export, with the record type's own read
// permission. /auth/me leaves out the permissions of a module the agency has switched off, so neither button shows
// for one. The server still decides each file (a section the user may not read is left out of a print and named on
// its front page; an export over the agency's ExportMaxRows is refused), and a refusal is shown as the server words it.
import { useRef, useState, type ReactNode } from 'react';
import { FileArchive, FileDown, Printer } from 'lucide-react';
import { fetchFile, saveFile, type DownloadedFile } from '../api/download';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { Button } from './Button';
import { ProblemMessage } from './ProblemMessage';
import styles from './DownloadButtons.module.css';

type Send = Parameters<typeof fetchFile>[0];

interface DownloadButtonProps {
  label: string;
  icon: ReactNode;
  /** What the button is doing while the server builds the file: "Preparing the report…". */
  busyLabel: string;
  /** What failed, for an error's title: "Could not print the report". */
  failure: string;
  send: Send;
  fallbackName: string;
  /** Said with the download, as a reminder of what the file holds. */
  note?: string;
  /** In running content (a list item), not a page header's toolbar: the button and its outcome start at the left. */
  inline?: boolean | undefined;
  /** The step the screen expects next. */
  isPrimary?: boolean | undefined;
  /** Not now: something the file needs is still being saved. */
  isDisabled?: boolean | undefined;
  /** Told once the file is here, where making it changed what the screen shows (a print that is kept). */
  onDownloaded?: (() => void) | undefined;
}

function DownloadButton({
  label,
  icon,
  busyLabel,
  failure,
  send,
  fallbackName,
  note,
  inline,
  isPrimary,
  isDisabled,
  onDownloaded,
}: DownloadButtonProps) {
  const [busy, setBusy] = useState(false);
  // What came of the last download, as said when it finished: the note belongs to that file, not to later edits.
  const [done, setDone] = useState<{ file: DownloadedFile; note: string | undefined }>();
  const [problem, setProblem] = useState<unknown>();
  const buttonRef = useRef<HTMLButtonElement>(null);
  const download = async () => {
    setBusy(true);
    setDone(undefined);
    setProblem(undefined);
    try {
      const file = await fetchFile(send, fallbackName);
      saveFile(file);
      setDone({ file, note });
      onDownloaded?.();
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className={inline ? `${styles.download} ${styles.inline}` : styles.download}>
      <Button
        ref={buttonRef}
        {...(isPrimary ? { variant: 'primary' as const } : {})}
        onPress={() => void download()}
        isPending={busy}
        isDisabled={isDisabled ?? false}
      >
        {icon}
        {busy ? busyLabel : label}
      </Button>
      {/* Always rendered and shown (an empty paragraph takes no space): a live region added or shown together with its
          text is often not announced. */}
      <p className={styles.outcome} role="status">
        {done && `Downloaded ${done.file.fileName}.${done.note ? ` ${done.note}` : ''}`}
      </p>
      {problem !== undefined && (
        <div className={styles.problem}>
          <ProblemMessage
            error={problem}
            action={failure}
            onDismiss={() => {
              setProblem(undefined);
              // The message's Dismiss goes away with it: the focus goes back to the button it came from.
              buttonRef.current?.focus();
            }}
          />
        </div>
      )}
    </div>
  );
}

export interface PrintReportButtonProps {
  user: CurrentUser;
  /** The record type's read permission (incident.read, arrest.read, case.read). */
  readPermission: string;
  /** The record's print route: `() => api.POST('/api/v1/incidents/{id}/report', { ..., parseAs: 'blob' })`. */
  print: Send;
  /** The name to save under if the server gives none. */
  fallbackName: string;
  /** The record has changes not saved yet: the print is of the saved record, and the download says so. */
  hasUnsavedChanges?: boolean;
}

/** Prints the record's report (PDF) with the agency's default sections. */
export function PrintReportButton({
  user,
  readPermission,
  print,
  fallbackName,
  hasUnsavedChanges,
}: PrintReportButtonProps) {
  if (!hasPermission(user, Permissions.recordsPrint) || !hasPermission(user, readPermission)) return null;
  return (
    <DownloadButton
      label="Print report"
      icon={<Printer aria-hidden="true" />}
      busyLabel="Preparing the report…"
      failure="Could not print the report"
      send={print}
      fallbackName={fallbackName}
      note={hasUnsavedChanges ? 'It shows the saved record, without the changes not saved yet.' : undefined}
    />
  );
}

export interface DownloadPdfButtonProps {
  /** What the button says: "Preview packet (PDF)", "Filing packet with 2 files (ZIP)". */
  label: string;
  busyLabel: string;
  failure: string;
  /** The file's route, e.g. `() => api.POST('/api/v1/filings/{filingId}/packet/pdf', { ..., parseAs: 'blob' })`. */
  send: Send;
  fallbackName: string;
  /** In running content rather than a page header (see DownloadButton). */
  inline?: boolean;
  /** Said with the download: what the file is for, or what to do with it. */
  note?: string | undefined;
  isPrimary?: boolean | undefined;
  isDisabled?: boolean | undefined;
  onDownloaded?: (() => void) | undefined;
}

/**
 * Downloads another file the server prints (the case filing packet): the caller decides who sees it, as the server
 * does, and the server still refuses as it words it.
 */
export function DownloadPdfButton({
  label,
  busyLabel,
  failure,
  send,
  fallbackName,
  inline,
  note,
  isPrimary,
  isDisabled,
  onDownloaded,
}: DownloadPdfButtonProps) {
  return (
    <DownloadButton
      inline={inline}
      {...(note === undefined ? {} : { note })}
      isPrimary={isPrimary}
      isDisabled={isDisabled}
      onDownloaded={onDownloaded}
      label={label}
      icon={<Printer aria-hidden="true" />}
      busyLabel={busyLabel}
      failure={failure}
      send={send}
      fallbackName={fallbackName}
    />
  );
}

/** Downloads several files the server puts together as one ZIP (a case filing's packet with its files), as DownloadPdfButton does. */
export function DownloadZipButton({ label, busyLabel, failure, send, fallbackName, inline }: DownloadPdfButtonProps) {
  return (
    <DownloadButton
      inline={inline}
      label={label}
      icon={<FileArchive aria-hidden="true" />}
      busyLabel={busyLabel}
      failure={failure}
      send={send}
      fallbackName={fallbackName}
    />
  );
}

export interface ExportCsvButtonProps {
  user: CurrentUser;
  /** The list's read permission (incident.read, arrest.read, name.read…). */
  readPermission: string;
  /** The list's export route, with the list's filters and sort in the body. */
  exportList: Send;
  fallbackName: string;
  /** What failed, for an error's title, where the file is not a list: "Could not export the report". */
  failure?: string;
  /** Said with the download, as a reminder of what the file holds (or leaves out). */
  note?: string;
}

/** Exports the list, as filtered and sorted, every page of it, to CSV. */
export function ExportCsvButton({
  user,
  readPermission,
  exportList,
  fallbackName,
  failure,
  note,
}: ExportCsvButtonProps) {
  if (!hasPermission(user, Permissions.recordsExport) || !hasPermission(user, readPermission)) return null;
  return (
    <DownloadButton
      label="Export to CSV"
      icon={<FileDown aria-hidden="true" />}
      busyLabel="Preparing the export…"
      failure={failure ?? 'Could not export the list'}
      send={exportList}
      fallbackName={fallbackName}
      note={note}
    />
  );
}

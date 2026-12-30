// Uploading a file of calls and following what becomes of its items: the import of a live connection's day file
// (ImportCallsScreen) and the test file of a connection in test (TestFileScreen) are this with other words around it. The
// upload being followed is in the URL, so its result can be come back to.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, CheckCircle2 } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { formatSize } from '../../components/attachmentForm';
import { Button } from '../../components/Button';
import { FileField } from '../../components/fields';
import { focusIfLost, focusWhenPresent } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { BatchCard } from './AcceptanceBatches';
import {
  batchPolls,
  dayFileProblem,
  fileBatchQuery,
  isBeingWorkedOn,
  outcomeLines,
  uploadFile,
  type FileBatch,
  type FileKind,
} from './fileImportQueries';
import { sampleContentType } from './matching';
import styles from './interfaces.module.css';

export function FileUpload({
  kind,
  connectionId,
  maxBytes,
  description,
  submitLabel,
  isDisabled = false,
  onUploaded,
}: {
  kind: FileKind;
  /** Undefined until one is chosen. */
  connectionId: string | undefined;
  maxBytes: number;
  description: string;
  submitLabel: string;
  isDisabled?: boolean;
  /** Called once the file is taken, also when this form has gone from the page meanwhile (`useIsOpen`). */
  onUploaded: (batchId: string) => void;
}) {
  const [file, setFile] = useState<File>();
  const fileProblem = file && dayFileProblem(file, maxBytes);
  const upload = useMutation({
    mutationFn: ({ to, chosen }: { to: string; chosen: File }) =>
      uploadFile(kind, to, chosen, sampleContentType(chosen) ?? ''),
    onSuccess: ({ batchId }) => {
      setFile(undefined);
      onUploaded(batchId);
    },
  });
  return (
    <>
      <FileField
        label="File"
        acceptedFileTypes={['.csv', '.txt', '.json', '.xml']}
        file={file}
        onChange={(f) => {
          upload.reset();
          setFile(f);
        }}
        describeFile={(f) => `${f.name}, ${formatSize(f.size)}`}
        isDisabled={isDisabled || upload.isPending}
        error={fileProblem}
        description={description}
      />
      {upload.error && <ProblemMessage error={upload.error} action="Could not upload the file" />}
      <div className={styles.actions}>
        <Button
          variant="primary"
          isDisabled={isDisabled || !connectionId || !file || fileProblem !== undefined}
          isPending={upload.isPending}
          onPress={() => file && connectionId && upload.mutate({ to: connectionId, chosen: file })}
        >
          {submitLabel}
        </Button>
      </div>
    </>
  );
}

export function BatchResult({
  kind,
  batchId,
  isNew,
  actions,
}: {
  kind: FileKind;
  batchId: string;
  /** It was uploaded on this page just now: its result takes the focus from the form. */
  isNew: boolean;
  /** What to go on to, once every item is worked through. */
  actions?: (batch: FileBatch) => ReactNode;
}) {
  const queryClient = useQueryClient();
  const [from, setFrom] = useState(0);
  const {
    data: batch,
    error,
    isFetching,
    refetch,
    // Read so that every read that lands renders this again, also one whose counts have not moved.
    dataUpdatedAt,
  } = useQuery(fileBatchQuery(kind, batchId, from));
  const { data: settings } = useAgencySettings();
  const section = useRef<HTMLElement>(null);
  const problem = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (isNew) focusWhenPresent(() => section.current);
  }, [isNew, batchId]);

  // The query's own count, which it stops asking by (`batchPolls`); from then on the person asks.
  const reads = dataUpdatedAt
    ? (queryClient.getQueryState(fileBatchQuery(kind, batchId).queryKey)?.dataUpdateCount ?? 0)
    : 0;
  const stopped = reads >= from + batchPolls;

  if (isProblem(error, ProblemCodes.notFound))
    return (
      <StatusMessage kind="info" title="That upload is no longer kept, or is not one you may see">
        <p>What an upload brought in stays. Upload the file again if you are not sure of it.</p>
      </StatusMessage>
    );
  const again = async () => {
    await refetch();
    // The button goes when there is nothing left to check, and is another one after a first read that failed twice.
    focusIfLost(() => section.current ?? problem.current);
  };
  const checkAgain = (
    <Button isPending={isFetching} onPress={() => void again()}>
      Check again
    </Button>
  );
  if (error && !batch)
    return (
      <div ref={problem} tabIndex={-1}>
        <ProblemMessage error={error} action="Could not load what became of the file" actions={checkAgain} />
      </div>
    );

  const lines = batch ? outcomeLines(batch.counts) : [];
  const waiting = batch?.counts.find((c) => c.outcome === 'Waiting')?.messages ?? 0;
  const done = batch ? batch.messages - waiting : 0;
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  // What of it is accepted automatically, once there is a count: nothing while the items are still being read, nor of a file
  // whose connection leaves everything to a person.
  const accepted = batch?.finished ? batch.acceptance : null;
  return (
    <section ref={section} tabIndex={-1} aria-labelledby="batch-title" className={styles.section}>
      <h2 id="batch-title">What became of the file</h2>
      {batch && settings && (
        <p className={styles.note}>
          {batch.messages.toLocaleString('en-US')} {batch.messages === 1 ? 'call' : 'calls'} to {batch.connectionName},
          uploaded by {batch.uploadedBy} on {when(batch.receivedUtc)}
        </p>
      )}
      {/* Announced when it changes state, not at each count. */}
      <p role="status" className={styles.batchState}>
        {!batch
          ? 'Looking at the file…'
          : batch.finished
            ? 'Every call in the file has been worked through.'
            : 'Working through the calls. You can leave this page; the work goes on.'}
      </p>
      {batch && !batch.finished && (
        <>
          <progress className={styles.progress} max={batch.messages} value={done} aria-label="Calls worked through" />
          <p className={styles.note}>
            {done.toLocaleString('en-US')} of {batch.messages.toLocaleString('en-US')} worked through
          </p>
          {error && <ProblemMessage error={error} action="Could not look again: these counts are the last ones read" />}
          {(stopped || error) && <div className={styles.actions}>{checkAgain}</div>}
        </>
      )}
      {lines.length > 0 && (
        <ul className={styles.outcomes}>
          {lines.map((line) => {
            const Icon = line.needsPerson ? AlertTriangle : CheckCircle2;
            return (
              <li key={line.key} className={line.needsPerson ? styles.outcomeHeld : undefined}>
                <Icon aria-hidden="true" />
                <div>
                  <p>
                    <strong>{line.count.toLocaleString('en-US')}</strong> {line.text}.
                  </p>
                  {line.toDo && <p className={styles.note}>{line.toDo}</p>}
                </div>
              </li>
            );
          })}
        </ul>
      )}
      {batch && accepted && (
        <ul className={styles.rules} aria-label="Accepted automatically">
          <BatchCard
            connectionId={batch.connectionId}
            batch={accepted}
            when={when}
            onConfirmed={async () => {
              setFrom(reads);
              await refetch();
            }}
          >
            {isBeingWorkedOn(batch) && (stopped || error) && checkAgain}
          </BatchCard>
        </ul>
      )}
      {batch?.finished && actions && <div className={styles.actions}>{actions(batch)}</div>}
    </section>
  );
}

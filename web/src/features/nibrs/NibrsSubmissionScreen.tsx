// A NIBRS submission's page (roadmap 1.15 PR 8; Documents/specs/1.15-nibrs-submission.md, "Screens (PR 8)"): its status
// while it is prepared (read again every two seconds until it is prepared or failed, and only then), its counts, the
// reports held and why, each opening its record's NIBRS section, the lists the clerk may add to the next preparation with
// "Prepare again with these", the file's download, "Record as sent", "Discard" (asking, once the file was downloaded, that
// it was not uploaded) and "Withdraw"; "Load response" and the stored responses; the items by outcome with the state's
// numbers and messages; "Accept the rest" (for Texas, with DPS's "nothing else"); the response lines matched to no report;
// an item's outcome by hand, and "The state holds a copy" on a 056 or 759. The manual channel only: nothing is sent to the
// state from here (owner decision 3 of 6 December 2026).
//
// Everything offered is what the server says the status allows, to a holder of nibrs.submit (restricted access, held
// agency-wide only); the server still decides each request and its refusal is shown by its code. Items are listed only
// where the reader may read their record (GET .../items), the state's results reduced as the server reduces them; the page
// says how many others the submission holds, never which.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Ban, CheckCheck, ExternalLink, FileDown, FileUp, Send, Trash2, Undo2, Upload } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { fetchFile, saveFile } from '../../api/download';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage, type StatusKind } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  nibrsKeys,
  nibrsResponseFile,
  nibrsSubmissionFile,
  nibrsSubmissionItemsQuery,
  nibrsSubmissionQuery,
  nibrsUnmatchedQuery,
  removeNibrsResponse,
  withdrawNibrsSubmission,
  type NibrsAcceptance,
  type NibrsResponseLoaded,
  type NibrsSubmission,
  type NibrsSubmissionItem,
  type NibrsSubmissionOutcome,
  type NibrsSubmissionResponse,
  type NibrsSubmissionResult,
} from './api';
import {
  acceptedNumberLabels,
  duplicateErrors,
  itemHref,
  itemName,
  manualOutcomesFrom,
  monthName,
  outcomeLabels,
  submissionActionLabels,
} from './labels';
import {
  itemFilterOf,
  itemTabs,
  type ItemTab,
  type NibrsSubmissionSearch,
  type NibrsSubmissionView,
} from './listSearch';
import { OutcomeBadge, SubmissionStatusBadge } from './SubmissionParts';
import {
  AcceptRestDialog,
  DiscardDialog,
  LoadResponseDialog,
  OutcomeDialog,
  PrepareDialog,
  RecordSentDialog,
  StateCopyDialog,
  type PrepareRequest,
} from './submissionDialogs';
import styles from './nibrs.module.css';

export function NibrsSubmissionScreen({ id, view }: { id: string; view: NibrsSubmissionView }) {
  const settings = useAgencySettings();
  const { data: submission, error } = useQuery(nibrsSubmissionQuery(id));
  useEffect(() => {
    document.title = `${
      submission
        ? `${monthName(submission.summary.reportingYear, submission.summary.reportingMonth)} NIBRS submission ${submission.summary.sequence}`
        : 'NIBRS submission'
    } — Authority Records`;
  }, [submission]);
  if (error)
    return (
      <>
        <ProblemMessage error={error} action="Could not load the submission" />
        {error instanceof ApiProblem && error.code === ProblemCodes.notFound && <OtherAgencyHint />}
      </>
    );
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!submission || !settings.data) return <p role="status">Loading…</p>;
  return (
    <SubmissionPage
      submission={submission}
      view={view}
      timeZone={settings.data.timeZoneId}
      clock={settings.data.timeDisplayFormat}
    />
  );
}

type Dialog =
  | { kind: 'sent' | 'discard' | 'withdraw' | 'response' | 'accept' }
  | { kind: 'prepare'; request: PrepareRequest }
  | { kind: 'outcome' | 'copy'; item: NibrsSubmissionItem }
  | { kind: 'remove'; response: NibrsSubmissionResponse };

function SubmissionPage({
  submission: s,
  view,
  timeZone,
  clock,
}: {
  submission: NibrsSubmission;
  view: NibrsSubmissionView;
  timeZone: string;
  clock: string;
}) {
  const queryClient = useQueryClient();
  const navigate = useNavigate({ from: '/nibrs/submissions/$submissionId' });
  const user = useCurrentUser();
  const canSubmit = hasPermission(user, Permissions.nibrsSubmit);
  const { summary } = s;
  const status = summary.status;
  const sent = status === 'Sent' || status === 'Closed';
  const month = monthName(summary.reportingYear, summary.reportingMonth);
  // The agency's today when the page opened, the dialogs' default date.
  const [today] = useState(() => toLocalInput(Date.now(), timeZone).slice(0, 10));
  const [dialog, setDialog] = useState<Dialog>();
  const [notice, setNotice] = useState<{ kind: StatusKind; text: string }>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const outcomeRef = useRef<HTMLDivElement>(null);

  const when = (utc: string | null | undefined) => (utc ? formatInstant(utcInstant(utc), timeZone, clock) : '—');
  const active = s.responses.filter((r) => !r.removedAtUtc);
  const endingLoaded = active.some((r) => r.hasEndingRecord);
  const latestActive = active.at(-1);
  const unmatchedLines = active.reduce((n, r) => n + r.unmatchedCount, 0);

  /** After a change: everything NIBRS is read again (the list, the due months, the queue, this page). */
  const refresh = () => queryClient.invalidateQueries({ queryKey: nibrsKeys.all });
  const done = async (text: string, kind: StatusKind = 'success') => {
    setDialog(undefined);
    setProblem(undefined);
    setNotice({ kind, text });
    await refresh();
  };
  // The outcome of an action takes the focus, so a keyboard or screen reader user hears it where the dialog closed.
  useEffect(() => {
    if (notice || problem) focusWhenPresent(() => outcomeRef.current);
  }, [notice, problem]);

  const run = async (action: string, send: () => Promise<unknown>, text: string) => {
    setDialog(undefined);
    setNotice(undefined);
    setProblem(undefined);
    try {
      await send();
      await done(text);
    } catch (e) {
      setProblem({ error: e, action });
      await refresh();
    }
  };

  const go = (change: NibrsSubmissionSearch) =>
    void navigate({
      search: (prev: NibrsSubmissionSearch) => {
        const next = { ...prev, ...change };
        return { items: next.items, outcome: next.outcome, page: next.page, size: next.size };
      },
    });

  return (
    <>
      <PageHeader
        eyebrow="NIBRS submission"
        title={`${month}, submission ${summary.sequence}`}
        meta={
          <span className={styles.submissionLine}>
            <SubmissionStatusBadge status={status} />
            <span>{summary.format === 'TexasDpsFlatFile' ? 'Texas DPS format' : 'FBI format'}</span>
            <span>
              ORI <span className={styles.mono}>{s.ori}</span>
            </span>
          </span>
        }
      />
      {(notice || problem) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {notice && (
            <StatusMessage kind={notice.kind} dismissible onDismiss={() => setNotice(undefined)}>
              {notice.text}
            </StatusMessage>
          )}
          {problem && (
            <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
          )}
        </div>
      )}
      <StatusNote submission={s} when={when} canSubmit={canSubmit} />

      {canSubmit && (status === 'Prepared' || status === 'Failed' || status === 'Withdrawn' || sent) && (
        <div className={styles.actions} role="group" aria-label="Submission actions">
          {/* The file stays downloadable once sent or withdrawn (NibrsSubmission.RecordFileDownloaded): an upload to redo. */}
          {s.hasFile && (status === 'Prepared' || status === 'Withdrawn' || sent) && (
            <DownloadFileButton
              label="Download file"
              busyLabel="Downloading the file…"
              failure="Could not download the file"
              send={nibrsSubmissionFile(s.summary.id)}
              fallbackName={`nibrs-${summary.reportingYear}-${String(summary.reportingMonth).padStart(2, '0')}.txt`}
              onDone={() => void refresh()}
            />
          )}
          {status === 'Prepared' && s.hasFile && (
            <Button variant="primary" onPress={() => setDialog({ kind: 'sent' })}>
              <Send aria-hidden="true" />
              Record as sent
            </Button>
          )}
          {status === 'Failed' && (
            <Button
              variant="primary"
              onPress={() =>
                setDialog({
                  kind: 'prepare',
                  // As it was asked for: its zero report choice and the earlier submission whose rejections it added.
                  request: {
                    year: summary.reportingYear,
                    month: summary.reportingMonth,
                    zeroReport: summary.zeroReportRequested,
                    ...(s.includeRejectedFrom ? { includeRejectedFrom: s.includeRejectedFrom } : {}),
                  },
                })
              }
            >
              <FileUp aria-hidden="true" />
              Prepare again
            </Button>
          )}
          {sent && (
            <Button onPress={() => setDialog({ kind: 'response' })}>
              <Upload aria-hidden="true" />
              Load response
            </Button>
          )}
          {sent && endingLoaded && summary.pendingCount > 0 && (
            <Button variant="primary" onPress={() => setDialog({ kind: 'accept' })}>
              <CheckCheck aria-hidden="true" />
              Accept the rest
            </Button>
          )}
          {sent && summary.rejectedCount > 0 && (
            <Button
              onPress={() =>
                setDialog({
                  kind: 'prepare',
                  request: {
                    year: summary.reportingYear,
                    month: summary.reportingMonth,
                    includeRejectedFrom: s.summary.id,
                  },
                })
              }
            >
              <FileUp aria-hidden="true" />
              Prepare again with its rejected reports
            </Button>
          )}
          {/* While no response is loaded; the server also refuses once an outcome reached a report (has-outcomes). */}
          {status === 'Sent' && active.length === 0 && (
            <Button variant="danger" onPress={() => setDialog({ kind: 'withdraw' })}>
              <Undo2 aria-hidden="true" />
              Withdraw
            </Button>
          )}
          {(status === 'Prepared' || status === 'Failed') && (
            <Button variant="danger" onPress={() => setDialog({ kind: 'discard' })}>
              <Ban aria-hidden="true" />
              Discard
            </Button>
          )}
        </div>
      )}

      <section className={styles.panel} aria-labelledby="nibrs-submission-facts">
        <h2 id="nibrs-submission-facts" className={styles.panelTitle}>
          The submission
        </h2>
        <dl className={styles.facts}>
          <Fact label="Month" value={month} />
          <Fact label="Prepared" value={when(summary.preparedAtUtc)} />
          <Fact label="File downloaded" value={when(s.fileDownloadedAtUtc)} />
          <Fact label="Lines in the file" value={s.hasFile ? s.fileLineCount.toLocaleString() : 'No file'} />
          <Fact label="Sent on" value={summary.sentOn ? formatWallDate(summary.sentOn) : '—'} />
          <Fact label="State's reference" value={s.stateReference ?? '—'} />
          {summary.zeroReportRequested && <Fact label="Zero report" value="Asked for" />}
          {s.includedReportCount > 0 && <Fact label="Reports added by name" value={s.includedReportCount} />}
          {s.closedAtUtc && <Fact label="Closed" value={when(s.closedAtUtc)} />}
          {s.withdrawnAtUtc && <Fact label="Withdrawn" value={when(s.withdrawnAtUtc)} />}
          {s.discardedAtUtc && <Fact label="Discarded" value={when(s.discardedAtUtc)} />}
        </dl>
        <h3 className={styles.subTitle}>Counts</h3>
        <dl className={styles.facts}>
          <Fact label="New reports" value={summary.newReportCount} />
          <Fact label="Replacements" value={summary.replacementCount} />
          <Fact label="Deletes" value={summary.deleteCount} />
          <Fact label="Held" value={summary.heldCount} />
          {sent && (
            <>
              <Fact label="Awaiting the state" value={summary.pendingCount} />
              <Fact label="Accepted" value={summary.acceptedCount} />
              <Fact label="Accepted with warnings" value={summary.acceptedWithWarningsCount} />
              <Fact label="Rejected" value={summary.rejectedCount} />
            </>
          )}
        </dl>
        {s.itemsNotShown > 0 && (
          <p className={styles.note}>
            The counts are the whole submission's. It holds {s.itemsNotShown.toLocaleString()} other{' '}
            {s.itemsNotShown === 1 ? 'report' : 'reports'} of records you may not open, not listed here.
          </p>
        )}
      </section>

      {(sent || s.responses.length > 0) && (
        <Responses
          submission={s}
          canSubmit={canSubmit}
          latestActive={latestActive}
          when={when}
          onRemove={(response) => setDialog({ kind: 'remove', response })}
        />
      )}

      {canSubmit && unmatchedLines > 0 && <Unmatched submissionId={s.summary.id} responses={s.responses} />}

      {status !== 'Preparing' && status !== 'Failed' && (
        <Items
          submission={s}
          view={view}
          canSubmit={canSubmit}
          onSelect={(tab) => go({ items: tab === 'written' ? undefined : tab, outcome: undefined, page: undefined })}
          onOutcome={(outcome) => go({ outcome, page: undefined })}
          onPage={(page) => go({ page })}
          onPageSize={(size) => go({ size, page: undefined })}
          onRecordOutcome={(item) => setDialog({ kind: 'outcome', item })}
          onStateCopy={(item) => setDialog({ kind: 'copy', item })}
          onPrepareAgain={(include) =>
            setDialog({
              kind: 'prepare',
              request: { year: summary.reportingYear, month: summary.reportingMonth, include },
            })
          }
        />
      )}

      {dialog?.kind === 'prepare' && (
        <PrepareDialog
          request={dialog.request}
          onClose={() => setDialog(undefined)}
          onPrepared={(id) => {
            setDialog(undefined);
            void refresh();
            void navigate({ to: '/nibrs/submissions/$submissionId', params: { submissionId: id }, search: {} });
          }}
        />
      )}
      {dialog?.kind === 'sent' && (
        <RecordSentDialog
          submissionId={s.summary.id}
          today={today}
          onClose={() => setDialog(undefined)}
          onDone={() => void done('Recorded as sent. Every report in it now waits for the state’s answer.')}
        />
      )}
      {dialog?.kind === 'discard' && (
        <DiscardDialog
          submissionId={s.summary.id}
          downloaded={s.fileDownloadedAtUtc !== null}
          onClose={() => setDialog(undefined)}
          onDone={() => void done('Discarded. Its reports are due again.')}
        />
      )}
      {dialog?.kind === 'withdraw' && (
        <ConfirmDialog
          isOpen
          title="Withdraw this submission?"
          confirmLabel="Withdraw"
          onCancel={() => setDialog(undefined)}
          onConfirm={() =>
            void run(
              'Could not withdraw the submission',
              () => withdrawNibrsSubmission(s.summary.id),
              'Withdrawn. Its reports are due again.',
            )
          }
        >
          Only for a file the state never received or processed. Its reports are due again and go into the month's next
          preparation; an outcome recorded by hand goes with it, unless it reached a report, when it cannot be
          withdrawn.
        </ConfirmDialog>
      )}
      {dialog?.kind === 'remove' && (
        <ConfirmDialog
          isOpen
          title={`Remove ${dialog.response.fileName}?`}
          confirmLabel="Remove response"
          onCancel={() => setDialog(undefined)}
          onConfirm={() =>
            void run(
              'Could not remove the response',
              () => removeNibrsResponse(s.summary.id, dialog.response.id),
              `Removed ${dialog.response.fileName}. The outcomes it set are awaiting the state again.`,
            )
          }
        >
          For a response loaded by mistake. The outcomes it set go back to awaiting the state; the file is kept, marked
          removed, and can be loaded again.
        </ConfirmDialog>
      )}
      {dialog?.kind === 'response' && (
        <LoadResponseDialog
          submissionId={s.summary.id}
          today={today}
          onClose={() => setDialog(undefined)}
          onLoaded={(loaded, fileName) =>
            void done(loadedText(loaded, fileName), loaded.kind === 'Other' ? 'warning' : 'success')
          }
        />
      )}
      {dialog?.kind === 'accept' && (
        <AcceptRestDialog
          submissionId={s.summary.id}
          texas={summary.format === 'TexasDpsFlatFile'}
          pending={summary.pendingCount}
          today={today}
          onClose={() => setDialog(undefined)}
          onDone={(result) => void done(acceptedText(result))}
        />
      )}
      {dialog?.kind === 'outcome' && (
        <OutcomeDialog
          submissionId={s.summary.id}
          item={dialog.item}
          today={today}
          onClose={() => setDialog(undefined)}
          onDone={() => void done(`Outcome of ${itemName(dialog.item)} recorded.`)}
        />
      )}
      {dialog?.kind === 'copy' && (
        <StateCopyDialog
          submissionId={s.summary.id}
          item={dialog.item}
          today={today}
          onClose={() => setDialog(undefined)}
          onDone={() =>
            void done(`Recorded: the state holds a copy of ${itemName(dialog.item)}. The next submission replaces it.`)
          }
        />
      )}
    </>
  );
}

function Fact({ label, value }: { label: string; value: React.ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd>{typeof value === 'number' ? value.toLocaleString() : value}</dd>
    </div>
  );
}

/** What the status means now, and what is next. */
function StatusNote({
  submission: s,
  when,
  canSubmit,
}: {
  submission: NibrsSubmission;
  when: (utc: string | null | undefined) => string;
  canSubmit: boolean;
}) {
  switch (s.summary.status) {
    case 'Preparing':
      return (
        <StatusMessage kind="info" title="Preparing">
          The file is being built and every report checked. This page shows it when it is done.
        </StatusMessage>
      );
    case 'Failed':
      return (
        <StatusMessage kind="error" title="The preparation failed">
          {s.failureReason ?? 'No reason was recorded.'}
          {s.includedReportCount > 0 &&
            ' The reports added to it by name are not carried over: add them again from the list of the next preparation.'}
          {canSubmit && ' Prepare the month again once it is put right, or discard this one.'}
        </StatusMessage>
      );
    case 'Prepared':
      if (!s.hasFile)
        return (
          <StatusMessage kind="warning" title="No file">
            Every report of the month is held, so there is nothing to send. Correct the held reports and prepare the
            month again, or discard this submission.
          </StatusMessage>
        );
      return s.fileDownloadedAtUtc ? (
        <StatusMessage kind="info" title="Downloaded, not recorded as sent">
          The file was downloaded {when(s.fileDownloadedAtUtc)}. Once it is uploaded in the state program's portal,
          record it as sent; if it was not uploaded, discard it, saying so. Until then no month can be prepared.
        </StatusMessage>
      ) : (
        <StatusMessage kind="info" title="Ready to download">
          Download the file and upload it in the state program's portal, then record it as sent.
        </StatusMessage>
      );
    case 'Sent':
      return (
        <StatusMessage kind="info" title="Awaiting the state">
          Load the response files the state returns. Once the Error Data Set with its ending record is loaded, accept
          the reports it names with no error.
        </StatusMessage>
      );
    case 'Discarded':
      return <StatusMessage kind="info">Discarded {when(s.discardedAtUtc)}: its reports were due again.</StatusMessage>;
    case 'Withdrawn':
      return <StatusMessage kind="info">Withdrawn {when(s.withdrawnAtUtc)}: its reports were due again.</StatusMessage>;
    case 'Closed':
      return (
        <StatusMessage kind="success">Closed {when(s.closedAtUtc)}: every report in it has an outcome.</StatusMessage>
      );
    default:
      return null;
  }
}

/** The response files loaded, in order, each downloadable again; the latest one not removed can be removed. */
function Responses({
  submission: s,
  canSubmit,
  latestActive,
  when,
  onRemove,
}: {
  submission: NibrsSubmission;
  canSubmit: boolean;
  latestActive: NibrsSubmissionResponse | undefined;
  when: (utc: string | null | undefined) => string;
  onRemove: (response: NibrsSubmissionResponse) => void;
}) {
  return (
    <section className={styles.panel} aria-labelledby="nibrs-submission-responses">
      <h2 id="nibrs-submission-responses" className={styles.panelTitle}>
        Responses
      </h2>
      {s.responses.length === 0 ? (
        <p className={styles.muted}>No response loaded yet.</p>
      ) : (
        <ul className={styles.responseList}>
          {s.responses.map((r) => (
            <li key={r.id} className={styles.responseLine}>
              <span className={styles.mono}>{r.fileName}</span>
              <span>{responseKindLabels[r.kind]}</span>
              {r.hasEndingRecord && <span className={styles.muted}>with its ending record</span>}
              <span className={styles.muted}>
                {r.lineCount.toLocaleString()} {r.lineCount === 1 ? 'line' : 'lines'}, {r.matchedCount.toLocaleString()}{' '}
                matched, {r.unmatchedCount.toLocaleString()} not matched
              </span>
              <span className={styles.muted}>Loaded {when(r.loadedAtUtc)}</span>
              {r.removedAtUtc && <span className={`${styles.badge} ${styles.archived}`}>Removed</span>}
              {canSubmit && (
                <DownloadFileButton
                  label="Download"
                  ariaLabel={`Download ${r.fileName}`}
                  busyLabel="Downloading…"
                  failure="Could not download the response"
                  send={nibrsResponseFile(s.summary.id, r.id)}
                  fallbackName={r.fileName}
                />
              )}
              {canSubmit && latestActive?.id === r.id && (
                <Button variant="quiet" onPress={() => onRemove(r)} aria-label={`Remove ${r.fileName}`}>
                  <Trash2 aria-hidden="true" />
                  Remove
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

const responseKindLabels = {
  ErrorDataSet: 'Error Data Set',
  WarningDataSet: 'Warning Data Set',
  Other: 'Not in the FBI’s layouts',
} as const;

/** The lines of the responses matched to no report, as the state wrote them. */
function Unmatched({ submissionId, responses }: { submissionId: string; responses: NibrsSubmissionResponse[] }) {
  const [page, setPage] = useState(1);
  const [size, setSize] = useState(50);
  const { data, error } = useQuery(nibrsUnmatchedQuery(submissionId, page, size));
  const fileOf = (responseId: string) => responses.find((r) => r.id === responseId)?.fileName ?? 'A response';
  return (
    <section className={styles.panel} aria-labelledby="nibrs-submission-unmatched">
      <h2 id="nibrs-submission-unmatched" className={styles.panelTitle}>
        Lines matched to no report
      </h2>
      <p className={styles.note}>
        Their number is no report's of this submission, more than one report's, or none. An error naming neither a line
        nor a report stops "Accept the rest" until each is dealt with by hand.
      </p>
      {error ? (
        <ProblemMessage error={error} action="Could not load the unmatched lines" />
      ) : !data ? (
        <p role="status">Loading…</p>
      ) : (
        <>
          <ul className={styles.results}>
            {data.page.items.map((l) => (
              <li key={`${l.responseId}-${l.responseLine ?? ''}-${l.number}`}>
                <ResultText
                  result={{ ...l, recordedByHand: false }}
                  where={`${fileOf(l.responseId)}${l.responseLine ? `, line ${l.responseLine}` : ''}`}
                  number={l.returnedNumber}
                />
              </li>
            ))}
          </ul>
          {data.page.totalCount > data.page.pageSize && (
            <Pager
              label="Unmatched line pages"
              page={data.page.pageNumber}
              pageSize={data.page.pageSize}
              totalCount={data.page.totalCount}
              onPageChange={setPage}
              onPageSizeChange={(next) => {
                setSize(next);
                setPage(1);
              }}
            />
          )}
        </>
      )}
    </section>
  );
}

const tabLabels: Record<ItemTab, string> = { written: 'In the file', held: 'Held', listed: 'To add' };

const tabNotes: Record<ItemTab, string> = {
  written: 'The reports the file carries, in its order: new reports, replacements, deletes and the zero report.',
  held: 'Reports kept out of the file, with why. Correct the record, and the next preparation takes it.',
  listed:
    'Reports kept out because they are yours to add: rejected and unchanged since, or deleted at the state and reportable again. Choose them and prepare the month again with them.',
};

const tabEmpty: Record<ItemTab, string> = {
  written: 'No report in the file that you may open.',
  held: 'No report held that you may open.',
  listed: 'No report to add that you may open.',
};

function Items({
  submission: s,
  view,
  canSubmit,
  onSelect,
  onOutcome,
  onPage,
  onPageSize,
  onRecordOutcome,
  onStateCopy,
  onPrepareAgain,
}: {
  submission: NibrsSubmission;
  view: NibrsSubmissionView;
  canSubmit: boolean;
  onSelect: (tab: ItemTab) => void;
  onOutcome: (outcome: NibrsSubmissionOutcome | undefined) => void;
  onPage: (page: number) => void;
  onPageSize: (size: number) => void;
  onRecordOutcome: (item: NibrsSubmissionItem) => void;
  onStateCopy: (item: NibrsSubmissionItem) => void;
  onPrepareAgain: (include: { kind: NonNullable<NibrsSubmissionItem['sourceKind']>; id: string }[]) => void;
}) {
  const status = s.summary.status;
  const sent = status === 'Sent' || status === 'Closed';
  const {
    data: page,
    error,
    isFetching,
  } = useQuery(
    nibrsSubmissionItemsQuery(s.summary.id, {
      filter: itemFilterOf[view.tab],
      outcome: view.outcome,
      page: view.page,
      size: view.size,
    }),
  );
  // The reports chosen to add, kept while paging the list.
  const [chosen, setChosen] = useState<
    Map<string, { kind: NonNullable<NibrsSubmissionItem['sourceKind']>; id: string }>
  >(() => new Map());
  const choose = (item: NibrsSubmissionItem, on: boolean) =>
    setChosen((before) => {
      const next = new Map(before);
      if (on && item.sourceKind && item.sourceId) next.set(item.itemId, { kind: item.sourceKind, id: item.sourceId });
      else next.delete(item.itemId);
      return next;
    });
  const canAct = canSubmit && sent;
  return (
    <section className={styles.panel} aria-labelledby="nibrs-submission-items">
      <h2 id="nibrs-submission-items" className={styles.panelTitle}>
        Its reports
      </h2>
      <Tabs
        label="The submission's reports"
        tabs={itemTabs.map((t) => ({ key: t, label: tabLabels[t] }))}
        selectedKey={view.tab}
        onSelect={(key) => onSelect(key as ItemTab)}
      >
        <p className={styles.note}>{tabNotes[view.tab]}</p>
        {view.tab === 'written' && sent && (
          <div className={styles.filters}>
            <SelectField
              label="Outcome"
              options={[
                { id: 'all', label: 'Every outcome' },
                ...(['Pending', 'Accepted', 'AcceptedWithWarnings', 'Rejected', 'Resolved', 'Withdrawn'] as const).map(
                  (o) => ({ id: o, label: outcomeLabels[o] }),
                ),
              ]}
              selectedKey={view.outcome ?? 'all'}
              onSelectionChange={(key) => onOutcome(key === 'all' ? undefined : (key as NibrsSubmissionOutcome))}
            />
          </div>
        )}
        {view.tab === 'listed' && canSubmit && (
          <div className={styles.filters}>
            <Button
              variant="primary"
              isDisabled={chosen.size === 0}
              onPress={() => onPrepareAgain([...chosen.values()])}
            >
              <FileUp aria-hidden="true" />
              Prepare again with these{chosen.size ? ` (${chosen.size})` : ''}
            </Button>
          </div>
        )}
        {error ? (
          <ProblemMessage error={error} action="Could not load the submission's reports" />
        ) : !page ? (
          <p role="status">Loading…</p>
        ) : page.items.length === 0 ? (
          <p className={styles.muted}>{page.totalCount > 0 ? 'No reports on this page.' : tabEmpty[view.tab]}</p>
        ) : (
          <ul className={styles.itemList} aria-label={`${tabLabels[view.tab]}`} aria-busy={isFetching || undefined}>
            {page.items.map((item) => (
              <li key={item.itemId} className={styles.itemCard}>
                <ItemCard
                  item={item}
                  showOutcome={sent && !item.held}
                  canRecordOutcome={canAct && !item.held && manualOutcomesFrom(item.outcome).length > 0}
                  canStateCopy={
                    canAct &&
                    // A rejection the clerk marked resolved still names the copy (RecordNibrsStateCopyHandler).
                    (item.outcome === 'Rejected' || item.outcome === 'Resolved') &&
                    item.action === 'Report' &&
                    !item.rejectedAfterAcceptance &&
                    item.results.some(
                      (r) => r.kind === 'Error' && (duplicateErrors as readonly string[]).includes(r.number),
                    )
                  }
                  chooser={
                    view.tab === 'listed' && canSubmit && item.sourceKind && item.sourceId
                      ? { chosen: chosen.has(item.itemId), onChange: (on) => choose(item, on) }
                      : undefined
                  }
                  onRecordOutcome={() => onRecordOutcome(item)}
                  onStateCopy={() => onStateCopy(item)}
                />
              </li>
            ))}
          </ul>
        )}
        {page && page.totalCount > 0 && (
          <Pager
            label="Report pages"
            page={page.pageNumber}
            pageSize={page.pageSize}
            totalCount={page.totalCount}
            onPageChange={onPage}
            onPageSizeChange={onPageSize}
          />
        )}
      </Tabs>
    </section>
  );
}

function ItemCard({
  item,
  showOutcome,
  canRecordOutcome,
  canStateCopy,
  chooser,
  onRecordOutcome,
  onStateCopy,
}: {
  item: NibrsSubmissionItem;
  showOutcome: boolean;
  canRecordOutcome: boolean;
  canStateCopy: boolean;
  chooser: { chosen: boolean; onChange: (on: boolean) => void } | undefined;
  onRecordOutcome: () => void;
  onStateCopy: () => void;
}) {
  const name = itemName(item);
  const href = itemHref(item);
  const lines =
    item.firstLine !== null
      ? item.lastLine !== null && item.lastLine !== item.firstLine
        ? `${item.firstLine}–${item.lastLine}`
        : String(item.firstLine)
      : null;
  return (
    <>
      <div className={styles.itemHead}>
        <h3 className={styles.itemTitle}>
          {href ? (
            <a href={href} className={styles.recordLink}>
              {name}
              <span className="sr-only">, classic view, opens its NIBRS section</span>
              <ExternalLink aria-hidden="true" className={styles.linkIcon} />
            </a>
          ) : (
            name
          )}
        </h3>
        <span className={styles.muted}>{submissionActionLabels[item.action]}</span>
        {showOutcome && <OutcomeBadge outcome={item.outcome} />}
        {item.rejectedAfterAcceptance && (
          <span className={`${styles.badge} ${styles.voided}`}>Rejected after acceptance</span>
        )}
        {item.rejectedUnchanged && <span className={styles.muted}>Rejected before, unchanged since</span>}
        {item.deletedAtState && <span className={styles.muted}>Deleted at the state, reportable again</span>}
      </div>
      <dl className={styles.itemBody}>
        {item.reportNumber && item.reportType && (
          <div className={styles.fact}>
            <dt>{acceptedNumberLabels[item.reportType]}</dt>
            <dd className={styles.mono}>{item.reportNumber}</dd>
          </div>
        )}
        {item.deleteNumber && (
          <div className={styles.fact}>
            <dt>Deletes the state's copy of</dt>
            <dd className={styles.mono}>{item.deleteNumber}</dd>
          </div>
        )}
        {lines && (
          <div className={styles.fact}>
            <dt>Lines in the file</dt>
            <dd>{lines}</dd>
          </div>
        )}
        {item.outcomeAtUtc && item.outcomeSource && (
          <div className={styles.fact}>
            <dt>Outcome from</dt>
            <dd>{item.outcomeSource === 'Clerk' ? 'Recorded by hand' : 'A response'}</dd>
          </div>
        )}
      </dl>
      {item.held && (item.holdReasons.length > 0 || item.heldRules.length > 0 || item.heldRulesNotShown > 0) && (
        <div>
          <h4 className={styles.subTitle}>Why it is held</h4>
          <ul className={styles.results}>
            {item.holdReasons.map((r) => (
              <li key={r}>{r}</li>
            ))}
          </ul>
          {(item.heldRules.length > 0 || item.heldRulesNotShown > 0) && (
            <p className={styles.muted}>
              {item.heldRules.length > 0 && (
                <>
                  Rules: <span className={styles.mono}>{item.heldRules.join(', ')}</span>
                </>
              )}
              {item.heldRulesNotShown > 0 &&
                `${item.heldRules.length ? ', and' : ''} ${item.heldRulesNotShown.toLocaleString()} more not shown`}
            </p>
          )}
        </div>
      )}
      {(item.results.length > 0 || item.resultsWithheld.length > 0) && (
        <div>
          <h4 className={styles.subTitle}>What the state said</h4>
          <ul className={styles.results}>
            {item.results.map((r, i) => (
              <li key={`${r.kind}-${r.number}-${r.responseLine ?? 'hand'}-${i}`}>
                <ResultText result={r} />
              </li>
            ))}
            {item.resultsWithheld.map((w) => (
              <li key={w} className={styles.muted}>
                {w}
              </li>
            ))}
          </ul>
        </div>
      )}
      {(chooser || canRecordOutcome || canStateCopy) && (
        <div className={styles.itemActions}>
          {chooser && (
            <CheckboxField
              label={`Add ${name} to the next preparation`}
              isSelected={chooser.chosen}
              onChange={chooser.onChange}
            />
          )}
          {canRecordOutcome && (
            <Button onPress={onRecordOutcome} aria-label={`Record outcome of ${name}`}>
              Record outcome
            </Button>
          )}
          {canStateCopy && (
            <Button onPress={onStateCopy} aria-label={`The state holds a copy of ${name}`}>
              The state holds a copy
            </Button>
          )}
        </div>
      )}
    </>
  );
}

/** "Error 404, Level 4, DE 13: the value is not valid. Value in error: XX." */
function ResultText({
  result: r,
  where,
  number,
}: {
  result: Pick<
    NibrsSubmissionResult,
    'kind' | 'number' | 'segmentLevel' | 'dataElement' | 'message' | 'valueInError' | 'recordedByHand' | 'responseLine'
  >;
  /** Where the line came from, for a line matched to no report. */
  where?: string;
  /** The incident or transaction number the line names, for a line matched to no report. */
  number?: string | null;
}) {
  const head = [
    `${r.kind === 'Error' ? 'Error' : 'Warning'} ${r.number}`,
    r.segmentLevel ? `Level ${r.segmentLevel}` : null,
    r.dataElement ? `DE ${r.dataElement}` : null,
  ]
    .filter(Boolean)
    .join(', ');
  return (
    <>
      <span className={styles.mono}>{head}</span>
      {r.message && <>: {r.message}</>}
      {r.valueInError && (
        <>
          {' '}
          <span className={styles.muted}>Value in error:</span> <span className={styles.mono}>{r.valueInError}</span>
        </>
      )}
      {number && (
        <>
          {' '}
          <span className={styles.muted}>Number:</span> <span className={styles.mono}>{number}</span>
        </>
      )}
      {where && <span className={styles.muted}> ({where})</span>}
      {r.recordedByHand && <span className={styles.muted}> (recorded by hand)</span>}
    </>
  );
}

/** "Loaded eds.txt: an Error Data Set of 3 lines with its ending record; 2 matched, 1 rejected, 1 not matched." */
export function loadedText(r: NibrsResponseLoaded, fileName: string): string {
  if (r.kind === 'Other')
    return `Loaded ${fileName}, kept as a file in neither of the FBI's layouts: ${r.whyOther ?? 'it matched nothing'}. Record the outcomes by hand.`;
  const parts = [
    `${r.matchedCount.toLocaleString()} matched`,
    `${r.rejectedCount.toLocaleString()} rejected`,
    `${r.warnedCount.toLocaleString()} with warnings`,
    `${r.unmatchedCount.toLocaleString()} not matched`,
  ];
  if (r.rejectedAfterAcceptanceCount)
    parts.push(`${r.rejectedAfterAcceptanceCount.toLocaleString()} rejected after acceptance`);
  if (r.leftForClerkCount) parts.push(`${r.leftForClerkCount.toLocaleString()} left for you to record by hand`);
  return `Loaded ${fileName}: ${r.kind === 'ErrorDataSet' ? 'an Error Data Set' : 'a Warning Data Set'} of ${r.lineCount.toLocaleString()} ${
    r.lineCount === 1 ? 'line' : 'lines'
  }${r.hasEndingRecord ? ' with its ending record' : ''}; ${parts.join(', ')}.`;
}

/** "12 accepted, 1 with warnings; 2 left awaiting the state." */
export function acceptedText(r: NibrsAcceptance): string {
  const left = r.leftPendingCount ? ` ${r.leftPendingCount.toLocaleString()} left awaiting the state.` : '';
  return `${r.acceptedCount.toLocaleString()} accepted, ${r.acceptedWithWarningsCount.toLocaleString()} with warnings.${left}${
    r.submissionStatus === 'Closed' ? ' Every report has an outcome: the submission is closed.' : ''
  }`;
}

/**
 * Downloads a file the server hands out (the submission's file, a stored response) under the name it gives, and says
 * so; the server records the first download of the submission's file.
 */
function DownloadFileButton({
  label,
  ariaLabel,
  busyLabel,
  failure,
  send,
  fallbackName,
  onDone,
}: {
  label: string;
  ariaLabel?: string;
  busyLabel: string;
  failure: string;
  send: Parameters<typeof fetchFile>[0];
  fallbackName: string;
  onDone?: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const buttonRef = useRef<HTMLButtonElement>(null);
  const download = async () => {
    setBusy(true);
    setSaved(undefined);
    setProblem(undefined);
    try {
      const file = await fetchFile(send, fallbackName);
      saveFile(file);
      setSaved(file.fileName);
      onDone?.();
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <span className={styles.stack}>
      <Button
        ref={buttonRef}
        onPress={() => void download()}
        isPending={busy}
        aria-label={busy ? undefined : ariaLabel}
      >
        <FileDown aria-hidden="true" />
        {busy ? busyLabel : label}
      </Button>
      <span className={styles.muted} role="status">
        {saved && `Downloaded ${saved}.`}
      </span>
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action={failure}
          onDismiss={() => {
            setProblem(undefined);
            buttonRef.current?.focus();
          }}
        />
      )}
    </span>
  );
}

// NIBRS submissions (roadmap 1.15 PR 8; Documents/specs/1.15-nibrs-submission.md, "Screens (PR 8)"): the agency's months
// from its first NIBRS month (setting NibrsSubmissionStartMonth) to its current one, newest first, each with its
// submissions, their status and counts, and, for a holder of nibrs.submit, the month marked past due once its due day has
// passed with nothing sent (GET /nibrs/due's pastDueMonths: the server's rule, not the screen's). "Prepare" shows what the
// month would take, counted now, and the zero report choice, and asks for the submission, which is built in the
// background; its page shows it while it is prepared. The counts of a submission are the whole batch's and name no record.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { FileUp } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatWallDate } from '../../time/wallClock';
import { toLocalInput } from '../../time/zonedTime';
import { nibrsDueQuery, nibrsKeys, nibrsSubmissionsQuery, type NibrsSubmissionSummary } from './api';
import { monthKey, monthName, monthsBetween, parseMonthKey } from './labels';
import type { NibrsSubmissionsSearch } from './listSearch';
import { SubmissionStatusBadge, submissionCounts } from './SubmissionParts';
import { PrepareDialog, type PrepareRequest } from './submissionDialogs';
import styles from './nibrs.module.css';

export function NibrsSubmissionsScreen({ page, size }: { page: number; size: number }) {
  const navigate = useNavigate({ from: '/nibrs/submissions' });
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const canSubmit = hasPermission(user, Permissions.nibrsSubmit);
  const settings = useAgencySettings();
  // The agency's month now, to ask for its counts; the server's answer names the month it holds as current.
  const [now] = useState(() => Date.now());
  const today = settings.data ? toLocalInput(now, settings.data.timeZoneId).slice(0, 10) : undefined;
  const asked = parseMonthKey(today?.slice(0, 7));
  const due = useQuery({ ...nibrsDueQuery(asked?.year ?? 0, asked?.month ?? 0), enabled: asked !== undefined });
  const list = useQuery(nibrsSubmissionsQuery(page, size));
  const [preparing, setPreparing] = useState<PrepareRequest>();

  useEffect(() => {
    document.title = 'NIBRS submissions — Authority Records';
  }, []);

  const start = due.data?.startMonth ?? null;
  const months = start && due.data ? monthsBetween(start, due.data.currentMonth) : [];
  const pastDue = new Set(canSubmit ? (due.data?.pastDueMonths ?? []) : []);
  const byMonth = new Map<string, NibrsSubmissionSummary[]>();
  for (const s of list.data?.items ?? []) {
    const key = monthKey(s.reportingYear, s.reportingMonth);
    byMonth.set(key, [...(byMonth.get(key) ?? []), s]);
  }
  // Months whose submissions are on this page, and those the start month and the agency's month bound, newest first.
  const shown = [...new Set([...months, ...byMonth.keys()])].sort().reverse();
  // On a later page only the months its submissions are of.
  const rows = page === 1 ? shown : shown.filter((m) => byMonth.has(m));
  // A month older than this page's oldest submission may have submissions on a later page: never say it has none.
  const more = list.data ? list.data.pageNumber * list.data.pageSize < list.data.totalCount : false;
  const oldestShown = [...byMonth.keys()].sort()[0];
  const maybeLater = (key: string) => more && (oldestShown === undefined || key < oldestShown);

  const error = settings.error ?? due.error ?? list.error;
  return (
    <>
      <PageHeader
        eyebrow="NIBRS"
        title="NIBRS submissions"
        meta={
          !due.data
            ? 'The agency’s monthly files for the state program'
            : start
              ? `From ${monthNameOf(start)}${pastDue.size ? `, ${pastDue.size} past due` : ''}`
              : 'The agency’s first NIBRS month is not set'
        }
      />
      <p className={styles.note}>
        Each month's reports go to the state in one file you download here and upload in the state program's portal; the
        state's answer is loaded back on the submission's page. Nothing is sent from here.
      </p>
      {error ? (
        <ProblemMessage error={error} action="Could not load the NIBRS submissions" />
      ) : !due.data || !list.data ? (
        <p role="status">Loading…</p>
      ) : (
        <>
          {!start && (
            <StatusMessage kind="info" title="No first NIBRS month">
              Set the agency's first NIBRS month (setting NibrsSubmissionStartMonth) in the agency's settings before
              preparing a submission. Nothing is sent for the months before it.
            </StatusMessage>
          )}
          {rows.length === 0 ? (
            <p className={styles.muted}>No submissions yet.</p>
          ) : (
            <ul className={styles.monthList} aria-label="Months">
              {rows.map((key) => {
                const { year, month } = parseMonthKey(key) ?? { year: 0, month: 0 };
                const submissions = byMonth.get(key) ?? [];
                const isPastDue = pastDue.has(key);
                const preparable = start !== null && months.includes(key);
                return (
                  <li key={key} className={styles.monthCard}>
                    <div className={styles.monthHead}>
                      <h2 className={styles.monthTitle}>{monthName(year, month)}</h2>
                      {isPastDue && <span className={`${styles.badge} ${styles.voided}`}>Past due</span>}
                      {key === due.data.currentMonth && <span className={styles.muted}>Current month</span>}
                      {canSubmit && preparable && (
                        <Button
                          className={styles.monthAction}
                          onPress={() => setPreparing({ year, month })}
                          aria-label={`Prepare ${monthName(year, month)}`}
                        >
                          <FileUp aria-hidden="true" />
                          Prepare
                        </Button>
                      )}
                    </div>
                    {isPastDue && (
                      <p className={styles.muted}>
                        Its due day has passed and no submission of it is recorded as sent.
                      </p>
                    )}
                    {submissions.length === 0 ? (
                      <p className={styles.muted}>
                        {maybeLater(key) ? 'Its submissions, if any, are on a later page.' : 'No submission.'}
                      </p>
                    ) : (
                      <ul className={styles.submissionList}>
                        {submissions.map((s) => (
                          <li key={s.id}>
                            <SubmissionLine submission={s} />
                          </li>
                        ))}
                      </ul>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
          {list.data.totalCount > list.data.pageSize && (
            <Pager
              label="NIBRS submission pages"
              page={list.data.pageNumber}
              pageSize={list.data.pageSize}
              totalCount={list.data.totalCount}
              onPageChange={(p) => void navigate({ search: (prev: NibrsSubmissionsSearch) => ({ ...prev, page: p }) })}
              onPageSizeChange={(s) => void navigate({ search: () => ({ size: s }) })}
            />
          )}
        </>
      )}
      {preparing && (
        <PrepareDialog
          request={preparing}
          onClose={() => setPreparing(undefined)}
          onPrepared={(id) => {
            setPreparing(undefined);
            void queryClient.invalidateQueries({ queryKey: nibrsKeys.all });
            void navigate({ to: '/nibrs/submissions/$submissionId', params: { submissionId: id }, search: {} });
          }}
        />
      )}
    </>
  );
}

function monthNameOf(key: string) {
  const m = parseMonthKey(key);
  return m ? monthName(m.year, m.month) : key;
}

/** "Submission 2 · Sent 3 Dec 2026 · 14 new, 2 replacements, 1 held", linking to its page. */
function SubmissionLine({ submission: s }: { submission: NibrsSubmissionSummary }) {
  return (
    <span className={styles.submissionLine}>
      <Link
        to="/nibrs/submissions/$submissionId"
        params={{ submissionId: s.id }}
        search={{}}
        className={styles.recordLink}
      >
        Submission {s.sequence}
      </Link>
      <SubmissionStatusBadge status={s.status} />
      {s.sentOn && <span className={styles.muted}>Sent {formatWallDate(s.sentOn)}</span>}
      {s.zeroReportRequested && <span className={styles.muted}>Zero report asked for</span>}
      <span className={styles.muted}>{submissionCounts(s)}</span>
    </span>
  );
}

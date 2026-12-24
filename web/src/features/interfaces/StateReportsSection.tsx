// The agency's monthly reports to the state in the message monitor (roadmap 1G.0 PR 16, D38): one card with the months past due, each
// submission somebody still has to do something about, and when the last one went. A person sends them, so no connection has them and
// nothing here is sent again. Who may open the submissions is led to them; anyone else is told how they stand and no number of them.
import { useRef } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle, CheckCircle2, Clock } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { count } from './messages';
import { ReadProblem } from './ReadProblem';
import { monthsPastDue, stateReportsQuery, waitsForAPerson, whatItWaitsFor, type StateReport } from './stateReports';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

export function StateReportsSection({ when }: { when: (utc: string) => string }) {
  const user = useCurrentUser();
  const reports = useQuery(stateReportsQuery);
  const section = useRef<HTMLElement>(null);
  const { data } = reports;
  // An agency that has made none and is late with none has nothing to read here.
  const isEmpty = !data || (data.unfinished.length === 0 && data.pastDueMonths.length === 0 && data.lastSent === null);
  if (!reports.error && isEmpty) return null;

  const isBad = data !== undefined && (data.pastDueMonths.length > 0 || data.unfinished.some(waitsForAPerson));
  const Icon = isBad ? AlertTriangle : data && data.unfinished.length > 0 ? Clock : CheckCircle2;
  const last = data?.lastSent;
  const mayOpen = hasPermission(user, Permissions.nibrsReport);
  const mayAudit = hasPermission(user, Permissions.interfaceAudit);
  return (
    <section ref={section} tabIndex={-1} aria-labelledby="state-reports-title" className={styles.causes}>
      <h2 id="state-reports-title">Monthly reports to the state</h2>
      <ReadProblem
        query={reports}
        action="Could not load how the reports to the state stand"
        focusAfter={() => section.current}
      />
      {data && !isEmpty && (
        <div className={`${styles.group} ${isBad ? styles.groupHeld : ''}`}>
          <Icon aria-hidden="true" />
          <div className={styles.groupText}>
            {data.pastDueMonths.length > 0 && (
              <p>
                <strong>Past due: {monthsPastDue(data.pastDueMonths)}.</strong> No report is recorded as sent for{' '}
                {data.pastDueMonths.length === 1 ? 'that month' : 'those months'}.
              </p>
            )}
            {data.unfinished.map((r) => (
              <p key={r.id}>
                <ReportName report={r} />: {whatItWaitsFor(r, when)}
              </p>
            ))}
            {data.moreUnfinished > 0 && (
              <p>
                {count(data.moreUnfinished)} older {data.moreUnfinished === 1 ? 'one is' : 'ones are'} not finished
                either.
              </p>
            )}
            {last && !data.unfinished.some((r) => r.id === last.id) && (
              <p className={styles.note}>
                The last one that was sent, <ReportName report={last} />: {whatItWaitsFor(last, when)}
              </p>
            )}
            {/* One that was withdrawn was recorded as sent, and is not any more. */}
            {!last && <p className={styles.note}>None is recorded as sent now.</p>}
            {(mayOpen || mayAudit) && (
              <div className={styles.actions}>
                {mayOpen && (
                  <Link className={shared.secondaryLink} to="/nibrs/submissions">
                    NIBRS submissions
                  </Link>
                )}
                {mayAudit && (
                  <Link
                    className={shared.secondaryLink}
                    to="/admin/interfaces/ledger"
                    search={{ source: 'StateReports' }}
                  >
                    Reports that were sent
                  </Link>
                )}
              </div>
            )}
          </div>
        </div>
      )}
    </section>
  );
}

/** Its counts come only to who may open it (nibrs.report), so they say whether its page is offered. */
function ReportName({ report }: { report: StateReport }) {
  return report.reports === null ? (
    <strong>{report.name}</strong>
  ) : (
    <Link to="/nibrs/submissions/$submissionId" params={{ submissionId: report.id }} className="standaloneLink">
      {report.name}
    </Link>
  );
}

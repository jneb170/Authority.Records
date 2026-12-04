// The reports catalog (spec "UI (React)", /app/reports): the standard reports this reader may run, each with the
// question it answers, then the custom reports (1.28): Mine, Shared with me and, for an administrator, the agency's
// others (builder/SavedReportsSections.tsx). The server lists only the standard reports whose records the reader can
// read (D11), so a report the reader may not run is absent rather than refused, and a section shows only where it has
// entries.
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { BarChart3, CalendarDays, ChartNoAxesColumn } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SavedReportsSections } from './builder/SavedReportsSections';
import './builder/notice';
import { dailyActivityKey, reportCatalogQuery } from './api';
import styles from './reports.module.css';

export function ReportCatalogScreen() {
  const { data: catalog, error } = useQuery(reportCatalogQuery);
  const user = useCurrentUser();
  const navigate = useNavigate();
  useEffect(() => {
    document.title = 'Reports — Authority Records';
  }, []);
  // A custom report just deleted, said once: the history entry's state is cleared, so Back or a reload does not repeat it.
  const noticeInState = useRouterState({ select: (s) => s.location.state.reportNotice });
  const [notice, setNotice] = useState(noticeInState);
  useEffect(() => {
    if (noticeInState !== undefined) void navigate({ to: '/reports', search: {}, state: {}, replace: true });
  }, [noticeInState, navigate]);

  const standard = catalog?.standard ?? [];
  return (
    <>
      <PageHeader eyebrow="Reports" title="Reports" meta="Standard reports and statistics for the agency" />
      <p className={styles.note}>
        Counts include only the records you may open. Each report says how it counts, and every figure lists the records
        it counted.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {hasPermission(user, Permissions.reportsRun) && (
        <p>
          <Link to="/analytics" search={{}} className={styles.inlineLink}>
            <ChartNoAxesColumn aria-hidden="true" />
            Analytics: the week at a glance, and the activity map
          </Link>
        </p>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the reports you may run" />
      ) : !catalog ? (
        <p role="status">Loading the reports…</p>
      ) : (
        <section aria-labelledby="reports-standard">
          <h2 id="reports-standard" className={styles.sectionTitle}>
            Standard reports
          </h2>
          {standard.length === 0 ? (
            <p className={styles.note}>There are no reports of records you may open.</p>
          ) : (
            <ul className={styles.catalog}>
              {standard.map((r) => (
                <li key={r.key} className={styles.catalogItem}>
                  {r.route === dailyActivityKey ? (
                    <Link to="/reports/daily-activity" search={{}} className={styles.catalogLink}>
                      <CalendarDays aria-hidden="true" />
                      {r.title}
                    </Link>
                  ) : (
                    <Link
                      to="/reports/standard/$key"
                      params={{ key: r.key }}
                      search={{}}
                      className={styles.catalogLink}
                    >
                      <BarChart3 aria-hidden="true" />
                      {r.title}
                    </Link>
                  )}
                  <p className={styles.catalogQuestion}>{r.question}</p>
                </li>
              ))}
            </ul>
          )}
        </section>
      )}
      <SavedReportsSections />
    </>
  );
}

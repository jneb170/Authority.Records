// The catalog's custom reports (spec "Saved reports and sharing"): Mine, Shared with me (shared with one of the reader's
// units, or with the agency) and, for an administrator (admin.config), the agency's other reports, so a departed
// officer's can be found (Review "PR 7", item 9). Each shows its owner, last change and sharing, and a section shows
// only where it has entries. Running a shared report needs only reports.run; building one needs reports.build.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { FilePlus2, ListChecks, Table2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { displayNamesQuery } from '../../../api/users';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { unitsQuery } from '../StandardReportScreen';
import { savedReportsQuery, type SavedReportSummary } from './api';
import { changedOn, describeSharing } from './BuilderScreen';
import { outputLabels } from './DefinitionForm';
import { keyWords } from './DefinitionSummary';
import reportStyles from '../reports.module.css';

export function SavedReportsSections() {
  const user = useCurrentUser();
  const canBuild = hasPermission(user, Permissions.reportsBuild);
  const { data: settings } = useAgencySettings();
  const { data, error } = useQuery(savedReportsQuery);
  const { data: unitList } = useQuery({ ...unitsQuery, enabled: hasPermission(user, Permissions.configRead) });
  const units = unitList?.map((u) => ({ id: u.id, label: u.name }));
  const others = [...(data?.sharedWithMe ?? []), ...(data?.others ?? [])];
  const { data: names } = useQuery({
    ...displayNamesQuery(others.map((r) => r.ownerUserId)),
    enabled: hasPermission(user, Permissions.recordsRead) && others.length > 0,
  });

  const section = (id: string, heading: string, reports: SavedReportSummary[]) =>
    reports.length > 0 && (
      <section aria-labelledby={id}>
        <h2 id={id} className={reportStyles.sectionTitle}>
          {heading} <span className={reportStyles.count}>({reports.length})</span>
        </h2>
        <ul className={reportStyles.catalog}>
          {reports.map((r) => (
            <li key={r.id} className={reportStyles.catalogItem}>
              <Link to="/reports/saved/$id" params={{ id: r.id }} className={reportStyles.catalogLink}>
                <Table2 aria-hidden="true" />
                {r.name}
              </Link>
              {r.description && <p className={reportStyles.catalogQuestion}>{r.description}</p>}
              <p className={reportStyles.note}>
                {keyWords(r.source)} · {outputLabels[r.output]} · {describeSharing({ ...r, sharedUnitIds: [] }, units)}
                {!r.isMine && ` · ${names?.[r.ownerUserId] ?? 'another user'}`} · changed{' '}
                {changedOn(r.lastChangedUtc, settings?.timeZoneId)}
              </p>
            </li>
          ))}
        </ul>
      </section>
    );

  return (
    <>
      {canBuild && (
        <p className={reportStyles.inlineLinks}>
          <Link to="/reports/builder" search={{}} className={reportStyles.inlineLink}>
            <FilePlus2 aria-hidden="true" />
            New custom report
          </Link>
          <Link to="/reports/code-groups" className={reportStyles.inlineLink}>
            <ListChecks aria-hidden="true" />
            Code groups
          </Link>
        </p>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the custom reports" />
      ) : (
        data && (
          <>
            {section('reports-mine', 'Mine', data.mine)}
            {section('reports-shared', 'Shared with me', data.sharedWithMe)}
            {section('reports-others', "The agency's other custom reports", data.others)}
          </>
        )
      )}
    </>
  );
}

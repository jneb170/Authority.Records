// The case page (GET /cases/{id}), in the removed classic page's order: summary, the incident's exceptional clearance
// still standing on a reopened case, the approval banner, the steps, solvability, tasks, activity log, the report and
// its supplements, the incident's arrests, filings and the history; and the case on an incident by the incident's record
// number, which replaces itself with the id route, or says no case is open (Documents/specs/web-cases.md, "Case page").
// The classic address /incidents/{n}/case redirects to the latter (classic retirement B17). Cases have no edit lock:
// there is no Modify here.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { FolderPlus } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PrintReportButton } from '../../components/DownloadButtons';
import { NarrativesSection } from '../../components/NarrativesSection';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { caseAttachmentOwner } from './caseAttachments';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { RestrictionsPanel } from '../../components/RestrictionsPanel';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import {
  caseByIncidentQuery,
  caseFilingsQuery,
  caseKeys,
  caseQuery,
  incidentByNumberQuery,
  openCase,
  printCaseReport,
  type CaseDetail,
} from './api';
import { caseNumber } from './CaseListScreen';
import { caseSummary } from './caseSummary';
import { useCaseSources } from './useCaseSources';
import {
  ActivitySection,
  ApprovalBanner,
  HistorySection,
  Section,
  SolvabilitySection,
  StillClearedWarning,
  SummaryCard,
  TasksSection,
} from './CaseSections';
import { CaseStatusBadge } from './CaseStatusBadge';
import { afterCaseChange, CaseSteps } from './CaseSteps';
import { supplementOwner } from './supplements';
import { showsSupplementReview, SupplementReviewPanel } from './SupplementReview';
import type { Narrative } from '../../api/narratives';
import { FilingsSection } from './FilingsSection';
import { shownName } from './filingDefendants';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import styles from './caseScreen.module.css';

export function CaseScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: detail, error } = useQuery(caseQuery(id));
  const number = detail ? caseNumber(detail.summary) : undefined;

  useEffect(() => {
    document.title = `${number ? `Case ${number}` : 'Case'} — Authority Records`;
  }, [number]);

  if (error)
    return isProblem(error, ProblemCodes.notFound) ? (
      <NotFoundScreen />
    ) : (
      <>
        <PageHeader eyebrow="Investigations" title="Case" />
        <ProblemMessage error={error} action="Could not load the case" />
      </>
    );
  if (settingsError)
    return (
      <>
        <PageHeader eyebrow="Investigations" title="Case" />
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      </>
    );
  if (!detail || !settings)
    return (
      <p className={styles.muted} aria-busy="true">
        Loading the case…
      </p>
    );
  return <CaseView detail={detail} user={user} settings={settings} />;
}

function CaseView({
  detail,
  user,
  settings,
}: {
  detail: CaseDetail;
  user: CurrentUser;
  settings: NonNullable<ReturnType<typeof useAgencySettings>['data']>;
}) {
  const s = detail.summary;
  const isSupervisor = hasPermission(user, Permissions.caseSupervise);
  // The report status, for the summary (and, in the work-log slice, whether a supplement may be written).
  // The incident is read, and linked, only for a reader who can read incidents: never a refusal on the case page.
  // A reader who sees the case only through the unit it is assigned to may not see its incident (roadmap 1.3, the owner's
  // ruling of 6 December 2026): the case says so (incidentHidden), and the incident is never asked for, since asking would
  // be recorded as a refused attempt at a restricted record.
  const readsIncidents = hasPermission(user, Permissions.incidentRead) && !detail.incidentHidden;
  const incident = useQuery({ ...incidentByNumberQuery(s.incidentRecordNumber), enabled: readsIncidents });
  const filings = useQuery(caseFilingsQuery(s.id));
  const sources = useCaseSources(detail, user);
  const queryClient = useQueryClient();
  const number = caseNumber(s);
  const ctx = {
    zone: settings.timeZoneId,
    modes: { ambiguousLocalTime: settings.ambiguousLocalTime, nonexistentLocalTime: settings.nonexistentLocalTime },
  };
  const work = { user, ctx };
  const narrativeOwner = {
    ...supplementOwner(detail, user, incident.data?.status, () => afterCaseChange(queryClient, s.id, true)),
    // Each supplement the agency reviews carries its review: its state, the steps this user may take, its history.
    renderReview: (n: Narrative, editing: boolean) =>
      showsSupplementReview(n) ? (
        <SupplementReviewPanel
          incidentId={s.incidentId}
          narrative={n}
          zone={settings.timeZoneId}
          clock={settings.timeDisplayFormat}
          editing={editing}
        />
      ) : null,
  };

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/cases" search={{}}>
              Cases
            </Link>
          </li>
          <li>
            {readsIncidents ? (
              <Link to="/incidents/$incidentId" params={{ incidentId: s.incidentId }}>
                Incident {number}
              </Link>
            ) : (
              `Incident ${number}`
            )}
          </li>
          <li aria-current="page">Case file</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Case"
        pin={{ recordType: 'Case', recordId: s.id }}
        title={number}
        summary={caseSummary(detail, sources, {
          zone: settings.timeZoneId,
          clock: settings.timeDisplayFormat,
        })}
        meta={
          <span className={styles.headerMeta}>
            <CaseStatusBadge status={s.status} />
            {detail.approval?.pending && <span className={styles.flagInfo}>Awaiting approval</span>}
            {/* A case has no restrictions of its own: its incident's decide who opens it (roadmap 1.3). */}
            {readsIncidents && (
              <RestrictionsPanel
                type="incidents"
                id={s.incidentId}
                noun="incident"
                recordKey={caseKeys.detail(s.id)}
                onAnotherPage
              />
            )}
          </span>
        }
        actions={
          <PrintReportButton
            user={user}
            readPermission={Permissions.caseRead}
            print={printCaseReport(s.id)}
            fallbackName={`case-${s.incidentRecordNumber}.pdf`}
          />
        }
        // Above the four cells, as on an incident: a request waiting for approval or returned (owner, 24 December 2026),
        // and an incident still cleared while its case is open again.
        notices={
          <div className={styles.notices}>
            <StillClearedWarning detail={detail} user={user} incident={incident.data} />
            <ApprovalBanner
              detail={detail}
              settings={settings}
              userId={user.userId}
              isSupervisor={isSupervisor}
              canClear={hasPermission(user, Permissions.incidentClear)}
              readsArrests={hasPermission(user, Permissions.arrestRead)}
            />
          </div>
        }
      />
      <div className={styles.page}>
        <SummaryCard
          readsIncidents={readsIncidents}
          detail={detail}
          settings={settings}
          userId={user.userId}
          incident={
            incident.data
              ? { id: incident.data.id, recordNumber: incident.data.recordNumber, status: incident.data.status }
              : undefined
          }
        />
        <CaseSteps
          detail={detail}
          user={user}
          ctx={ctx}
          incident={incident.data}
          incidentPending={readsIncidents && incident.isPending}
        />
        <SolvabilitySection detail={detail} settings={settings} userId={user.userId} work={work} />
        <TasksSection detail={detail} settings={settings} userId={user.userId} work={work} />
        <ActivitySection detail={detail} settings={settings} userId={user.userId} work={work} />
        {/* Left out, not a role message, for a reader who cannot read the incident or narratives. */}
        {readsIncidents && hasPermission(user, Permissions.recordsRead) && (
          <Section
            id="narratives"
            title="Report and supplements"
            lead="The original report and every supplement on the incident. A supplement written here counts as activity on the case."
          >
            <NarrativesSection
              owner={narrativeOwner}
              user={user}
              settings={settings}
              addTitleId="case-supplement-title"
              headingId="narratives-title"
            />
          </Section>
        )}
        {/* Files on the case itself (roadmap 1.8): later material after the report is closed goes here (D6). Left out
            without records.read. A case has no Modify: they change when this session may work the case (A12). */}
        {hasPermission(user, Permissions.recordsRead) && (
          <Section
            id="attachments"
            title="Case attachments"
            lead="Files on the case: later photos, statements and papers. The report's own files are on the incident."
          >
            <AttachmentsSection
              owner={caseAttachmentOwner(detail, user)}
              user={user}
              settings={settings}
              headingId="attachments-title"
            />
          </Section>
        )}
        {/* Null for a reader who cannot read arrests: the card is left out, never shown empty. */}
        {filings.data?.arrests && (
          <Section id="arrests" title="Arrests on the incident">
            {filings.data.arrests.length === 0 ? (
              <p className={styles.muted}>No arrest is linked to the incident.</p>
            ) : (
              <ul className={styles.items} aria-label="Arrests on the incident">
                {filings.data.arrests.map((a) => (
                  <li key={a.arrestId} className={styles.item}>
                    <Link to="/arrests/$arrestId" params={{ arrestId: a.arrestId }}>
                      Arrest {a.arrestNum || `#${a.recordNumber}`}
                    </Link>
                    {a.name && <> · {shownName(a.name, a.pseudonym, a.nameWithheld)}</>}
                    <span className={styles.muted}>
                      {' '}
                      · arrested{' '}
                      {formatInstant(utcInstant(a.arrestedAtUtc), settings.timeZoneId, settings.timeDisplayFormat)}
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </Section>
        )}
        <FilingsSection caseId={s.id} settings={settings} user={user} detail={detail} ctx={ctx} />
        <HistorySection detail={detail} settings={settings} userId={user.userId} />
      </div>
    </>
  );
}

/**
 * /cases/by-incident/{n}: the incident first (its 404 is "Page not found", as the classic page), then its case. A case
 * replaces this route with its own; no case is the "no case" page, with Open case for a supervisor once the report is
 * past Draft.
 */
export function CaseByIncidentScreen({ recordNumber }: { recordNumber: number }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const valid = recordNumber > 0;
  const incident = useQuery({ ...incidentByNumberQuery(recordNumber), enabled: valid });
  const found = useQuery({ ...caseByIncidentQuery(recordNumber), enabled: Boolean(incident.data) });
  const [opening, setOpening] = useState(false);
  const [openError, setOpenError] = useState<unknown>();

  const caseId = found.data?.summary.id;
  useEffect(() => {
    if (!caseId || !found.data) return;
    queryClient.setQueryData(caseKeys.detail(caseId), found.data);
    void navigate({ to: '/cases/$caseId', params: { caseId }, replace: true });
  }, [caseId, found.data, navigate, queryClient]);

  useEffect(() => {
    document.title = `Case on incident ${recordNumber} — Authority Records`;
  }, [recordNumber]);

  if (!valid) return <NotFoundScreen />;
  if (incident.error)
    return isProblem(incident.error, ProblemCodes.notFound) ? (
      <NotFoundScreen />
    ) : (
      <>
        <PageHeader eyebrow="Investigations" title="Case" />
        <ProblemMessage error={incident.error} action="Could not load the incident" />
      </>
    );
  if (found.error && !isProblem(found.error, ProblemCodes.notFound))
    return (
      <>
        <PageHeader eyebrow="Investigations" title="Case" />
        <ProblemMessage error={found.error} action="Could not load the case" />
      </>
    );
  // While a "no case" answer is being read again, show nothing: Open case on a stale answer would be refused.
  if (!incident.data || !found.error || found.isFetching)
    return (
      <p className={styles.muted} aria-busy="true">
        Loading the case…
      </p>
    );

  const inc = incident.data;
  const number = inc.details.incidentNum.trim() || `#${inc.recordNumber}`;
  const draft = inc.status === 'Draft';
  const mayOpen = hasPermission(user, Permissions.caseSupervise) && !draft;
  const open = async () => {
    setOpening(true);
    setOpenError(undefined);
    try {
      const opened = await openCase(inc.id);
      // 201 with the case, or with only { id } for a role that may open cases but not read them (the document types
      // the first only).
      const answer = opened as { summary?: { id: string }; id?: string };
      const openedId = answer.summary?.id ?? answer.id ?? '';
      await queryClient.invalidateQueries({ queryKey: caseKeys.all });
      void navigate({ to: '/cases/$caseId', params: { caseId: openedId }, replace: true });
    } catch (e) {
      setOpenError(e);
      setOpening(false);
    }
  };
  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/cases" search={{}}>
              Cases
            </Link>
          </li>
          <li>
            <Link to="/incidents/$incidentId" params={{ incidentId: inc.id }}>
              Incident {number}
            </Link>
          </li>
          <li aria-current="page">Case file</li>
        </ol>
      </nav>
      <PageHeader eyebrow="Case file" title={`No case is open on Incident ${number}`} />
      <section className={styles.card} aria-label="No case">
        {draft ? (
          <p>A case opens when the incident report is opened.</p>
        ) : mayOpen ? (
          <>
            <p>Open a case to follow this incident up. It then waits in the unassigned queue.</p>
            <Button variant="primary" onPress={() => void open()} isPending={opening}>
              <FolderPlus aria-hidden="true" />
              {opening ? 'Opening…' : 'Open case'}
            </Button>
          </>
        ) : (
          <p>A supervisor can open one for follow-up.</p>
        )}
        {openError !== undefined && <ProblemMessage error={openError} action="Could not open the case" />}
      </section>
    </>
  );
}

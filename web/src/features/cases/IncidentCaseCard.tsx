// The case on the React incident screen's "Record" aside (Documents/specs/web-cases.md, PR e): where it stands, who has
// it and what is due next, with a way in. It mirrors the classic CasePanel: Open case for case.supervise once the report
// is past Draft, the screening line, and the same reading of "no case" (404 on the by-incident read). Withheld, never
// shown empty, without case.read (rule of 2026-11-26), so the incident screen adds it with one line and no check.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { isProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { caseByIncidentQuery, caseKeys, openCase } from './api';
import { solvabilityFactors } from './caseCodes';
import { CaseStatusBadge } from './CaseStatusBadge';
import { formatAgencyDate, formatInstantDate } from './caseTime';
import styles from './IncidentCaseCard.module.css';
import { Dd, StandIn } from '../../components/Value';

export interface IncidentCaseCardProps {
  incident: { id: string; recordNumber: number; status: string };
}

export function IncidentCaseCard({ incident }: IncidentCaseCardProps) {
  const user = useCurrentUser();
  if (!hasPermission(user, Permissions.caseRead)) return null;
  return <CaseCard incident={incident} />;
}

function CaseCard({ incident }: IncidentCaseCardProps) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const settings = useAgencySettings().data;
  const draft = incident.status === 'Draft';
  // A case opens with the report, so a Draft has none: no request, no 404.
  const found = useQuery({ ...caseByIncidentQuery(incident.recordNumber), enabled: !draft });
  const [opening, setOpening] = useState(false);
  const [openError, setOpenError] = useState<unknown>();

  // Opening the report creates the case in the same save: read it again when the status changes (as CasePanel does).
  const seen = useRef(incident.status);
  useEffect(() => {
    if (seen.current === incident.status) return;
    seen.current = incident.status;
    void queryClient.invalidateQueries({ queryKey: caseKeys.byIncident(incident.recordNumber) });
  }, [incident.status, incident.recordNumber, queryClient]);

  const open = async () => {
    setOpening(true);
    setOpenError(undefined);
    try {
      const opened = (await openCase(incident.id)) as { summary?: { id: string }; id?: string };
      // 201 with the case, or only { id } for a role that may open cases but not read them.
      const caseId = opened.summary?.id ?? opened.id ?? '';
      await queryClient.invalidateQueries({ queryKey: caseKeys.all });
      void navigate({ to: '/cases/$caseId', params: { caseId } });
    } catch (e) {
      setOpenError(e);
      setOpening(false);
    }
  };

  const noCase = isProblem(found.error, ProblemCodes.notFound);
  let body;
  if (draft && !found.data) {
    body = <p className={styles.muted}>No case yet. A case opens for follow-up when the report is opened.</p>;
  } else if (found.isPending) {
    body = (
      <p className={styles.muted} aria-busy="true">
        Loading the case…
      </p>
    );
  } else if (found.error && !noCase) {
    body = <ProblemMessage error={found.error} action="Could not load the case" />;
  } else if (!found.data) {
    body =
      incident.status === 'Draft' ? (
        <p className={styles.muted}>No case yet. A case opens for follow-up when the report is opened.</p>
      ) : hasPermission(user, Permissions.caseSupervise) ? (
        <>
          <p className={styles.muted}>No case is open on this incident. Open one to screen it and assign follow-up.</p>
          {openError != null && <ProblemMessage error={openError} action="Could not open the case" />}
          <Button variant="primary" onPress={() => void open()} isDisabled={opening}>
            {opening ? 'Opening…' : 'Open case'}
          </Button>
        </>
      ) : (
        <p className={styles.muted}>No case is open on this incident. A supervisor can open one for follow-up.</p>
      );
  } else {
    const s = found.data.summary;
    const reporter = found.data.solvability?.reportedByUserId;
    const isReporter = Boolean(reporter) && reporter === user.userId;
    const factorsMissing = s.solvabilityFactors == null;
    const screening = s.awaitingScreening || !factorsMissing || isReporter;
    body = (
      <>
        <dl className={styles.facts}>
          <dt>Status</dt>
          <Dd>
            <CaseStatusBadge status={s.status} />
          </Dd>
          <dt>Investigator</dt>
          <Dd>
            {s.primaryInvestigatorName ?? <StandIn>Unassigned</StandIn>}
            {s.assignedUnitName ? <span className={styles.muted}> · {s.assignedUnitName}</span> : null}
          </Dd>
          <dt>Next due</dt>
          <Dd>
            {s.openTaskCount > 0 && s.nextTaskDueOn && (
              <span className={styles.line + (s.hasOverdueTask ? ` ${styles.warn}` : '')}>
                {s.hasOverdueTask ? 'Task overdue since' : 'Task due'} {formatAgencyDate(s.nextTaskDueOn)}
                <span className={styles.muted}>
                  {' '}
                  · {s.openTaskCount} open {s.openTaskCount === 1 ? 'task' : 'tasks'}
                </span>
              </span>
            )}
            {s.supplementDueOn && (
              <span className={styles.line + (s.isSupplementOverdue ? ` ${styles.warn}` : '')}>
                {s.isSupplementOverdue ? 'Supplement overdue since' : 'Supplement due'}{' '}
                {formatAgencyDate(s.supplementDueOn)}
              </span>
            )}
            {!(s.openTaskCount > 0 && s.nextTaskDueOn) && !s.supplementDueOn && (
              <span className={styles.muted}>Nothing due</span>
            )}
          </Dd>
          <dt>Opened</dt>
          <Dd>{settings ? formatInstantDate(s.openedAtUtc, settings.timeZoneId) : null}</Dd>
        </dl>
        {screening && (
          <p className={styles.screening}>
            {s.awaitingScreening && <>Waiting to be screened for follow-up. </>}
            {s.solvabilityFactors == null ? (
              isReporter && (
                <>
                  Solvability factors not recorded.{' '}
                  <Link to="/cases/$caseId" params={{ caseId: s.id }}>
                    Record what your report shows
                  </Link>
                </>
              )
            ) : (
              <>
                {s.solvabilityFactors.length} of {solvabilityFactors.length} solvability factors present.
              </>
            )}
          </p>
        )}
        <Link className={styles.link} to="/cases/$caseId" params={{ caseId: s.id }}>
          Open case file
        </Link>
      </>
    );
  }

  return (
    <section className={styles.card} aria-labelledby="incident-case-title">
      <h3 id="incident-case-title" className={styles.title}>
        Case
      </h3>
      {body}
    </section>
  );
}

// Reports that carry a call's number but are not linked to it (POST /incidents/possible-duplicates), each with "This is
// its report": the link decides who sees the call and is never taken off, so it asks first (roadmap 1G.0, D11 and D12).
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ExternalLink, Link2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { possibleDuplicatesQuery, type PossibleDuplicate } from '../incidents/api';
import { callGotReport, linkCall } from './api';
import styles from './calls.module.css';

/** Only a report with the call's own number, not voided, can be linked (LinkCallToReportCommand). */
export const linkable = (reports: readonly PossibleDuplicate[], linked: readonly string[] = []) =>
  reports.filter((r) => r.sameCfsNumber && r.status !== 'Voided' && !linked.includes(r.incidentId));

export function ReportsToLink({
  callId,
  callNumber,
  linked,
}: {
  callId: string;
  callNumber: string;
  linked: readonly string[];
}) {
  const { data } = useQuery(possibleDuplicatesQuery({ cfsNumber: callNumber }));
  const reports = linkable(data ?? [], linked);
  if (reports.length === 0) return null;
  return (
    <>
      <h3 className={styles.subTitle}>Reports with this call number, not linked</h3>
      <LinkableReports callId={callId} callNumber={callNumber} reports={reports} />
    </>
  );
}

export function LinkableReports({
  callId,
  callNumber,
  reports,
  onLinked,
}: {
  callId: string;
  callNumber: string;
  reports: readonly PossibleDuplicate[];
  onLinked?: (report: PossibleDuplicate) => void;
}) {
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState<PossibleDuplicate>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const link = async (report: PossibleDuplicate) => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await linkCall(callId, report.incidentId);
      onLinked?.(report);
      await callGotReport(queryClient);
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  const nameOf = (r: PossibleDuplicate) => r.incidentNum || `ID ${r.recordNumber}`;
  return (
    <>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not link the report" onDismiss={() => setProblem(undefined)} />
      )}
      <ul className={styles.reports}>
        {reports.map((r) => (
          <li key={r.incidentId}>
            <a href={`/app/incidents/${r.incidentId}`} target="_blank" rel="noopener noreferrer">
              Incident {nameOf(r)}
              <ExternalLink aria-hidden="true" className={styles.inlineIcon} />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>{' '}
            <StatusBadge status={r.status} />
            <Button isDisabled={busy} onPress={() => setAsking(r)} aria-label={`This is its report: ${nameOf(r)}`}>
              <Link2 aria-hidden="true" />
              This is its report
            </Button>
          </li>
        ))}
      </ul>
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking ? `Link call ${callNumber} to incident ${nameOf(asking)}?` : ''}
        confirmLabel="Link them"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void link(asking)}
      >
        <p>From then on only people who may read that report see the call. A link cannot be taken off.</p>
        <p>Nothing of the call is copied into the report.</p>
      </ConfirmDialog>
    </>
  );
}

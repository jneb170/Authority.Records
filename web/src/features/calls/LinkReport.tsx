// Reports that carry a call's number but are not linked to it (POST /incidents/possible-duplicates), each with "This is
// its report": the link decides who sees the call and is never taken off, so it asks first (roadmap 1G.0, D11 and D12).
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ExternalLink, Link2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { possibleDuplicatesQuery, type PossibleDuplicate } from '../incidents/api';
import { callGotReport, linkCall } from './api';
import styles from './calls.module.css';

/** Only a report with the call's own number, not voided, can be linked (LinkCallToReportCommand). */
export const linkable = (reports: readonly PossibleDuplicate[], linked: readonly string[] = []) =>
  reports.filter((r) => r.sameCfsNumber && r.status !== 'Voided' && !linked.includes(r.incidentId));

const nameOf = (r: PossibleDuplicate) => r.incidentNum || `ID ${r.recordNumber}`;

/** On a call's page: the reports with its number that are not linked yet, and the one linked just now. */
export function ReportsToLink({
  callId,
  callNumber,
  linked,
}: {
  callId: string;
  callNumber: string;
  linked: readonly string[];
}) {
  const queryClient = useQueryClient();
  const { data } = useQuery(possibleDuplicatesQuery({ cfsNumber: callNumber }));
  const reports = linkable(data ?? [], linked);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [done, setDone] = useState<string>();
  const note = useRef<HTMLParagraphElement>(null);
  const link = async (report: PossibleDuplicate) => {
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    setDone(undefined);
    try {
      await linkCall(callId, report.incidentId);
      setDone(nameOf(report));
      // Its button is about to go.
      focusWhenPresent(() => note.current);
      await callGotReport(queryClient);
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <>
      {done && (
        <p ref={note} tabIndex={-1} className={styles.note}>
          Incident {done} is linked to this call.
        </p>
      )}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not link the report" onDismiss={() => setProblem(undefined)} />
      )}
      {reports.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Reports with this call number, not linked</h3>
          <LinkableReports callNumber={callNumber} reports={reports} isBusy={busy} onLink={(r) => void link(r)} />
        </>
      )}
    </>
  );
}

/** The reports with the button that links one, once the person has said so. */
export function LinkableReports({
  callNumber,
  reports,
  isBusy,
  onLink,
}: {
  callNumber: string;
  reports: readonly PossibleDuplicate[];
  isBusy: boolean;
  onLink: (report: PossibleDuplicate) => void;
}) {
  const [asking, setAsking] = useState<PossibleDuplicate>();
  return (
    <>
      <ul className={styles.reports}>
        {reports.map((r) => (
          <li key={r.incidentId}>
            <a href={`/app/incidents/${r.incidentId}`} target="_blank" rel="noopener noreferrer">
              Incident {nameOf(r)}
              <ExternalLink aria-hidden="true" className={styles.inlineIcon} />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>{' '}
            <StatusBadge status={r.status} />
            <Button isDisabled={isBusy} onPress={() => setAsking(r)} aria-label={`This is its report: ${nameOf(r)}`}>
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
        onConfirm={() => {
          setAsking(undefined);
          if (asking) onLink(asking);
        }}
      >
        <p>From then on only people who may read that report see the call. A link cannot be taken off.</p>
        <p>Nothing of the call is copied into the report.</p>
      </ConfirmDialog>
    </>
  );
}

// What the page of what was sent, its open line and the list of records that wait or failed show the same way (roadmap 1G.0 PR 14).
import type { ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { CircleHelp, CheckCircle2, Hand, OctagonX } from 'lucide-react';
import { outcomeLabels, type LedgerLine, type LedgerOutcome } from './ledger';
import styles from './messages.module.css';

const marks: Record<LedgerOutcome, [icon: typeof Hand, tone: string | undefined]> = {
  Sent: [CheckCircle2, styles.done],
  Withheld: [Hand, undefined],
  NotConfirmed: [CircleHelp, styles.held],
  Refused: [OctagonX, styles.failed],
};

export function LedgerOutcomeMark({ outcome }: { outcome: LedgerOutcome }) {
  const [Icon, tone] = marks[outcome];
  return (
    <span className={`${styles.outcome} ${tone ?? ''}`}>
      <Icon aria-hidden="true" />
      {outcomeLabels[outcome]}
    </span>
  );
}

/** A record by its number, with the way to its page; a voided one has none. */
export function RecordLink({ id, number, isVoided }: { id: string; number: string; isVoided: boolean }): ReactNode {
  if (isVoided) return `${number} (voided)`;
  return (
    <Link to="/arrests/$arrestId" params={{ arrestId: id }} className="standaloneLink">
      {number}
    </Link>
  );
}

/**
 * A line's record: what the server gives the reader of it, and in words what it does not. A monthly report to the state by its month and number, with
 * the way to its page for who may open it: its counts come only to them.
 */
export function LineRecord({ line }: { line: LedgerLine }): ReactNode {
  if (line.stateReport)
    return line.stateReport.reports === null ? (
      line.stateReport.name
    ) : (
      <Link to="/nibrs/submissions/$submissionId" params={{ submissionId: line.id }} className="standaloneLink">
        {line.stateReport.name}
      </Link>
    );
  if (line.recordId !== null && line.recordNumber !== null)
    return <RecordLink id={line.recordId} number={line.recordNumber} isVoided={line.recordVoided} />;
  return isSealed(line) ? 'A sealed record' : 'One you may not see';
}

const isSealed = (line: LedgerLine) => line.reasons.some((r) => r.reason === 'SealedByOrder');

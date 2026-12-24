// What the message monitor's list, causes and open message show the same way: what became of a message as a shape and a
// word, and the way to the page where a cause is put right.
import { Link } from '@tanstack/react-router';
import { AlertTriangle, CheckCircle2, CircleSlash, Clock, OctagonX } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { fixPage, outcomeLabel, type MessageGroup, type Outcome } from './messages';
import styles from './messages.module.css';
import shared from './interfaces.module.css';

const icons: Record<Outcome, typeof Clock> = {
  Waiting: Clock,
  Duplicate: CircleSlash,
  Stored: CheckCircle2,
  Suggested: CheckCircle2,
  Superseded: CircleSlash,
  Held: AlertTriangle,
  Failed: OctagonX,
  Skipped: CircleSlash,
  Tested: CheckCircle2,
};

const tones: Partial<Record<Outcome, string | undefined>> = {
  Held: styles.held,
  Failed: styles.failed,
  Stored: styles.done,
  Suggested: styles.done,
  Tested: styles.done,
};

export function OutcomeMark({ outcome, messageTypeKey }: { outcome: Outcome; messageTypeKey: string }) {
  const Icon = icons[outcome];
  return (
    <span className={`${styles.outcome} ${tones[outcome] ?? ''}`}>
      <Icon aria-hidden="true" />
      {outcomeLabel(outcome, messageTypeKey)}
    </span>
  );
}

/** "Match codes" or "Match fields", for a cause that is put right there; nothing for the others. */
export function FixLink({
  connectionId,
  outcome,
  cause,
  isPrimary = false,
}: {
  connectionId: string;
  outcome: Outcome;
  cause: MessageGroup['heldCause'];
  isPrimary?: boolean;
}) {
  const canChange = hasPermission(useCurrentUser(), Permissions.interfaceConfigure);
  const page = fixPage(outcome, cause);
  if (!page) return null;
  return (
    <Link
      className={isPrimary && canChange ? shared.primaryLink : shared.secondaryLink}
      to={
        page === 'codes'
          ? '/admin/interfaces/connections/$connectionId/codes'
          : '/admin/interfaces/connections/$connectionId/fields'
      }
      params={{ connectionId }}
      search={{}}
    >
      {canChange ? 'Match' : 'See the'} {page}
    </Link>
  );
}

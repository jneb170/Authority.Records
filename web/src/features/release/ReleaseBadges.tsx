// The release area's badges. Each says its state in words (and an icon); the colour only repeats it.
import type { ReactNode } from 'react';
import {
  AlertTriangle,
  Ban,
  CheckCircle2,
  Clock,
  EyeOff,
  HelpCircle,
  Lock,
  ShieldCheck,
  UserRoundX,
} from 'lucide-react';
import type { ReleaseCopyElement } from './api';
import { isDecided } from './copyText';
import { copyStatusLabel, flagLabel, letterStatusLabel } from './labels';
import styles from './release.module.css';

/** A request's deadline flag (D9): Overdue or Due soon; nothing otherwise. */
export function FlagBadge({ flag }: { flag: string | null | undefined }) {
  const label = flagLabel(flag);
  if (!label) return null;
  const overdue = flag === 'Overdue';
  return (
    <span className={`${styles.badge} ${overdue ? styles.danger : styles.attention}`}>
      {overdue ? <AlertTriangle aria-hidden="true" /> : <Clock aria-hidden="true" />}
      {label}
    </span>
  );
}

/** A request's status, as the server words it for the agency's state. */
export function RequestStatusBadge({ status, label }: { status: string; label: string }) {
  return <span className={`${styles.badge} ${status === 'Closed' ? styles.withheld : styles.included}`}>{label}</span>;
}

export function CopyStatusBadge({ status }: { status: string }) {
  const kind = status === 'Issued' ? styles.pseudonym : status === 'Draft' ? styles.attention : styles.withheld;
  return <span className={`${styles.badge} ${kind}`}>{copyStatusLabel(status)}</span>;
}

/** A letter's status. Final and not sent stands out: nothing says it left the agency. */
export function LetterStatusBadge({ status }: { status: string }) {
  const kind =
    status === 'Sent'
      ? styles.pseudonym
      : status === 'Final'
        ? styles.danger
        : status === 'Draft'
          ? styles.attention
          : styles.withheld;
  return (
    <span className={`${styles.badge} ${kind}`}>
      {status === 'Final' && <AlertTriangle aria-hidden="true" />}
      {letterStatusLabel(status)}
    </span>
  );
}

/**
 * Where an element of a copy stands, in the words the copy's reader needs: what the law fixes first (a protected item
 * can only be withheld; a pseudonym replaces a name), then the clerk's decision, or that one is still needed.
 */
export function ElementStateBadges({ element }: { element: ReleaseCopyElement }) {
  const badges: { key: string; className: string | undefined; icon: ReactNode; text: string }[] = [];
  switch (element.protection) {
    case 'Withheld':
      badges.push({ key: 'p', className: styles.danger, icon: <Lock aria-hidden="true" />, text: 'Withheld by law' });
      // Protected since the copy was decided: not recorded until a save writes the protection (ReleaseCopy.Recheck).
      if (!isDecided(element) || element.protectionPending)
        badges.push({
          key: 'd',
          className: styles.attention,
          icon: <AlertTriangle aria-hidden="true" />,
          text: 'Not recorded yet',
        });
      break;
    case 'Pseudonym':
      badges.push({
        key: 'p',
        className: styles.pseudonym,
        icon: <UserRoundX aria-hidden="true" />,
        text: 'Pseudonym on file',
      });
      break;
    case 'Unreadable':
      badges.push({
        key: 'p',
        className: styles.withheld,
        icon: <EyeOff aria-hidden="true" />,
        text: 'You cannot read this',
      });
      break;
    case 'NeedsAgeConfirmation':
    case 'NeedsLocationConfirmation': {
      const what = element.protection === 'NeedsAgeConfirmation' ? 'Age' : 'Location';
      badges.push(
        element.confirmed
          ? {
              key: 'p',
              className: styles.included,
              icon: <ShieldCheck aria-hidden="true" />,
              text: `${what} confirmed`,
            }
          : {
              key: 'p',
              className: styles.attention,
              icon: <HelpCircle aria-hidden="true" />,
              text: `${what} to confirm`,
            },
      );
      break;
    }
  }
  if (element.protection !== 'Withheld') {
    if (element.changedSinceDecided)
      badges.push({
        key: 'd',
        className: styles.attention,
        icon: <AlertTriangle aria-hidden="true" />,
        text: 'Changed: decide again',
      });
    else if (!isDecided(element))
      badges.push({
        key: 'd',
        className: styles.attention,
        icon: <HelpCircle aria-hidden="true" />,
        text: 'Not decided',
      });
    else if (element.decision === 'Included')
      badges.push({
        key: 'd',
        className: styles.included,
        icon: <CheckCircle2 aria-hidden="true" />,
        text: element.clerkSpans.length + element.mandatorySpans.length > 0 ? 'Included, parts withheld' : 'Included',
      });
    else badges.push({ key: 'd', className: styles.withheld, icon: <Ban aria-hidden="true" />, text: 'Withheld' });
  }
  return (
    <span className={styles.badges}>
      {badges.map((b) => (
        <span key={b.key} className={`${styles.badge} ${b.className}`}>
          {b.icon}
          {b.text}
        </span>
      ))}
    </span>
  );
}

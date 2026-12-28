// Small pieces the evidence screens share: the status badge, a due date that says when it is past, the report an item was
// taken in from, and the hooks that label the agency's picklist codes.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { picklistQuery } from '../../api/lookups';
import { PrintPointer } from '../../components/PrintPointer';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { EvidencePicklists } from './api';
import { codeLabel, formatDate, isOverdue } from './display';
import { statusLabels, type EvidenceStatus } from './labels';
import styles from './evidence.module.css';

const statusTone: Record<EvidenceStatus, string | undefined> = {
  Submitted: styles.badgeWarning,
  InStorage: undefined,
  InTransit: styles.badgeWarning,
  CheckedOut: undefined,
  Missing: styles.badgeDanger,
  Disposed: styles.badgeNeutral,
};

export function StatusBadge({ status }: { status: EvidenceStatus }) {
  return <span className={[styles.badge, statusTone[status]].filter(Boolean).join(' ')}>{statusLabels[status]}</span>;
}

/** What an item told by its tag alone shows in place of a status: that, and never why (roadmap 1.20). */
export function LegalHoldBadge() {
  return <span className={`${styles.badge} ${styles.badgeWarning}`}>Legal hold</span>;
}

/** An item's status, or that it is under a legal hold where no more is told of it. */
export const ItemBadge = ({ item }: { item: { tagOnly: false; status: EvidenceStatus } | { tagOnly: true } }) =>
  item.tagOnly ? <LegalHoldBadge /> : <StatusBadge status={item.status} />;

/** A due date; past due on a checkout or a hand-off still out, it says so in words as well. */
export function DueText({ dueOn, status, today }: { dueOn: string | null; status: EvidenceStatus; today: string }) {
  if (!dueOn) return <span className={styles.muted}>—</span>;
  return (
    <span>
      {formatDate(dueOn)}
      {isOverdue(dueOn, status, today) && (
        <>
          {' '}
          <span className={`${styles.badge} ${styles.badgeDanger}`}>Overdue</span>
        </>
      )}
    </span>
  );
}

/** The report an item was taken in from, as a link to it. */
export function ReportLink({
  ownerType,
  ownerId,
  itemNumber,
}: {
  ownerType: string | null;
  ownerId: string | null;
  itemNumber: number | null;
}) {
  if (!ownerType || !ownerId) return <span className={styles.muted}>No report</span>;
  const item = itemNumber != null ? `, item ${itemNumber}` : '';
  switch (ownerType) {
    case 'Incident':
      return (
        <Link to="/incidents/$incidentId" params={{ incidentId: ownerId }} className={styles.targetLink}>
          Incident report{item}
        </Link>
      );
    case 'Arrest':
      return (
        <Link to="/arrests/$arrestId" params={{ arrestId: ownerId }} className={styles.targetLink}>
          Arrest report{item}
        </Link>
      );
    case 'Citation':
      return (
        <Link to="/citations/$citationId" params={{ citationId: ownerId }} className={styles.targetLink}>
          Citation{item}
        </Link>
      );
    default:
      return <span>{ownerType}</span>;
  }
}

/**
 * Labels for the agency's evidence picklist codes. Without picklist.read nothing is asked, and a code shows as itself (the
 * server sends codes, not their words).
 */
export function useEvidenceLabels() {
  const user = useCurrentUser();
  const enabled = hasPermission(user, Permissions.picklistRead);
  const categories = useQuery({ ...picklistQuery(EvidencePicklists.category), enabled });
  const packaging = useQuery({ ...picklistQuery(EvidencePicklists.packaging), enabled });
  const parties = useQuery({ ...picklistQuery(EvidencePicklists.party), enabled });
  const purposes = useQuery({ ...picklistQuery(EvidencePicklists.purpose), enabled });
  return {
    category: codeLabel(categories.data),
    packaging: codeLabel(packaging.data),
    party: codeLabel(parties.data),
    purpose: codeLabel(purposes.data),
  };
}

/**
 * What a browser print of an evidence screen prints: only a pointer (spec, "React screens"). Labels and the chain of custody
 * for court are logged prints of their own (PRs 7a and 7b), never a print of a page.
 */
export function EvidencePrintPointer() {
  return (
    <PrintPointer recordName="evidence">
      Evidence labels and the chain of custody for court are printed as logged documents of their own, never from this
      page.
    </PrintPointer>
  );
}

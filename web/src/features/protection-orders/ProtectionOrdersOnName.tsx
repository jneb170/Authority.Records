// The protection orders on a person's name record (roadmap 1.18, the name section; web/src/features/names/
// profileSections.tsx): their side of each order, its status and what it forbids, in force first. Shown only to a user
// who may read protection orders: anyone else sees nothing at all, never "none" (a withheld type is not shown empty).
// Nothing confidential is in it. A restricted item (roadmap 1.3, decision 6c: an order in force on a person hidden from
// this reader whose name matches this one) is its sentence alone, first: no number, side, type, status or link, and the
// server sends one at most, so it gives no count.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import { protectionOrdersOnNameQuery, type ProtectionOrderOnName } from './api';
import { OrderStatus } from './OrderStatus';
import { personText } from './ProtectionOrderListScreen';
import { PlaceList } from './orderSections';
import { custodyKindLabel, roleLabel, serviceLabel } from './labels';
import styles from './protectionOrders.module.css';

export function ProtectionOrdersOnName({ nameId }: { nameId: string }) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.protectionOrderRead);
  const { data: orders, error } = useQuery({ ...protectionOrdersOnNameQuery(nameId), enabled: canRead });
  if (!canRead) return null;

  return (
    <section className={styles.card} aria-labelledby="name-protection-orders">
      <h2 id="name-protection-orders" tabIndex={-1} className={styles.cardTitle}>
        Protection orders
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the protection orders" />
      ) : !orders ? (
        <p className={styles.muted}>Loading the protection orders…</p>
      ) : orders.length === 0 ? (
        <p className={styles.empty}>No protection orders on record for this person in this agency.</p>
      ) : (
        <ul className={styles.list}>
          {orders.map((o, i) =>
            !isListed(o) ? (
              // A restricted item has no id: its place in the server's order is its key.
              <li key={`restricted-${i}`}>
                <p className={styles.order}>
                  <strong>Restricted order on file</strong>
                </p>
                <p>{o.statusSentence}</p>
              </li>
            ) : (
              <li key={o.id}>
                <p className={styles.order}>
                  <Link className="standaloneLink" to="/protection-orders/$orderId" params={{ orderId: o.id }}>
                    Order #{o.recordNumber}
                  </Link>
                  <span>{o.typeLabel}</span>
                  <OrderStatus status={o.status} inForce={o.inForce} expiringSoon={o.expiringSoon} />
                  <span className={styles.muted}>
                    {roleLabel(o.role)} · Service: {serviceLabel(o.serviceState)}
                  </span>
                </p>
                <p>{o.statusSentence}</p>
                {o.otherParties.length > 0 && (
                  <p>
                    {o.role === 'Restrained' ? 'Protects: ' : 'Other parties: '}
                    {o.otherParties.map((p) => personText(p)).join('; ')}
                  </p>
                )}
                {o.conditions.length > 0 && <p>Conditions: {o.conditions.join('; ')}</p>}
                {o.places.length > 0 && <PlaceList places={o.places} />}
                {o.custody && !o.custody.withdrawal && (
                  <p className={styles.muted}>
                    Recorded as {custodyKindLabel(o.custody.kind).toLowerCase()} from {o.custody.occurredOn}.
                  </p>
                )}
                {o.advisories.map((a) => (
                  <p key={a.code} className={styles.muted}>
                    {a.message}
                  </p>
                ))}
              </li>
            ),
          )}
        </ul>
      )}
      <p className={styles.note}>
        Per this agency's records. Confirm an order in your state's system or NCIC, or with the issuing court, before
        acting on it.
      </p>
    </section>
  );
}

type ListedOrder = ProtectionOrderOnName & {
  id: string;
  recordNumber: number;
  role: NonNullable<ProtectionOrderOnName['role']>;
  status: NonNullable<ProtectionOrderOnName['status']>;
  serviceState: NonNullable<ProtectionOrderOnName['serviceState']>;
};

/** An order the reader may open: every item but the restricted one carries its id, number, side, status and service. */
function isListed(o: ProtectionOrderOnName): o is ListedOrder {
  return (
    !o.restricted &&
    o.id != null &&
    o.recordNumber != null &&
    o.role != null &&
    o.status != null &&
    o.serviceState != null
  );
}

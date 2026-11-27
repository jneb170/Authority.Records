// One protection order, read only (Documents/specs/1.18-protection-orders.md, "Screens": the status sentence first).
// The server works out the status for the agency's today and writes the sentence; the screen only shows it. Entry,
// correction and the history's actions come in the next slice.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { displayNamesQuery } from '../locations/api';
import { protectionOrderQuery } from './api';
import { OrderStatus } from './OrderStatus';
import { Conditions, History, OrderFacts, Parties, Service, historyUserIds } from './orderSections';
import { serviceLabel } from './labels';
import styles from './protectionOrders.module.css';

export function ProtectionOrderScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const { data: order, error } = useQuery(protectionOrderQuery(id));
  // Who recorded, served and withdrew, by name: only for a caller who may read the record pages' user names.
  const userIds = order ? historyUserIds(order) : [];
  const { data: names } = useQuery({
    ...displayNamesQuery(userIds),
    enabled: hasPermission(user, Permissions.recordsRead) && userIds.length > 0,
  });

  useEffect(() => {
    document.title = order
      ? `Protection order #${order.recordNumber} — Authority Records`
      : 'Protection order — Authority Records';
  }, [order]);

  if (error) return <ProblemMessage error={error} action="Could not load the protection order" />;
  if (!order) return <p className={styles.muted}>Loading the protection order…</p>;

  return (
    <>
      <PageHeader
        eyebrow="Protection order"
        title={`Protection order #${order.recordNumber}`}
        meta={order.typeLabel ?? undefined}
      />
      <div className={styles.stack}>
        <section className={styles.card} aria-labelledby="order-status">
          <h2 id="order-status" className={styles.cardTitle}>
            Status
          </h2>
          <p className={styles.order}>
            <OrderStatus status={order.status} inForce={order.inForce} expiringSoon={order.expiringSoon} />
            <span className={styles.muted}>Service: {serviceLabel(order.serviceState)}</span>
          </p>
          <p className={styles.sentence}>{order.statusSentence}</p>
          {order.advisories.length > 0 && (
            <>
              <h3 className={styles.subTitle}>Check</h3>
              <ul className={styles.advisories}>
                {order.advisories.map((a) => (
                  <li key={a.code}>{a.message}</li>
                ))}
              </ul>
            </>
          )}
          <p className={styles.note}>
            Per this agency's records. Confirm the order in TCIC or NCIC, or with the issuing court, before acting on
            it.
          </p>
        </section>
        <OrderFacts order={order} />
        <Parties order={order} />
        <Conditions order={order} />
        <Service order={order} names={names} />
        <History order={order} names={names} />
      </div>
    </>
  );
}

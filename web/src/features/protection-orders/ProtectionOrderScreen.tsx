// One protection order, read only (Documents/specs/1.18-protection-orders.md, "Screens": the status sentence first).
// The server works out the status for the agency's today and writes the sentence; the screen only shows it. Entry,
// correction and the history's actions come in the next slice.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { displayNamesQuery } from '../locations/api';
import { protectionOrderByNumberQuery, protectionOrderOptionsQuery, protectionOrderQuery } from './api';
import { HistoryActions } from './HistoryActions';
import { OrderEditor } from './OrderEditor';
import { OrderStatus } from './OrderStatus';
import { Conditions, History, OrderFacts, Parties, Service, historyUserIds } from './orderSections';
import { serviceLabel } from './labels';
import styles from './protectionOrders.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';

export function ProtectionOrderScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const { data: order, error } = useQuery(protectionOrderQuery(id));
  // The lock timeout is the agency's (the editor waits for it, never guesses one).
  const { data: settings } = useAgencySettings();
  // The history's lists (service methods), only for someone who may add to it.
  const mayAdd =
    hasPermission(user, Permissions.protectionOrderServe) || hasPermission(user, Permissions.protectionOrderWrite);
  const { data: options } = useQuery({ ...protectionOrderOptionsQuery(), enabled: mayAdd });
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

  if (error instanceof ApiProblem && error.code === ProblemCodes.notFound) return <OrderNotFound />;
  // A failed read again (offline, a server error, on focus) keeps the order on screen, with any unsaved correction; a
  // first load shows the error, and so does a refusal (401, 403): the server decides who may see the record. As the
  // warrant page does.
  const refused = error instanceof ApiProblem && (error.status === 401 || error.status === 403);
  if (error && (!order || refused))
    return <ProblemMessage error={error} action="Could not load the protection order" />;
  if (!order) return <p className={styles.muted}>Loading the protection order…</p>;

  const facts = (
    <>
      <OrderFacts order={order} />
      <Parties order={order} />
      <Conditions order={order} />
    </>
  );

  return (
    <>
      <PageHeader
        eyebrow="Protection order"
        title={`Protection order #${order.recordNumber}`}
        meta={order.typeLabel ?? undefined}
      />
      <div className={styles.stack}>
        {error ? (
          <StatusMessage kind="warning">
            Could not read the protection order again, so this is what was read last: it may be out of date. Confirm it
            before acting, and try again shortly.
          </StatusMessage>
        ) : null}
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
            Per this agency's records. Confirm the order in your state's system or NCIC, or with the issuing court,
            before acting on it.
          </p>
        </section>
        {/* Keyed by the order: nothing typed, shown or asked for on one order carries over to the next. */}
        {settings ? <OrderEditor key={order.id} order={order} settings={settings} view={facts} /> : facts}
        <Service order={order} names={names} />
        <History order={order} names={names} />
        {settings && options && <HistoryActions order={order} options={options} timeZoneId={settings.timeZoneId} />}
      </div>
    </>
  );
}

/** An order by its record number (the audit log links this way): opens it by id, replacing the address. */
export function ProtectionOrderByNumberScreen({ recordNumber }: { recordNumber: string }) {
  const n = /^\d{1,18}$/.test(recordNumber) ? Number(recordNumber) : NaN;
  const { data, error } = useQuery({ ...protectionOrderByNumberQuery(n), enabled: Number.isSafeInteger(n) });
  const navigate = useNavigate();
  useEffect(() => {
    if (data) void navigate({ to: '/protection-orders/$orderId', params: { orderId: data.id }, replace: true });
  }, [data, navigate]);
  if (!Number.isSafeInteger(n) || (error instanceof ApiProblem && error.code === ProblemCodes.notFound))
    return <OrderNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the protection order" />;
  return <p aria-busy="true">Loading the protection order…</p>;
}

/** Another agency's order, a deleted one, or none: the API cannot tell them apart and neither does the screen. */
function OrderNotFound() {
  useEffect(() => {
    document.title = 'Protection order not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Protection orders"
        title="Protection order not found"
        meta="There is no protection order at this address, or it is not in your agency."
      />
      <OtherAgencyHint />
    </>
  );
}

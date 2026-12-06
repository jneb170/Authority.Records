// The parts of the order page (ProtectionOrderScreen.tsx), read only. Nothing here is confidential (D11): a protected
// person's contact details and the places' descriptions are never in the order's view, and the restrained person's
// address and a place of service are withheld by the server when they name a protected address.
import type { ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import type { ProtectionOrder } from './api';
import {
  appliesToLabel,
  custodyKindLabel,
  distanceUnitLabel,
  expiryReasonLabel,
  expiryText,
  outcomeLabel,
  placeKindLabel,
  relationLabel,
  roleLabel,
  sourceLabel,
  terminationKindLabel,
} from './labels';
import styles from './protectionOrders.module.css';

type Schemas = components['schemas'];
type Names = Record<string, string> | undefined;

export function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}

export function Facts({ children }: { children: ReactNode }) {
  return <dl className={styles.facts}>{children}</dl>;
}

/** A labelled value; an empty one says "None" in muted text rather than leaving a gap. */
export function Fact({ label, mono, children }: { label: string; mono?: boolean; children?: ReactNode }) {
  const empty = children === undefined || children === null || children === '' || children === false;
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd className={empty ? styles.empty : mono ? styles.mono : undefined}>{empty ? 'None' : children}</dd>
    </div>
  );
}

export function addressText(a: Schemas['PostalAddress'] | null | undefined): string | undefined {
  if (!a) return undefined;
  const line = [a.street, a.city, [a.state, a.zip].filter(Boolean).join(' '), a.county ? `${a.county} County` : null]
    .filter(Boolean)
    .join(', ');
  return line || undefined;
}

/** A user a record names, by name where the caller may see it, else "a user of the agency". */
const userText = (names: Names, id: string | null | undefined) =>
  id ? (names?.[id] ?? 'A user of the agency') : undefined;

export function OrderFacts({ order }: { order: ProtectionOrder }) {
  const user = useCurrentUser();
  // The server answers no link both when none is recorded and when the caller cannot read that type: the row is shown
  // only to a reader of the type, so a withheld link never reads as "None".
  const canReadIncidents = hasPermission(user, Permissions.incidentRead);
  const canReadArrests = hasPermission(user, Permissions.arrestRead);
  return (
    <Card id="order-facts" title="The order">
      <Facts>
        <Fact label="Type">{order.typeLabel}</Fact>
        <Fact label="Issuing court">{order.issuingCourtName}</Fact>
        <Fact label="Court ORI" mono>
          {order.issuingCourtOri}
        </Fact>
        <Fact label="Issuing state">{order.issuingState}</Fact>
        <Fact label="Judge or magistrate">{order.judgeName}</Fact>
        <Fact label="Court case #" mono>
          {order.courtCaseNumber}
        </Fact>
        <Fact label="Issued">{order.issuedOn}</Fact>
        <Fact label="In effect from">{order.effectiveOn}</Fact>
        <Fact label="Expires">{expiryText(order.expiryKind, order.expiresOn, order.expiresAtTime)}</Fact>
        <Fact label="Received">{`${order.receivedOn}, from ${sourceLabel(order.receivedFrom).toLowerCase()}`}</Fact>
        <Fact label="Restrained person's address">
          {order.restrainedJuvenileDetailsWithheld
            ? 'Withheld: the restrained person was a juvenile when the order was issued. Only users who may see juvenile records read it.'
            : order.restrainedAddressWithheld
              ? "Withheld: it is a protected person's address. It is read with the confidential details."
              : addressText(order.restrainedAddress)}
        </Fact>
        <Fact label="Other terms">{order.otherTerms}</Fact>
        {canReadIncidents && (
          <Fact label="Incident">
            {order.linkedIncident && (
              <Link to="/incidents/$incidentId" params={{ incidentId: order.linkedIncident.id }}>
                Incident #{order.linkedIncident.recordNumber}
              </Link>
            )}
          </Fact>
        )}
        {canReadArrests && (
          <Fact label="Arrest">
            {order.linkedArrest && (
              <Link to="/arrests/$arrestId" params={{ arrestId: order.linkedArrest.id }}>
                Arrest #{order.linkedArrest.recordNumber}
              </Link>
            )}
          </Fact>
        )}
      </Facts>
      {order.hasConfidentialDetails && (
        <p className={styles.note}>
          Confidential details are recorded for this order (a protected person's contact details or a place's
          description). They are shown only to users who may read confidential details.
        </p>
      )}
    </Card>
  );
}

export function Parties({ order }: { order: ProtectionOrder }) {
  return (
    <Card id="order-parties" title="Parties">
      <ul className={styles.list}>
        {order.parties.map((p) => (
          <li key={p.id}>
            <strong>{roleLabel(p.role)}: </strong>
            {/* The server withholds a name from a caller who cannot read names: then no link to a page they cannot open. A
                party whose name record the caller may not open (only a juvenile subject, roadmap 1.3 D15) is named with no
                record number: the order shows who it is, and there is no link to the record. */}
            {p.nameRecordNumber ? (
              <Link to="/names/$nameId" params={{ nameId: p.nameId }}>
                {p.displayName ?? `Name #${p.nameRecordNumber}`}
              </Link>
            ) : (
              (p.displayName ?? 'Name withheld')
            )}
            {p.nameAsOnOrder && <> (on the order: {p.nameAsOnOrder})</>}
            {p.relationshipLabel && <>, {p.relationshipLabel.toLowerCase()}</>}
            {partyFlags(p).length > 0 && <span className={styles.muted}> · {partyFlags(p).join(' · ')}</span>}
          </li>
        ))}
      </ul>
    </Card>
  );
}

function partyFlags(p: Schemas['ProtectionOrderPartyDto']) {
  return [
    p.courtExcludedDetails && 'Court excluded identifying details',
    p.applicantAddressProtected && "Applicant's address protected",
    p.pseudonymOnFile && 'Pseudonym on file',
    p.addressConfidentialityParticipant && 'Address Confidentiality Program participant',
  ].filter((x): x is string => Boolean(x));
}

export function Conditions({ order }: { order: ProtectionOrder }) {
  return (
    <Card id="order-conditions" title="Conditions and protected places">
      {order.conditions.length === 0 ? (
        <p className={styles.empty}>No conditions recorded.</p>
      ) : (
        <ul className={styles.list}>
          {order.conditions.map((c) => (
            <li key={c.conditionId}>
              <strong>{c.label ?? c.value ?? 'Condition'}</strong>{' '}
              <span className={styles.mono}>(PCO {c.ncicCode})</span>
              {', binds '}
              {appliesToLabel(c.appliesTo).toLowerCase()}
              {c.details && <>: {c.details}</>}
            </li>
          ))}
        </ul>
      )}
      <h3 className={styles.subTitle}>Protected places</h3>
      <PlaceList places={order.places} />
    </Card>
  );
}

export function PlaceList({ places }: { places: Schemas['ProtectionOrderPlaceDto'][] }) {
  if (places.length === 0) return <p className={styles.empty}>No protected places recorded.</p>;
  return (
    <ul className={styles.list}>
      {places.map((p) => (
        <li key={p.id}>
          {placeKindLabel(p.kind)}
          {p.minimumDistance !== null &&
            `: stay at least ${p.minimumDistance} ${distanceUnitLabel(p.distanceUnit) || ''} away`.trimEnd()}
          {p.descriptionOmittedByCourt && <span className={styles.muted}> · description omitted by the court</span>}
          {p.hasDescription && <span className={styles.muted}> · description recorded (confidential)</span>}
        </li>
      ))}
    </ul>
  );
}

/** Another order of the agency, linked; one the server gives no number for (deleted, or not visible) is said in words. */
function OtherOrder({ id, number }: { id: string; number: number | null }) {
  if (number === null) return <>an order you cannot see</>;
  return (
    <Link to="/protection-orders/$orderId" params={{ orderId: id }}>
      order #{number}
    </Link>
  );
}

function Withdrawn({ w, names }: { w: Schemas['ProtectionOrderWithdrawalDto'] | null; names: Names }) {
  if (!w) return null;
  return (
    <span className={styles.withdrawn}>
      {' '}
      · Withdrawn by {userText(names, w.byUserId)}: {w.reason}
    </span>
  );
}

/** The users a history names, for GET /users/display-names. */
export function historyUserIds(order: ProtectionOrder): string[] {
  const h = order.history;
  const entries = [...h.service, ...h.modifications, ...h.expiryChanges, ...h.custodyNotices, ...h.terminations];
  return [
    ...entries.map((e) => e.recordedByUserId),
    ...h.service.map((e) => e.servedByUserId),
    ...[...h.service, ...h.modifications, ...h.custodyNotices, ...h.terminations].map((e) => e.withdrawal?.byUserId),
  ].filter((x): x is string => Boolean(x));
}

export function Service({ order, names }: { order: ProtectionOrder; names: Names }) {
  const entries = order.history.service;
  const modified = new Map(order.history.modifications.map((m) => [m.id, m.modifiedOn]));
  return (
    <Card id="order-service" title="Service">
      {entries.length === 0 ? (
        <p className={styles.empty}>No service recorded.</p>
      ) : (
        <ul className={styles.list}>
          {entries.map((e) => (
            <li key={e.id} className={e.withdrawal ? styles.withdrawn : undefined}>
              <strong>{outcomeLabel(e.outcome)}</strong> {e.servedOn}
              {e.servedAtTime && ` at ${e.servedAtTime.slice(0, 5)}`}
              {e.modificationId && ` (the modification of ${modified.get(e.modificationId) ?? 'a later date'})`}
              {e.methodLabel && `, ${e.methodLabel.toLowerCase()}`}
              {(e.servedByUserId || e.servedByText) && `, by ${userText(names, e.servedByUserId) ?? e.servedByText}`}
              {e.placeWithheld ? (
                <span className={styles.muted}>
                  {order.restrainedJuvenileDetailsWithheld
                    ? " · place withheld (a protected address, or the restrained person's while they are withheld as a juvenile's)"
                    : ' · place withheld (a protected address)'}
                </span>
              ) : (
                e.place && `, at ${e.place}`
              )}
              {e.notes && <>. {e.notes}</>}
              <Withdrawn w={e.withdrawal} names={names} />
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

export function History({ order, names }: { order: ProtectionOrder; names: Names }) {
  const h = order.history;
  const any =
    h.modifications.length +
      h.expiryChanges.length +
      h.custodyNotices.length +
      h.terminations.length +
      h.relatedOrders.length >
    0;
  return (
    <Card id="order-history" title="History">
      {!any && (
        <p className={styles.empty}>
          No modifications, expiry changes, custody notices, terminations or related orders.
        </p>
      )}
      {h.terminations.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Termination</h3>
          <ul className={styles.list}>
            {h.terminations.map((t) => (
              <li key={t.id} className={t.withdrawal ? styles.withdrawn : undefined}>
                <strong>{terminationKindLabel(t.kind)}</strong> from {t.effectiveOn} (received {t.receivedOn} from{' '}
                {sourceLabel(t.receivedFrom).toLowerCase()})
                {t.supersedingOrderId && (
                  <>
                    , superseded by <OtherOrder id={t.supersedingOrderId} number={t.supersedingOrderRecordNumber} />
                  </>
                )}
                {t.courtText && <>. {t.courtText}</>}
                {t.note && <>. {t.note}</>}
                <Withdrawn w={t.withdrawal} names={names} />
              </li>
            ))}
          </ul>
        </>
      )}
      {h.modifications.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Court modifications</h3>
          <ul className={styles.list}>
            {h.modifications.map((m) => (
              <li key={m.id} className={m.withdrawal ? styles.withdrawn : undefined}>
                <strong>{m.modifiedOn}</strong> (received {m.receivedOn} from{' '}
                {sourceLabel(m.receivedFrom).toLowerCase()}){m.summary && <>: {m.summary}</>}
                {m.courtText && <>. {m.courtText}</>}
                <Withdrawn w={m.withdrawal} names={names} />
              </li>
            ))}
          </ul>
        </>
      )}
      {h.expiryChanges.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Expiry changes</h3>
          <ul className={styles.list}>
            {h.expiryChanges.map((c) => (
              <li key={c.id}>
                <strong>{expiryReasonLabel(c.reason)}</strong>: from{' '}
                {expiryText(c.previousKind, c.previousExpiresOn, c.previousExpiresAtTime).toLowerCase()} to{' '}
                {expiryText(c.newKind, c.newExpiresOn, c.newExpiresAtTime).toLowerCase()} (received {c.receivedOn} from{' '}
                {sourceLabel(c.receivedFrom).toLowerCase()}, recorded by {userText(names, c.recordedByUserId)})
                {c.note && <>. {c.note}</>}
              </li>
            ))}
          </ul>
        </>
      )}
      {h.custodyNotices.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Custody notices</h3>
          <ul className={styles.list}>
            {h.custodyNotices.map((n) => (
              <li key={n.id} className={n.withdrawal ? styles.withdrawn : undefined}>
                <strong>{custodyKindLabel(n.kind)}</strong> {n.occurredOn} (received {n.receivedOn} from{' '}
                {sourceLabel(n.receivedFrom).toLowerCase()}){n.note && <>. {n.note}</>}
                <Withdrawn w={n.withdrawal} names={names} />
              </li>
            ))}
          </ul>
        </>
      )}
      {h.relatedOrders.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Related orders</h3>
          <ul className={styles.list}>
            {h.relatedOrders.map((r) => (
              <li key={r.linkId}>
                {relationLabel(r.kind, r.incoming)} <OtherOrder id={r.otherOrderId} number={r.otherRecordNumber} />
                {r.note && <>: {r.note}</>}
              </li>
            ))}
          </ul>
        </>
      )}
    </Card>
  );
}

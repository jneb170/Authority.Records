// The order's confidential details on its page (D11), for holders of protection-order.confidential only: the protected
// people's addresses, phones, workplaces and schools, the places' descriptions, the restrained person's address when it
// is a protected person's, and the places of service that name one. Nothing is read until the holder asks ("Show"), as
// each read is its own entry in the access audit; while the order is being corrected under its lock, what was shown can
// be edited, and the correction's Save sends it too (OrderEditor).
import type { ReactNode } from 'react';
import type { FieldPath, UseFormReturn } from 'react-hook-form';
import { EyeOff, ShieldAlert } from 'lucide-react';
import type { components } from '../../api/schema.gen';
import { Button } from '../../components/Button';
import { Form, FormTextField } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import type { ProtectionOrder } from './api';
import {
  ConfidentialLimits,
  type ConfidentialDetails as Details,
  type ConfidentialFormValues,
} from './confidentialForm';
import { placeKindLabel } from './labels';
import { Limits } from './orderForm';
import styles from './protectionOrders.module.css';

type PostalAddress = components['schemas']['PostalAddress'];

/** An address on one line, the parts recorded only. */
export function addressText(a: PostalAddress | null | undefined): string {
  if (!a) return '';
  const place = [a.state, a.zip].filter(Boolean).join(' ');
  return [a.street, a.city, place, a.county ? `${a.county} County` : null].filter(Boolean).join(', ');
}

function partyName(order: ProtectionOrder, partyId: string): string {
  const p = order.parties.find((x) => x.id === partyId);
  if (!p) return 'A protected person';
  if (p.displayName) return p.displayName;
  return p.nameRecordNumber ? `Name #${p.nameRecordNumber}` : 'Name withheld';
}

export function ConfidentialDetails({
  order,
  shown,
  onShow,
  onHide,
  details,
  error,
  isLoading,
  editing,
  isReadOnly,
  form,
  formId,
  onSubmit,
}: {
  order: ProtectionOrder;
  /** The holder asked to see them. */
  shown: boolean;
  onShow: () => void;
  onHide: () => void;
  details: Details | undefined;
  error: unknown;
  isLoading: boolean;
  /** The order is being corrected under its lock, and the details were read: they are fields. */
  editing: boolean;
  /** Fields kept on screen after an edit that ended unsaved. */
  isReadOnly: boolean;
  form: UseFormReturn<ConfidentialFormValues>;
  formId: string;
  /** Enter in a field saves, as in the correction's own form. */
  onSubmit: () => void;
}) {
  return (
    <section className={styles.card} aria-labelledby="order-confidential">
      <h2 id="order-confidential" className={styles.cardTitle}>
        <ShieldAlert aria-hidden="true" className={styles.titleIcon} />
        Confidential details
      </h2>
      {!shown ? (
        <>
          <p className={styles.note}>
            The protected people's addresses, phones, workplaces and schools, and the places' descriptions
            {order.restrainedAddressWithheld
              ? ", with the restrained person's address, which is a protected person's"
              : ''}
            . {order.hasConfidentialDetails ? 'Some are recorded.' : 'None are recorded.'} Each time they are shown is
            recorded in the access audit.
          </p>
          <div className={styles.actions}>
            <Button variant="secondary" onPress={onShow}>
              Show confidential details
            </Button>
          </div>
        </>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the confidential details" />
      ) : isLoading || !details ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the confidential details…
        </p>
      ) : (
        <>
          {details.restrainedAddress && order.restrainedAddressWithheld && (
            <p>
              <strong>The restrained person's address</strong> (a protected person's, withheld from other readers):{' '}
              {addressText(details.restrainedAddress)}
            </p>
          )}
          {details.advisories.length > 0 && (
            <ul className={styles.advisories}>
              {details.advisories.map((a) => (
                <li key={a.code}>{a.message}</li>
              ))}
            </ul>
          )}
          {editing ? (
            <Form
              id={formId}
              label="The confidential details"
              onSubmit={(e) => {
                e.preventDefault();
                if (!isReadOnly) onSubmit();
              }}
            >
              <Fields order={order} form={form} formId={formId} isReadOnly={isReadOnly} />
            </Form>
          ) : (
            <View order={order} details={details} />
          )}
          {!editing && (
            <div className={styles.actions}>
              <Button variant="quiet" onPress={onHide}>
                <EyeOff aria-hidden="true" />
                Hide confidential details
              </Button>
            </div>
          )}
        </>
      )}
    </section>
  );
}

function Line({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

function View({ order, details }: { order: ProtectionOrder; details: Details }) {
  const protectedParties = order.parties.filter((p) => p.role === 'Protected');
  return (
    <>
      <h3 className={styles.subTitle}>Protected persons</h3>
      {protectedParties.length === 0 ? (
        <p className={styles.empty}>No protected person on the order.</p>
      ) : (
        protectedParties.map((p) => {
          const c = details.contacts.find((x) => x.partyId === p.id);
          const none =
            !c || (!c.address && !c.phone && !c.workplaceName && !c.workplaceAddress && !c.childCareOrSchool);
          return (
            <div key={p.id} className={styles.entry}>
              <p>
                <strong>{partyName(order, p.id)}</strong>
              </p>
              {none ? (
                <p className={styles.empty}>Nothing recorded.</p>
              ) : (
                <dl className={styles.facts}>
                  {c.address && <Line label="Address">{addressText(c.address)}</Line>}
                  {c.phone && <Line label="Phone">{c.phone}</Line>}
                  {c.workplaceName && <Line label="Workplace">{c.workplaceName}</Line>}
                  {c.workplaceAddress && <Line label="Workplace address">{addressText(c.workplaceAddress)}</Line>}
                  {c.childCareOrSchool && <Line label="Child care or school">{c.childCareOrSchool}</Line>}
                </dl>
              )}
            </div>
          );
        })
      )}
      <h3 className={styles.subTitle}>Protected places</h3>
      {order.places.length === 0 ? (
        <p className={styles.empty}>No protected place on the order.</p>
      ) : (
        <ul className={styles.list}>
          {order.places.map((p) => (
            <li key={p.id}>
              {placeKindLabel(p.kind)}:{' '}
              {details.places.find((x) => x.placeId === p.id)?.description ?? (
                <span className={styles.muted}>no description recorded</span>
              )}
            </li>
          ))}
        </ul>
      )}
      {details.servicePlaces.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Places of service at a protected address</h3>
          <ul className={styles.list}>
            {details.servicePlaces.map((s) => {
              const entry = order.history.service.find((e) => e.id === s.serviceEntryId);
              return (
                <li key={s.serviceEntryId}>
                  {entry ? `${entry.servedOn}: ` : ''}
                  {s.place}
                </li>
              );
            })}
          </ul>
        </>
      )}
    </>
  );
}

function Fields({
  order,
  form,
  formId,
  isReadOnly,
}: {
  order: ProtectionOrder;
  form: UseFormReturn<ConfidentialFormValues>;
  formId: string;
  isReadOnly: boolean;
}) {
  const { control, getValues } = form;
  const field = (name: FieldPath<ConfidentialFormValues>, label: string, maxLength: number) => (
    <FormTextField
      formId={formId}
      name={name}
      control={control}
      label={label}
      maxLength={maxLength}
      isReadOnly={isReadOnly}
    />
  );
  const address = (prefix: `contacts.${number}.home` | `contacts.${number}.work`, what: string) => (
    <div className={styles.grid}>
      {field(`${prefix}.street`, `${what}: street`, Limits.street)}
      {field(`${prefix}.city`, `${what}: city`, Limits.city)}
      {field(`${prefix}.state`, `${what}: state`, 2)}
      {field(`${prefix}.zip`, `${what}: ZIP code`, Limits.zip)}
      {field(`${prefix}.county`, `${what}: county`, Limits.county)}
    </div>
  );
  const contacts = getValues('contacts');
  const places = getValues('places');
  return (
    <>
      <p className={styles.note}>
        Saved with the correction. A person or place added in this correction gets its details once the correction is
        saved.
      </p>
      <h3 className={styles.subTitle}>Protected persons</h3>
      {contacts.length === 0 && <p className={styles.empty}>No protected person on the order.</p>}
      {contacts.map((c, i) => (
        <fieldset key={c.partyId} className={styles.entry}>
          <legend>
            <strong>{partyName(order, c.partyId)}</strong>
          </legend>
          {address(`contacts.${i}.home`, 'Address')}
          <div className={styles.grid}>
            {field(`contacts.${i}.phone`, 'Phone', ConfidentialLimits.phone)}
            {field(`contacts.${i}.workplaceName`, 'Workplace', ConfidentialLimits.workplaceName)}
          </div>
          {address(`contacts.${i}.work`, 'Workplace address')}
          {field(`contacts.${i}.childCareOrSchool`, 'Child care or school', ConfidentialLimits.childCareOrSchool)}
        </fieldset>
      ))}
      <h3 className={styles.subTitle}>Protected places</h3>
      {places.length === 0 && <p className={styles.empty}>No protected place on the order.</p>}
      {places.map((p, i) => {
        const place = order.places.find((x) => x.id === p.placeId);
        return (
          <div key={p.placeId}>
            {field(
              `places.${i}.description`,
              `${place ? placeKindLabel(place.kind) : 'Place'}: description or address`,
              ConfidentialLimits.placeDescription,
            )}
          </div>
        );
      })}
    </>
  );
}

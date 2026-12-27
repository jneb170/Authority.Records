// The order's confidential details on its page (D11), for holders of protection-order.confidential only: the protected
// people's addresses, phones, workplaces and schools, the places' descriptions, the restrained person's address when it
// is a protected person's, and the places of service that name one. Each read is its own entry in the access audit, so
// they are read only when the holder asks: Show, Edit (which starts from a fresh read under the order's lock) and the
// read after a save. They are saved apart from the correction, with their own Save, under the same lock (D11, D22):
// PUT .../confidential replaces them all and takes no version, so editing always starts from the newest read, and
// typing left after the lock was lost is never sent; it can only be discarded.
import { useEffect, useImperativeHandle, useRef, useState, type ReactNode, type Ref } from 'react';
import { useForm, type FieldPath, type UseFormReturn } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { EyeOff, Pencil, Save, ShieldAlert, X } from 'lucide-react';
import type { components } from '../../api/schema.gen';
import { ApiProblem } from '../../api/problems';
import { Button } from '../../components/Button';
import { Form, FormTextField, applyServerErrors } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  protectionOrderConfidentialKey,
  protectionOrderConfidentialQuery,
  saveProtectionOrderConfidential,
  type ProtectionOrder,
} from './api';
import {
  ConfidentialLimits,
  confidentialFormSchema,
  confidentialServerField,
  confidentialValues,
  sentRows,
  toConfidentialBody,
  type ConfidentialDetails as Details,
  type ConfidentialFormValues,
} from './confidentialForm';
import { placeKindLabel } from './labels';
import { Limits } from './orderForm';
import styles from './protectionOrders.module.css';
import { Dd } from '../../components/Value';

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
  editing,
  onActivity,
  onDirtyChange,
  controlRef,
}: {
  order: ProtectionOrder;
  /** The order's lock is held for editing (the correction's Modify). */
  editing: boolean;
  /** Typing renews the lock, as in the correction. */
  onActivity: () => void;
  /** Unsaved confidential typing, so the correction's Save, Release and leaving wait for it. */
  onDirtyChange: (dirty: boolean) => void;
  /** Release's "Discard and release" discards this typing too. */
  controlRef?: Ref<{ discard: () => void }>;
}) {
  const queryClient = useQueryClient();
  const formId = 'protection-order-confidential';
  const [shown, setShown] = useState(false);
  const [editMode, setEditMode] = useState(false);
  const [starting, setStarting] = useState(false);
  const [saved, setSaved] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const details = useQuery({ ...protectionOrderConfidentialQuery(order.id), enabled: shown });
  const form = useForm<ConfidentialFormValues>({
    resolver: zodResolver(confidentialFormSchema),
    shouldFocusError: false,
    defaultValues: confidentialValues(order, undefined),
  });
  const dirty = form.formState.isDirty;
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange]);
  const watch = form.watch;
  useEffect(() => {
    const subscription = watch(() => onActivity());
    return () => subscription.unsubscribe();
  }, [watch, onActivity]);

  // The lock ended (saved, released, lapsed or lost): with nothing typed the edit simply ends; typing stays on screen,
  // read only, to copy or discard, and is never sent.
  if (!editing && editMode && !dirty) setEditMode(false);

  // Each Hide ends any read still on its way: a late answer is dropped, never put back on screen or in the form.
  const hidden = useRef(0);
  const hide = () => {
    hidden.current += 1;
    setShown(false);
    setSaved(false);
    queryClient.removeQueries({ queryKey: protectionOrderConfidentialKey(order.id) });
    form.reset(confidentialValues(order, undefined));
  };

  // Editing starts from a fresh read (the save replaces everything and takes no version).
  const startEdit = async () => {
    setStarting(true);
    setProblem(undefined);
    setSaved(false);
    const asked = hidden.current;
    try {
      const fresh = await queryClient.fetchQuery({ ...protectionOrderConfidentialQuery(order.id), staleTime: 0 });
      if (hidden.current !== asked) {
        queryClient.removeQueries({ queryKey: protectionOrderConfidentialKey(order.id) });
        return;
      }
      form.reset(confidentialValues(order, fresh));
      setEditMode(true);
    } catch (e) {
      setProblem(e);
    } finally {
      setStarting(false);
    }
  };

  const discard = () => {
    form.reset(confidentialValues(order, details.data));
    setEditMode(false);
    setProblem(undefined);
  };
  useImperativeHandle(controlRef, () => ({ discard }));

  const save = async () => {
    setProblem(undefined);
    if (!(await form.trigger())) return;
    const values = form.getValues();
    const rows = sentRows(values, order);
    try {
      await saveProtectionOrderConfidential(order.id, toConfidentialBody(values, order));
    } catch (e) {
      // The server's indices are the body's rows; the form's rows are every person and place shown.
      const { handled, unplaced } = applyServerErrors(e, form, (name) => {
        const field = confidentialServerField(name);
        const m = field ? /^(contacts|places)\.(\d+)\.(.+)$/.exec(field) : null;
        if (!m) return undefined;
        const list = m[1] === 'contacts' ? rows.contacts : rows.places;
        const row = list[Number(m[2])];
        return (row === undefined ? undefined : `${m[1]}.${row}.${m[3]}`) as
          FieldPath<ConfidentialFormValues> | undefined;
      });
      if (!handled || unplaced.length > 0)
        setProblem(
          handled && e instanceof ApiProblem
            ? new ApiProblem(e.status, { ...e.problem, detail: unplaced.join(' ') })
            : e,
        );
      return;
    }
    form.reset(values);
    setEditMode(false);
    setSaved(true);
    // Read back as saved: the advisories and the withheld address depend on what was saved (one view, the holder's).
    await queryClient.invalidateQueries({ queryKey: protectionOrderConfidentialKey(order.id) });
  };

  return (
    <section className={styles.card} aria-labelledby="order-confidential">
      <h2 id="order-confidential" className={styles.cardTitle}>
        <ShieldAlert aria-hidden="true" className={styles.titleIcon} />
        Confidential details
      </h2>
      {saved && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
          Confidential details saved.
        </StatusMessage>
      )}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="The confidential details were not saved"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {!shown ? (
        <>
          <p className={styles.note}>
            The protected people's addresses, phones, workplaces and schools, and the places' descriptions
            {order.restrainedAddressWithheld && !order.restrainedJuvenileDetailsWithheld
              ? ", with the restrained person's address, which is a protected person's"
              : ''}
            . {order.hasConfidentialDetails ? 'Some are recorded.' : 'None are recorded.'} Each time they are shown is
            recorded in the access audit.
          </p>
          <div className={styles.actions}>
            <Button variant="secondary" onPress={() => setShown(true)}>
              Show confidential details
            </Button>
          </div>
        </>
      ) : details.error ? (
        <ProblemMessage error={details.error} action="Could not load the confidential details" />
      ) : !details.data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the confidential details…
        </p>
      ) : (
        <>
          {details.data.restrainedAddress && order.restrainedAddressWithheld && (
            <p>
              <strong>The restrained person's address</strong> (a protected person's, withheld from other readers):{' '}
              {addressText(details.data.restrainedAddress)}
            </p>
          )}
          {details.data.advisories.length > 0 && (
            <ul className={styles.advisories}>
              {details.data.advisories.map((a) => (
                <li key={a.code}>{a.message}</li>
              ))}
            </ul>
          )}
          {editMode ? (
            <Form
              id={formId}
              label="The confidential details"
              onSubmit={(e) => {
                e.preventDefault();
                if (editing) void save();
              }}
            >
              {!editing && (
                <StatusMessage kind="warning">
                  The order's lock was released or lost, so these changes cannot be saved. They are kept below, read
                  only, to copy; Discard, then Modify and Edit again to start from the newest details.
                </StatusMessage>
              )}
              <Fields order={order} form={form} formId={formId} isReadOnly={!editing} />
              <div className={styles.actions}>
                {editing && (
                  <Button type="submit" variant="primary" isDisabled={form.formState.isSubmitting}>
                    <Save aria-hidden="true" />
                    Save confidential details
                  </Button>
                )}
                <Button variant="quiet" onPress={discard}>
                  <X aria-hidden="true" />
                  {editing ? 'Cancel' : 'Discard'}
                </Button>
              </div>
            </Form>
          ) : (
            <>
              <View order={order} details={details.data} />
              <div className={styles.actions}>
                {editing && (
                  <Button variant="secondary" onPress={() => void startEdit()} isDisabled={starting}>
                    <Pencil aria-hidden="true" />
                    Edit confidential details
                  </Button>
                )}
                <Button variant="quiet" onPress={hide} isDisabled={starting}>
                  <EyeOff aria-hidden="true" />
                  Hide confidential details
                </Button>
              </div>
            </>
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
      <Dd>{children}</Dd>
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
        A person or place added in a correction gets its details here once the correction is saved.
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

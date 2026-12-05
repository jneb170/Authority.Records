// The order's fields, for entry and for correction under the lock (Documents/specs/1.18-protection-orders.md,
// "Screens"). Parties are people in the name index, chosen by search; a party never becomes another person (remove
// them and add the other), so their confidential details never pass to someone else. Nothing confidential is typed
// here: the free-text fields say that a protected person's address goes in the confidential details, which every
// reader of the order does not see (D11).
import { useController, useFieldArray, type Control, type FieldPath, type UseFormReturn } from 'react-hook-form';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormTextField, fieldId } from '../../components/form';
import { NameSearch } from '../arrests/ArresteePicker';
import type { ProtectionOrderOptions } from './api';
import { appliesToLabel, bradyLabel, placeKindLabel, sourceLabel, sources } from './labels';
import { emptyParty, Limits, type OrderFormValues } from './orderForm';
import styles from './protectionOrders.module.css';

/** The entry hint on every free-text field every reader sees (D11). */
export const notConfidential =
  "Every reader of the order sees this. Never put a protected person's address, phone or workplace here: those go in the confidential details.";

type Form = UseFormReturn<OrderFormValues>;

function FormSelect({
  formId,
  name,
  control,
  label,
  options,
  isReadOnly,
  description,
}: {
  formId: string;
  name: FieldPath<OrderFormValues>;
  control: Control<OrderFormValues>;
  label: string;
  options: { id: string; label: string }[];
  isReadOnly?: boolean;
  description?: string;
}) {
  const { field, fieldState } = useController({ name, control });
  const value = (field.value as string | null | undefined) ?? '';
  // Read mode keeps the value in the tab order and selectable (the skill: isReadOnly, not disabled).
  if (isReadOnly)
    return (
      <TextField
        id={fieldId(formId, name)}
        label={label}
        value={options.find((o) => o.id === value)?.label ?? value}
        isReadOnly
      />
    );
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      {...(description ? { description } : {})}
      {...(fieldState.error?.message ? { error: fieldState.error.message } : {})}
      options={options}
      selectedKey={value}
      onSelectionChange={field.onChange}
    />
  );
}

function FormCheckbox({
  name,
  control,
  label,
  isReadOnly,
}: {
  name: FieldPath<OrderFormValues>;
  control: Control<OrderFormValues>;
  label: string;
  isReadOnly?: boolean;
}) {
  const { field } = useController({ name, control });
  return (
    <CheckboxField label={label} isSelected={Boolean(field.value)} onChange={field.onChange} isReadOnly={isReadOnly} />
  );
}

export interface OrderFieldsProps {
  form: Form;
  formId: string;
  options: ProtectionOrderOptions;
  isReadOnly: boolean;
  /** Entry: the expiry is entered here. A correction shows it read only: it changes through an expiry change (D6). */
  isCreate: boolean;
  /** The order's view withholds the restrained person's address (a protected person's); it is changed with the confidential details. */
  restrainedAddressWithheld?: boolean;
  /** The restrained person was a juvenile and the reader may not see juvenile records: their address is withheld. */
  restrainedJuvenileDetailsWithheld?: boolean;
  onActivity?: () => void;
}

export function OrderFields({
  form,
  formId,
  options,
  isReadOnly,
  isCreate,
  restrainedAddressWithheld,
  restrainedJuvenileDetailsWithheld,
  onActivity,
}: OrderFieldsProps) {
  const { control, watch, setValue, formState } = form;
  const protectedParties = useFieldArray({ control, name: 'protectedParties' });
  const conditions = useFieldArray({ control, name: 'conditions' });
  const places = useFieldArray({ control, name: 'places' });
  const restrained = watch('restrained');
  const expiryKind = watch('expiryKind');
  const field = (name: FieldPath<OrderFormValues>, label: string, extra: Record<string, unknown> = {}) => (
    <FormTextField formId={formId} name={name} control={control} label={label} isReadOnly={isReadOnly} {...extra} />
  );
  const typeOptions = [{ id: '', label: 'Choose a type' }, ...options.types.map((t) => ({ id: t.id, label: t.label }))];
  const relationshipOptions = [
    { id: '', label: 'Not recorded' },
    ...options.relationships.map((r) => ({ id: r.id, label: r.label })),
  ];
  const conditionOptions = [
    { id: '', label: 'Choose a condition' },
    ...options.conditions.map((c) => ({ id: c.id, label: c.ncicCode ? `${c.label} (PCO ${c.ncicCode})` : c.label })),
  ];
  const errors = formState.errors;

  return (
    <div className={styles.stack}>
      <section className={styles.card} aria-labelledby={`${formId}-facts`}>
        <h2 id={`${formId}-facts`} className={styles.cardTitle}>
          The order
        </h2>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="typeId"
            control={control}
            label="Type (required)"
            options={typeOptions}
            isReadOnly={isReadOnly}
          />
          {field('issuingCourtName', 'Issuing court', { isRequired: true, maxLength: Limits.courtName })}
          {field('issuingCourtOri', 'Court ORI', { maxLength: Limits.courtOri, mono: true })}
          {field('issuingState', 'Issuing state', { maxLength: 2, description: 'Two letters, such as TX.' })}
          {field('judgeName', 'Judge or magistrate', { maxLength: Limits.judgeName })}
          {field('courtCaseNumber', 'Court case #', { maxLength: Limits.courtCaseNumber, mono: true })}
          {field('issuedOn', 'Issued', { type: 'date', isRequired: true })}
          {field('effectiveOn', 'In effect from', {
            type: 'date',
            description: 'Leave blank when it takes effect on issue, as most orders do.',
          })}
          {field('receivedOn', 'Received', { type: 'date', isRequired: true })}
          <FormSelect
            formId={formId}
            name="receivedFrom"
            control={control}
            label="Received from"
            options={sources.map((s) => ({ id: s, label: sourceLabel(s) }))}
            isReadOnly={isReadOnly}
          />
          <FormSelect
            formId={formId}
            name="bradyIndicator"
            control={control}
            label="Firearms prohibition (Brady)"
            options={(['NotDetermined', 'Yes', 'No', 'Unknown'] as const).map((b) => ({ id: b, label: bradyLabel(b) }))}
            isReadOnly={isReadOnly}
          />
        </div>
        {isCreate && (
          <>
            <h3 className={styles.subTitle}>Expiry</h3>
            <div className={styles.grid}>
              <FormSelect
                formId={formId}
                name="expiryKind"
                control={control}
                label="How the order states its end"
                options={[
                  { id: 'Date', label: 'On a date' },
                  { id: 'NonExpiring', label: 'It does not expire' },
                  { id: 'NotStated', label: 'Not stated on the order' },
                ]}
                isReadOnly={isReadOnly}
              />
              {expiryKind === 'Date' && field('expiresOn', 'Expires on', { type: 'date', isRequired: true })}
              {expiryKind === 'Date' &&
                field('expiresAtTime', 'At (as on the order)', {
                  description: 'A time written on the order, such as 17:00. Shown, never applied.',
                  maxLength: 5,
                })}
            </div>
          </>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-restrained`}>
        <h2 id={`${formId}-restrained`} className={styles.cardTitle}>
          Restrained person
        </h2>
        {restrained ? (
          <p className={styles.order}>
            <strong>{restrained.nameLabel}</strong>
            {!isReadOnly && (
              <Button variant="quiet" onPress={() => setValue('restrained', null, { shouldDirty: true })}>
                Choose another person
              </Button>
            )}
          </p>
        ) : (
          !isReadOnly && (
            <NameSearch
              id={fieldId(formId, 'restrained')}
              label="Find the restrained person in the name index"
              fieldError={errors.restrained?.message}
              onActivity={onActivity}
              // A new person is a new party (no id): the old one is removed with what was recorded for them.
              onChoose={(n) =>
                setValue('restrained', emptyParty(n.id, n.label), { shouldDirty: true, shouldValidate: true })
              }
            />
          )
        )}
        {restrained && (
          <div className={styles.grid}>
            {field('restrained.nameAsOnOrder', 'Name as on the order', { maxLength: Limits.nameAsOnOrder })}
            <FormCheckbox
              name="restrained.pseudonymOnFile"
              control={control}
              label="Pseudonym on file"
              isReadOnly={isReadOnly}
            />
          </div>
        )}
        <h3 className={styles.subTitle}>Their address, as on the order</h3>
        {restrainedJuvenileDetailsWithheld ? (
          <p className={styles.note}>
            Withheld: the restrained person was a juvenile when the order was issued, and only users who may see
            juvenile records read it. This correction keeps it as it is; it cannot be changed here.
          </p>
        ) : restrainedAddressWithheld ? (
          <p className={styles.note}>
            Withheld: it is a protected person's address. This correction keeps it as it is; it cannot be changed here.
          </p>
        ) : (
          <div className={styles.grid}>
            {field('restrainedStreet', 'Street', { maxLength: Limits.street })}
            {field('restrainedCity', 'City', { maxLength: Limits.city })}
            {field('restrainedState', 'State', { maxLength: 2 })}
            {field('restrainedZip', 'ZIP', { maxLength: Limits.zip })}
            {field('restrainedCounty', 'County', { maxLength: Limits.county })}
          </div>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-protected`}>
        <h2 id={`${formId}-protected`} className={styles.cardTitle}>
          Protected persons
        </h2>
        {!isCreate && !isReadOnly && (
          <p className={styles.note}>
            Removing a person also removes their confidential details, so a person who has some can be removed only by
            someone who may see them, such as the records unit.
          </p>
        )}
        {errors.protectedParties?.message && (
          <p className={styles.fieldError} id={fieldId(formId, 'protectedParties')}>
            {errors.protectedParties.message}
          </p>
        )}
        <ul className={styles.list}>
          {protectedParties.fields.map((p, i) => (
            <li key={p.id} className={styles.entry}>
              <p className={styles.order}>
                <strong>{p.nameLabel}</strong>
                {!isReadOnly && (
                  <Button
                    variant="quiet"
                    onPress={() => protectedParties.remove(i)}
                    aria-label={`Remove ${p.nameLabel}`}
                  >
                    <Trash2 aria-hidden="true" />
                    Remove
                  </Button>
                )}
              </p>
              <div className={styles.grid}>
                {field(`protectedParties.${i}.nameAsOnOrder`, 'Name as on the order', {
                  maxLength: Limits.nameAsOnOrder,
                })}
                <FormSelect
                  formId={formId}
                  name={`protectedParties.${i}.relationshipId`}
                  control={control}
                  label="Relationship to the restrained person"
                  options={relationshipOptions}
                  isReadOnly={isReadOnly}
                />
                <FormCheckbox
                  name={`protectedParties.${i}.courtExcludedDetails`}
                  control={control}
                  label="The court excluded identifying details"
                  isReadOnly={isReadOnly}
                />
                <FormCheckbox
                  name={`protectedParties.${i}.applicantAddressProtected`}
                  control={control}
                  label="Applicant's address protected"
                  isReadOnly={isReadOnly}
                />
                <FormCheckbox
                  name={`protectedParties.${i}.pseudonymOnFile`}
                  control={control}
                  label="Pseudonym on file"
                  isReadOnly={isReadOnly}
                />
                <FormCheckbox
                  name={`protectedParties.${i}.addressConfidentialityParticipant`}
                  control={control}
                  label="Address Confidentiality Program participant"
                  isReadOnly={isReadOnly}
                />
              </div>
            </li>
          ))}
        </ul>
        {!isReadOnly && protectedParties.fields.length < Limits.maxProtected && (
          <NameSearch
            id={fieldId(formId, 'protectedParties-add')}
            label="Add a protected person from the name index"
            onActivity={onActivity}
            onChoose={(n) => protectedParties.append(emptyParty(n.id, n.label))}
          />
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-conditions`}>
        <h2 id={`${formId}-conditions`} className={styles.cardTitle}>
          Conditions
        </h2>
        {errors.conditions?.message && <p className={styles.fieldError}>{errors.conditions.message}</p>}
        <ul className={styles.list}>
          {conditions.fields.map((c, i) => (
            <li key={c.id} className={styles.entry}>
              <div className={styles.grid}>
                <FormSelect
                  formId={formId}
                  name={`conditions.${i}.conditionId`}
                  control={control}
                  label="Condition"
                  options={conditionOptions}
                  isReadOnly={isReadOnly}
                />
                <FormSelect
                  formId={formId}
                  name={`conditions.${i}.appliesTo`}
                  control={control}
                  label="Binds"
                  options={(['RestrainedPerson', 'AllParties', 'ProtectedPerson'] as const).map((a) => ({
                    id: a,
                    label: appliesToLabel(a),
                  }))}
                  isReadOnly={isReadOnly}
                />
                {field(`conditions.${i}.details`, 'Details', {
                  maxLength: Limits.conditionDetails,
                  description: notConfidential,
                })}
              </div>
              {!isReadOnly && (
                <Button variant="quiet" onPress={() => conditions.remove(i)}>
                  <Trash2 aria-hidden="true" />
                  Remove this condition
                </Button>
              )}
            </li>
          ))}
        </ul>
        {!isReadOnly && conditions.fields.length < Limits.maxConditions && (
          <Button
            variant="secondary"
            onPress={() => conditions.append({ conditionId: '', appliesTo: 'RestrainedPerson', details: '' })}
          >
            <Plus aria-hidden="true" />
            Add a condition
          </Button>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-places`}>
        <h2 id={`${formId}-places`} className={styles.cardTitle}>
          Protected places
        </h2>
        <p className={styles.note}>
          A place's kind and distance only. Its description or address is confidential, and is entered with the
          confidential details
          {!isCreate && !isReadOnly
            ? '; removing a place also removes its description, so it takes someone who may see it'
            : ''}
          .
        </p>
        <ul className={styles.list}>
          {places.fields.map((p, i) => (
            <li key={p.id} className={styles.entry}>
              <div className={styles.grid}>
                <FormSelect
                  formId={formId}
                  name={`places.${i}.kind`}
                  control={control}
                  label="Kind of place"
                  options={(['Residence', 'WorkplaceOrBusiness', 'ChildCareFacility', 'School', 'Other'] as const).map(
                    (k) => ({ id: k, label: placeKindLabel(k) }),
                  )}
                  isReadOnly={isReadOnly}
                />
                {field(`places.${i}.minimumDistance`, 'Stay at least', {
                  maxLength: 9,
                  description: 'A number, such as 500.',
                })}
                <FormSelect
                  formId={formId}
                  name={`places.${i}.distanceUnit`}
                  control={control}
                  label="Unit"
                  options={[
                    { id: '', label: 'No distance' },
                    { id: 'Feet', label: 'Feet' },
                    { id: 'Yards', label: 'Yards' },
                    { id: 'Miles', label: 'Miles' },
                  ]}
                  isReadOnly={isReadOnly}
                />
                <FormCheckbox
                  name={`places.${i}.descriptionOmittedByCourt`}
                  control={control}
                  label="The court omitted its description"
                  isReadOnly={isReadOnly}
                />
              </div>
              {!isReadOnly && (
                <Button variant="quiet" onPress={() => places.remove(i)}>
                  <Trash2 aria-hidden="true" />
                  Remove this place
                </Button>
              )}
            </li>
          ))}
        </ul>
        {!isReadOnly && places.fields.length < Limits.maxPlaces && (
          <Button
            variant="secondary"
            onPress={() =>
              places.append({
                placeId: null,
                kind: 'Residence',
                minimumDistance: '',
                distanceUnit: '',
                descriptionOmittedByCourt: false,
              })
            }
          >
            <Plus aria-hidden="true" />
            Add a place
          </Button>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-terms`}>
        <h2 id={`${formId}-terms`} className={styles.cardTitle}>
          Other terms
        </h2>
        {field('otherTerms', 'Other terms of the order', {
          multiline: true,
          rows: 4,
          maxLength: Limits.otherTerms,
          description: notConfidential,
        })}
      </section>
    </div>
  );
}

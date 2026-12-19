// The warrant's fields, for entry and for correction under the lock (Documents/specs/1.16-warrants.md, "Screens"):
// the subject chosen with the name picker, charges from the agency's catalog or written out, server validation on its
// fields. Descriptors stay on the name record (D9): only the name and date of birth as written on the warrant are
// typed here.
import { useController, useFieldArray, type Control, type FieldPath, type UseFormReturn } from 'react-hook-form';
import { Plus, Trash2 } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormTextField, fieldId } from '../../components/form';
import { NameSearch } from '../arrests/ArresteePicker';
import type { WarrantOptions } from './api';
import { bondKindLabel, levelLabel, ownerLabel, owners } from './labels';
import { emptyCharge, levelFromCharges, Limits, withCatalogCharge, type WarrantFormValues } from './warrantForm';
import styles from './warrants.module.css';

type Form = UseFormReturn<WarrantFormValues>;

function FormSelect({
  formId,
  name,
  control,
  label,
  options,
  isReadOnly,
  description,
  help,
}: {
  formId: string;
  name: FieldPath<WarrantFormValues>;
  control: Control<WarrantFormValues>;
  label: string;
  options: { id: string; label: string }[];
  isReadOnly?: boolean;
  description?: string;
  help?: string;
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
        {...(help ? { help } : {})}
        isReadOnly
      />
    );
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      {...(description ? { description } : {})}
      {...(help ? { help } : {})}
      {...(fieldState.error?.message ? { error: fieldState.error.message } : {})}
      options={options}
      selectedKey={value}
      onSelectionChange={field.onChange}
    />
  );
}

export interface WarrantFieldsProps {
  form: Form;
  formId: string;
  options: WarrantOptions;
  isReadOnly: boolean;
  /** Entry: the level follows the catalog charges until the clerk sets it (D10). A correction never changes it unasked. */
  isCreate?: boolean;
  /** A closed warrant: only its notes and the paper's location can change (Warrant.Update, D5). */
  closed?: boolean;
  onActivity?: () => void;
}

export function WarrantFields({
  form,
  formId,
  options,
  isReadOnly,
  isCreate = false,
  closed = false,
  onActivity,
}: WarrantFieldsProps) {
  // The facts a closed warrant keeps as they are; its notes and the paper's location stay editable.
  const frozen = isReadOnly || closed;
  const user = useCurrentUser();
  const { control, watch, setValue, getFieldState, formState } = form;
  const charges = useFieldArray({ control, name: 'charges' });
  const subject = watch('subject');
  const bondKind = watch('bondKind');
  const owner = watch('stateFileOwner');
  const cautionIds = watch('cautionIds');
  const issuedOn = watch('issuedOn');
  const errors = formState.errors;
  const field = (name: FieldPath<WarrantFormValues>, label: string, extra: Record<string, unknown> = {}) => (
    <FormTextField
      formId={formId}
      name={name}
      control={control}
      label={label}
      isReadOnly={name === 'notes' || name === 'paperLocation' ? isReadOnly : frozen}
      {...extra}
    />
  );
  // The catalog picker searches charge.read's catalog; without it, charges are written out.
  const canSearchCharges = hasPermission(user, Permissions.chargeRead);

  const typeOptions = [{ id: '', label: 'Choose a type' }, ...options.types.map((t) => ({ id: t.id, label: t.label }))];
  const extraditionOptions = [
    { id: '', label: 'Choose the extradition limits' },
    ...options.extradition.map((e) => ({
      id: e.value,
      label: `${e.label} (EXL ${e.felonyCode} / ${e.misdemeanorCode})`,
    })),
  ];

  /** After a catalog charge is added or removed, the level follows the charges until the clerk sets it (D10). */
  const followLevel = () => {
    if (!isCreate || getFieldState('level').isDirty) return;
    // With no catalog charge left, a level the charges set goes too: the clerk chooses it (D10).
    const level = levelFromCharges(form.getValues('charges')) ?? '';
    setValue('level', level, { shouldValidate: formState.isSubmitted });
  };

  const toggleCaution = (id: string, on: boolean) => {
    const next = on ? [...cautionIds, id] : cautionIds.filter((c) => c !== id);
    setValue('cautionIds', next, { shouldDirty: true, shouldValidate: formState.isSubmitted });
    onActivity?.();
  };

  return (
    <div className={styles.stack}>
      {closed && !isReadOnly && (
        <p className={styles.warningBox}>
          This warrant is closed: only its notes and where the paper is can change. To correct its facts, withdraw the
          closing entry first.
        </p>
      )}
      <section className={styles.card} aria-labelledby={`${formId}-facts`}>
        <h2 id={`${formId}-facts`} className={styles.cardTitle}>
          The warrant
        </h2>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="typeId"
            control={control}
            label="Type (required)"
            options={typeOptions}
            isReadOnly={frozen}
          />
          {field('warrantNumber', 'Warrant #', { isRequired: true, maxLength: Limits.warrantNumber, mono: true })}
          {field('courtCaseNumber', 'Court case #', { maxLength: Limits.courtCaseNumber, mono: true })}
          {field('issuingCourtName', 'Issuing court', { isRequired: true, maxLength: Limits.courtName })}
          {field('issuingCourtOri', 'Court ORI', { maxLength: Limits.ori, mono: true })}
          {field('issuingState', 'Issuing state', { maxLength: 2, description: 'Two letters.' })}
          {field('judgeName', 'Judge or magistrate', { maxLength: Limits.judgeName })}
          {field('issuedOn', 'Issued', { type: 'date', isRequired: true })}
          {field('receivedOn', 'Received', { type: 'date', isRequired: true })}
          {field('expiresOn', 'Stated expiry', {
            type: 'date',
            description: "Shown, never applied: closing is a person's act.",
            help: 'Only when the warrant states one.',
          })}
          <FormSelect
            formId={formId}
            name="level"
            control={control}
            label="Level (required)"
            {...(isCreate ? { help: 'Follows the charges from the catalog until you choose.' } : {})}
            options={[
              { id: '', label: 'Choose the level' },
              { id: 'Felony', label: levelLabel('Felony') },
              { id: 'Misdemeanor', label: levelLabel('Misdemeanor') },
            ]}
            isReadOnly={frozen}
          />
        </div>
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-subject`}>
        <h2 id={`${formId}-subject`} className={styles.cardTitle}>
          Wanted person
        </h2>
        <p className={styles.note}>
          The person from the name index. Their description stays on their name record; complete it there.
        </p>
        {subject ? (
          <p className={styles.order}>
            <strong>{subject.nameLabel}</strong>
            {!frozen && (
              <Button variant="quiet" onPress={() => setValue('subject', null, { shouldDirty: true })}>
                Choose another person
              </Button>
            )}
          </p>
        ) : (
          !frozen && (
            <NameSearch
              id={fieldId(formId, 'subject')}
              label="Find the wanted person in the name index"
              fieldError={errors.subject?.message}
              onActivity={onActivity}
              onChoose={(n) =>
                setValue('subject', { nameId: n.id, nameLabel: n.label }, { shouldDirty: true, shouldValidate: true })
              }
            />
          )
        )}
        <div className={styles.grid}>
          {field('subjectNameAsOnWarrant', 'Name as on the warrant', {
            isRequired: true,
            maxLength: Limits.subjectName,
          })}
          {field('subjectDateOfBirthOnWarrant', 'Date of birth as on the warrant', { type: 'date' })}
        </div>
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-charges`}>
        <h2 id={`${formId}-charges`} className={styles.cardTitle}>
          Charges
        </h2>
        {errors.charges?.message && (
          <p className={styles.fieldError} id={fieldId(formId, 'charges')}>
            {errors.charges.message}
          </p>
        )}
        <ul className={styles.list}>
          {charges.fields.map((c, i) => (
            <li key={c.id} className={styles.entry}>
              <p className={styles.order}>
                <strong>Charge {i + 1}</strong>
                {c.chargeId && <span>{c.chargeLabel}</span>}
                {!frozen && charges.fields.length > 1 && (
                  <Button
                    variant="quiet"
                    onPress={() => {
                      charges.remove(i);
                      followLevel();
                    }}
                    aria-label={`Remove charge ${i + 1}`}
                  >
                    <Trash2 aria-hidden="true" />
                    Remove
                  </Button>
                )}
              </p>
              <div className={styles.grid}>
                {!c.chargeId &&
                  field(`charges.${i}.offenseText`, 'Offense as written', {
                    isRequired: true,
                    maxLength: Limits.offenseText,
                  })}
                {field(`charges.${i}.counts`, 'Counts', { maxLength: 2 })}
                {field(`charges.${i}.ncicOffenseCode`, 'NCIC offense code', {
                  maxLength: 4,
                  mono: true,
                  description: 'Four digits, as entered.',
                })}
                {field(`charges.${i}.originalCaseNumber`, 'Original case, cause or citation #', {
                  maxLength: Limits.originalCaseNumber,
                  mono: true,
                })}
              </div>
            </li>
          ))}
        </ul>
        {!frozen && charges.fields.length < Limits.maxCharges && (
          <div className={styles.actions}>
            {canSearchCharges && (
              <ChargePicker
                id={fieldId(formId, 'charge-search')}
                label="Add a charge from the catalog"
                effectiveOn={issuedOn || undefined}
                isChosen={(id) => form.getValues('charges').some((x) => x.chargeId === id)}
                onChoose={(ch) => {
                  const { index, line } = withCatalogCharge(form.getValues('charges'), {
                    id: ch.id,
                    label: [ch.offenseName, chargeSummary(ch)].filter(Boolean).join(', '),
                    level: ch.chargeLevel,
                  });
                  if (index < form.getValues('charges').length) {
                    charges.update(index, line);
                    // Its "write out the offense" error goes with the field it named.
                    form.clearErrors(`charges.${index}.offenseText`);
                  } else charges.append(line);
                  followLevel();
                  onActivity?.();
                }}
              />
            )}
            <Button variant="secondary" onPress={() => charges.append(emptyCharge())}>
              <Plus aria-hidden="true" />
              Add a charge written out
            </Button>
          </div>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-bond`}>
        <h2 id={`${formId}-bond`} className={styles.cardTitle}>
          Bond, cautions and extradition
        </h2>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="bondKind"
            control={control}
            label="Bond"
            options={(['NotStated', 'NoBond', 'Amount'] as const).map((k) => ({ id: k, label: bondKindLabel(k) }))}
            isReadOnly={frozen}
          />
          {bondKind === 'Amount' && field('bondAmount', 'Amount in dollars', { isRequired: true, maxLength: 14 })}
          {bondKind === 'Amount' && (
            <FormSelect
              formId={formId}
              name="bondTypeId"
              control={control}
              label="Bond type"
              options={[
                { id: '', label: 'Not recorded' },
                ...options.bondTypes.map((b) => ({ id: b.id, label: b.label })),
              ]}
              isReadOnly={frozen}
            />
          )}
          {field('bondNote', 'Bond note', { maxLength: Limits.bondNote })}
        </div>
        <h3 className={styles.subTitle} id={fieldId(formId, 'cautionIds')}>
          Cautions and medical conditions
        </h3>
        {errors.cautionIds?.message && <p className={styles.fieldError}>{errors.cautionIds.message}</p>}
        <div className={styles.grid} role="group" aria-labelledby={fieldId(formId, 'cautionIds')}>
          {options.cautions.map((c) => (
            <CheckboxField
              key={c.id}
              label={c.value && /^\d\d$/.test(c.value) ? `${c.label} (CMC ${c.value})` : c.label}
              isSelected={cautionIds.includes(c.id)}
              onChange={(on) => toggleCaution(c.id, on)}
              isReadOnly={frozen}
            />
          ))}
        </div>
        <div className={styles.grid}>
          {field('cautionNote', 'Caution note', {
            maxLength: Limits.cautionNote,
            description: 'Required with "other".',
          })}
        </div>
        <h3 className={styles.subTitle}>Extradition</h3>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="extradition"
            control={control}
            label="Extradition (required)"
            options={extraditionOptions}
            isReadOnly={frozen}
          />
          {field('extraditionLimits', 'Extradition limits', {
            maxLength: Limits.extraditionLimits,
            description: 'Required where NCIC carries the limits in its remarks.',
          })}
        </div>
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-state`}>
        <h2 id={`${formId}-state`} className={styles.cardTitle}>
          State file and paper
        </h2>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="stateFileOwner"
            control={control}
            label="Entered in the state file by"
            options={owners.map((o) => ({ id: o, label: ownerLabel(o) }))}
            isReadOnly={frozen}
          />
          {owner === 'OtherAgency' &&
            field('ownerAgencyName', 'Entering agency', { isRequired: true, maxLength: Limits.ownerAgencyName })}
          {owner === 'OtherAgency' &&
            field('ownerAgencyOri', "Entering agency's ORI", { maxLength: Limits.ori, mono: true })}
          {owner === 'NotEntered' &&
            field('notEnteredReason', 'Why it is not entered', {
              isRequired: true,
              maxLength: Limits.notEnteredReason,
            })}
          {field('paperLocation', 'Where the paper is', { maxLength: Limits.paperLocation })}
        </div>
        {field('notes', 'Notes', { multiline: true, maxLength: Limits.notes })}
      </section>
    </div>
  );
}

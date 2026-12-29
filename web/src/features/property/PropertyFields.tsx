// The property item's fields, for the item page (read and edit) and the new-item form. The item stores codes, not
// picklist ids (D4): the NIBRS description and the NCIC article type, gun type and gun make are chosen from the
// agency's picklists by their value, and a stored code that is not in the user's agency's list stays an option, so a
// save sends it back unchanged unless the user picks another. Firearm fields show only for firearms (13).
import { useQuery } from '@tanstack/react-query';
import { useController, useWatch, type Control } from 'react-hook-form';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { fieldId, FormTextField } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { typedAsName, typedInCapitals, typedInDigits } from '../../components/keyboardKinds';
import { PropertyPicklists, SerialStates, picklistQuery, type PicklistItem } from './api';
import { useIdentifiableFromNumber } from './useIdentifiableFromNumber';
import { isFirearm, propertyLabels, propertyLimits, type PropertyFormValues } from './propertyForm';
import styles from './property.module.css';

/** The labels the record gave its codes (from the server, in the viewer's agency's terms). */
export interface CodeLabels {
  propertyDescriptionCode?: string | null | undefined;
  articleTypeCode?: string | null | undefined;
  gunTypeCode?: string | null | undefined;
  gunMakeCode?: string | null | undefined;
}

/** Said where a code is chosen from the agency's picklists and the user's role cannot read them (picklist.read). */
export const noPicklistsHint = "Your role cannot read the agency's picklists, so this cannot be changed here.";

export const serialStateOptions = [
  { id: SerialStates.known, label: 'Known: enter it below' },
  { id: SerialStates.none, label: 'None: the item has no serial number' },
  { id: SerialStates.unknown, label: 'Unknown: it may have one' },
];

export const identifiableOptions = [
  { id: 'yes', label: 'Yes, it can be told apart' },
  { id: 'no', label: 'No (cash, loose drugs)' },
];

/** The options for a code select: "Not set" (unless required), the agency's items by value, the loaded code if missing. */
export function codeOptions(
  items: Pick<PicklistItem, 'value' | 'label'>[] | undefined,
  loaded: string,
  loadedLabel: string | null | undefined,
  required: boolean,
  showCode: boolean,
) {
  const options = [
    ...(required ? [] : [{ id: '', label: 'Not set' }]),
    ...(items ?? []).map((i) => ({ id: i.value, label: showCode ? `${i.value} · ${i.label}` : i.label })),
  ];
  if (loaded && !options.some((o) => o.id === loaded))
    options.push({ id: loaded, label: `${loadedLabel ?? loaded} (not in your agency's list)` });
  return options;
}

/** A code's label for reading: the agency's item, else the record's label, else the code itself; "—" when not set. */
export function codeLabel(
  items: Pick<PicklistItem, 'value' | 'label'>[] | undefined,
  code: string,
  recordLabel: string | null | undefined,
  showCode: boolean,
) {
  if (!code) return '—';
  const label = items?.find((i) => i.value === code)?.label ?? recordLabel ?? undefined;
  if (!label || label === code) return code;
  return showCode ? `${code} · ${label}` : label;
}

function CodeField({
  formId,
  control,
  name,
  picklist,
  isReadOnly,
  loaded,
  loadedLabel,
  isRequired,
  showCode,
  emptyHint,
}: {
  formId: string;
  control: Control<PropertyFormValues>;
  name: 'propertyDescriptionCode' | 'articleTypeCode' | 'gunTypeCode' | 'gunMakeCode';
  picklist: string;
  isReadOnly: boolean;
  loaded: string;
  loadedLabel: string | null | undefined;
  isRequired?: boolean;
  showCode?: boolean;
  /** Said when the agency has loaded no codes into this picklist. */
  emptyHint?: string;
}) {
  const { field, fieldState } = useController({ name, control });
  const user = useCurrentUser();
  // The codes are the agency's picklists (picklist.read). Without it, or when they cannot be read, the code is shown
  // as stored, with the record's label, and cannot be changed here; a save sends it back unchanged.
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const { data: items, error } = useQuery({ ...picklistQuery(picklist), enabled: canReadPicklists });
  const value = field.value ?? '';
  const id = fieldId(formId, name);
  const label = propertyLabels[name];
  if (isReadOnly || error || !canReadPicklists)
    return (
      <TextField
        id={id}
        label={label}
        value={codeLabel(items, value, loadedLabel, Boolean(showCode))}
        isReadOnly
        description={!isReadOnly && !canReadPicklists ? noPicklistsHint : undefined}
      />
    );
  return (
    <SelectField
      id={id}
      label={label}
      isRequired={isRequired}
      placeholder="Choose…"
      description={items && items.length === 0 ? emptyHint : undefined}
      options={codeOptions(items, loaded, loadedLabel, Boolean(isRequired), Boolean(showCode))}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

function ChoiceField({
  formId,
  control,
  name,
  options,
  isReadOnly,
  isRequired,
  description,
  help,
}: {
  formId: string;
  control: Control<PropertyFormValues>;
  name: 'isIdentifiable' | 'serialNumberState';
  options: { id: string; label: string }[];
  isReadOnly: boolean;
  isRequired?: boolean;
  description?: string;
  help?: string;
}) {
  const { field, fieldState } = useController({ name, control });
  const id = fieldId(formId, name);
  const value = (field.value as string | undefined) ?? '';
  if (isReadOnly)
    return (
      <TextField
        id={id}
        label={propertyLabels[name]}
        value={options.find((o) => o.id === value)?.label ?? '—'}
        help={help}
        isReadOnly
      />
    );
  return (
    <SelectField
      id={id}
      label={propertyLabels[name]}
      isRequired={isRequired}
      placeholder="Choose…"
      description={description}
      help={help}
      options={options}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

export interface PropertyFieldsProps {
  formId: string;
  control: Control<PropertyFormValues>;
  isReadOnly: boolean;
  /** The values the record was loaded with (codes kept as options), and the labels the server gave its codes. */
  loaded: PropertyFormValues;
  labels?: CodeLabels;
}

export function PropertyFields({ formId, control, isReadOnly, loaded, labels = {} }: PropertyFieldsProps) {
  const code = useWatch({ control, name: 'propertyDescriptionCode' });
  const serialState = useWatch({ control, name: 'serialNumberState' });
  useIdentifiableFromNumber(control, isReadOnly);
  const firearm = isFirearm(code);
  const ncicHint = 'Your agency has not loaded this NCIC code table, so none can be chosen.';
  return (
    <>
      <section className={styles.card} aria-labelledby={`${formId}-what`}>
        <h2 id={`${formId}-what`} tabIndex={-1} className={styles.cardTitle}>
          What it is
        </h2>
        <div className={styles.fieldGrid}>
          <CodeField
            formId={formId}
            control={control}
            name="propertyDescriptionCode"
            picklist={PropertyPicklists.description}
            isReadOnly={isReadOnly}
            loaded={loaded.propertyDescriptionCode}
            loadedLabel={labels.propertyDescriptionCode}
            isRequired
            showCode
          />
          <ChoiceField
            formId={formId}
            control={control}
            name="isIdentifiable"
            options={identifiableOptions}
            isReadOnly={isReadOnly}
            isRequired
            description="Yes shares it with your jurisdiction's other agencies; no keeps it your agency's."
            help="An item with a serial or owner-applied number can be told apart: typing one answers Yes."
          />
          <CodeField
            formId={formId}
            control={control}
            name="articleTypeCode"
            picklist={PropertyPicklists.articleType}
            isReadOnly={isReadOnly}
            loaded={loaded.articleTypeCode}
            loadedLabel={labels.articleTypeCode}
            showCode
            emptyHint={ncicHint}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="make"
            {...typedAsName}
            label={propertyLabels.make}
            isReadOnly={isReadOnly}
            maxLength={propertyLimits.make}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="model"
            {...typedAsName}
            label={propertyLabels.model}
            isReadOnly={isReadOnly}
            maxLength={propertyLimits.model}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="color"
            label={propertyLabels.color}
            isReadOnly={isReadOnly}
            maxLength={propertyLimits.color}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="size"
            label={propertyLabels.size}
            isReadOnly={isReadOnly}
            maxLength={propertyLimits.size}
          />
        </div>
        <FormTextField
          formId={formId}
          control={control}
          name="description"
          label={propertyLabels.description}
          help="What the item is and its distinguishing marks. What happened to it goes on the report."
          multiline
          rows={3}
          isReadOnly={isReadOnly}
          maxLength={propertyLimits.description}
        />
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-numbers`}>
        <h2 id={`${formId}-numbers`} tabIndex={-1} className={styles.cardTitle}>
          Numbers
        </h2>
        <div className={styles.fieldGrid}>
          <ChoiceField
            formId={formId}
            control={control}
            name="serialNumberState"
            options={serialStateOptions}
            isReadOnly={isReadOnly}
            isRequired
          />
          {serialState === SerialStates.known && (
            <FormTextField
              formId={formId}
              control={control}
              name="serialNumber"
              {...typedInCapitals}
              label={propertyLabels.serialNumber}
              help="As it is marked on the item. The index compares letters and digits only."
              mono
              autoComplete="off"
              isReadOnly={isReadOnly}
              maxLength={propertyLimits.serialAsMarked}
            />
          )}
          <FormTextField
            formId={formId}
            control={control}
            name="ownerAppliedNumber"
            {...typedInCapitals}
            label={propertyLabels.ownerAppliedNumber}
            help="A number the owner engraved or marked on it, if any."
            mono
            autoComplete="off"
            isReadOnly={isReadOnly}
            maxLength={propertyLimits.serialAsMarked}
          />
        </div>
      </section>

      {firearm && (
        <section className={styles.card} aria-labelledby={`${formId}-firearm`}>
          <h2 id={`${formId}-firearm`} tabIndex={-1} className={styles.cardTitle}>
            Firearm
          </h2>
          <div className={styles.fieldGrid}>
            <CodeField
              formId={formId}
              control={control}
              name="gunTypeCode"
              picklist={PropertyPicklists.gunType}
              isReadOnly={isReadOnly}
              loaded={loaded.gunTypeCode}
              loadedLabel={labels.gunTypeCode}
              showCode
              emptyHint={ncicHint}
            />
            <CodeField
              formId={formId}
              control={control}
              name="gunMakeCode"
              picklist={PropertyPicklists.gunMake}
              isReadOnly={isReadOnly}
              loaded={loaded.gunMakeCode}
              loadedLabel={labels.gunMakeCode}
              showCode
              emptyHint={ncicHint}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="caliber"
              {...typedInDigits}
              label={propertyLabels.caliber}
              help="Digits only, as NCIC writes it: 9 for 9 mm, 12 for 12 gauge."
              mono
              isReadOnly={isReadOnly}
              maxLength={propertyLimits.caliber}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="barrelLength"
              inputMode="decimal"
              label={propertyLabels.barrelLength}
              isReadOnly={isReadOnly}
              maxLength={5}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="finish"
              label={propertyLabels.finish}
              isReadOnly={isReadOnly}
              maxLength={propertyLimits.finish}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="importer"
              {...typedAsName}
              label={propertyLabels.importer}
              isReadOnly={isReadOnly}
              maxLength={propertyLimits.importer}
            />
          </div>
        </section>
      )}
    </>
  );
}

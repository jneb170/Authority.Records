// The vehicle's fields, for the vehicle page (read and edit) and the new-vehicle form. The shared vehicle stores codes,
// not picklist ids (D3): make, style and colours are NCIC codes chosen from the agency's picklists by their value; when
// the agency has loaded none of a table (or the user cannot read picklists) the code is typed, and the server accepts it
// only if it is in the embedded NCIC table. A stored code that is not in the user's agency's list stays an option, so
// a save sends it back unchanged unless the user picks another. The vehicle type is one of a fixed list. The VIN field
// says its warnings as the user types and asks for the reason a new VIN with warnings is right (D2); it takes a
// keyboard-wedge scan, whose closing Enter does not send the form (D22).
import { useQuery } from '@tanstack/react-query';
import { useController, useWatch, type Control } from 'react-hook-form';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { fieldId, FormTextField } from '../../components/form';
import { StatusMessage } from '../../components/StatusMessage';
import { typedAsName, typedInCapitals, typedInDigits } from '../../components/keyboardKinds';
import { VehiclePicklists, VinStates, type PicklistItem } from './api';
import { vehicleTypeLabel, vehicleTypes } from './display';
import { acceptedWarningsText, describeVinWarning, plateLimits, vinLimits } from './vin';
import { pendingVinWarnings, vehicleLabels, vehicleLimits, type VehicleFormValues } from './vehicleForm';
import styles from './vehicles.module.css';

type CodeName =
  | 'makeCode'
  | 'styleCode'
  | 'primaryColorCode'
  | 'secondaryColorCode'
  | 'vehicleTypeCode'
  | 'plateStateCode'
  | 'plateTypeCode';

/** The labels the record gave its codes (from the server, in the viewer's agency's terms). */
export type CodeLabels = Partial<Record<CodeName, string | null | undefined>>;

/** The options for a code select: "Not set", the agency's items by value, the loaded code if missing. */
export function codeOptions(
  items: Pick<PicklistItem, 'value' | 'label'>[] | undefined,
  loaded: string,
  loadedLabel: string | null | undefined,
  showCode: boolean,
) {
  const options = [
    { id: '', label: 'Not set' },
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

/**
 * A code chosen from one of the agency's picklists, or typed where it has loaded none (or the user's role cannot read
 * them). `typedHint` says what to type then.
 */
export function useCodeList(picklist: string) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.picklistRead);
  const query = useQuery({ ...picklistQuery(picklist), enabled: canRead });
  const typed = !canRead || Boolean(query.error) || (query.data !== undefined && query.data.length === 0);
  return { items: query.data, typed, loading: canRead && query.isPending, canRead };
}

function CodeField({
  formId,
  control,
  name,
  picklist,
  isReadOnly,
  loaded,
  loadedLabel,
  showCode = true,
  typedHint,
}: {
  formId: string;
  control: Control<VehicleFormValues>;
  name: CodeName;
  picklist: string;
  isReadOnly: boolean;
  loaded: string;
  loadedLabel: string | null | undefined;
  showCode?: boolean;
  typedHint: string;
}) {
  const { field, fieldState } = useController({ name, control });
  const { items, typed, canRead } = useCodeList(picklist);
  const value = (field.value as string | undefined) ?? '';
  const id = fieldId(formId, name);
  const label = vehicleLabels[name];
  if (isReadOnly)
    return <TextField id={id} label={label} value={codeLabel(items, value, loadedLabel, showCode)} isReadOnly />;
  if (typed)
    return (
      <TextField
        id={id}
        label={label}
        mono
        autoComplete="off"
        maxLength={vehicleLimits.code}
        {...typedInCapitals}
        value={value}
        onChange={(v) => field.onChange(v.toUpperCase())}
        onBlur={field.onBlur}
        inputRef={field.ref}
        description={
          canRead
            ? `Your agency has not loaded this table: ${typedHint}`
            : `Your role cannot read the agency's picklists: ${typedHint}`
        }
        error={fieldState.error?.message}
      />
    );
  return (
    <SelectField
      id={id}
      label={label}
      placeholder="Choose…"
      options={codeOptions(items, loaded, loadedLabel, showCode)}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

/** The fixed vehicle types (D3), labelled from the agency's VehicleType picklist where it has the value. */
function TypeField({
  formId,
  control,
  isReadOnly,
  loadedLabel,
}: {
  formId: string;
  control: Control<VehicleFormValues>;
  isReadOnly: boolean;
  loadedLabel: string | null | undefined;
}) {
  const { field, fieldState } = useController({ name: 'vehicleTypeCode', control });
  const { items } = useCodeList(VehiclePicklists.type);
  const value = field.value ?? '';
  const label = (t: string) => vehicleTypeLabel(t, items?.find((i) => i.value === t)?.label);
  const id = fieldId(formId, 'vehicleTypeCode');
  if (isReadOnly)
    return (
      <TextField
        id={id}
        label={vehicleLabels.vehicleTypeCode}
        value={value ? (items ? label(value) : (loadedLabel ?? label(value))) : '—'}
        isReadOnly
      />
    );
  return (
    <SelectField
      id={id}
      label={vehicleLabels.vehicleTypeCode}
      placeholder="Choose…"
      options={[{ id: '', label: 'Not set' }, ...vehicleTypes.map((t) => ({ id: t, label: label(t) }))]}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

const vinStateOptions = [
  { id: VinStates.known, label: 'Known: enter it below' },
  { id: VinStates.unknown, label: 'Unknown: not read yet' },
];

export interface VehicleFieldsProps {
  formId: string;
  control: Control<VehicleFormValues>;
  isReadOnly: boolean;
  /** The values the record was loaded with (codes kept as options), and the labels the server gave its codes. */
  loaded: VehicleFormValues;
  labels?: CodeLabels;
  /** The VIN the vehicle has (its warnings were accepted); none on the new-vehicle form. */
  storedVin?: string | null;
  /** The warnings accepted on the stored VIN (`vinWarnings`), said under the VIN while it is unchanged. */
  acceptedWarnings?: readonly string[];
  /** The warnings the server raised on the last send (422 vehicle.vin-warning), if the screen's own check missed any. */
  serverWarnings?: readonly string[];
}

export function VehicleFields({
  formId,
  control,
  isReadOnly,
  loaded,
  labels = {},
  storedVin,
  acceptedWarnings = [],
  serverWarnings = [],
}: VehicleFieldsProps) {
  const vinState = useWatch({ control, name: 'vinState' });
  const vin = useWatch({ control, name: 'vin' });
  const own = pendingVinWarnings({ vinState, vin }, storedVin);
  const pending = own.length > 0 || vinState !== VinStates.known ? own : serverWarnings;
  const vinField = useController({ name: 'vinState', control });
  const accepted = vinState === VinStates.known && pending.length === 0 ? acceptedWarningsText(acceptedWarnings) : '';
  const ncic = (table: string) => `type the NCIC ${table} code.`;
  return (
    <>
      <section className={styles.card} aria-labelledby={`${formId}-identity`}>
        <h2 id={`${formId}-identity`} tabIndex={-1} className={styles.cardTitle}>
          Identification
        </h2>
        <div className={styles.fieldGrid}>
          {isReadOnly ? (
            <TextField
              id={fieldId(formId, 'vinState')}
              label={vehicleLabels.vinState}
              value={vinState === VinStates.known ? 'Known' : 'Unknown: not read yet'}
              isReadOnly
            />
          ) : (
            <SelectField
              id={fieldId(formId, 'vinState')}
              label={vehicleLabels.vinState}
              isRequired
              options={vinStateOptions}
              selectedKey={vinField.field.value}
              onSelectionChange={(key) => {
                vinField.field.onChange(key);
                vinField.field.onBlur();
              }}
              error={vinField.fieldState.error?.message}
            />
          )}
          {vinState === VinStates.known && (
            <FormTextField
              formId={formId}
              control={control}
              name="vin"
              {...typedInCapitals}
              label={vehicleLabels.vin}
              isRequired={!isReadOnly}
              isReadOnly={isReadOnly}
              mono
              autoComplete="off"
              maxLength={vinLimits.asTyped}
              description={accepted || undefined}
              help={
                isReadOnly
                  ? undefined
                  : `${vinLimits.min} to ${vinLimits.max} letters and digits; spaces and dashes are dropped. A scanned VIN may end with Enter: it does not send the form.`
              }
              // A keyboard-wedge scanner ends with Enter; here it must not submit a half-filled form.
              onKeyDown={(e) => {
                if (e.key === 'Enter') e.preventDefault();
                else e.continuePropagation();
              }}
            />
          )}
          <FormTextField
            formId={formId}
            control={control}
            name="ownerAppliedNumber"
            {...typedInCapitals}
            label={vehicleLabels.ownerAppliedNumber}
            isReadOnly={isReadOnly}
            mono
            autoComplete="off"
            maxLength={vehicleLimits.ownerAppliedNumberAsMarked}
            help={isReadOnly ? undefined : 'A number the owner marked on the vehicle, as marked.'}
          />
        </div>
        {!isReadOnly && pending.length > 0 && (
          <div className={styles.stack}>
            <StatusMessage kind="warning" title="Check the VIN">
              {pending.map(describeVinWarning).join(' ')} If it is right as read (an older, imported or kit vehicle),
              say why below.
            </StatusMessage>
            <FormTextField
              formId={formId}
              control={control}
              name="vinOverrideReason"
              label={vehicleLabels.vinOverrideReason}
              isRequired
              multiline
              rows={2}
              maxLength={vehicleLimits.reason}
              description="Kept in the audit trail as written: leave the VIN itself out."
            />
          </div>
        )}
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-description`}>
        <h2 id={`${formId}-description`} tabIndex={-1} className={styles.cardTitle}>
          Description
        </h2>
        <div className={styles.fieldGrid}>
          <FormTextField
            formId={formId}
            control={control}
            name="modelYear"
            {...typedInDigits}
            label={vehicleLabels.modelYear}
            isReadOnly={isReadOnly}
            maxLength={4}
            autoComplete="off"
          />
          <CodeField
            formId={formId}
            control={control}
            name="makeCode"
            picklist={VehiclePicklists.make}
            isReadOnly={isReadOnly}
            loaded={loaded.makeCode}
            loadedLabel={labels.makeCode}
            typedHint={ncic('make (VMA)')}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="model"
            {...typedAsName}
            label={vehicleLabels.model}
            isReadOnly={isReadOnly}
            maxLength={vehicleLimits.model}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="modelCode"
            {...typedInCapitals}
            label={vehicleLabels.modelCode}
            isReadOnly={isReadOnly}
            mono
            maxLength={vehicleLimits.modelCode}
            description={isReadOnly ? undefined : 'Optional: up to 3 letters and digits (NCIC VMO).'}
          />
          <CodeField
            formId={formId}
            control={control}
            name="styleCode"
            picklist={VehiclePicklists.style}
            isReadOnly={isReadOnly}
            loaded={loaded.styleCode}
            loadedLabel={labels.styleCode}
            typedHint={ncic('style (VST)')}
          />
          <TypeField formId={formId} control={control} isReadOnly={isReadOnly} loadedLabel={labels.vehicleTypeCode} />
          <CodeField
            formId={formId}
            control={control}
            name="primaryColorCode"
            picklist={VehiclePicklists.color}
            isReadOnly={isReadOnly}
            loaded={loaded.primaryColorCode}
            loadedLabel={labels.primaryColorCode}
            showCode={false}
            typedHint={ncic('color (VCO)')}
          />
          <CodeField
            formId={formId}
            control={control}
            name="secondaryColorCode"
            picklist={VehiclePicklists.color}
            isReadOnly={isReadOnly}
            loaded={loaded.secondaryColorCode}
            loadedLabel={labels.secondaryColorCode}
            showCode={false}
            typedHint={`${ncic('color (VCO)')} Two-tone: the front or top color first.`}
          />
        </div>
        <FormTextField
          formId={formId}
          control={control}
          name="features"
          label={vehicleLabels.features}
          help={
            isReadOnly
              ? undefined
              : 'What the vehicle is: damage, decals, aftermarket parts. What happened on a report goes on the report.'
          }
          multiline
          rows={3}
          isReadOnly={isReadOnly}
          maxLength={vehicleLimits.features}
        />
      </section>
    </>
  );
}

/** The first plate on the new-vehicle form (optional): a later plate is recorded on the vehicle's page. */
export function FirstPlateFields({ formId, control }: { formId: string; control: Control<VehicleFormValues> }) {
  const unknown = useController({ name: 'plateStateUnknown', control });
  const nonExpiring = useController({ name: 'plateNonExpiring', control });
  return (
    <section className={styles.card} aria-labelledby={`${formId}-plate`}>
      <h2 id={`${formId}-plate`} className={styles.cardTitle}>
        Plate
      </h2>
      <p className={styles.muted}>Optional. Recording the plate now checks the index for it before you add.</p>
      <div className={styles.fieldGrid}>
        <FormTextField
          formId={formId}
          control={control}
          name="plateNumber"
          {...typedInCapitals}
          label={vehicleLabels.plateNumber}
          mono
          autoComplete="off"
          maxLength={plateLimits.asTyped}
          description={`Up to ${plateLimits.max} letters and digits, as NCIC takes it.`}
        />
        <CodeField
          formId={formId}
          control={control}
          name="plateStateCode"
          picklist={VehiclePicklists.state}
          isReadOnly={false}
          loaded=""
          loadedLabel={undefined}
          typedHint="type the US postal code (TX)."
        />
        <CheckboxField
          label={vehicleLabels.plateStateUnknown}
          isSelected={unknown.field.value}
          onChange={(v) => unknown.field.onChange(v)}
        />
        <FormTextField
          formId={formId}
          control={control}
          name="plateExpiryYear"
          {...typedInDigits}
          label={vehicleLabels.plateExpiryYear}
          maxLength={4}
          autoComplete="off"
        />
        <CheckboxField
          label={vehicleLabels.plateNonExpiring}
          isSelected={nonExpiring.field.value}
          onChange={(v) => nonExpiring.field.onChange(v)}
        />
        <CodeField
          formId={formId}
          control={control}
          name="plateTypeCode"
          picklist={VehiclePicklists.plateType}
          isReadOnly={false}
          loaded=""
          loadedLabel={undefined}
          typedHint="type the NCIC plate type (LIT) code."
        />
      </div>
    </section>
  );
}

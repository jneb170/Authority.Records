// A field contact's fields, for entry and for a change under the lock (roadmap 1.17, PR 8a): the kind first, since the
// rest follows from it; when and where; the vehicles and the people, one card each, so nobody shares a line with anybody
// (D9: a person's own page shows their contact and no one else's); what the officer did and on what basis. The state's
// questions about a stop are StopDataFields'.
import { useState, type ReactNode } from 'react';
import { useController, useFieldArray, type Control, type FieldPath, type UseFormReturn } from 'react-hook-form';
import { Car, Trash2, UserPlus, UserX } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormDateTimeField, FormTextField, fieldId } from '../../components/form';
import { LocationPicker } from '../../components/LocationPicker';
import { vehicleWithheldHint } from '../../components/PseudonymNote';
import { StatusMessage } from '../../components/StatusMessage';
import { resolveLocal } from '../../time/zonedTime';
import { NameSearch } from '../arrests/ArresteePicker';
import { NewNameDialog } from '../arrests/NewNameDialog';
import { occurredOnChoices } from '../incidents/incidentForm';
import { VehiclePicker } from '../vehicles/VehiclePicker';
import type { FieldContact, FieldContactOptions } from './api';
import {
  asksReason,
  contactLabels,
  emptyPerson,
  emptyVehicle,
  limits,
  nextRole,
  offeredActions,
  type FieldContactValues,
  type FormContext,
  type PersonLine,
} from './fieldContactForm';
import { kinds } from './labels';
import styles from './field-contacts.module.css';

type Form = UseFormReturn<FieldContactValues>;
type Name = FieldPath<FieldContactValues>;

const withheldText = 'It names someone who is not shown to you, so it is shown in part and kept as recorded.';

function FormSelect({
  formId,
  name,
  control,
  label,
  options,
  isReadOnly = false,
  isRequired = false,
  description,
}: {
  formId: string;
  name: Name;
  control: Control<FieldContactValues>;
  label: string;
  options: { id: string; label: string }[];
  isReadOnly?: boolean;
  isRequired?: boolean;
  description?: string | undefined;
}) {
  const { field, fieldState } = useController({ name, control });
  const value = (field.value as string | null | undefined) ?? '';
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
      description={description}
      isRequired={isRequired}
      {...(fieldState.error?.message ? { error: fieldState.error.message } : {})}
      options={options}
      selectedKey={value}
      onSelectionChange={field.onChange}
    />
  );
}

export interface FieldContactFieldsProps {
  form: Form;
  formId: string;
  options: FieldContactOptions;
  settings: AgencySettings;
  context: FormContext;
  isReadOnly: boolean;
  /** The contact as it stands, for a change. */
  stored?: FieldContact | undefined;
  /** The stop's questions, shown after the people of a motor vehicle stop. */
  stopSection?: ReactNode;
}

export function FieldContactFields({
  form,
  formId,
  options,
  settings,
  context,
  isReadOnly,
  stored,
  stopSection,
}: FieldContactFieldsProps) {
  const user = useCurrentUser();
  const { control, watch, setValue, formState } = form;
  const kind = watch('kind');
  const isStop = kind === 'MotorVehicleStop';
  const kindField = useController({ name: 'kind', control });
  const location = useController({ name: 'locationId', control });
  // A submitted contact is made a stop only once it is returned (FieldContact.Update): it would have no stop data.
  const mayBecomeStop = !(
    context.stopHasOwnReason &&
    stored?.status === 'Submitted' &&
    stored.kind !== 'MotorVehicleStop'
  );
  const kindsOffered = kinds.filter(
    (k) => options.kinds.some((o) => o.value === k.id) && (mayBecomeStop || k.id !== 'MotorVehicleStop'),
  );
  // The contact says that some of its texts are shown in part, not which: one that holds nothing is free to fill in.
  const held = (name: 'locationDetail' | 'legalBasis' | 'narrative') =>
    Boolean(stored?.textWithheld) && Boolean(stored?.[name]);
  const kindRules = options.kinds.find((k) => k.value === kind);
  const reasons = [
    { id: '', label: 'Choose the reason' },
    ...options.reasons.map((r) => ({ id: r.id, label: r.label })),
    // A reason the agency has since retired stays on the contact that has it.
    ...(stored?.reasonId && !options.reasons.some((r) => r.id === stored.reasonId)
      ? [{ id: stored.reasonId, label: stored.reason ?? 'The reason recorded' }]
      : []),
  ];

  const time = (name: 'contactedAt' | 'endedAt') => {
    const choice = `${name}Choice` as const;
    // An answer kept from before (the form opened, or the contact read, in the repeated hour) asks nothing of another time.
    const asks =
      resolveLocal(watch(name), context.zone)?.kind === 'ambiguous' &&
      (watch(choice) !== undefined || settings.ambiguousLocalTime === 'Ask');
    return (
      <div>
        <FormDateTimeField
          formId={formId}
          control={control}
          name={name}
          label={contactLabels[name] ?? name}
          timeZone={context.zone}
          isReadOnly={isReadOnly}
          isRequired={name === 'contactedAt'}
          description={name === 'endedAt' ? 'Optional.' : `In ${context.zone}`}
        />
        {!isReadOnly && asks && (
          <SelectField
            id={fieldId(formId, choice)}
            label={`${contactLabels[name]}: that time happens twice (the clocks went back). Which one?`}
            options={occurredOnChoices}
            selectedKey={watch(choice) ?? ''}
            onSelectionChange={(k) =>
              setValue(choice, (k || undefined) as FieldContactValues[typeof choice], { shouldDirty: true })
            }
            error={formState.errors[choice]?.message}
          />
        )}
      </div>
    );
  };

  return (
    <div className={styles.stack}>
      <section className={styles.card} aria-labelledby={`${formId}-what`}>
        <h2 id={`${formId}-what`} className={styles.cardTitle}>
          The contact
        </h2>
        <div className={styles.group}>
          <ChoiceField
            id={fieldId(formId, 'kind')}
            label={contactLabels.kind ?? ''}
            isRequired
            isReadOnly={isReadOnly}
            options={kindsOffered.map((k) => ({ ...k }))}
            value={kind}
            onChange={(k) => {
              kindField.field.onChange(k);
              // Someone already on the form takes the part the new kind gives them, while nobody chose another.
              const people = form.getValues('persons');
              const only = people.length === 1 && !people[0]?.lineId ? people[0] : undefined;
              if (only && (only.role === 'Contacted' || only.role === 'Driver'))
                setValue('persons.0.role', nextRole(k, []), { shouldDirty: true });
              // A stop needs its driver in its vehicle.
              const [car, another] = form.getValues('vehicles');
              if (only && !only.vehicleKey && k === 'MotorVehicleStop' && car && !another)
                setValue('persons.0.vehicleKey', car.key, { shouldDirty: true });
            }}
            description={kinds.find((k) => k.id === kind)?.help}
            error={formState.errors.kind?.message}
          />
          {!isReadOnly && !isStop && stored?.kind === 'MotorVehicleStop' && stored.stopData && (
            <StatusMessage kind="warning">
              Saved as another kind, this contact loses its stop data. Choosing a motor vehicle stop again does not
              bring it back.
            </StatusMessage>
          )}
          {kind !== '' && asksReason(kind, context) && (
            <FormSelect
              formId={formId}
              name="reasonId"
              control={control}
              label={contactLabels.reasonId ?? ''}
              options={reasons}
              isReadOnly={isReadOnly}
              isRequired
            />
          )}
          <div className={styles.grid}>
            {time('contactedAt')}
            {time('endedAt')}
          </div>
          {context.locationHidden && !location.field.value && (
            <p className={styles.note}>
              This contact is at a location you may not see. It stays as recorded unless you choose another.
            </p>
          )}
          {isReadOnly ? (
            stored?.place && <TextField label="Location" value={stored.place} isReadOnly />
          ) : (
            <LocationPicker
              id={fieldId(formId, 'locationId')}
              isRequired={!context.locationHidden}
              value={location.field.value}
              onChange={location.field.onChange}
              canRead={hasPermission(user, Permissions.locationRead)}
              canCreate={
                hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)
              }
              canReadPicklists={hasPermission(user, Permissions.picklistRead)}
              agencyState={settings.state}
              error={formState.errors.locationId?.message}
            />
          )}
          <FormTextField
            formId={formId}
            name="locationDetail"
            control={control}
            label={contactLabels.locationDetail ?? ''}
            maxLength={limits.locationDetail}
            isReadOnly={isReadOnly || held('locationDetail')}
            description={held('locationDetail') ? withheldText : 'Such as a direction of travel or a parking lot.'}
          />
        </div>
      </section>

      <Vehicles form={form} formId={formId} settings={settings} isReadOnly={isReadOnly} isStop={isStop} />
      <People form={form} formId={formId} options={options} isReadOnly={isReadOnly} kind={kind} />

      {isStop && stopSection}

      <Actions form={form} formId={formId} options={options} isReadOnly={isReadOnly} stored={stored} />

      <section className={styles.card} aria-labelledby={`${formId}-why`}>
        <h2 id={`${formId}-why`} className={styles.cardTitle}>
          Basis and narrative
        </h2>
        <div className={styles.group}>
          <FormTextField
            formId={formId}
            name="legalBasis"
            control={control}
            label={contactLabels.legalBasis ?? ''}
            multiline
            rows={3}
            maxLength={limits.legalBasis}
            isReadOnly={isReadOnly || held('legalBasis')}
            description={
              held('legalBasis')
                ? withheldText
                : isStop
                  ? 'What was seen or known that justified the stop. A linked citation answers it.'
                  : kindRules?.needsLegalBasis
                    ? 'What was seen or known that justified it. Needed before the contact is submitted.'
                    : 'What was seen or known that led to it.'
            }
          />
          <FormTextField
            formId={formId}
            name="narrative"
            control={control}
            label={contactLabels.narrative ?? ''}
            multiline
            rows={5}
            maxLength={limits.narrative}
            isReadOnly={isReadOnly || held('narrative')}
            {...(held('narrative') ? { description: withheldText } : {})}
          />
        </div>
      </section>
    </div>
  );
}

function ListError({ formId, name, message }: { formId: string; name: string; message: string | undefined }) {
  return (
    <p id={fieldId(formId, name)} tabIndex={-1} role={message ? 'alert' : undefined} className={styles.fieldError}>
      {message}
    </p>
  );
}

/** A list's own error ("Name at least one…"): React Hook Form keeps it on the array, or on its root. */
const listMessage = (e: unknown): string | undefined => {
  const error = e as { message?: string; root?: { message?: string } } | undefined;
  return error?.message ?? error?.root?.message;
};

function Vehicles({
  form,
  formId,
  settings,
  isReadOnly,
  isStop,
}: {
  form: Form;
  formId: string;
  settings: AgencySettings;
  isReadOnly: boolean;
  isStop: boolean;
}) {
  const user = useCurrentUser();
  const { control, watch, setValue, getValues, formState } = form;
  const list = useFieldArray({ control, name: 'vehicles', keyName: 'rowId' });
  const lines = watch('vehicles');
  // While a vehicle here is withheld from the user, no other vehicle record is put on the contact and that one is not taken
  // off: the server refuses it (FieldContactPseudonyms), so it is not offered.
  const held = lines.some((v) => v.vehicleWithheld);

  const add = (line: FieldContactValues['vehicles'][number]) => {
    // The first vehicle takes whoever was driving or riding: a stop needs its vehicle and its driver together.
    if (lines.length === 0)
      getValues('persons').forEach((p, i) => {
        if (!p.vehicleKey && (p.role === 'Driver' || p.role === 'Passenger'))
          setValue(`persons.${i}.vehicleKey`, line.key, { shouldDirty: true });
      });
    list.append(line, { shouldFocus: false });
  };
  const remove = (index: number) => {
    const gone = lines[index]?.key;
    getValues('persons').forEach((p, i) => {
      if (p.vehicleKey && p.vehicleKey === gone) setValue(`persons.${i}.vehicleKey`, '', { shouldDirty: true });
    });
    list.remove(index);
  };

  return (
    <section className={styles.card} aria-labelledby={`${formId}-vehicles`}>
      <h2 id={`${formId}-vehicles`} className={styles.cardTitle}>
        {isStop ? 'Vehicle' : 'Vehicles'}
      </h2>
      <ListError formId={formId} name="vehicles" message={listMessage(formState.errors.vehicles)} />
      {list.fields.map((row, i) => {
        const line = lines[i];
        if (!line) return null;
        const title = line.vehicleId || line.hidden || line.lineId ? line.label : 'Vehicle not in the index';
        return (
          <div key={row.rowId} className={styles.entry} role="group" aria-label={`Vehicle ${i + 1}`}>
            <div className={styles.entryHead}>
              <h3>
                Vehicle {i + 1}: {title}
              </h3>
              {/* A line whose words are withheld is kept by the server (FieldContactPseudonyms), so it is not taken off. */}
              {!isReadOnly && !line.descriptionWithheld && !line.vehicleWithheld && (
                <Button variant="quiet" onPress={() => remove(i)}>
                  <Trash2 aria-hidden="true" />
                  Remove vehicle {i + 1}
                </Button>
              )}
            </div>
            {line.vehicleWithheld ? (
              <p className={styles.note}>{vehicleWithheldHint} They are kept as recorded.</p>
            ) : (
              <div className={styles.grid}>
                <FormTextField
                  formId={formId}
                  name={`vehicles.${i}.plateNumber`}
                  control={control}
                  label="Plate seen"
                  upperCase
                  mono
                  maxLength={limits.plateTyped}
                  isReadOnly={isReadOnly}
                  {...(line.vehicleId ? { description: 'Blank takes the record’s own.' } : {})}
                />
                <FormTextField
                  formId={formId}
                  name={`vehicles.${i}.plateStateCode`}
                  control={control}
                  label="Plate state"
                  upperCase
                  maxLength={2}
                  isReadOnly={isReadOnly}
                />
              </div>
            )}
            <FormTextField
              formId={formId}
              name={`vehicles.${i}.description`}
              control={control}
              label="Description"
              maxLength={limits.description}
              isReadOnly={isReadOnly || line.descriptionWithheld}
              description={line.descriptionWithheld ? withheldText : 'Colour, make, damage, stickers.'}
            />
          </div>
        );
      })}
      {!isReadOnly && lines.length < limits.vehicles && (
        <div className={styles.stack}>
          {held && (
            <p className={styles.note}>
              A vehicle on this contact is withheld from you, so none can be added from the vehicle index here.
            </p>
          )}
          {!held && hasPermission(user, Permissions.vehicleRead) && (
            <VehiclePicker
              isRequired={false}
              id={`${formId}-vehicle-search`}
              onChoose={(v) =>
                add({
                  ...emptyVehicle(''),
                  vehicleId: v.id,
                  label: [v.title, v.plate].filter(Boolean).join(' · '),
                })
              }
            />
          )}
          <div>
            <Button onPress={() => add(emptyVehicle(settings.state))}>
              <Car aria-hidden="true" />
              Add a vehicle not in the index
            </Button>
          </div>
        </div>
      )}
    </section>
  );
}

function People({
  form,
  formId,
  options,
  isReadOnly,
  kind,
}: {
  form: Form;
  formId: string;
  options: FieldContactOptions;
  isReadOnly: boolean;
  kind: string;
}) {
  const user = useCurrentUser();
  const { control, watch, formState } = form;
  const list = useFieldArray({ control, name: 'persons', keyName: 'rowId' });
  const lines = watch('persons');
  const vehicles = watch('vehicles');
  const [typed, setTyped] = useState('');
  const [naming, setNaming] = useState(false);
  const mayReadNames = hasPermission(user, Permissions.nameRead);
  // While someone on the contact is under a protected name, nobody new is tied to a name record here, and that person is
  // not taken off: the server refuses it (FieldContactPseudonyms), so it is not offered.
  const held = lines.some((p) => p.nameWithheld);

  const add = (who: Partial<PersonLine>) => {
    const role = nextRole(kind, lines);
    const rides = role === 'Driver' || role === 'Passenger';
    list.append(
      {
        ...emptyPerson(role),
        ...who,
        vehicleKey: rides && vehicles.length === 1 ? (vehicles[0]?.key ?? '') : '',
      },
      { shouldFocus: false },
    );
  };
  const roleOptions = options.personRoles.map((r) => ({ id: r.value, label: r.label }));
  const vehicleOptions = [
    { id: '', label: 'Not in a vehicle' },
    ...vehicles.map((v, i) => ({
      id: v.key,
      label: `Vehicle ${i + 1}${v.label || v.plateNumber ? `: ${v.label || v.plateNumber}` : ''}`,
    })),
  ];

  return (
    <section className={styles.card} aria-labelledby={`${formId}-persons`}>
      <h2 id={`${formId}-persons`} className={styles.cardTitle}>
        People
      </h2>
      <ListError formId={formId} name="persons" message={listMessage(formState.errors.persons)} />
      {list.fields.map((row, i) => {
        const line = lines[i];
        if (!line) return null;
        return (
          <div key={row.rowId} className={styles.entry} role="group" aria-label={`Person ${i + 1}`}>
            <div className={styles.entryHead}>
              <h3>
                Person {i + 1}: {line.label}
              </h3>
              {!isReadOnly && !line.nameWithheld && !line.descriptionWithheld && (
                <Button variant="quiet" onPress={() => list.remove(i)}>
                  <Trash2 aria-hidden="true" />
                  Remove person {i + 1}
                </Button>
              )}
            </div>
            <div className={styles.grid}>
              <FormSelect
                formId={formId}
                name={`persons.${i}.role`}
                control={control}
                label="Part in the contact"
                options={roleOptions}
                isReadOnly={isReadOnly}
                isRequired
              />
              {vehicles.length > 0 && (
                <FormSelect
                  formId={formId}
                  name={`persons.${i}.vehicleKey`}
                  control={control}
                  label="In which vehicle"
                  options={vehicleOptions}
                  isReadOnly={
                    isReadOnly ||
                    // Which vehicle a person under a protected name was in may be what withholds it, so it stays as recorded.
                    (line.nameWithheld && vehicles.some((v) => v.key === line.vehicleKey && v.vehicleWithheld))
                  }
                />
              )}
              {!line.bornKnown && !line.nameWithheld && (
                <>
                  <FormTextField
                    formId={formId}
                    name={`persons.${i}.estimatedAgeLow`}
                    control={control}
                    label="Youngest age it could be"
                    inputMode="numeric"
                    maxLength={3}
                    isReadOnly={isReadOnly}
                  />
                  <FormTextField
                    formId={formId}
                    name={`persons.${i}.estimatedAgeHigh`}
                    control={control}
                    label="Oldest age it could be"
                    inputMode="numeric"
                    maxLength={3}
                    isReadOnly={isReadOnly}
                  />
                </>
              )}
            </div>
            <FormTextField
              formId={formId}
              name={`persons.${i}.descriptionAtTime`}
              control={control}
              label="Description at the time"
              multiline
              rows={2}
              maxLength={limits.description}
              isReadOnly={isReadOnly || line.descriptionWithheld}
              isRequired={line.unidentified}
              description={line.descriptionWithheld ? withheldText : 'Clothing, build, marks, anything carried.'}
            />
          </div>
        );
      })}
      {!isReadOnly && held && (
        <p className={styles.note}>
          Someone on this contact is under a protected name, so nobody can be added from the name index here.
        </p>
      )}
      {!isReadOnly && lines.length < limits.persons && (
        <div className={styles.stack}>
          {mayReadNames && !held && (
            <NameSearch
              id={`${formId}-name-search`}
              label="Add a person from the name index"
              onTyped={setTyped}
              onChoose={(n) => add(named(n))}
            />
          )}
          <div className={styles.actions}>
            {mayReadNames && !held && hasPermission(user, Permissions.nameWrite) && (
              <Button onPress={() => setNaming(true)}>
                <UserPlus aria-hidden="true" />
                New name…
              </Button>
            )}
            <Button onPress={() => add({})}>
              <UserX aria-hidden="true" />
              Add a person not identified
            </Button>
          </div>
        </div>
      )}
      {naming && (
        <NewNameDialog
          typed={typed}
          onCancel={() => setNaming(false)}
          onChosen={(n) => {
            setNaming(false);
            add(named(n));
          }}
        />
      )}
    </section>
  );
}

const named = (n: { id: string; label: string; dateOfBirth?: string | null | undefined }): Partial<PersonLine> => ({
  nameId: n.id,
  label: n.label,
  unidentified: false,
  // A date of birth on the record is their age: none is estimated (EstimatedAge.Check). Of a name just entered, whether
  // it has one is not known here, and the server says so if an age is given.
  bornKnown: Boolean(n.dateOfBirth),
});

function Actions({
  form,
  formId,
  options,
  isReadOnly,
  stored,
}: {
  form: Form;
  formId: string;
  options: FieldContactOptions;
  isReadOnly: boolean;
  stored: FieldContact | undefined;
}) {
  const { control, watch, formState } = form;
  const list = useFieldArray({ control, name: 'actions', keyName: 'rowId' });
  const chosen = watch('actions');
  const offered = offeredActions(options, stored);
  if (offered.length === 0) return null;
  return (
    <section className={styles.card} aria-labelledby={`${formId}-actions`}>
      <h2 id={`${formId}-actions`} className={styles.cardTitle}>
        Actions taken
      </h2>
      <ListError formId={formId} name="actions" message={listMessage(formState.errors.actions)} />
      <div role="group" aria-labelledby={`${formId}-actions`} className={styles.checks}>
        {offered.map((a) => {
          const at = chosen.findIndex((c) => c.actionId === a.id);
          const line = chosen[at];
          const asksBasis = line !== undefined && (a.needsBasis || line.basis !== '');
          return (
            <div key={a.id} {...(asksBasis ? { className: styles.wholeRow } : {})}>
              <CheckboxField
                label={a.label}
                isSelected={at >= 0}
                isReadOnly={isReadOnly || Boolean(line?.basisWithheld)}
                onChange={(on) => {
                  if (on) list.append({ actionId: a.id, basis: '', basisWithheld: false }, { shouldFocus: false });
                  else if (at >= 0) list.remove(at);
                }}
              />
              {asksBasis && (
                <FormTextField
                  key={list.fields[at]?.rowId}
                  formId={formId}
                  name={`actions.${at}.basis`}
                  control={control}
                  label={`Basis: ${a.label.toLowerCase()}`}
                  multiline
                  rows={2}
                  maxLength={limits.legalBasis}
                  isReadOnly={isReadOnly || line.basisWithheld}
                  description={line.basisWithheld ? withheldText : 'What justified it, in your own words.'}
                />
              )}
            </div>
          );
        })}
      </div>
    </section>
  );
}

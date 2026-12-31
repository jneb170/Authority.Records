// A stolen vehicle's own part of the entry page (roadmap 4.13, entry by type, "Stolen vehicle"): the vehicle, looked up by its plate
// first or typed as new, whether they took it and whether it has been found; and, under Who, whether that person was ever allowed to use
// it. One vehicle, kept on the page until the one save. The answers and what they stand for are in stolenVehicle.ts.
import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { picklistQuery } from '../../../api/lookups';
import { Button } from '../../../components/Button';
import { ChoiceField, yesNo } from '../../../components/ChoiceField';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { typedInCapitals, typedInDigits } from '../../../components/keyboardKinds';
import { LocationPicker, type LocationPickerProps } from '../../../components/LocationPicker';
import { VehiclePicklists } from '../../vehicles/api';
import { makeName, vehicleTypeLabel, vehicleTypes } from '../../vehicles/display';
import { codeOptions, useCodeList } from '../../vehicles/VehicleFields';
import { VehiclePicker } from '../../vehicles/VehiclePicker';
import { pendingVinWarnings, vehicleLimits, type VehicleFormValues } from '../../vehicles/vehicleForm';
import { describeVinWarning, plateLimits, vinLimits } from '../../vehicles/vin';
import {
  emptyVehicle,
  hasVehicle,
  isFound,
  vehicleFieldId,
  vehicleSearchId,
  type NewVehicle,
  type VehicleAnswers,
  type VehicleProblems,
} from './stolenVehicle';
import own from './entry.module.css';

export const ownMotorId = vehicleFieldId('ownMotor');
export const tookVehicleId = 'entry-took-vehicle';
export const permissionId = 'entry-had-permission';
export const foundPlaceId = 'entry-found-place';
const chosenId = 'entry-vehicle-chosen';

/** The question that decides what a vehicle of the kind Other is for the state report. */
export const ownMotorQuestion = 'Does it drive on land by its own motor?';

/** What the page says in place of an offense where whoever took it once had permission. */
export const permissionText =
  'The state report may not count this as a stolen vehicle. Choose the offense in the NIBRS part.';

interface PartProps {
  answers: VehicleAnswers;
  onChange: (changed: Partial<VehicleAnswers>) => void;
}

export interface VehiclePartProps extends PartProps {
  /** Whether this person may put a vehicle on a report as stolen: read the vehicle index, and write property and records. */
  canPut: boolean;
  /** Whether they may add one to the index. */
  canAdd: boolean;
  problems: VehicleProblems;
  /** What is said at the question about its motor while it holds the press. */
  motorError?: string | undefined;
  /** Whether the agency has a role for a recovered item: without it nothing is asked of a vehicle found again. */
  asksFound: boolean;
  /** For the place it was found. */
  places: Pick<LocationPickerProps, 'canRead' | 'canCreate' | 'canReadPicklists' | 'agencyState'>;
}

export function VehiclePart({
  answers,
  onChange,
  canPut,
  canAdd,
  problems,
  motorError,
  asksFound,
  places,
}: VehiclePartProps) {
  const types = useQuery(picklistQuery(VehiclePicklists.type));
  const { vehicleOnFile: onFile, newVehicle } = answers;
  const kindLabel = (kind: string) => vehicleTypeLabel(kind, types.data?.find((t) => t.value === kind)?.label);
  const kindField = (
    <SelectField
      id={vehicleFieldId('vehicleKind')}
      label="Kind of vehicle"
      placeholder="Choose"
      options={vehicleTypes.map((kind) => ({ id: kind, label: kindLabel(kind) }))}
      selectedKey={answers.vehicleKind || null}
      onSelectionChange={(vehicleKind) => onChange({ vehicleKind })}
      error={problems.vehicleKind}
      isRequired
    />
  );
  /** Back to the search: what was chosen or typed goes, and what was answered about it stays. */
  const again = () => {
    onChange({ vehicleOnFile: undefined, newVehicle: undefined, vehicleKind: '', ownMotor: '' });
    focusWhenPresent(() => document.getElementById(vehicleSearchId));
  };

  return (
    <div className={own.who}>
      {!canPut && (
        <p className={own.quiet}>
          Your roles don’t let you put a stolen vehicle on a report. Somebody who may can add it once it is saved.
        </p>
      )}
      {canPut && !hasVehicle(answers) && (
        <VehiclePicker
          id={vehicleSearchId}
          isRequired={false}
          canAdd={canAdd}
          onChoose={(v) => {
            onChange({
              vehicleOnFile: {
                id: v.id,
                recordNumber: v.recordNumber,
                title: v.title,
                plate: v.plate,
                ...v.described,
              },
              vehicleKind: v.described.kind,
              ownMotor: '',
            });
            focusWhenPresent(() => document.getElementById(chosenId));
          }}
          onTypeNew={(typed) => {
            onChange({ newVehicle: emptyVehicle(typed) });
            focusWhenPresent(() => document.getElementById(vehicleFieldId('plateNumber')));
          }}
        />
      )}
      {onFile && (
        <>
          <div className={own.person}>
            <span id={chosenId} tabIndex={-1} className={own.personName}>
              <strong>{onFile.title}</strong>
              <span className={own.quiet}>
                {onFile.kind && ` ${kindLabel(onFile.kind)}`}
                {onFile.plate && ` · ${onFile.plate}`} · on file, No. {onFile.recordNumber}
              </span>
            </span>
            <Button variant="quiet" onPress={again}>
              Choose another vehicle
            </Button>
          </div>
          {!onFile.kind && <div className={own.newPersonFields}>{kindField}</div>}
        </>
      )}
      {newVehicle && (
        <NewVehicleFields
          vehicle={newVehicle}
          onChange={(vehicle) => onChange({ newVehicle: vehicle })}
          problems={problems}
          kindField={kindField}
          onCancel={again}
        />
      )}
      {hasVehicle(answers) && answers.vehicleKind === 'Other' && (
        <ChoiceField
          id={ownMotorId}
          label={ownMotorQuestion}
          description="The state report counts it as a stolen vehicle only if it does. A golf cart or an all-terrain vehicle: Yes."
          options={yesNo}
          value={answers.ownMotor}
          onChange={(ownMotor) => onChange({ ownMotor: ownMotor as VehicleAnswers['ownMotor'] })}
          error={answers.ownMotor === '' ? (problems.ownMotor ?? motorError) : undefined}
        />
      )}
      <ChoiceField
        id={tookVehicleId}
        label="Did they take the vehicle?"
        description={answers.tookVehicle === 'no' ? 'They tried to, and did not get away with it.' : undefined}
        options={yesNo}
        value={answers.tookVehicle}
        onChange={(took) => onChange({ tookVehicle: took as VehicleAnswers['tookVehicle'] })}
      />
      {answers.tookVehicle === 'yes' && canPut && (
        <>
          <div className={own.newPersonFields}>
            <TextField
              id={vehicleFieldId('vehicleValue')}
              label="Value of the vehicle, in dollars"
              description="Leave blank if not known."
              value={answers.vehicleValue}
              onChange={(vehicleValue) => onChange({ vehicleValue })}
              inputMode="numeric"
              maxLength={12}
              error={problems.vehicleValue}
            />
          </div>
          {asksFound && (
            <ChoiceField
              id="entry-vehicle-found"
              label="Has it been found?"
              options={yesNo}
              value={answers.vehicleFound}
              onChange={(found) => onChange({ vehicleFound: found as VehicleAnswers['vehicleFound'] })}
            />
          )}
          {asksFound && isFound(answers) && (
            <div className={own.newPersonFields}>
              <TextField
                id={vehicleFieldId('foundOn')}
                label="Date it was found"
                type="date"
                isRequired
                value={answers.foundOn}
                onChange={(foundOn) => onChange({ foundOn })}
                error={problems.foundOn}
              />
              <LocationPicker
                id={foundPlaceId}
                label="Where it was found"
                value={answers.foundLocationId}
                onChange={(foundLocationId) => onChange({ foundLocationId })}
                {...places}
              />
            </div>
          )}
        </>
      )}
    </div>
  );
}

/** A code of one of the agency's lists, or typed where it has loaded none: `label` is what the choice is called in a sentence. */
function CodeSelect({
  id,
  label,
  picklist,
  value,
  onChange,
  error,
  showCode = false,
}: {
  id: string;
  label: string;
  picklist: string;
  value: string;
  onChange: (code: string, label: string) => void;
  error?: string | undefined;
  showCode?: boolean;
}) {
  const { items, typed } = useCodeList(picklist);
  if (typed)
    return (
      <TextField
        id={id}
        label={label}
        description="The NCIC code."
        mono
        autoComplete="off"
        maxLength={vehicleLimits.code}
        {...typedInCapitals}
        value={value}
        // A code is no word of a sentence.
        onChange={(code) => onChange(code.toUpperCase(), '')}
        error={error}
      />
    );
  return (
    <SelectField
      id={id}
      label={label}
      placeholder="Choose"
      options={codeOptions(items, value, undefined, showCode)}
      selectedKey={value}
      onSelectionChange={(code) => onChange(code, items?.find((i) => i.value === code)?.label ?? '')}
      error={error}
    />
  );
}

/** What an officer has of a vehicle at the scene; the rest is on its own record, after the first save. */
function NewVehicleFields({
  vehicle,
  onChange,
  problems,
  kindField,
  onCancel,
}: {
  vehicle: NewVehicle;
  onChange: (vehicle: NewVehicle) => void;
  problems: VehicleProblems;
  kindField: ReactNode;
  onCancel: () => void;
}) {
  const { values } = vehicle;
  // What was answered about the vehicle's duplicates was answered of what it said then.
  const set = (
    changed: Partial<VehicleFormValues>,
    words: Partial<Pick<NewVehicle, 'makeLabel' | 'colorLabel'>> = {},
  ) => onChange({ ...vehicle, ...words, values: { ...values, ...changed }, review: undefined });
  const warnings = pendingVinWarnings({ ...values, vinState: 'Known' });
  return (
    <fieldset className={own.newPerson}>
      <legend>New vehicle</legend>
      <div className={own.newPersonFields}>
        <TextField
          id={vehicleFieldId('plateNumber')}
          label="License plate"
          description="Leave blank if not known."
          mono
          autoComplete="off"
          maxLength={plateLimits.asTyped}
          {...typedInCapitals}
          value={values.plateNumber}
          onChange={(plateNumber) =>
            // A state is the plate's: with no plate there is none to give.
            set(plateNumber.trim() ? { plateNumber } : { plateNumber, plateStateCode: '', plateStateUnknown: false })
          }
          error={problems.plateNumber}
        />
        {values.plateNumber.trim() !== '' && (
          <>
            {!values.plateStateUnknown && (
              <CodeSelect
                id={vehicleFieldId('plateStateCode')}
                label="State of the plate"
                picklist={VehiclePicklists.state}
                value={values.plateStateCode}
                onChange={(plateStateCode) => set({ plateStateCode })}
                error={problems.plateStateCode}
                showCode
              />
            )}
            <CheckboxField
              label="State of the plate not known"
              isSelected={values.plateStateUnknown}
              onChange={(plateStateUnknown) => set({ plateStateUnknown, plateStateCode: '' })}
            />
          </>
        )}
        <TextField
          id={vehicleFieldId('vin')}
          label="VIN"
          description="Leave blank if not known."
          mono
          autoComplete="off"
          maxLength={vinLimits.asTyped}
          {...typedInCapitals}
          value={values.vin}
          onChange={(vin) => set({ vin })}
          error={problems.vin}
        />
        {(warnings.length > 0 || values.vinOverrideReason !== '') && (
          <TextField
            id={vehicleFieldId('vinOverrideReason')}
            label="Why the VIN is right"
            description={
              warnings.length > 0
                ? `${warnings.map(describeVinWarning).join(' ')} Correct it, or say why it is right.`
                : undefined
            }
            maxLength={vehicleLimits.reason}
            value={values.vinOverrideReason}
            onChange={(vinOverrideReason) => set({ vinOverrideReason })}
            error={problems.vinOverrideReason}
          />
        )}
        {kindField}
        <TextField
          id={vehicleFieldId('modelYear')}
          label="Year"
          maxLength={4}
          autoComplete="off"
          {...typedInDigits}
          value={values.modelYear}
          onChange={(modelYear) => set({ modelYear })}
          error={problems.modelYear}
        />
        <CodeSelect
          id={vehicleFieldId('makeCode')}
          label="Make"
          picklist={VehiclePicklists.make}
          value={values.makeCode}
          onChange={(makeCode, makeLabel) => set({ makeCode }, { makeLabel })}
          error={problems.makeCode}
        />
        <TextField
          id={vehicleFieldId('model')}
          label="Model"
          maxLength={vehicleLimits.model}
          value={values.model}
          onChange={(model) => set({ model })}
          error={problems.model}
        />
        <CodeSelect
          id={vehicleFieldId('primaryColorCode')}
          label="Color"
          picklist={VehiclePicklists.color}
          value={values.primaryColorCode}
          onChange={(primaryColorCode, colorLabel) => set({ primaryColorCode }, { colorLabel })}
          error={problems.primaryColorCode}
        />
      </div>
      <div className={own.newPersonActions}>
        <Button variant="quiet" onPress={onCancel}>
          Don’t enter this one: look it up
        </Button>
      </div>
    </fieldset>
  );
}

/** "Did that person ever have permission to use it?": the line the manual draws between a stolen vehicle and one kept too long. */
export function PermissionQuestion({ answers, onChange, error }: PartProps & { error?: string | undefined }) {
  return (
    <ChoiceField
      id={permissionId}
      label="Did that person ever have permission to use it?"
      options={yesNo}
      value={answers.hadPermission}
      onChange={(had) => onChange({ hadPermission: had as VehicleAnswers['hadPermission'] })}
      description={answers.hadPermission === 'yes' ? permissionText : undefined}
      error={answers.hadPermission === '' ? error : undefined}
    />
  );
}

/** A vehicle as the questions of a save name it: never by its plate or its VIN. */
export const vehicleName = (a: VehicleAnswers) => {
  const v = a.newVehicle;
  if (!v) return 'the vehicle';
  const name = [v.values.modelYear, makeName(v.makeLabel), v.values.model, v.colorLabel.toLowerCase()]
    .map((part) => part.trim())
    .filter(Boolean)
    .join(' ');
  return name || 'the vehicle';
};

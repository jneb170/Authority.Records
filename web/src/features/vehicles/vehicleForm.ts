// The vehicle form: values, the checks that need no server, and the request bodies. The server stays the authority:
// every rule here names what it mirrors, and anything else comes back as a 400 on its field (vehicleServerFields).
// Rules: VehicleDetailsValidator and VehiclePlateInputValidator (Modules.Records.Application/Vehicles/
// VehicleValidators.cs), CreateVehicleCommandValidator, and the limits on Vehicle and VehiclePlate
// (Modules.Records.Domain/Entities/).
import { z } from 'zod';
import {
  VinStates,
  type CreateVehicleRequest,
  type FindVehicleMatchesRequest,
  type Vehicle,
  type VehicleDetailsRequest,
  type VehiclePlateRequest,
  type VinState,
} from './api';
import { normalizeNumber, normalizeVin, plateLimits, vinLimits, vinWarningsFor } from './vin';

/** Vehicle's column sizes and the validators' limits. */
export const vehicleLimits = {
  code: 10,
  modelCode: 3,
  model: 50,
  ownerAppliedNumberAsMarked: 40,
  ownerAppliedNumber: 30,
  features: 2000,
  earliestYear: 1900,
  /** VehiclePlate.ExpiryYearsAhead. */
  expiryYearsAhead: 20,
  /** VehicleVinOverrideAudit and VehicleDuplicateOverrideAudit: ReasonMaxLength. */
  reason: 500,
} as const;

/** FindVehicleMatchesQueryValidator: a plate or owner-applied number this short never matches (VehicleNumbers). */
export const minimumPlateMatchLength = 3;

export interface VehicleFormValues {
  vinState: VinState;
  vin: string;
  modelYear: string;
  makeCode: string;
  model: string;
  modelCode: string;
  styleCode: string;
  primaryColorCode: string;
  secondaryColorCode: string;
  vehicleTypeCode: string;
  ownerAppliedNumber: string;
  features: string;
  /** Why a VIN that raises warnings is right (D2): asked for only while a new VIN raises any. */
  vinOverrideReason: string;
  // The first plate, on the new-vehicle form only (a later plate is recorded on the vehicle's page).
  plateNumber: string;
  plateStateCode: string;
  plateStateUnknown: boolean;
  plateExpiryYear: string;
  plateNonExpiring: boolean;
  plateTypeCode: string;
}

/** The agency's calendar year, for the year limits (the server's are the agency's too, within a day). */
const thisYear = () => new Date().getFullYear();

/** A year as typed: four digits, or undefined. */
export function yearValue(text: string): number | undefined {
  const t = text.trim();
  return /^\d{4}$/.test(t) ? Number(t) : undefined;
}

type Issue = [field: keyof VehicleFormValues, message: string];

/** A plate's fields as the plate rules read them (VehiclePlateInputValidator), on either form. */
export interface PlateFields {
  number: string;
  stateCode: string;
  stateUnknown: boolean;
  expiryYear: string;
  nonExpiring: boolean;
}

/** What is wrong with a plate, by field (`number`, `stateCode`, `expiryYear`): VehiclePlateInputValidator. */
export function plateIssues(p: PlateFields): [keyof PlateFields, string][] {
  const issues: [keyof PlateFields, string][] = [];
  const n = normalizeNumber(p.number);
  if (!n) issues.push(['number', 'Enter the plate number.']);
  else if (p.number.length > plateLimits.asTyped || n.length > plateLimits.max)
    issues.push(['number', `A plate number has 1 to ${plateLimits.max} letters and digits.`]);
  if (!p.stateUnknown && !p.stateCode.trim())
    issues.push(['stateCode', "Give the plate's state, or say it is unknown."]);
  if (p.expiryYear.trim() !== '') {
    const year = yearValue(p.expiryYear);
    if (p.nonExpiring) issues.push(['expiryYear', 'A non-expiring plate has no expiry year.']);
    else if (
      year === undefined ||
      year < vehicleLimits.earliestYear ||
      year > thisYear() + vehicleLimits.expiryYearsAhead
    )
      issues.push([
        'expiryYear',
        `The expiry year must be from ${vehicleLimits.earliestYear} to ${vehicleLimits.expiryYearsAhead} years ahead.`,
      ]);
  }
  return issues;
}

const text = (max: number, label: string) => z.string().max(max, `${label} cannot be longer than ${max} characters.`);

const schemaFor = (storedModelYear?: string) =>
  z
  .object({
    vinState: z.enum([VinStates.known, VinStates.unknown]),
    vin: z.string(),
    modelYear: z.string(),
    makeCode: text(vehicleLimits.code, 'The make'),
    model: text(vehicleLimits.model, 'The model'),
    modelCode: z.string(),
    styleCode: text(vehicleLimits.code, 'The style'),
    primaryColorCode: text(vehicleLimits.code, 'The color'),
    secondaryColorCode: text(vehicleLimits.code, 'The second color'),
    vehicleTypeCode: z.string(),
    ownerAppliedNumber: z.string(),
    features: text(vehicleLimits.features, 'The features'),
    vinOverrideReason: text(vehicleLimits.reason, 'The reason'),
    plateNumber: z.string(),
    plateStateCode: z.string(),
    plateStateUnknown: z.boolean(),
    plateExpiryYear: z.string(),
    plateNonExpiring: z.boolean(),
    plateTypeCode: z.string(),
  })
  .superRefine((v, ctx) => {
    const issues: Issue[] = [];
    // The VIN is recorded only while its state is Known, and then it has 5 to 20 letters and digits.
    if (v.vinState === VinStates.known) {
      const vin = normalizeVin(v.vin);
      if (!vin || vin.length < vinLimits.min || vin.length > vinLimits.max || v.vin.length > vinLimits.asTyped)
        issues.push([
          'vin',
          `Enter the VIN (${vinLimits.min} to ${vinLimits.max} letters and digits), or say it is unknown.`,
        ]);
    }
    if (v.modelYear.trim() !== '') {
      const year = yearValue(v.modelYear);
      if (year === undefined || year < vehicleLimits.earliestYear || (year > thisYear() + 1 && v.modelYear !== storedModelYear))
        issues.push(['modelYear', `The model year must be from ${vehicleLimits.earliestYear} to next year.`]);
    }
    if (v.modelCode.trim() !== '' && !/^[A-Za-z0-9]{1,3}$/.test(v.modelCode.trim()))
      issues.push(['modelCode', 'The NCIC model code is up to 3 letters and digits.']);
    if (v.secondaryColorCode.trim() && !v.primaryColorCode.trim())
      issues.push(['secondaryColorCode', 'A second color needs a first color.']);
    if (v.ownerAppliedNumber.trim() !== '') {
      const n = normalizeNumber(v.ownerAppliedNumber);
      if (v.ownerAppliedNumber.length > vehicleLimits.ownerAppliedNumberAsMarked)
        issues.push([
          'ownerAppliedNumber',
          `An owner-applied number cannot be longer than ${vehicleLimits.ownerAppliedNumberAsMarked} characters.`,
        ]);
      else if (!n)
        issues.push(['ownerAppliedNumber', 'An owner-applied number must have at least one letter or digit.']);
      else if (n.length > vehicleLimits.ownerAppliedNumber)
        issues.push([
          'ownerAppliedNumber',
          `An owner-applied number cannot have more than ${vehicleLimits.ownerAppliedNumber} letters and digits.`,
        ]);
    }
    // The first plate is optional: it is checked once any of its fields is filled in, so a state, expiry or type given
    // without a number is said, not dropped from the create (toCreateRequest sends a plate only with a number).
    if (
      v.plateNumber.trim() !== '' ||
      v.plateStateCode.trim() !== '' ||
      v.plateExpiryYear.trim() !== '' ||
      v.plateTypeCode.trim() !== '' ||
      v.plateStateUnknown ||
      v.plateNonExpiring
    ) {
      const fields: Record<keyof PlateFields, keyof VehicleFormValues> = {
        number: 'plateNumber',
        stateCode: 'plateStateCode',
        stateUnknown: 'plateStateUnknown',
        expiryYear: 'plateExpiryYear',
        nonExpiring: 'plateNonExpiring',
      };
      for (const [field, message] of plateIssues(plateOf(v))) issues.push([fields[field], message]);
    }
    for (const [path, message] of issues) ctx.addIssue({ code: 'custom', path: [path], message });
  });

export const vehicleFormSchema = schemaFor();

/**
 * For a vehicle on file: the model year it already holds passes, as the server lets it (an agency further east saved it
 * in its new year).
 */
export const savedVehicleFormSchema = (storedModelYear: string) => schemaFor(storedModelYear);

/** The first plate's fields from the new-vehicle form. */
const plateOf = (v: VehicleFormValues): PlateFields => ({
  number: v.plateNumber,
  stateCode: v.plateStateCode,
  stateUnknown: v.plateStateUnknown,
  expiryYear: v.plateExpiryYear,
  nonExpiring: v.plateNonExpiring,
});

/** Every field's label, for the error summary and the fields. */
export const vehicleLabels: Record<keyof VehicleFormValues, string> = {
  vinState: 'VIN',
  vin: 'VIN as read',
  modelYear: 'Model year',
  makeCode: 'Make',
  model: 'Model',
  modelCode: 'NCIC model code',
  styleCode: 'Style',
  primaryColorCode: 'Color',
  secondaryColorCode: 'Second color',
  vehicleTypeCode: 'Vehicle type',
  ownerAppliedNumber: 'Owner-applied number',
  features: 'Features and distinguishing marks',
  vinOverrideReason: 'Why the VIN is right',
  plateNumber: 'Plate number',
  plateStateCode: 'Plate state',
  plateStateUnknown: 'State unknown',
  plateExpiryYear: 'Expiry year',
  plateNonExpiring: 'Does not expire',
  plateTypeCode: 'Plate type',
};

/**
 * The validators' property names, lower-cased (`Details.Vin` → `vin`, `Plate.Number` → `number`) → the form's fields.
 * The plate's own names are the plate fields', so they never land on a detail of the same name.
 */
export const vehicleServerFields: Record<string, keyof VehicleFormValues> = {
  ...Object.fromEntries(
    (
      [
        'vinState',
        'vin',
        'modelYear',
        'makeCode',
        'model',
        'modelCode',
        'styleCode',
        'primaryColorCode',
        'secondaryColorCode',
        'vehicleTypeCode',
        'ownerAppliedNumber',
        'features',
        'vinOverrideReason',
      ] as const
    ).map((k) => [k.toLowerCase(), k]),
  ),
  number: 'plateNumber',
  statecode: 'plateStateCode',
  expiryyear: 'plateExpiryYear',
  platetypecode: 'plateTypeCode',
};

/** A blank form for a new vehicle: the VIN is asked for first; Unknown is a choice away. */
export function emptyValues(): VehicleFormValues {
  return {
    vinState: VinStates.known,
    vin: '',
    modelYear: '',
    makeCode: '',
    model: '',
    modelCode: '',
    styleCode: '',
    primaryColorCode: '',
    secondaryColorCode: '',
    vehicleTypeCode: '',
    ownerAppliedNumber: '',
    features: '',
    vinOverrideReason: '',
    plateNumber: '',
    plateStateCode: '',
    plateStateUnknown: false,
    plateExpiryYear: '',
    plateNonExpiring: false,
    plateTypeCode: '',
  };
}

const vinStateOf = (s: string): VinState => (s === VinStates.known ? VinStates.known : VinStates.unknown);

/** The form's values for a stored vehicle. */
export function valuesOf(v: Vehicle): VehicleFormValues {
  return {
    ...emptyValues(),
    vinState: vinStateOf(v.vinState),
    vin: v.vin ?? '',
    modelYear: v.modelYear == null ? '' : String(v.modelYear),
    makeCode: v.makeCode ?? '',
    model: v.model ?? '',
    modelCode: v.modelCode ?? '',
    styleCode: v.styleCode ?? '',
    primaryColorCode: v.primaryColorCode ?? '',
    secondaryColorCode: v.secondaryColorCode ?? '',
    vehicleTypeCode: v.vehicleTypeCode ?? '',
    ownerAppliedNumber: v.ownerAppliedNumber ?? '',
    features: v.features ?? '',
  };
}

type DetailField = Exclude<
  keyof VehicleFormValues,
  | 'vinState'
  | 'modelYear'
  | 'vinOverrideReason'
  | 'plateNumber'
  | 'plateStateCode'
  | 'plateStateUnknown'
  | 'plateExpiryYear'
  | 'plateNonExpiring'
  | 'plateTypeCode'
>;

/**
 * The vehicle's details as the create and save send them. A save replaces every field (a field left out is cleared),
 * so the body names every field the contract has: `satisfies Required<...>` makes a field the contract gains a type
 * error here until it is handled.
 *
 * `changed` says which fields the user edited (React Hook Form's dirty fields). Every other field goes back exactly as
 * `latest` (the newest read of the vehicle) has it, so a field someone else changed while this user's lock had lapsed
 * is kept, not reverted to what this screen loaded earlier. An edited field is sent as typed, blank as null. The VIN
 * goes only with the state Known: the server refuses one otherwise.
 */
export function toDetailsRequest(
  values: VehicleFormValues,
  latest?: Vehicle,
  changed: (field: keyof VehicleFormValues) => boolean = () => true,
): VehicleDetailsRequest {
  const kept = (key: keyof VehicleFormValues) => latest !== undefined && !changed(key);
  const field = (key: DetailField, stored: string | null | undefined) =>
    kept(key) ? (stored ?? null) : values[key].trim() ? values[key].trim() : null;
  const state = kept('vinState') && latest ? latest.vinState : values.vinState;
  const year = kept('modelYear') && latest ? (latest.modelYear ?? null) : (yearValue(values.modelYear) ?? null);
  return {
    vinState: state,
    vin: state === VinStates.known ? field('vin', latest?.vin) : null,
    modelYear: year,
    makeCode: field('makeCode', latest?.makeCode),
    model: field('model', latest?.model),
    modelCode: field('modelCode', latest?.modelCode)?.toUpperCase() ?? null,
    styleCode: field('styleCode', latest?.styleCode),
    primaryColorCode: field('primaryColorCode', latest?.primaryColorCode),
    secondaryColorCode: field('secondaryColorCode', latest?.secondaryColorCode),
    vehicleTypeCode: field('vehicleTypeCode', latest?.vehicleTypeCode),
    ownerAppliedNumber: field('ownerAppliedNumber', latest?.ownerAppliedNumber),
    features: field('features', latest?.features),
  } satisfies Required<VehicleDetailsRequest>;
}

/** A plate as the plate request takes it, from its fields; dates and source as given (none on the new-vehicle form). */
export function toPlateRequest(
  p: PlateFields & { plateTypeCode: string },
  dates: { fromDate?: string | null; toDate?: string | null } = {},
): VehiclePlateRequest {
  const expiry = p.nonExpiring ? null : (yearValue(p.expiryYear) ?? null);
  return {
    number: p.number.trim(),
    stateCode: p.stateUnknown ? null : p.stateCode.trim() || null,
    stateUnknown: p.stateUnknown,
    expiryYear: expiry,
    isNonExpiring: p.nonExpiring,
    plateTypeCode: p.plateTypeCode.trim() || null,
    fromDate: dates.fromDate || null,
    toDate: dates.toDate || null,
    sourceOwnerType: null,
    sourceOwnerId: null,
  } satisfies Required<VehiclePlateRequest>;
}

/** What the user confirmed after the duplicate check: every candidate reviewed, and the reason when it is asked. */
export interface DuplicateReview {
  reviewedMatchVehicleIds: string[];
  notDuplicateReason: string | null;
}

export function toCreateRequest(values: VehicleFormValues, review?: DuplicateReview): CreateVehicleRequest {
  const hasPlate = values.plateNumber.trim() !== '';
  return {
    details: toDetailsRequest(values),
    plate: hasPlate ? toPlateRequest({ ...plateOf(values), plateTypeCode: values.plateTypeCode }) : null,
    vinOverrideReason: values.vinOverrideReason.trim() || null,
    reviewedMatchVehicleIds: review?.reviewedMatchVehicleIds ?? null,
    notDuplicateReason: review?.notDuplicateReason ?? null,
    createdFromOwnerType: null,
    createdFromOwnerId: null,
  } satisfies Required<CreateVehicleRequest>;
}

/**
 * The warnings the VIN on the form would raise that are not already accepted on the vehicle (Vehicle.NewVinWarnings):
 * none while the VIN is unknown, too short to keep, or the one the vehicle has (it keeps its override).
 */
export function pendingVinWarnings(values: Pick<VehicleFormValues, 'vinState' | 'vin'>, storedVin?: string | null) {
  if (values.vinState !== VinStates.known) return [];
  const vin = normalizeVin(values.vin);
  if (!vin || vin.length < vinLimits.min || vin.length > vinLimits.max) return [];
  if (storedVin && normalizeVin(storedVin) === vin) return [];
  return vinWarningsFor(vin);
}

/** The reason's error, when a new VIN raises warnings and none is given (the server's 422, said before sending). */
export function vinReasonIssue(values: VehicleFormValues, storedVin?: string | null): string | undefined {
  if (pendingVinWarnings(values, storedVin).length === 0 || values.vinOverrideReason.trim() !== '') return undefined;
  return 'Say why the VIN is right, or correct it.';
}

/**
 * Search before create, from what is typed: undefined until there is a VIN of at least five letters and digits, or a
 * plate or owner-applied number of at least three (FindVehicleMatchesQueryValidator), so nothing is sent before then.
 */
export function matchRequest(v: VehicleFormValues, excludeVehicleId?: string): FindVehicleMatchesRequest | undefined {
  const vin = v.vinState === VinStates.known ? normalizeVin(v.vin) : undefined;
  const plate = normalizeNumber(v.plateNumber);
  const owner = normalizeNumber(v.ownerAppliedNumber);
  const vinOk = vin !== undefined && vin.length >= vinLimits.min && vin.length <= vinLimits.max;
  const plateOk = plate !== undefined && plate.length >= minimumPlateMatchLength && plate.length <= plateLimits.max;
  const ownerOk =
    owner !== undefined && owner.length >= minimumPlateMatchLength && owner.length <= vehicleLimits.ownerAppliedNumber;
  if (!vinOk && !plateOk && !ownerOk) return undefined;
  const orNull = (s: string) => (s.trim() ? s.trim() : null);
  return {
    vin: vinOk ? vin : null,
    plateNumber: plateOk ? plate : null,
    plateStateCode: plateOk && !v.plateStateUnknown ? orNull(v.plateStateCode) : null,
    plateTypeCode: plateOk ? orNull(v.plateTypeCode) : null,
    ownerAppliedNumber: ownerOk ? owner : null,
    makeCode: orNull(v.makeCode),
    modelYear: yearValue(v.modelYear) ?? null,
    excludeVehicleId: excludeVehicleId ?? null,
  } satisfies Required<FindVehicleMatchesRequest>;
}

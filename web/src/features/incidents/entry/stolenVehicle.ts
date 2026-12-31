// What a stolen vehicle's page asks beyond what every crime's does (roadmap 4.13, entry by type, "Stolen vehicle"): the vehicle, whether
// it was taken and found again, and whether whoever took it was ever allowed to use it. Apart from the page and from fills.ts, which
// works out the state report's answers from these. The plate and the VIN stay in the page's own state and go out in the one save: never in
// an address, a sentence or a hint.
import type { components } from '../../../api/schema.gen';
import {
  emptyValues as emptyItemValues,
  propertyLimits,
  toCreateRequest as toItemRequest,
} from '../../property/propertyForm';
import { dateIssues, factLimits } from '../../property/reportFacts';
import { SerialStates } from '../../property/api';
import { VinStates, type VehicleMatchCandidate } from '../../vehicles/api';
import { makeName } from '../../vehicles/display';
import {
  emptyValues,
  toCreateRequest,
  vehicleFormSchema,
  vinReasonIssue,
  type DuplicateReview,
  type VehicleFormValues,
} from '../../vehicles/vehicleForm';

/** Motor vehicle theft. Any other vehicle's theft is all other larceny (23H). */
export const vehicleTheft = '240';

/**
 * The kinds of a vehicle record (`VehicleTypes`), each read against the manual's definition of a motor vehicle for 240: one that is
 * self-propelled and runs on land. The others are a theft (23H) with an item of their own description (data element 15), and no count of
 * stolen vehicles. "Other" is asked (`ownMotor`).
 */
export const kindsOfVehicle = [
  { id: 'Automobile', offense: '240', description: '03' },
  { id: 'Truck', offense: '240', description: '37' },
  { id: 'Motorcycle', offense: '240', description: '24' },
  { id: 'RecreationalVehicle', offense: '240', description: '28' },
  { id: 'Bus', offense: '240', description: '05' },
  { id: 'Trailer', offense: '23H', description: '78' },
  { id: 'ConstructionEquipment', offense: '23H', description: '15' },
  { id: 'FarmEquipment', offense: '23H', description: '12' },
  { id: 'Aircraft', offense: '23H', description: '01' },
  { id: 'Boat', offense: '23H', description: '39' },
] as const;
/** "Does it drive on land by its own motor?", of a vehicle of the kind Other. */
const otherKinds = {
  yes: { offense: '240', description: '24' },
  no: { offense: '23H', description: '77' },
} as const;

/** A vehicle found in the index: what the page says of it, and its record number. */
export interface VehicleOnFile {
  id: string;
  recordNumber: number;
  /** "2019 Toyota Camry · Blue". */
  title: string;
  plate?: string | undefined;
  year: string;
  make: string;
  model: string;
  color: string;
  /** Its kind on its own record; empty where the record has none. */
  kind: string;
}

/** A vehicle typed on the page: the index's own fields, as far as the page asks them, with the words of its codes. */
export interface NewVehicle {
  values: VehicleFormValues;
  makeLabel: string;
  colorLabel: string;
  /** The answer to its duplicate question. */
  review?: DuplicateReview | undefined;
}

/** What a stolen vehicle's page holds beyond what every crime's does. Kept when the type is changed, and filed by it alone. */
export interface VehicleAnswers {
  vehicleOnFile: VehicleOnFile | undefined;
  /** Typed as new; left out while the vehicle is looked up. */
  newVehicle: NewVehicle | undefined;
  /** "What kind of vehicle is it?": from its record, or the officer's answer. */
  vehicleKind: string;
  /** "Does it drive on land by its own motor?", of the kind Other alone. */
  ownMotor: '' | 'yes' | 'no';
  /** Of a vehicle that was taken, whole dollars as typed, or empty. */
  vehicleValue: string;
  /** "Did they take the vehicle?": attempted or completed (data element 7). */
  tookVehicle: '' | 'yes' | 'no';
  /** "Did that person ever have permission to use it?", of somebody known. */
  hadPermission: '' | 'yes' | 'no';
  /** "Has it been found?", the calendar date and the place. */
  vehicleFound: '' | 'yes' | 'no';
  foundOn: string;
  foundLocationId: string | null;
}

export const noVehicleAnswers: VehicleAnswers = {
  vehicleOnFile: undefined,
  newVehicle: undefined,
  vehicleKind: '',
  ownMotor: '',
  vehicleValue: '',
  tookVehicle: '',
  hadPermission: '',
  vehicleFound: '',
  foundOn: '',
  foundLocationId: null,
};

/** Whether any of them is answered: another type of report keeps them on the page and saves none. */
export const holdsVehicle = (a: VehicleAnswers) =>
  (Object.keys(noVehicleAnswers) as (keyof VehicleAnswers)[]).some((key) => a[key] !== noVehicleAnswers[key]);

/** Whether the page has a vehicle at all, on file or typed. */
export const hasVehicle = (a: Pick<VehicleAnswers, 'vehicleOnFile' | 'newVehicle'>) =>
  a.vehicleOnFile !== undefined || a.newVehicle !== undefined;

type KindAnswers = Pick<VehicleAnswers, 'vehicleKind' | 'ownMotor'>;

/** The offense and the property description of the vehicle's kind; undefined until its kind, and of "Other" its motor, was answered. */
export const vehicleClass = (a: KindAnswers): { offense: string; description: string } | undefined =>
  a.vehicleKind === 'Other'
    ? a.ownMotor === ''
      ? undefined
      : otherKinds[a.ownMotor]
    : kindsOfVehicle.find((k) => k.id === a.vehicleKind);

/** The offense: 240 while nobody has said what kind of vehicle it is, and none while "Other" waits for its motor. */
export const vehicleOffenses = (a: KindAnswers): string[] =>
  a.vehicleKind === '' ? [vehicleTheft] : [vehicleClass(a)?.offense].filter((code) => code !== undefined);

/**
 * Whether the type's own charge is of another offense than this vehicle's: "unauthorized use of a vehicle" on a trailer, which is no
 * motor vehicle. The type then does not put it on. One whose offenses are not known goes on, and so does one of no offense of this
 * page at all (`outsidePattern`): that one goes on as on any page, and fills in no offense (E3).
 */
export const isChargeOfAnother = (
  charge: { nibrsCodes: readonly string[]; outsidePattern?: boolean | undefined },
  a: KindAnswers,
) => {
  const kind = vehicleClass(a);
  return (
    kind !== undefined &&
    !charge.outsidePattern &&
    charge.nibrsCodes.length > 0 &&
    !charge.nibrsCodes.includes(kind.offense)
  );
};

/** The kinds of item a saved report of this pattern has its vehicle as: a motor vehicle's, and those of the kinds that are none. */
const ownDescriptions: readonly string[] = ['78', '15', '12', '01', '39'];
export const isOtherVehicle = (descriptionCode: string) => ownDescriptions.includes(descriptionCode);
/** The kind a saved item's description stands for. */
export const kindOfDescription = (descriptionCode: string): string =>
  kindsOfVehicle.find((k) => k.description === descriptionCode)?.id ?? '';

/** The new vehicle's form as the index takes it: a VIN left blank is one nobody knows, and the kind is the page's answer. */
const formOf = (vehicle: NewVehicle, kind: string): VehicleFormValues => ({
  ...vehicle.values,
  vinState: vehicle.values.vin.trim() ? VinStates.known : VinStates.unknown,
  vehicleTypeCode: kind,
});

export const emptyVehicle = (typed: Partial<Pick<VehicleFormValues, 'plateNumber' | 'vin'>> = {}): NewVehicle => ({
  values: { ...emptyValues(), ...typed },
  makeLabel: '',
  colorLabel: '',
});

/** The fields of the part, for what is wrong with each. */
export type VehicleField = keyof VehicleFormValues | 'vehicleKind' | 'ownMotor' | 'vehicleValue' | 'foundOn';
export type VehicleProblems = Partial<Record<VehicleField, string>>;
export const vehicleFieldId = (field: VehicleField) => `entry-vehicle-${field}`;
/** The search box of the vehicle, whose typed text holds a save. */
export const vehicleSearchId = 'entry-vehicle';

/** What is wrong with the vehicle as it stands, by field, in the page's order: it holds any save, as a wrong item does. */
export function vehicleProblems(
  a: VehicleAnswers,
  dates: { today: string; occurredOn: string | undefined },
): VehicleProblems {
  const problems: VehicleProblems = {};
  if (a.newVehicle) {
    const form = formOf(a.newVehicle, a.vehicleKind);
    for (const issue of vehicleFormSchema.safeParse(form).error?.issues ?? []) {
      const field = issue.path[0] as keyof VehicleFormValues;
      problems[field] ??= issue.message;
    }
    const reason = vinReasonIssue(form);
    if (reason) problems.vinOverrideReason ??= reason;
  }
  if (hasVehicle(a) && a.vehicleKind === '') problems.vehicleKind = 'Choose what kind of vehicle it is.';
  const value = a.vehicleValue.trim().replace(/[,$\s]/g, '');
  // Until it is answered there is no item to hold the loss, and what was typed of it would be left out without a word.
  if (
    hasVehicle(a) &&
    a.vehicleKind === 'Other' &&
    a.ownMotor === '' &&
    a.tookVehicle === 'yes' &&
    (value !== '' || isFound(a))
  )
    problems.ownMotor = 'Answer this before the report is saved: the value and where it was found are saved with it.';
  if (a.tookVehicle === 'yes' && value !== '' && !/^\d+$/.test(value))
    problems.vehicleValue = 'The value is whole dollars, with no cents.';
  else if (a.tookVehicle === 'yes' && Number(value) > factLimits.valueMax)
    problems.vehicleValue = `The value cannot be more than $${factLimits.valueMax.toLocaleString('en-US')}.`;
  if (isFound(a)) {
    const [date] = dateIssues(a.foundOn, 'recovered', dates.today, dates.occurredOn, () => true);
    if (date) problems.foundOn = a.foundOn === '' ? 'Enter the date the vehicle was found.' : date;
  }
  return problems;
}

/** Whether it was taken and found again: one nobody took is not found. */
export const isFound = (a: Pick<VehicleAnswers, 'tookVehicle' | 'vehicleFound'>) =>
  a.tookVehicle === 'yes' && a.vehicleFound === 'yes';

/** The vehicle in the words of a sentence: never by its plate or its VIN (E18, rule 5). */
export interface VehicleWords {
  year: string;
  color: string;
  make: string;
  model: string;
  /** The kind in the list's words, for a vehicle with none of them. */
  kind: string;
}

export function vehicleWords(a: VehicleAnswers, kindLabel: string): VehicleWords | undefined {
  if (a.vehicleOnFile) {
    const { year, color, make, model } = a.vehicleOnFile;
    return { year, color, make: makeName(make).trim(), model, kind: kindLabel };
  }
  if (!a.newVehicle) return undefined;
  const { values, makeLabel, colorLabel } = a.newVehicle;
  return {
    year: values.modelYear.trim(),
    color: colorLabel.trim(),
    make: makeName(makeLabel).trim(),
    model: values.model.trim(),
    kind: kindLabel,
  };
}

/** The agency's roles the vehicle is put on the report in. */
export interface VehicleRoleIds {
  stolen: string | undefined;
  recovered: string | undefined;
  /** A victim's own vehicle: for one nobody took, and for one that is on the report as an item that does not name it. */
  victimVehicle: string | undefined;
}

/**
 * Which way the vehicle goes on the report. A motor vehicle that was taken is the property item that names it (roadmap 1.9, D24), which
 * is all the state counts. A taken vehicle of another kind is an item of its own description that names none, with the vehicle beside it in a
 * role; and one nobody took, or of which nobody has said so yet, is on the report in that role alone.
 */
const goesOn = (a: VehicleAnswers) => {
  const taken = a.tookVehicle === 'yes';
  const isMotorVehicle = vehicleClass(a)?.offense === vehicleTheft;
  return { asItem: taken && vehicleClass(a) !== undefined, inRole: !(taken && isMotorVehicle) };
};

/** The role the agency's list lacks for the vehicle as it stands, in words; undefined where it has them all. */
export function missingVehicleRole(a: VehicleAnswers, roles: VehicleRoleIds): string | undefined {
  if (!hasVehicle(a)) return undefined;
  const { asItem, inRole } = goesOn(a);
  if (asItem && !roles.stolen) return 'property roles has none for a stolen item';
  if (asItem && isFound(a) && !roles.recovered) return 'property roles has none for a recovered item';
  if (inRole && !roles.victimVehicle) return 'vehicle roles has none for a victim’s vehicle';
  return undefined;
}

const vehicleRef = 'vehicle';

export type VehicleParts = {
  vehicles: components['schemas']['StartReportVehicleRequest'][];
  property: components['schemas']['StartReportItemRequest'][];
};

/** The vehicle as the one save takes it, or undefined with none on the page. */
export function vehicleParts(a: VehicleAnswers, roles: VehicleRoleIds): VehicleParts | undefined {
  if (!hasVehicle(a)) return undefined;
  const { asItem, inRole } = goesOn(a);
  const kind = vehicleClass(a);
  const isMotorVehicle = kind?.offense === vehicleTheft;
  const dollars = a.vehicleValue.trim().replace(/[,$\s]/g, '');
  const facts = { value: dollars === '' ? null : Number(dollars), isValueUnknown: dollars === '' };
  const words = vehicleWords(a, '');
  return {
    vehicles: [
      {
        ref: vehicleRef,
        ...(a.vehicleOnFile
          ? { vehicleId: a.vehicleOnFile.id }
          : a.newVehicle && {
              new: toCreateRequest(formOf(a.newVehicle, a.vehicleKind), a.newVehicle.review),
            }),
        roles: inRole && roles.victimVehicle ? [{ roleId: roles.victimVehicle }] : [],
      },
    ],
    property:
      asItem && kind && roles.stolen
        ? [
            {
              ref: `${vehicleRef}-item`,
              ...(isMotorVehicle && { vehicleRef }),
              new: toItemRequest({
                ...emptyItemValues(),
                propertyDescriptionCode: kind.description,
                isIdentifiable: 'no',
                serialNumberState: SerialStates.unknown,
                // One that names the vehicle has nothing of its own: the vehicle's record says what it is.
                ...(!isMotorVehicle && {
                  make: (words?.make ?? '').slice(0, propertyLimits.make),
                  model: (words?.model ?? '').slice(0, propertyLimits.model),
                  color: (words?.color ?? '').slice(0, propertyLimits.color),
                }),
              }),
              roles: [
                { roleId: roles.stolen, facts },
                ...(isFound(a) && roles.recovered
                  ? [
                      {
                        roleId: roles.recovered,
                        involvedOn: a.foundOn,
                        facts: { ...facts, ...(a.foundLocationId && { locationId: a.foundLocationId }) },
                      },
                    ]
                  : []),
              ],
              differentFromRefs: [],
            },
          ]
        : [],
  };
}

/** The one save's question about the new vehicle: whether it is on file, and why a VIN that looks wrong is right. */
export interface VehicleQuestion {
  matches: VehicleMatchCandidate[];
  /** The agency keeps no second vehicle with this VIN: use the one on file. */
  blocked: boolean;
  reasonRequired: boolean;
  /** Its VIN raises warnings the page did not see, as codes. */
  vinWarnings: string[];
}

/** A vehicle on file as the page holds it, from a candidate of the question. */
export const onFileOf = (c: VehicleMatchCandidate, title: string, kind: string): VehicleOnFile => ({
  id: c.vehicleId,
  recordNumber: c.recordNumber,
  title,
  year: c.modelYear ? String(c.modelYear) : '',
  make: c.makeLabel || c.makeCode || '',
  model: c.model ?? '',
  color: c.primaryColorLabel || c.primaryColorCode || '',
  kind,
});

/** A refusal's errors about the vehicle, by field: `Vehicles[0].New.Details.Vin`, `Vehicles[0].New.Plate.Number`. */
export function refusedVehicle(
  errors: Record<string, string[]> | null | undefined,
  serverFields: Readonly<Record<string, keyof VehicleFormValues>>,
): VehicleProblems {
  const problems: VehicleProblems = {};
  for (const [key, messages] of Object.entries(errors ?? {})) {
    if (!/^vehicles\[/i.test(key)) continue;
    const field = serverFields[(key.split('.').pop() ?? '').toLowerCase()];
    if (field && field !== 'vehicleTypeCode') problems[field] ??= messages.join(' ');
  }
  return problems;
}

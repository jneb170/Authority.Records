// The property item form: values, the checks that need no server, and the request bodies. The server stays the
// authority: every rule here names what it mirrors, and anything else comes back as a 400 on its field
// (propertyServerFields). Rules: PropertyItemDetailsValidator and CreatePropertyItemCommandValidator
// (Modules.Records.Application/PropertyItems/), the limits on PropertyItem (Modules.Records.Domain/Entities/).
import { z } from 'zod';
import {
  PropertyCodes,
  SerialStates,
  type CreatePropertyRequest,
  type FindPropertyMatchesRequest,
  type PropertyDetailsInput,
  type PropertyItem,
  type SerialState,
} from './api';

/** PropertyItem's column sizes. */
export const propertyLimits = {
  make: 50,
  model: 50,
  serialAsMarked: 40,
  serial: 30,
  color: 50,
  size: 50,
  description: 2000,
  code: 10,
  caliber: 4,
  finish: 50,
  importer: 50,
  barrelLengthMax: 99.9,
  /** CreatePropertyItemCommandValidator.ReasonMaxLength. */
  notDuplicateReason: 500,
} as const;

/** PropertyNumbers.MinimumMatchLength: a number shorter than this never matches and is not searched. */
export const minimumMatchLength = 4;

/**
 * A serial or owner-applied number as the index compares it (PropertyNumbers.Normalize): upper case A to Z and 0 to
 * 9 only, or undefined when nothing is left.
 */
export function normalizeNumber(value: string | null | undefined): string | undefined {
  const n = (value ?? '').toUpperCase().replace(/[^A-Z0-9]/g, '');
  return n === '' ? undefined : n;
}

/** Whether a number is long enough to search or match on (PropertyNumbers.IsMatchable). */
export const isMatchable = (value: string | null | undefined) =>
  (normalizeNumber(value)?.length ?? 0) >= minimumMatchLength;

/** "yes" or "no", or "" until the user says: the API requires the answer (isIdentifiable), so nothing defaults it. */
export type Identifiable = '' | 'yes' | 'no';

export interface PropertyFormValues {
  propertyDescriptionCode: string;
  isIdentifiable: Identifiable;
  articleTypeCode: string;
  make: string;
  model: string;
  serialNumberState: SerialState;
  serialNumber: string;
  ownerAppliedNumber: string;
  color: string;
  size: string;
  description: string;
  gunTypeCode: string;
  gunMakeCode: string;
  caliber: string;
  barrelLength: string;
  finish: string;
  importer: string;
}

const text = (max: number, label: string) => z.string().max(max, `${label} cannot be longer than ${max} characters.`);

/** A number field: at most 40 as marked, at most 30 letters and digits (PropertyItemDetailsValidator). */
const number = (label: string) =>
  z
    .string()
    .max(propertyLimits.serialAsMarked, `${label} cannot be longer than ${propertyLimits.serialAsMarked} characters.`)
    .refine(
      (v) => (normalizeNumber(v)?.length ?? 0) <= propertyLimits.serial,
      `${label} cannot have more than ${propertyLimits.serial} letters and digits.`,
    );

// The fields a section shows only for some items (the serial while its state is Known, the firearm card for code 13)
// are checked only while they show: a hidden field never blocks a save with an error the user cannot see. Their
// values are not sent then either (toDetailsInput).
export const propertyFormSchema = z
  .object({
    // Required, and one of the NIBRS DE 15 codes (the select offers only those).
    propertyDescriptionCode: z.string().min(1, 'Choose a property description.'),
    isIdentifiable: z.enum(['', 'yes', 'no']),
    articleTypeCode: text(propertyLimits.code, 'The article type'),
    make: text(propertyLimits.make, 'The make'),
    model: text(propertyLimits.model, 'The model'),
    serialNumberState: z.enum([SerialStates.known, SerialStates.none, SerialStates.unknown]),
    serialNumber: z.string(),
    ownerAppliedNumber: number('An owner-applied number'),
    color: text(propertyLimits.color, 'The colour'),
    size: text(propertyLimits.size, 'The size'),
    description: text(propertyLimits.description, 'The description'),
    gunTypeCode: z.string(),
    gunMakeCode: z.string(),
    caliber: z.string(),
    barrelLength: z.string(),
    finish: z.string(),
    importer: z.string(),
  })
  .superRefine((v, ctx) => {
    const issue = (path: keyof PropertyFormValues, message: string) =>
      ctx.addIssue({ code: 'custom', path: [path], message });
    const check = (path: keyof PropertyFormValues, schema: z.ZodType<string>) => {
      const r = schema.safeParse(v[path]);
      if (!r.success) issue(path, r.error.issues[0]?.message ?? 'Check this field.');
    };

    // The serial is recorded only when its state is Known, and then it has a letter or a digit.
    if (v.serialNumberState === SerialStates.known) {
      if (!normalizeNumber(v.serialNumber))
        issue('serialNumber', 'Enter the serial number, or say that the item has none or that it is unknown.');
      else check('serialNumber', number('A serial number'));
    }
    if (v.ownerAppliedNumber.trim() && !normalizeNumber(v.ownerAppliedNumber))
      issue('ownerAppliedNumber', 'An owner-applied number must have at least one letter or digit.');

    // Firearm details, only on an item described as firearms (13).
    if (isFirearm(v.propertyDescriptionCode)) {
      check('gunTypeCode', text(propertyLimits.code, 'The gun type'));
      check('gunMakeCode', text(propertyLimits.code, 'The gun make'));
      // Digits only, up to 4, as NCIC writes it.
      check(
        'caliber',
        z
          .string()
          .trim()
          .max(propertyLimits.caliber, `The caliber cannot be longer than ${propertyLimits.caliber} digits.`)
          .refine(
            (c) => /^\d*$/.test(c),
            'The caliber is written in digits only, as NCIC does (9 for 9 mm, 12 for 12 gauge).',
          ),
      );
      // Over 0 and up to 99.9 inches, checked as stored (rounded to tenths).
      const barrel = v.barrelLength.trim();
      if (barrel !== '') {
        const n = barrelLengthOf(barrel);
        if (n === undefined) issue('barrelLength', 'The barrel length is a number of inches, such as 4.5.');
        else if (n <= 0 || n > propertyLimits.barrelLengthMax)
          issue(
            'barrelLength',
            `The barrel length must be over 0 and no more than ${propertyLimits.barrelLengthMax} inches.`,
          );
      }
      check('finish', text(propertyLimits.finish, 'The finish'));
      check('importer', text(propertyLimits.importer, 'The importer'));
    }

    if (v.isIdentifiable === '') issue('isIdentifiable', 'Say whether the item can be told apart from others like it.');
    else if (v.isIdentifiable === 'no' && hasNumber(v))
      issue(
        'isIdentifiable',
        'An item with a serial number or an owner-applied number can be told apart, so it is identifiable.',
      );
  });

export type PropertyFormSchema = z.infer<typeof propertyFormSchema>;

export function hasNumber(v: Pick<PropertyFormValues, 'serialNumberState' | 'serialNumber' | 'ownerAppliedNumber'>) {
  return (
    (v.serialNumberState === SerialStates.known && v.serialNumber.trim() !== '') || v.ownerAppliedNumber.trim() !== ''
  );
}

/** The barrel length typed, rounded to tenths as the column stores it; undefined when it is not a number. */
export function barrelLengthOf(v: string): number | undefined {
  const t = v.trim();
  if (!/^\d{0,3}(\.\d*)?$/.test(t) || t === '' || t === '.') return undefined;
  return Math.round(Number(t) * 10) / 10;
}

/** Every field's label, for the error summary and the fields. */
export const propertyLabels: Record<keyof PropertyFormValues, string> = {
  propertyDescriptionCode: 'Property description',
  isIdentifiable: 'Can it be told apart?',
  articleTypeCode: 'Article type',
  make: 'Make or brand',
  model: 'Model',
  serialNumberState: 'Serial number',
  serialNumber: 'Serial number as marked',
  ownerAppliedNumber: 'Owner-applied number',
  color: 'Colour',
  size: 'Size',
  description: 'Description',
  gunTypeCode: 'Gun type',
  gunMakeCode: 'Gun make',
  caliber: 'Caliber',
  barrelLength: 'Barrel length (inches)',
  finish: 'Finish',
  importer: 'Importer',
};

/** The validators' property names, lower-cased (`Details.SerialNumber` → `serialnumber`) → the form's fields. */
export const propertyServerFields: Record<string, keyof PropertyFormValues> = Object.fromEntries(
  Object.keys(propertyLabels).map((k) => [k.toLowerCase(), k as keyof PropertyFormValues]),
);

/** A blank form for a new item. The serial is asked for first; None and Unknown are a choice away. */
export function emptyValues(): PropertyFormValues {
  return {
    propertyDescriptionCode: '',
    isIdentifiable: '',
    articleTypeCode: '',
    make: '',
    model: '',
    serialNumberState: SerialStates.known,
    serialNumber: '',
    ownerAppliedNumber: '',
    color: '',
    size: '',
    description: '',
    gunTypeCode: '',
    gunMakeCode: '',
    caliber: '',
    barrelLength: '',
    finish: '',
    importer: '',
  };
}

const serialStateOf = (s: string): SerialState =>
  s === SerialStates.known || s === SerialStates.none ? s : SerialStates.unknown;

/** The form's values for a stored item. */
export function valuesOf(item: PropertyItem): PropertyFormValues {
  return {
    propertyDescriptionCode: item.propertyDescriptionCode,
    isIdentifiable: item.isIdentifiable ? 'yes' : 'no',
    articleTypeCode: item.articleTypeCode ?? '',
    make: item.make ?? '',
    model: item.model ?? '',
    serialNumberState: serialStateOf(item.serialNumberState),
    serialNumber: item.serialNumber ?? '',
    ownerAppliedNumber: item.ownerAppliedNumber ?? '',
    color: item.color ?? '',
    size: item.size ?? '',
    description: item.description ?? '',
    gunTypeCode: item.gunTypeCode ?? '',
    gunMakeCode: item.gunMakeCode ?? '',
    caliber: item.caliber ?? '',
    barrelLength: item.barrelLength == null ? '' : String(item.barrelLength),
    finish: item.finish ?? '',
    importer: item.importer ?? '',
  };
}

/** Whether the firearm fields apply: only to an item described as firearms (13). */
export const isFirearm = (code: string) => code.trim() === PropertyCodes.firearms;

/**
 * The item's details as the create and save send them. A save replaces every field (a field left out is cleared), so
 * the body names every field the contract has: `satisfies Required<...>` makes a field the contract gains a type error
 * here until it is handled. `isIdentifiable` is always sent: the API refuses a body without it.
 *
 * `changed` says which fields the user edited (React Hook Form's dirty fields). Every other field goes back exactly as
 * `latest` (the newest read of the item) has it, so a field someone else changed while this user's lock had lapsed is
 * kept, not reverted to what this screen loaded earlier. An edited field is sent as typed, blank as null. The serial
 * goes only with the state Known, and the firearm fields only on firearms (13): the server refuses them otherwise.
 */
export function toDetailsInput(
  values: PropertyFormValues,
  latest?: PropertyItem,
  changed: (field: keyof PropertyFormValues) => boolean = () => true,
): PropertyDetailsInput {
  const kept = (key: keyof PropertyFormValues) => latest !== undefined && !changed(key);
  const field = (
    key: Exclude<keyof PropertyFormValues, 'isIdentifiable' | 'serialNumberState'>,
    stored: string | null,
  ) => (kept(key) ? stored : values[key].trim() ? values[key] : null);
  const code =
    kept('propertyDescriptionCode') && latest ? latest.propertyDescriptionCode : values.propertyDescriptionCode.trim();
  const state = kept('serialNumberState') && latest ? latest.serialNumberState : values.serialNumberState;
  const firearm = isFirearm(code);
  const barrel =
    kept('barrelLength') && latest ? (latest.barrelLength ?? null) : (barrelLengthOf(values.barrelLength) ?? null);
  return {
    propertyDescriptionCode: code,
    isIdentifiable: kept('isIdentifiable') && latest ? latest.isIdentifiable : values.isIdentifiable === 'yes',
    articleTypeCode: field('articleTypeCode', latest?.articleTypeCode ?? null),
    make: field('make', latest?.make ?? null),
    model: field('model', latest?.model ?? null),
    serialNumberState: state,
    serialNumber: state === SerialStates.known ? field('serialNumber', latest?.serialNumber ?? null) : null,
    ownerAppliedNumber: field('ownerAppliedNumber', latest?.ownerAppliedNumber ?? null),
    color: field('color', latest?.color ?? null),
    size: field('size', latest?.size ?? null),
    description: field('description', latest?.description ?? null),
    gunTypeCode: firearm ? field('gunTypeCode', latest?.gunTypeCode ?? null) : null,
    gunMakeCode: firearm ? field('gunMakeCode', latest?.gunMakeCode ?? null) : null,
    caliber: firearm ? field('caliber', latest?.caliber ?? null) : null,
    barrelLength: firearm ? barrel : null,
    finish: firearm ? field('finish', latest?.finish ?? null) : null,
    importer: firearm ? field('importer', latest?.importer ?? null) : null,
    // The vehicle record the item names (1.9 D24): these screens do not change it, so a save sends back the one the
    // newest read shows. Sending null would take a link this user can see off the item; a link the user cannot see
    // (vehicleWithheld) reads as null, and the server keeps it whatever is sent.
    vehicleId: latest?.vehicleId ?? null,
  } satisfies Required<PropertyDetailsInput>;
}

/** What the user confirmed after the duplicate check: every candidate reviewed, and the reason when it is asked. */
export interface DuplicateReview {
  reviewedMatchItemIds: string[];
  notDuplicateReason: string | null;
}

export function toCreateRequest(values: PropertyFormValues, review?: DuplicateReview): CreatePropertyRequest {
  return {
    details: toDetailsInput(values),
    reviewedMatchItemIds: review?.reviewedMatchItemIds ?? null,
    notDuplicateReason: review?.notDuplicateReason ?? null,
  };
}

/**
 * Search before create, from what is typed: undefined until there is a serial (state Known) or an owner-applied
 * number of at least four letters and digits (FindPropertyMatchesQueryValidator), so nothing is sent before then.
 */
export function matchRequest(v: PropertyFormValues): FindPropertyMatchesRequest | undefined {
  const serial =
    v.serialNumberState === SerialStates.known && isMatchable(v.serialNumber) ? v.serialNumber.trim() : null;
  const owner = isMatchable(v.ownerAppliedNumber) ? v.ownerAppliedNumber.trim() : null;
  if (!serial && !owner) return undefined;
  const orNull = (s: string) => (s.trim() ? s.trim() : null);
  return {
    serialNumber: serial,
    ownerAppliedNumber: owner,
    make: orNull(v.make),
    gunMakeCode: isFirearm(v.propertyDescriptionCode) ? orNull(v.gunMakeCode) : null,
    propertyDescriptionCode: orNull(v.propertyDescriptionCode),
  };
}

/**
 * Whether free text typed into a list filter looks like a serial or owner-applied number: a run of six or more
 * letters and digits with at least three digits ("7HXQ2T3", "1FTEW1E50KFA12345"). The list filters go into the
 * address, which browser history and proxy logs keep, so such text is held back and searched with the serial search
 * (a POST) instead. A model or a size ("Latitude 5440", "14-inch") is not held back.
 */
export function looksLikeNumber(text: string | null | undefined): boolean {
  return (text ?? '').split(/\s+/).some((token) => {
    const n = normalizeNumber(token) ?? '';
    return n.length >= 6 && (n.match(/\d/g)?.length ?? 0) >= 3;
  });
}

// The name form: values, the checks that need no server, and the request bodies. The server stays the authority:
// every rule here names what it mirrors, and anything else comes back as a 400 on its field (serverFields).
// Rules: CreateNameCommandValidator, UpdateNameDetailsCommandValidator, NameDetailsRules and SocialSecurityNumberRules
// in Modules.Records.Application/Names/Validators/.
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import type { FieldErrors, Resolver } from 'react-hook-form';
import type { components } from '../../api/schema.gen';
import type { Name } from './api';
import { calendarDate } from './nameDisplay';
import type { DuplicateReview } from '../../components/DuplicateReview';

export type UpdateNameRequest = components['schemas']['UpdateNameRequest'];
export type CreateNameRequest = components['schemas']['CreateNameRequest'];

/** Name.FingerprintClassificationMaxLength and Name.ModusOperandiMaxLength (Modules.Records.Domain/Entities/Name.cs). */
export const fingerprintMaxLength = 20;
export const modusOperandiMaxLength = 2000;

const text = (max: number, label: string) => z.string().max(max, `${label} must not exceed ${max} characters.`);
const whole = (min: number, max: number, message: string) =>
  z
    .string()
    .trim()
    .refine((v) => v === '' || (/^\d+$/.test(v) && Number(v) >= min && Number(v) <= max), message);

export function nameFormSchema(today: string) {
  return z
    .object({
      nameType: z.enum(['Person', 'Business']),
      // CreateNameCommandValidator: required, at most 250.
      lastOrBusinessName: z
        .string()
        .trim()
        .min(1, 'Last name (or business name) is required.')
        .max(250, 'Last/Business name must not exceed 250 characters.'),
      firstName: text(100, 'First name'),
      middleName: text(100, 'Middle name'),
      suffixId: z.string(),
      // NameDetailsRules.AddIdentityLengthRules.
      placeOfBirth: text(100, 'Place of birth'),
      // Not after today in the agency's zone (NameDetailsRules, the validators' date-of-birth rule).
      dateOfBirth: z.string().refine((v) => v === '' || v <= today, 'Date of birth cannot be in the future.'),
      deceasedDate: z.string(),
      isCitizen: z.boolean(),
      isUnidentified: z.boolean(),
      primaryPhone: text(25, 'Primary phone'),
      primaryPhoneExtension: text(10, 'Primary phone extension'),
      workPhone: text(25, 'Work phone'),
      workPhoneExtension: text(10, 'Work phone extension'),
      otherPhone: text(25, 'Other phone'),
      otherPhoneExtension: text(10, 'Other phone extension'),
      sexId: z.string(),
      raceId: z.string(),
      ethnicityId: z.string(),
      // Height 1 to 120 inches, weight 1 to 1000 lb (the validators), entered as feet and inches.
      heightFeet: whole(0, 10, 'Feet must be a whole number from 0 to 10.'),
      heightInches: whole(0, 11, 'Inches must be a whole number from 0 to 11.'),
      weightLbs: whole(1, 1000, 'Weight must be between 1 and 1000 lbs.'),
      hairColorId: z.string(),
      eyeColorId: z.string(),
      skinToneId: z.string(),
      // The stored SSN is masked; "replace" opens an empty field for a new one. Its format only: the server checks
      // the SSA rules (SocialSecurityNumberRules).
      ssnReplace: z.boolean(),
      // A proposed update's SSN, copied into the form (ProposedUpdates.tsx): its id and its masked value, as the
      // proposals answer it. The save sends both, and the server takes that proposal's number, which never leaves it
      // in full (UpdateNameRequest.SocialSecurityNumberProposalId). Empty when no proposal's SSN is being applied.
      ssnProposalId: z.string(),
      ssnProposalMasked: z.string(),
      ssn: z
        .string()
        .trim()
        .refine(
          (v) => v === '' || /^\d{3}-?\d{2}-?\d{4}$/.test(v),
          'SSN must be a valid Social Security Number (XXX-XX-XXXX), or left blank if unknown.',
        ),
      fbiNumber: text(20, 'FBI number'),
      localNumber: text(20, 'Local number'),
      // Letters and digits only, at most Name.FingerprintClassificationMaxLength, checked trimmed.
      fingerprintClassification: z
        .string()
        .trim()
        .max(fingerprintMaxLength, `Fingerprint classification must not exceed ${fingerprintMaxLength} characters.`)
        .regex(/^[A-Za-z0-9]*$/, 'Fingerprint classification may contain only letters and digits.'),
      driversLicenseNumber: text(50, "Driver's license number"),
      driversLicenseStateId: z.string(),
      modusOperandi: text(modusOperandiMaxLength, 'Modus operandi'),
      // The home and second address, chosen from the location index (LocationPicker); the server checks that a new one
      // is a location in the jurisdiction (UpdateNameDetailsHandler.EnsureNewAddressesExistAsync).
      primaryLocationId: z.string(),
      secondaryLocationId: z.string(),
    })
    .superRefine((v, ctx) => {
      // NameDetailsRules.AddDeceasedAfterBirthRule.
      if (v.nameType === 'Person' && v.dateOfBirth && v.deceasedDate && v.deceasedDate < v.dateOfBirth)
        ctx.addIssue({
          code: 'custom',
          path: ['deceasedDate'],
          message: 'Date of death must not be before the date of birth.',
        });
      const inches = toInches(v.heightFeet, v.heightInches);
      if (v.nameType === 'Person' && inches !== null && (inches < 1 || inches > 120))
        ctx.addIssue({ code: 'custom', path: ['heightFeet'], message: 'Height must be between 1 and 120 inches.' });
    });
}

export type NameFormValues = z.infer<ReturnType<typeof nameFormSchema>>;

/**
 * The fields a business holds: its type, its name, the phones and the addresses. Every other field is person-only, hidden for a
 * business and sent as null (details).
 */
const businessFields = new Set<string>([
  'nameType',
  'lastOrBusinessName',
  'primaryPhone',
  'primaryPhoneExtension',
  'workPhone',
  'workPhoneExtension',
  'otherPhone',
  'otherPhoneExtension',
  'primaryLocationId',
  'secondaryLocationId',
]);

/**
 * The form's resolver: the schema, except that a business is not held to the person-only fields' rules. Those fields
 * are hidden for a business and go as null, so an error on one could neither be seen nor fixed.
 */
export function nameFormResolver(today: string): Resolver<NameFormValues> {
  const inner = zodResolver(nameFormSchema(today));
  return async (values, context, options) => {
    const result = await inner(values, context, options);
    if (values.nameType !== 'Business' || Object.keys(result.errors).length === 0) return result;
    const errors = Object.fromEntries(Object.entries(result.errors).filter(([f]) => businessFields.has(f)));
    return Object.keys(errors).length > 0
      ? { values: {}, errors: errors as FieldErrors<NameFormValues> }
      : // The raw values: details() trims and drops the person-only fields itself.
        { values, errors: {} };
  };
}

/** The error summary's names for the fields: the fields' own labels (nameCards.tsx), so a link names its control. */
export const nameFormLabels: Record<keyof NameFormValues, string> = {
  nameType: 'Name type',
  lastOrBusinessName: 'Last or business name',
  firstName: 'First name',
  middleName: 'Middle name',
  suffixId: 'Suffix',
  placeOfBirth: 'Place of birth',
  dateOfBirth: 'Date of birth',
  deceasedDate: 'Date of death',
  isCitizen: 'US citizen',
  isUnidentified: 'Unidentified person',
  primaryPhone: 'Primary phone',
  primaryPhoneExtension: 'Primary ext.',
  workPhone: 'Work phone',
  workPhoneExtension: 'Work ext.',
  otherPhone: 'Other phone',
  otherPhoneExtension: 'Other ext.',
  sexId: 'Sex',
  raceId: 'Race',
  ethnicityId: 'Ethnicity',
  heightFeet: 'Height (ft)',
  heightInches: 'Height (in)',
  weightLbs: 'Weight (lb)',
  hairColorId: 'Hair',
  eyeColorId: 'Eyes',
  skinToneId: 'Skin tone',
  ssnReplace: 'SSN',
  ssnProposalId: 'SSN',
  ssnProposalMasked: 'SSN',
  ssn: 'SSN',
  fbiNumber: 'FBI number',
  localNumber: 'Local number',
  fingerprintClassification: 'Fingerprint class',
  driversLicenseNumber: 'Driver’s license number',
  driversLicenseStateId: 'License state',
  modusOperandi: 'Modus operandi',
  primaryLocationId: 'Primary address',
  secondaryLocationId: 'Secondary address',
};

/** The validators' property names, lower-cased (serverFieldKey) → the form's fields. */
export const serverFields: Record<string, keyof NameFormValues> = {
  nametype: 'nameType',
  lastorbusinessname: 'lastOrBusinessName',
  firstname: 'firstName',
  middlename: 'middleName',
  suffixid: 'suffixId',
  placeofbirth: 'placeOfBirth',
  dateofbirth: 'dateOfBirth',
  deceaseddate: 'deceasedDate',
  iscitizen: 'isCitizen',
  isunidentified: 'isUnidentified',
  primaryphone: 'primaryPhone',
  primaryphoneextension: 'primaryPhoneExtension',
  workphone: 'workPhone',
  workphoneextension: 'workPhoneExtension',
  otherphone: 'otherPhone',
  otherphoneextension: 'otherPhoneExtension',
  sexid: 'sexId',
  raceid: 'raceId',
  ethnicityid: 'ethnicityId',
  heightinches: 'heightFeet',
  weightlbs: 'weightLbs',
  haircolorid: 'hairColorId',
  eyecolorid: 'eyeColorId',
  skintoneid: 'skinToneId',
  socialsecuritynumber: 'ssn',
  fbinumber: 'fbiNumber',
  localnumber: 'localNumber',
  fingerprintclassification: 'fingerprintClassification',
  driverslicensenumber: 'driversLicenseNumber',
  driverslicensestateid: 'driversLicenseStateId',
  modusoperandi: 'modusOperandi',
  primarylocationid: 'primaryLocationId',
  secondarylocationid: 'secondaryLocationId',
};

const str = (v: string | null | undefined) => v ?? '';

/** The form's values for a stored name. */
export function valuesOf(name: Name): NameFormValues {
  const h = name.heightInches;
  return {
    nameType: name.nameType === 'Business' ? 'Business' : 'Person',
    lastOrBusinessName: name.lastOrBusinessName,
    firstName: str(name.firstName),
    middleName: str(name.middleName),
    suffixId: str(name.suffixId),
    placeOfBirth: str(name.placeOfBirth),
    dateOfBirth: calendarDate(name.dateOfBirth) ?? '',
    deceasedDate: calendarDate(name.deceasedDate) ?? '',
    isCitizen: name.isCitizen ?? false,
    isUnidentified: name.isUnidentified ?? false,
    primaryPhone: str(name.primaryPhone),
    primaryPhoneExtension: str(name.primaryPhoneExtension),
    workPhone: str(name.workPhone),
    workPhoneExtension: str(name.workPhoneExtension),
    otherPhone: str(name.otherPhone),
    otherPhoneExtension: str(name.otherPhoneExtension),
    sexId: str(name.sexId),
    raceId: str(name.raceId),
    ethnicityId: str(name.ethnicityId),
    heightFeet: h === null || h === undefined ? '' : String(Math.floor(h / 12)),
    heightInches: h === null || h === undefined ? '' : String(h % 12),
    weightLbs: name.weightLbs === null || name.weightLbs === undefined ? '' : String(name.weightLbs),
    hairColorId: str(name.hairColorId),
    eyeColorId: str(name.eyeColorId),
    skinToneId: str(name.skinToneId),
    ssnReplace: !name.socialSecurityNumber,
    ssnProposalId: '',
    ssnProposalMasked: '',
    ssn: '',
    fbiNumber: str(name.fbiNumber),
    localNumber: str(name.localNumber),
    fingerprintClassification: str(name.fingerprintClassification),
    driversLicenseNumber: str(name.driversLicenseNumber),
    driversLicenseStateId: str(name.driversLicenseStateId),
    modusOperandi: str(name.modusOperandi),
    primaryLocationId: str(name.primaryLocationId),
    secondaryLocationId: str(name.secondaryLocationId),
  };
}

/** Empty values for a new name (a person, as on the Blazor create page). */
export function emptyValues(): NameFormValues {
  return {
    ...valuesOf({ nameType: 'Person', lastOrBusinessName: '' } as Name),
    lastOrBusinessName: '',
    ssnReplace: true,
  };
}

function toInches(feet: string, inches: string): number | null {
  const f = feet.trim();
  const i = inches.trim();
  if (f === '' && i === '') return null;
  return Number(f || 0) * 12 + Number(i || 0);
}

const orNull = (v: string) => (v.trim() === '' ? null : v.trim());

/**
 * The details as the API takes them (UpdateNameRequest and CreateNameRequest share them). A business holds no
 * person-only detail: those go as null, as the Blazor pages send them. The SSN: kept, the masked value the read
 * returned goes back (the API keeps the stored number); a proposed update's, its masked value (with its id, in
 * `toUpdateRequest`); replaced, the new number, or null to clear it.
 */
function details(values: NameFormValues, storedMaskedSsn: string | null | undefined) {
  const person = values.nameType === 'Person';
  const p = <T>(v: T): T | null => (person ? v : null);
  const ssn = values.ssnProposalId
    ? values.ssnProposalMasked
    : values.ssnReplace
      ? orNull(values.ssn)
      : (storedMaskedSsn ?? null);
  const fpc = orNull(values.fingerprintClassification);
  return {
    nameType: values.nameType,
    lastOrBusinessName: values.lastOrBusinessName.trim(),
    firstName: p(orNull(values.firstName)),
    middleName: p(orNull(values.middleName)),
    suffixId: p(orNull(values.suffixId)),
    placeOfBirth: p(orNull(values.placeOfBirth)),
    dateOfBirth: p(orNull(values.dateOfBirth)),
    deceasedDate: p(orNull(values.deceasedDate)),
    isCitizen: person && values.isCitizen,
    isUnidentified: person && values.isUnidentified,
    primaryPhone: orNull(values.primaryPhone),
    primaryPhoneExtension: orNull(values.primaryPhoneExtension),
    workPhone: orNull(values.workPhone),
    workPhoneExtension: orNull(values.workPhoneExtension),
    otherPhone: orNull(values.otherPhone),
    otherPhoneExtension: orNull(values.otherPhoneExtension),
    sexId: p(orNull(values.sexId)),
    raceId: p(orNull(values.raceId)),
    ethnicityId: p(orNull(values.ethnicityId)),
    heightInches: p(toInches(values.heightFeet, values.heightInches)),
    weightLbs: p(values.weightLbs.trim() === '' ? null : Number(values.weightLbs)),
    hairColorId: p(orNull(values.hairColorId)),
    eyeColorId: p(orNull(values.eyeColorId)),
    skinToneId: p(orNull(values.skinToneId)),
    socialSecurityNumber: p(ssn),
    fbiNumber: p(orNull(values.fbiNumber)),
    localNumber: p(orNull(values.localNumber)),
    fingerprintClassification: p(fpc === null ? null : fpc.toUpperCase()),
    driversLicenseNumber: p(orNull(values.driversLicenseNumber)?.toUpperCase() ?? null),
    driversLicenseStateId: p(orNull(values.driversLicenseStateId)),
    modusOperandi: p(orNull(values.modusOperandi)),
  };
}

export type { DuplicateReview };

/** The parts of the one SSN value: the replace switch, what was typed and a proposed update's SSN. */
const ssnParts: (keyof NameFormValues)[] = ['ssn', 'ssnReplace', 'ssnProposalId', 'ssnProposalMasked'];

/**
 * The save: every field, because a save replaces them all (UpdateNameRequest: a field left out is cleared).
 *
 * `changed` says which fields the user edited (React Hook Form's dirty fields). Every other field goes back exactly as
 * `latest` (the newest read of the name) has it, so a field someone else changed while this user's lock had lapsed is
 * kept, not reverted to what this screen loaded earlier. Height is one value in two boxes, and the SSN one value with
 * its "replace" switch and a proposed update's SSN: any part edited counts for all.
 */
export function toUpdateRequest(
  values: NameFormValues,
  latest: Name,
  review?: DuplicateReview,
  changed: (field: keyof NameFormValues) => boolean = () => true,
) {
  const stored = valuesOf(latest);
  const edited = (f: keyof NameFormValues) =>
    changed(f) ||
    ((f === 'heightFeet' || f === 'heightInches') && (changed('heightFeet') || changed('heightInches'))) ||
    (ssnParts.includes(f) && ssnParts.some(changed));
  const effective = Object.fromEntries(
    (Object.keys(stored) as (keyof NameFormValues)[]).map((f) => [f, edited(f) ? values[f] : stored[f]]),
  ) as NameFormValues;
  const sent = details(effective, latest.socialSecurityNumber);
  return {
    ...sent,
    primaryLocationId: orNull(effective.primaryLocationId),
    secondaryLocationId: orNull(effective.secondaryLocationId),
    reviewedMatchNameIds: review?.reviewedMatchNameIds ?? null,
    notDuplicateReason: review?.notDuplicateReason ?? null,
    // Record versions (#278): the screen sets the version its edit began with (`baseVersion`, NameScreen.tsx), which
    // this function cannot know; the server refuses a save that still has none (400, 1.25 cleanup B).
    expectedVersion: null,
    // Applying a proposed update's SSN (1.25 PR 12a): its id with its masked value, only while that value is sent (a
    // business sends no SSN).
    socialSecurityNumberProposalId:
      effective.ssnProposalId && sent.socialSecurityNumber === effective.ssnProposalMasked
        ? effective.ssnProposalId
        : null,
  } satisfies Required<UpdateNameRequest>;
}

export function toCreateRequest(values: NameFormValues, review?: DuplicateReview) {
  return {
    ...details(values, null),
    reviewedMatchNameIds: review?.reviewedMatchNameIds ?? null,
    notDuplicateReason: review?.notDuplicateReason ?? null,
  } satisfies Required<CreateNameRequest>;
}

/**
 * Name case, as the Blazor pages apply it when a name field is left (NameCaseConverter.ToNameCase in
 * Modules.Records.UI/Helpers): each word capitalised, hyphenated parts each, O' and D' prefixes, Mc, and Mac before a
 * stem of two or more letters (MacPherson, but Mack).
 */
export function toNameCase(input: string): string {
  if (input.trim() === '') return input;
  return input.trim().toLowerCase().split(/ +/).filter(Boolean).map(capitalizePart).join(' ');
}

function capitalizePart(word: string): string {
  if (word.includes('-')) return word.split('-').map(capitalizePart).join('-');
  if (word.length > 2 && word.startsWith("o'")) return "O'" + capitalize(word.slice(2));
  if (word.length > 2 && word.startsWith("d'")) return "D'" + capitalize(word.slice(2));
  if (word.length > 4 && word.startsWith('mac') && /^\p{L}/u.test(word.slice(3)) && word.slice(3).length >= 2)
    return 'Mac' + capitalize(word.slice(3));
  if (word.length > 3 && word.startsWith('mc')) return 'Mc' + capitalize(word.slice(2));
  return capitalize(word);
}

const capitalize = (s: string) => (s ? s.charAt(0).toUpperCase() + s.slice(1) : s);

// The arrest editor's form: what can be checked without the server, and how its values become the API's
// UpdateArrestRequest (Documents/specs/web-arrests.md, "Record", "Arrestee snapshot", "Times"). The server stays the
// authority; each rule names what it mirrors. Values are flat (the snapshot's fields are prefixed `s`), so the error
// summary lists every one of them.
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import { z } from 'zod';
import type { AgencySettings } from '../../api/agency';
import { heightError, heightInches, heightText } from '../../components/typedHeight';
import { resolveLocal, toLocalInput } from '../../time/zonedTime';
import { lengthShown } from '../locations/sections/rules';
import type { Arrest, NameSnapshot, NameSnapshotRequest, UpdateArrestRequest } from './api';
import type { ReconciledLinks } from './links';
import { AmbiguousChoice, whichTimeOptions } from '../../time/enteredTime';
import { toWallInput, wallClockParts } from './wallClock';

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'> | undefined;

export { AmbiguousChoice, whichTimeOptions as arrestedAtChoices };

const max = (n: number) => z.string().max(n, `Must be ${n} characters or fewer.`);

/**
 * The snapshot's fields. They are sent only when one of them is edited (an untouched snapshot is left out of the save
 * and the server keeps it), so their rules (snapshotRules) run only then: a stored value the server would never check
 * on this save must not stop it.
 */
export const snapshotShape = {
  sNameType: z.enum(['Person', 'Business']),
  sLastOrBusinessName: z.string(),
  sFirstName: z.string(),
  sMiddleName: z.string(),
  sSuffixId: z.string(),
  sPlaceOfBirth: z.string(),
  sDateOfBirth: z.string(),
  sSexId: z.string(),
  sRaceId: z.string(),
  sEthnicityId: z.string(),
  sIsCitizen: z.enum(['yes', 'no']),
  sDeceasedDate: z.string(),
  sHeight: z.string(),
  sWeightLbs: z.string(),
  sHairColorId: z.string(),
  sEyeColorId: z.string(),
  // keep: the mask the API returned goes back and the stored number is kept; replace: what is typed (blank clears).
  sSsnMode: z.enum(['keep', 'replace']),
  sSsn: z.string(),
  sFbiNumber: z.string(),
  sLocalNumber: z.string(),
  sDriversLicenseNumber: z.string(),
  sDriversLicenseStateId: z.string(),
  sPrimaryPhone: z.string(),
  sPrimaryPhoneExtension: z.string(),
  sWorkPhone: z.string(),
  sWorkPhoneExtension: z.string(),
  sOtherPhone: z.string(),
  sOtherPhoneExtension: z.string(),
  sPrimaryAddress: z.string(),
  sSecondaryAddress: z.string(),
};

/**
 * Widths of the snapshot's text fields (SaveArrestPageCommandValidator and AddIdentityLengthRules; the snapshot
 * columns): names 250 and 100, place of birth 100, FBI and local numbers 20, licence 50, phones 25 and 10, addresses 500.
 */
const snapshotWidths: Partial<Record<keyof typeof snapshotShape, number>> = {
  sLastOrBusinessName: 250,
  sFirstName: 100,
  sMiddleName: 100,
  sPlaceOfBirth: 100,
  sFbiNumber: 20,
  sLocalNumber: 20,
  sDriversLicenseNumber: 50,
  sPrimaryPhone: 25,
  sPrimaryPhoneExtension: 10,
  sWorkPhone: 25,
  sWorkPhoneExtension: 10,
  sOtherPhone: 25,
  sOtherPhoneExtension: 10,
  sPrimaryAddress: 500,
  sSecondaryAddress: 500,
};

/** An address is shown without the name of a protected person who lives there, and is sent back as it was shown. */
const lengthOf = (field: SnapshotField, value: string) =>
  field === 'sPrimaryAddress' || field === 'sSecondaryAddress' ? lengthShown(value) : value.length;

export type SnapshotField = keyof typeof snapshotShape;
/** The snapshot's values in a form (the arrest's, and the citation's defendant: citationForm.ts). */
export type SnapshotValues = z.infer<z.ZodObject<typeof snapshotShape>>;

/** The snapshot fields' values for an arrest with no snapshot (as arrestValues gives them for atTimeOfName null). */
export const blankSnapshot = {
  sNameType: 'Person',
  sLastOrBusinessName: '',
  sFirstName: '',
  sMiddleName: '',
  sSuffixId: '',
  sPlaceOfBirth: '',
  sDateOfBirth: '',
  sSexId: '',
  sRaceId: '',
  sEthnicityId: '',
  sIsCitizen: 'no',
  sDeceasedDate: '',
  sHeight: '',
  sWeightLbs: '',
  sHairColorId: '',
  sEyeColorId: '',
  sSsnMode: 'replace',
  sSsn: '',
  sFbiNumber: '',
  sLocalNumber: '',
  sDriversLicenseNumber: '',
  sDriversLicenseStateId: '',
  sPrimaryPhone: '',
  sPrimaryPhoneExtension: '',
  sWorkPhone: '',
  sWorkPhoneExtension: '',
  sOtherPhone: '',
  sOtherPhoneExtension: '',
  sPrimaryAddress: '',
  sSecondaryAddress: '',
} as const satisfies Record<keyof typeof snapshotShape, string>;
export const snapshotFields = Object.keys(snapshotShape) as SnapshotField[];

/**
 * What the arrest type field says while the agency requires a type and an arrest that is not final has none: it can be
 * saved, and finalizing will ask for it (usability item 7, "warn, don't block, on drafts").
 */
export const arrestTypeDraftWarning =
  'Your agency needs an arrest type before the arrest is finalized. You can save without one for now.';

export interface FormContext {
  /** The agency's zone, in which a changed time is entered. */
  zone: string;
  modes: TimeModes;
  /**
   * Whether a save needs an arrest type: the agency requires one (GET /picklists/ArrestType/setting) and the arrest is
   * final. One that is not final is saved without it, and the field warns (arrestTypeDraftWarning).
   */
  arrestTypeRequired: boolean;
  /** The arrest as loaded: its time was entered as a date only. */
  timeUnknown: boolean;
  /**
   * The snapshot's values as loaded (arrestValues). While they are unchanged the snapshot is not sent, so its rules do
   * not run. Left out, they always run.
   */
  loadedSnapshot?: Record<SnapshotField, string>;
  /**
   * The time and choice as loaded (arrestValues). Left as they are, they go back unchanged and the server keeps the
   * arrest's own time and zone, so they are not checked against the agency's zone.
   */
  loaded?: { arrestedAt: string; arrestedAtChoice: 'earlier' | 'later' | undefined };
}

export const arrestFormSchema = (ctx: FormContext) =>
  z
    .object({
      // The column is 50 (ArrestConfiguration); the validators have no rule yet (spec, "API gaps").
      arrestNum: max(50),
      arrestTypeId: z.string(),
      // The location index's id ('' for none), chosen in the location picker.
      locationId: z.string(),
      arrestedAt: z.string(),
      arrestedAtChoice: z.enum(['earlier', 'later']).optional(),
      /** From a motor vehicle stop (1.17, A5): 'yes', 'no' or '' while not answered. */
      fromMotorVehicleStop: z.string(),
      ...snapshotShape,
    })
    .superRefine((v, ctx2) => {
      if (ctx.arrestTypeRequired && !v.arrestTypeId)
        ctx2.addIssue({ code: 'custom', path: ['arrestTypeId'], message: 'Choose the arrest type.' });

      // The snapshot's rules, when it is going to be sent (an edited field): SaveArrestPageCommandValidator's.
      const snapshotEdited =
        ctx.loadedSnapshot === undefined || snapshotFields.some((f) => v[f] !== ctx.loadedSnapshot?.[f]);
      if (snapshotEdited) snapshotRules(v, ctx2);

      // An untouched time is sent back as read and kept by the server, in whatever zone it was entered in.
      const timeUntouched =
        ctx.loaded !== undefined &&
        v.arrestedAt === ctx.loaded.arrestedAt &&
        v.arrestedAtChoice === ctx.loaded.arrestedAtChoice;

      // "Arrest date is required". On a date-only arrest the field starts empty: left empty it is not changed, and
      // a new value must carry a time, because the server records any changed time as known (spec, "Times").
      if (!v.arrestedAt) {
        if (!ctx.timeUnknown)
          ctx2.addIssue({ code: 'custom', path: ['arrestedAt'], message: 'Enter the date and time of the arrest.' });
      } else if (!timeUntouched) {
        const r = resolveLocal(v.arrestedAt, ctx.zone);
        if (!r) {
          ctx2.addIssue({ code: 'custom', path: ['arrestedAt'], message: 'Enter a date and time.' });
        } else if (r.kind === 'nonexistent' && (ctx.modes?.nonexistentLocalTime ?? 'Reject') === 'Reject') {
          ctx2.addIssue({
            code: 'custom',
            path: ['arrestedAt'],
            message: `That time does not exist in ${ctx.zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, ctx.zone).replace('T', ' ')}?`,
          });
        } else if (
          r.kind === 'ambiguous' &&
          (ctx.modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' &&
          !v.arrestedAtChoice
        ) {
          ctx2.addIssue({
            code: 'custom',
            path: ['arrestedAtChoice'],
            message: 'Choose which of the two times you mean.',
          });
        }
      }
    });

export type ArrestFormValues = z.infer<ReturnType<typeof arrestFormSchema>>;

/** NameSnapshotInputValidator's rules that a typed value can be checked against (the arrest's and the citation's save). */
export function snapshotRules(v: SnapshotValues, ctx: z.RefinementCtx) {
  const issue = (field: SnapshotField, message: string) => ctx.addIssue({ code: 'custom', path: [field], message });
  // "At Time Of last or business name is required".
  if (!v.sLastOrBusinessName.trim()) issue('sLastOrBusinessName', 'Enter the last or business name.');
  for (const [field, width] of Object.entries(snapshotWidths) as [SnapshotField, number][])
    if (lengthOf(field, String(v[field])) > width) issue(field, `Must be ${width} characters or fewer.`);
  // InclusiveBetween(1, 120) and (1, 1000); the height typed as 510, 5-10, 5'10" or 70 (components/typedHeight.ts).
  const height = heightError(v.sHeight);
  if (height) issue('sHeight', height);
  const weight = v.sWeightLbs.trim();
  if (weight && !(/^\d+$/.test(weight) && Number(weight) >= 1 && Number(weight) <= 1000))
    issue('sWeightLbs', 'Weight must be a whole number from 1 to 1000.');
  const isDate = (d: string) => /^\d{4}-\d{2}-\d{2}$/.test(d);
  if (v.sDateOfBirth && !isDate(v.sDateOfBirth)) issue('sDateOfBirth', 'Enter a date.');
  if (v.sDeceasedDate && !isDate(v.sDeceasedDate)) issue('sDeceasedDate', 'Enter a date.');
  // AddBirthNotInFutureRule is left to the server: "today" is the agency clock's, and a browser whose clock or day
  // differs would refuse a date the server accepts. Its error reaches this field (arrestServerFields).
  // AddDeceasedAfterBirthRule compares two typed dates, so it is safe to mirror.
  if (v.sDateOfBirth && v.sDeceasedDate && v.sDeceasedDate < v.sDateOfBirth)
    issue('sDeceasedDate', 'Date of death must not be before the date of birth.');
  // ValidSocialSecurityNumber, by shape only: the server also applies the SSA's numbering rules.
  if (v.sSsnMode === 'replace' && v.sSsn.trim() && !/^\d{3}-?\d{2}-?\d{4}$/.test(v.sSsn.trim()))
    issue('sSsn', 'Enter the SSN as 123-45-6789, or leave it blank.');
}

export const snapshotLabels: Record<SnapshotField, string> = {
  sNameType: 'Name type',
  sLastOrBusinessName: 'Last or business name',
  sFirstName: 'First name',
  sMiddleName: 'Middle name',
  sSuffixId: 'Suffix',
  sPlaceOfBirth: 'Place of birth',
  sDateOfBirth: 'Date of birth',
  sSexId: 'Sex',
  sRaceId: 'Race',
  sEthnicityId: 'Ethnicity',
  sIsCitizen: 'US citizen',
  sDeceasedDate: 'Deceased date',
  sHeight: 'Height',
  sWeightLbs: 'Weight (lbs)',
  sHairColorId: 'Hair color',
  sEyeColorId: 'Eye color',
  sSsnMode: 'SSN',
  sSsn: 'SSN',
  sFbiNumber: 'FBI number',
  sLocalNumber: 'Local number',
  sDriversLicenseNumber: 'License number',
  sDriversLicenseStateId: 'License state',
  sPrimaryPhone: 'Primary phone',
  sPrimaryPhoneExtension: 'Primary phone extension',
  sWorkPhone: 'Work phone',
  sWorkPhoneExtension: 'Work phone extension',
  sOtherPhone: 'Other phone',
  sOtherPhoneExtension: 'Other phone extension',
  sPrimaryAddress: 'Primary address',
  sSecondaryAddress: 'Secondary address',
};

export const arrestLabels: Record<keyof ArrestFormValues, string> = {
  arrestNum: 'Arrest number',
  arrestTypeId: 'Arrest type',
  locationId: 'Location',
  arrestedAt: 'Arrested at',
  arrestedAtChoice: 'Which time',
  fromMotorVehicleStop: 'From a motor vehicle stop',
  ...snapshotLabels,
};

/**
 * The validators' property names, lower-cased last segment (`AtTimeOfName.FirstName` → `firstname`) → the form's
 * fields. The two snapshot addresses share `address`, so their errors go to the summary, which quotes the message.
 */
export const snapshotServerFields: Record<string, SnapshotField> = {
  nametype: 'sNameType',
  lastorbusinessname: 'sLastOrBusinessName',
  firstname: 'sFirstName',
  middlename: 'sMiddleName',
  suffixid: 'sSuffixId',
  placeofbirth: 'sPlaceOfBirth',
  dateofbirth: 'sDateOfBirth',
  sexid: 'sSexId',
  raceid: 'sRaceId',
  ethnicityid: 'sEthnicityId',
  iscitizen: 'sIsCitizen',
  deceaseddate: 'sDeceasedDate',
  heightinches: 'sHeight',
  weightlbs: 'sWeightLbs',
  haircolorid: 'sHairColorId',
  eyecolorid: 'sEyeColorId',
  socialsecuritynumber: 'sSsn',
  fbinumber: 'sFbiNumber',
  localnumber: 'sLocalNumber',
  driverslicensenumber: 'sDriversLicenseNumber',
  driverslicensestateid: 'sDriversLicenseStateId',
  primaryphone: 'sPrimaryPhone',
  primaryphoneextension: 'sPrimaryPhoneExtension',
  workphone: 'sWorkPhone',
  workphoneextension: 'sWorkPhoneExtension',
  otherphone: 'sOtherPhone',
  otherphoneextension: 'sOtherPhoneExtension',
};

export const arrestServerFields: Record<string, keyof ArrestFormValues> = {
  arrestnum: 'arrestNum',
  arresttypeid: 'arrestTypeId',
  arrestedat: 'arrestedAt',
  arrestedatchoice: 'arrestedAtChoice',
  frommotorvehiclestop: 'fromMotorVehicleStop',
  ...snapshotServerFields,
};

const calendar = (value: string | null | undefined) => wallClockParts(value)?.date ?? '';

/** The form's values for a stored arrest. Picklist ids are strings; '' is "not set". */
export function arrestValues(arrest: Arrest, zone: string): ArrestFormValues {
  return {
    arrestNum: arrest.arrestNum ?? '',
    arrestTypeId: arrest.arrestTypeId ?? '',
    locationId: arrest.locationId ?? '',
    // A date-only arrest starts empty, so a date is never saved with a midnight nobody entered.
    arrestedAt: arrest.arrestedAtTimeUnknown ? '' : toWallInput(arrest.arrestedAt),
    arrestedAtChoice: storedChoice(arrest, zone),
    fromMotorVehicleStop: yesNoText(arrest.fromMotorVehicleStop),
    ...snapshotValues(arrest.atTimeOfName),
  };
}

/** The snapshot fields' values for a stored snapshot (blank, a person, for none). The SSN is only ever the API's mask. */
export function snapshotValues(stored: NameSnapshot | null | undefined): SnapshotValues {
  const s: Partial<NameSnapshot> = stored ?? {};
  return {
    sNameType: s.nameType === 'Business' ? 'Business' : 'Person',
    sLastOrBusinessName: s.lastOrBusinessName ?? '',
    sFirstName: s.firstName ?? '',
    sMiddleName: s.middleName ?? '',
    sSuffixId: s.suffixId ?? '',
    sPlaceOfBirth: s.placeOfBirth ?? '',
    sDateOfBirth: calendar(s.dateOfBirth),
    sSexId: s.sexId ?? '',
    sRaceId: s.raceId ?? '',
    sEthnicityId: s.ethnicityId ?? '',
    sIsCitizen: s.isCitizen ? 'yes' : 'no',
    sDeceasedDate: calendar(s.deceasedDate),
    sHeight: heightText(s.heightInches),
    sWeightLbs: s.weightLbs == null ? '' : String(s.weightLbs),
    sHairColorId: s.hairColorId ?? '',
    sEyeColorId: s.eyeColorId ?? '',
    sSsnMode: s.socialSecurityNumber ? 'keep' : 'replace',
    // Only ever the mask the API returned; never anything more.
    sSsn: s.socialSecurityNumber ?? '',
    sFbiNumber: s.fbiNumber ?? '',
    sLocalNumber: s.localNumber ?? '',
    sDriversLicenseNumber: s.driversLicenseNumber ?? '',
    sDriversLicenseStateId: s.driversLicenseStateId ?? '',
    sPrimaryPhone: s.primaryPhone ?? '',
    sPrimaryPhoneExtension: s.primaryPhoneExtension ?? '',
    sWorkPhone: s.workPhone ?? '',
    sWorkPhoneExtension: s.workPhoneExtension ?? '',
    sOtherPhone: s.otherPhone ?? '',
    sOtherPhoneExtension: s.otherPhoneExtension ?? '',
    sPrimaryAddress: s.primaryAddress?.address ?? '',
    sSecondaryAddress: s.secondaryAddress?.address ?? '',
  };
}

/**
 * Which of a repeated hour's two times a stored arrest is, from its zone label: the arrest keeps it when it is opened
 * and saved. Undefined when the time is not in a repeated hour of the agency's zone, or the label cannot tell.
 */
function storedChoice(arrest: Arrest, zone: string): ArrestFormValues['arrestedAtChoice'] {
  if (arrest.arrestedAtTimeUnknown) return undefined;
  const r = resolveLocal(toWallInput(arrest.arrestedAt), zone);
  if (r?.kind !== 'ambiguous' || !arrest.arrestedAtZone) return undefined;
  const label = (instant: number) =>
    new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'short' })
      .formatToParts(instant)
      .find((p) => p.type === 'timeZoneName')?.value;
  if (label(r.earlier.instant) === arrest.arrestedAtZone) return 'earlier';
  if (label(r.later.instant) === arrest.arrestedAtZone) return 'later';
  return undefined;
}

/** The reasons a save is not sent at all. */
export type SaveBlock =
  | { kind: 'no-name' }
  /** Another user changed the arrestee after this user started editing the snapshot. */
  | { kind: 'arrestee-changed' };

export type BuiltSave = { kind: 'ok'; body: UpdateArrestRequest } | SaveBlock;

/**
 * The PUT body. A save replaces every field (UpdateArrestRequest: a field left out is cleared), so every field goes
 * back as `latest` (the newest read of the arrest) has it unless the user changed it, so a change another user made
 * while this user's lock had lapsed is kept, not reverted to what this screen loaded.
 *
 * - The time: untouched, it goes back exactly as read, with no choice, so the arrest keeps its time and zone. Changed,
 *   it is the wall time in the agency's zone with `entryTimeZoneId` and, in a repeated hour, the choice.
 * - The snapshot: untouched, it is left out, so the server keeps it (SaveArrestPageHandler). Edited, every field goes,
 *   the untouched ones as `latest` has them; the SSN goes back as the mask (the stored number is kept for the same
 *   arrestee) or as typed. When `latest` names another arrestee than the one the user started from, nothing is sent.
 * - The links: the staged arrestee, primary and incident changes (links.ts), reconciled with the newest read, and the
 *   whole list of charges when it was changed (null leaves it).
 */
export function toUpdateRequest(
  values: ArrestFormValues,
  latest: Arrest,
  loadedNameId: string | null | undefined,
  changed: (field: keyof ArrestFormValues) => boolean,
  ctx: Pick<FormContext, 'zone' | 'modes'>,
  /** The staged links, reconciled with the newest read (links.ts). Left out, the links go back as `latest` has them. */
  links?: ReconciledLinks,
  /**
   * The version the edit began from (the read the form was last reset to), not `latest`'s: the server refuses a save
   * over a newer one (409 `concurrency`) and one without a version (400, 1.25 cleanup B).
   */
  expectedVersion: string | null = null,
): BuiltSave {
  const nameId = links?.nameId ?? latest.nameId;
  if (!nameId) return { kind: 'no-name' };
  // Another arrestee chosen here: the server copies the new person's snapshot (the screen discards snapshot edits
  // before the change), so no snapshot is sent.
  const newArrestee = Boolean(links && links.nameId && links.nameId !== latest.nameId);
  // "Copy from the name record" staged: the server copies the details afresh (the screen discards snapshot edits before
  // staging it), so no snapshot is sent with it either.
  const refresh = Boolean(links?.refreshSnapshot) && !newArrestee;
  const snapshotEdited = !newArrestee && !refresh && snapshotFields.some((f) => changed(f));
  if (snapshotEdited && latest.nameId !== loadedNameId) return { kind: 'arrestee-changed' };

  // A changed choice alone re-sends the time on screen only while it is still the newest read's: answered for a time
  // another user has since replaced, it would put the old time back.
  const timeChanged =
    (changed('arrestedAt') && values.arrestedAt !== '') ||
    (changed('arrestedAtChoice') &&
      !latest.arrestedAtTimeUnknown &&
      toWallInput(latest.arrestedAt) === values.arrestedAt);
  let arrestedAt = latest.arrestedAt;
  let arrestedAtChoice: number | null = null;
  if (timeChanged && values.arrestedAt) {
    arrestedAt = `${values.arrestedAt}:00`;
    const r = resolveLocal(values.arrestedAt, ctx.zone);
    // The user's answer, asked only when the agency's setting is Ask. Otherwise none is sent, so the server applies the
    // agency's current setting rather than one this tab read earlier (LocalTimeEntry: an explicit choice wins).
    if (r?.kind === 'ambiguous' && (ctx.modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' && values.arrestedAtChoice)
      arrestedAtChoice = values.arrestedAtChoice === 'later' ? AmbiguousChoice.standard : AmbiguousChoice.daylight;
  }

  const text = (key: keyof ArrestFormValues, stored: string | null | undefined) =>
    changed(key) ? (String(values[key] ?? '').trim() ? String(values[key]) : null) : (stored ?? null);

  return {
    kind: 'ok',
    body: {
      nameId,
      arrestedAt,
      arrestedAtChoice,
      entryTimeZoneId: ctx.zone,
      arrestNum: text('arrestNum', latest.arrestNum),
      arrestTypeId: text('arrestTypeId', latest.arrestTypeId),
      locationId: text('locationId', latest.locationId),
      primaryIncidentId: links ? links.primaryIncidentId : (latest.primaryIncidentId ?? null),
      incidentIdsToAdd: links?.incidentIdsToAdd ?? [],
      incidentIdsToRemove: links?.incidentIdsToRemove ?? [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      atTimeOfName: snapshotEdited ? toSnapshotRequest(values, latest.atTimeOfName ?? undefined, changed) : null,
      // Record versions (#278, "Record versions" in the http-api-conventions skill).
      expectedVersion,
      // API 1.25 PR 8: null keeps what the arrest says (a time typed here is known, as before the field existed); the
      // screen offers no "time unknown" box.
      arrestedAtTimeUnknown: null,
      refreshAtTimeOfName: refresh,
      // Post-MVP item 1: null keeps the arrest's officers; the screen sends its staged officers in their place.
      officers: null,
      // Null keeps the arrest's answer.
      fromMotorVehicleStop: changed('fromMotorVehicleStop') ? yesNoValue(values.fromMotorVehicleStop) : null,
      // Arrest to court, D2: the whole ordered list, never the ids beside it; null keeps the lines as they are.
      charges: links?.charges ?? null,
    } satisfies Required<UpdateArrestRequest>,
  };
}

/**
 * The snapshot as the save takes it: every field, the untouched ones as `stored` (the newest read) has them. The SSN goes
 * back as the read's mask (kept, or untouched), which the API turns back into the stored number only for the same
 * person, or as typed.
 */
export function toSnapshotRequest(
  values: SnapshotValues,
  stored: NameSnapshot | undefined,
  changed: (field: SnapshotField) => boolean,
): NameSnapshotRequest {
  const text = (key: SnapshotField, was: string | null | undefined) =>
    changed(key) ? (String(values[key]).trim() ? String(values[key]) : null) : (was ?? null);
  const id = (key: SnapshotField, was: string | null | undefined) =>
    changed(key) ? values[key] || null : (was ?? null);
  const day = (key: 'sDateOfBirth' | 'sDeceasedDate', was: string | null | undefined) =>
    changed(key) ? values[key] || null : calendar(was) || null;
  const number = (key: 'sWeightLbs', was: number | null | undefined) =>
    changed(key) ? (values[key].trim() ? Number(values[key]) : null) : (was ?? null);
  const address = (
    key: 'sPrimaryAddress' | 'sSecondaryAddress',
    was: NameSnapshot['primaryAddress'] | undefined,
  ): NonNullable<NameSnapshotRequest['primaryAddress']> | null => {
    if (!changed(key)) return was ?? null;
    const typed = values[key].trim() ? values[key] : null;
    if (!typed && !was?.locationId) return null;
    // The link to the location it came from is kept; only the text is edited (as on the classic page).
    return {
      address: typed,
      locationId: was?.locationId ?? null,
      locationRecordNumber: was?.locationRecordNumber ?? null,
    };
  };
  const ssnTouched = changed('sSsn') || changed('sSsnMode');
  const ssn =
    !ssnTouched || values.sSsnMode === 'keep'
      ? (stored?.socialSecurityNumber ?? null)
      : values.sSsn.trim()
        ? values.sSsn.trim()
        : null;

  return {
    nameType: changed('sNameType') ? values.sNameType : (stored?.nameType ?? values.sNameType),
    lastOrBusinessName: changed('sLastOrBusinessName')
      ? values.sLastOrBusinessName
      : (stored?.lastOrBusinessName ?? values.sLastOrBusinessName),
    firstName: text('sFirstName', stored?.firstName),
    middleName: text('sMiddleName', stored?.middleName),
    suffixId: id('sSuffixId', stored?.suffixId),
    placeOfBirth: text('sPlaceOfBirth', stored?.placeOfBirth),
    dateOfBirth: day('sDateOfBirth', stored?.dateOfBirth),
    sexId: id('sSexId', stored?.sexId),
    raceId: id('sRaceId', stored?.raceId),
    ethnicityId: id('sEthnicityId', stored?.ethnicityId),
    isCitizen: changed('sIsCitizen') ? values.sIsCitizen === 'yes' : Boolean(stored?.isCitizen),
    deceasedDate: day('sDeceasedDate', stored?.deceasedDate),
    heightInches: changed('sHeight') ? heightInches(values.sHeight) : (stored?.heightInches ?? null),
    weightLbs: number('sWeightLbs', stored?.weightLbs),
    hairColorId: id('sHairColorId', stored?.hairColorId),
    eyeColorId: id('sEyeColorId', stored?.eyeColorId),
    socialSecurityNumber: ssn,
    fbiNumber: text('sFbiNumber', stored?.fbiNumber),
    localNumber: text('sLocalNumber', stored?.localNumber),
    // Upper case what the user changed, so Save by key (which never leaves the field) sends what the blur would show.
    driversLicenseNumber: changed('sDriversLicenseNumber')
      ? (text('sDriversLicenseNumber', stored?.driversLicenseNumber)?.toUpperCase() ?? null)
      : text('sDriversLicenseNumber', stored?.driversLicenseNumber),
    driversLicenseStateId: id('sDriversLicenseStateId', stored?.driversLicenseStateId),
    primaryPhone: text('sPrimaryPhone', stored?.primaryPhone),
    primaryPhoneExtension: text('sPrimaryPhoneExtension', stored?.primaryPhoneExtension),
    workPhone: text('sWorkPhone', stored?.workPhone),
    workPhoneExtension: text('sWorkPhoneExtension', stored?.workPhoneExtension),
    otherPhone: text('sOtherPhone', stored?.otherPhone),
    otherPhoneExtension: text('sOtherPhoneExtension', stored?.otherPhoneExtension),
    primaryAddress: address('sPrimaryAddress', stored?.primaryAddress),
    secondaryAddress: address('sSecondaryAddress', stored?.secondaryAddress),
  } satisfies Required<NameSnapshotRequest>;
}

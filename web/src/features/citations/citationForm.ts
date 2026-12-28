// The citation's own details as a form, on the record (Modify, or "Correct issued citation…") and on the new-citation
// screen, and how their values become the API's bodies (Documents/specs/web-citations.md, "Record", "Times", "New
// citation"). The server stays the authority: each rule names the validator it mirrors, and only the rules a typed value
// can be checked against without the server are mirrored here.
import { yesNoText, yesNoValue } from '../../components/ChoiceField';
import { z } from 'zod';
import type { AgencySettings } from '../../api/agency';
import type { components } from '../../api/schema.gen';
import { resolveLocal, toLocalInput } from '../../time/zonedTime';
import { toWallInput, wallClockParts } from '../../time/wallClock';
import {
  snapshotFields,
  snapshotLabels,
  snapshotRules,
  snapshotServerFields,
  snapshotShape,
  snapshotValues,
  toSnapshotRequest,
  type SnapshotField,
} from '../arrests/arrestForm';
import type { Citation } from './api';
import { noLinkChanges, type CitationLinkChanges } from './citationLinks';

export type UpdateCitationRequest = components['schemas']['UpdateCitationRequest'];
export type CreateCitationRequest = components['schemas']['CreateCitationRequest'];

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'> | undefined;

/** AmbiguousTimeChoice: 1 the first of the two times (daylight), 0 the second (standard). */
export const AmbiguousChoice = { daylight: 1, standard: 0 } as const;

export const issueDateChoices = [
  { id: 'earlier', label: 'The first one (daylight time)' },
  { id: 'later', label: 'The second one (standard time)' },
];

/** SaveCitationPageCommandValidator.CitationNumMaxLength and the description's MaximumLength(500). */
export const citationNumMaxLength = 50;
export const descriptionMaxLength = 500;
/** CitationCorrectionRules.MaxReasonLength, as the server checks it: trimmed (CitationCorrectionReasonRule). */
export const correctionReasonMaxLength = 500;
/** CitationCorrectionReasonRule.RequiredMessage. */
export const correctionReasonRequiredMessage = 'Say why you are correcting this issued citation.';

/**
 * The widths of the parts a save sends beside the citation (CitationOfficerProfileInputValidator,
 * CitationVehicleInputValidator, CitationOffenseDetailsInputValidator, CitationTexasDetailsInputValidator; the
 * Citation*Configuration columns).
 */
export const partWidths = {
  oName: 250,
  oTitle: 100,
  oBadge: 50,
  oUnit: 50,
  vPlateNumber: 20,
  vMake: 50,
  vStyle: 50,
  vColor: 50,
  fSection: 50,
  fPrimary: 250,
  fOther: 1000,
  fOccurredAt: 250,
  fComplainantSig: 150,
  fDefendantSig: 150,
  fBondNotes: 500,
  fReceipt: 50,
  tDocket: 50,
  tPage: 25,
} as const;

/** The officer or complainant (CitationOfficerProfileInput), prefixed `o`. */
export const officerFields = [
  'oName',
  'oTitle',
  'oBadge',
  'oUnit',
  'oSourceNameId',
  'oSourceNameRecordNumber',
] as const;
/** The vehicle (CitationVehicleInput), prefixed `v`. */
export const vehicleFields = [
  'vPlateNumber',
  'vPlateStateId',
  'vPlateYear',
  'vModelYear',
  'vMake',
  'vStyle',
  'vColor',
  'vCommercial',
  'vHazmat',
] as const;
/** The offense, the court appearance and the acknowledgement (CitationOffenseDetailsInput, one part), prefixed `f`. */
export const offenseFields = [
  'fSourceTypeId',
  'fSection',
  'fGroupId',
  'fPrimary',
  'fSpeed',
  'fZone',
  'fSpeedBandId',
  'fOther',
  'fOccurredAt',
  'fAppearance',
  'fAppearanceLocationId',
  'fEarlierHearing',
  'fAffidavitDate',
  'fComplainantSig',
  'fDefendantSig',
  'fReceipt',
  'fBondNotes',
] as const;
/** The state's own form fields (CitationTexasDetailsInput), prefixed `t`. */
export const stateFormFields = ['tDocket', 'tPage'] as const;

/** The officer, vehicle, offense and the state's form fields, as the form holds them (partValues). */
export const partShape = {
  // The officer or complainant; the name record they were taken from, if any (its id and record number, as strings).
  oName: z.string(),
  oTitle: z.string(),
  oBadge: z.string(),
  oUnit: z.string(),
  oSourceNameId: z.string(),
  oSourceNameRecordNumber: z.string(),
  // The vehicle: picklist id '' is none; the years as typed.
  vPlateNumber: z.string(),
  vPlateStateId: z.string(),
  vPlateYear: z.string(),
  vModelYear: z.string(),
  vMake: z.string(),
  vStyle: z.string(),
  vColor: z.string(),
  vCommercial: z.boolean(),
  vHazmat: z.boolean(),
  // The violation, the court appearance and the acknowledgement: one part on the server (CitationOffenseDetails).
  fSourceTypeId: z.string(),
  fSection: z.string(),
  fGroupId: z.string(),
  fPrimary: z.string(),
  fSpeed: z.string(),
  fZone: z.string(),
  fSpeedBandId: z.string(),
  fOther: z.string(),
  fOccurredAt: z.string(),
  // A time on the clock (datetime-local), never resolved to an instant: the server stores it as typed with a zone.
  fAppearance: z.string(),
  fAppearanceLocationId: z.string(),
  fEarlierHearing: z.boolean(),
  // A date (yyyy-mm-dd).
  fAffidavitDate: z.string(),
  fComplainantSig: z.string(),
  fDefendantSig: z.string(),
  fReceipt: z.string(),
  fBondNotes: z.string(),
  // The state's own form fields.
  tDocket: z.string(),
  tPage: z.string(),
  // The violation flags ticked by hand (Source Manual), as keys sorted and joined with commas, so a box ticked and
  // unticked again leaves the form clean. Those a charge brought are the server's and never in it.
  violationFlags: z.string(),
};

export type PartValues = z.infer<z.ZodObject<typeof partShape>>;

/** The officer's name: CitationOfficerProfileInputValidator's NotEmpty, once any officer field is filled. */
export const officerNameRequiredMessage = 'Enter the officer’s name: it is required once any officer field is filled.';

const max = (n: number, what: string) => z.string().max(n, `${what} must not exceed ${n} characters.`);

/** "Issue time cannot be in the future." (the create's and the save's validators), on the agency's clock. */
const futureMessage = 'Issue time cannot be in the future.';

interface TimeCheck {
  zone: string;
  modes: TimeModes;
  /** Now, as an instant; the tests pass their own. */
  now: number;
}

/**
 * The issue date's checks for a typed value: a date and time (datetime-local) or, with `dateOnly`, a date. The server
 * decides in the end; these say before it does what it would refuse.
 */
function checkIssueDate(
  value: string,
  choice: 'earlier' | 'later' | undefined,
  dateOnly: boolean,
  t: TimeCheck,
  add: (path: 'issueDate' | 'issueDateChoice', message: string) => void,
) {
  if (dateOnly) {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return add('issueDate', 'Enter the date of the offense.');
    // Only the date is stored (midnight), so only the date is compared with today's on the agency's clock.
    if (value > toLocalInput(t.now, t.zone).slice(0, 10)) add('issueDate', futureMessage);
    return;
  }
  if (!value) return add('issueDate', 'Enter the date and time of the offense.');
  const r = resolveLocal(value, t.zone);
  if (!r) return add('issueDate', 'Enter a date and time.');
  if (r.kind === 'nonexistent' && (t.modes?.nonexistentLocalTime ?? 'Reject') === 'Reject')
    return add(
      'issueDate',
      `That time does not exist in ${t.zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, t.zone).replace('T', ' ')}?`,
    );
  if (r.kind === 'ambiguous' && (t.modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' && !choice)
    return add('issueDateChoice', 'Choose which of the two times you mean.');
  // The instant the server would read: the chosen one of a repeated hour, else the earlier (a later one is never
  // earlier, so a time in the future is caught either way); a skipped time as the agency's setting shifts it.
  const instant =
    r.kind === 'exact'
      ? r.instant
      : r.kind === 'ambiguous'
        ? (choice === 'later' ? r.later : r.earlier).instant
        : r.shifted.instant;
  // A minute's grace: the field holds whole minutes, and "Now" filled in a moment ago must not count as future.
  if (instant > t.now + 60_000) add('issueDate', futureMessage);
}

/* ---------------------------------------------------------------------------------------------------------------- */
/* The record: the citation's own details under the lock (PR 3a).                                                    */
/* ---------------------------------------------------------------------------------------------------------------- */

export interface EditContext extends TimeCheck {
  /**
   * Whether a save needs a court: the agency requires one (GET /picklists/Court/setting) and the citation is issued. A
   * pending one is saved without it, and the field warns (courtDraftWarning).
   */
  courtRequired: boolean;
  /** The citation as loaded: its time of day is unknown (the field starts empty). */
  timeUnknown: boolean;
  /** Issued: its number cannot be cleared ("An issued citation keeps its citation number."), and a save is a correction. */
  isIssued: boolean;
  /**
   * The agency requires a reason for a correction (`citationCorrectionReasonRequired`, the CitationCorrectionReason
   * setting): the save of an issued citation is refused without one (CitationCorrectionReasonRule).
   */
  reasonRequired: boolean;
  /**
   * The time and choice as loaded (citationValues). Left as they are, they go back unchanged and the server keeps the
   * citation's own time and zone, so they are not checked again (as the server does not: EntryTimeValidation).
   */
  loaded?: { issueDate: string; issueDateChoice: 'earlier' | 'later' | undefined };
  /**
   * The defendant snapshot's values as loaded (citationValues). While they are unchanged the snapshot is not sent, so
   * its rules (NameSnapshotInputValidator's) do not run: a stored value this save would not send must not stop it.
   */
  loadedSnapshot?: Record<SnapshotField, string>;
}

/**
 * What the court field says while the agency requires a court and a pending citation has none: it can be saved, and
 * issuing will ask for it (usability item 7, "warn, don't block, on drafts").
 */
export const courtDraftWarning =
  'Your agency needs a court before the citation is issued. You can save without one for now.';

export const citationFormSchema = (ctx: EditContext) =>
  z
    .object({
      citationNum: max(citationNumMaxLength, 'Citation number'),
      description: max(descriptionMaxLength, 'Description'),
      issueDate: z.string(),
      issueDateChoice: z.enum(['earlier', 'later']).optional(),
      // Picklist and location ids; '' is "none".
      courtId: z.string(),
      locationId: z.string(),
      // Why an issued citation is corrected; never read back (each correction is its own entry in the history).
      correctionReason: z.string(),
      /** From a motor vehicle stop (1.17, A5): 'yes', 'no' or '' while not answered. */
      fromMotorVehicleStop: z.string(),
      // The defendant as recorded on the citation (the snapshot, prefixed `s`, as the arrest's): never the name record.
      ...snapshotShape,
      ...partShape,
    })
    .superRefine((v, issues) => {
      const add = (
        path: 'citationNum' | 'issueDate' | 'issueDateChoice' | 'courtId' | 'correctionReason',
        message: string,
      ) => issues.addIssue({ code: 'custom', path: [path], message });
      if (ctx.isIssued && !v.citationNum.trim()) add('citationNum', 'An issued citation keeps its citation number.');
      if (ctx.isIssued) {
        const reason = v.correctionReason.trim();
        if (ctx.reasonRequired && !reason) add('correctionReason', correctionReasonRequiredMessage);
        if (reason.length > correctionReasonMaxLength)
          add('correctionReason', `The reason can't be longer than ${correctionReasonMaxLength} characters.`);
      }
      if (ctx.courtRequired && !v.courtId) add('courtId', 'Court is required.');
      partRules(v, (path, message) => issues.addIssue({ code: 'custom', path: [path], message }));
      // The snapshot's rules, when it is going to be sent (an edited field): the save's NameSnapshotInputValidator.
      // The date of death is not on this screen (DefendantSection.tsx), so a date of birth typed after the stored one
      // is refused on the date of birth, the field the user can change here.
      if (ctx.loadedSnapshot === undefined || snapshotFields.some((f) => v[f] !== ctx.loadedSnapshot?.[f]))
        snapshotRules(v, {
          ...issues,
          addIssue: (issue) =>
            issues.addIssue(
              typeof issue === 'object' && issue.path?.[0] === 'sDeceasedDate'
                ? { ...issue, path: ['sDateOfBirth'] }
                : issue,
            ),
        });
      const untouched =
        ctx.loaded !== undefined &&
        v.issueDate === ctx.loaded.issueDate &&
        v.issueDateChoice === ctx.loaded.issueDateChoice;
      if (untouched) return;
      // A citation whose time is unknown starts with the field empty: left empty it is not changed; a new value is a
      // date and time, because a time typed in a save is recorded as known.
      if (!v.issueDate && ctx.timeUnknown) return;
      checkIssueDate(v.issueDate, v.issueDateChoice, false, ctx, add);
    });

export type CitationFormValues = z.infer<ReturnType<typeof citationFormSchema>>;

export const citationLabels: Record<keyof CitationFormValues, string> = {
  citationNum: 'Citation number',
  description: 'Description',
  issueDate: 'Issue date and time',
  issueDateChoice: 'Which time',
  courtId: 'Court',
  locationId: 'Location',
  correctionReason: 'Reason for the correction',
  fromMotorVehicleStop: 'From a motor vehicle stop',
  ...snapshotLabels,
  oName: 'Officer name',
  oTitle: 'Title',
  oBadge: 'Badge or ID',
  oUnit: 'Unit',
  oSourceNameId: 'Officer’s name record',
  oSourceNameRecordNumber: 'Officer’s name record',
  vPlateNumber: 'Plate number',
  vPlateStateId: 'Plate state',
  vPlateYear: 'Plate year',
  vModelYear: 'Model year',
  vMake: 'Make',
  vStyle: 'Style',
  vColor: 'Color',
  vCommercial: 'Commercial vehicle',
  vHazmat: 'Hazardous material',
  fSourceTypeId: 'Violation source',
  fSection: 'Section',
  fGroupId: 'Violation group',
  fPrimary: 'Primary violation',
  fSpeed: 'Speed (mph)',
  fZone: 'Zone (mph)',
  fSpeedBandId: 'Speed band',
  fOther: 'Other violations',
  fOccurredAt: 'Occurred at',
  fAppearance: 'Court appearance date and time',
  fAppearanceLocationId: 'Appearance location',
  fEarlierHearing: 'Defendant demanded an earlier hearing',
  fAffidavitDate: 'Affidavit signed',
  fComplainantSig: 'Complainant signature',
  fDefendantSig: 'Defendant signature',
  fReceipt: 'Receipt number',
  fBondNotes: 'Accepted bond notes',
  tDocket: 'Docket number',
  tPage: 'Page number',
  violationFlags: 'Violation flags',
};

/** The validators' property names, lower-cased last segment → the form's fields. */
export const citationServerFields: Record<string, keyof CitationFormValues> = {
  citationnum: 'citationNum',
  description: 'description',
  issuedate: 'issueDate',
  issuedatechoice: 'issueDateChoice',
  courtid: 'courtId',
  locationid: 'locationId',
  correctionreason: 'correctionReason',
  frommotorvehiclestop: 'fromMotorVehicleStop',
  // The snapshot's (AtTimeOfName.FirstName → firstname). Its two addresses share `address`, so their errors go to the
  // summary, which quotes the message.
  ...snapshotServerFields,
  // The date of death is not on this screen: its rule (after the date of birth) is shown on the date of birth.
  deceaseddate: 'sDateOfBirth',
  // OfficerProfile.*
  officername: 'oName',
  title: 'oTitle',
  badgeoridentifier: 'oBadge',
  unitnumber: 'oUnit',
  sourcenameid: 'oSourceNameId',
  sourcenamerecordnumber: 'oSourceNameId',
  // Vehicle.*
  platenumber: 'vPlateNumber',
  platestateid: 'vPlateStateId',
  plateyear: 'vPlateYear',
  modelyear: 'vModelYear',
  make: 'vMake',
  style: 'vStyle',
  color: 'vColor',
  iscommercial: 'vCommercial',
  carrieshazardousmaterial: 'vHazmat',
  // OffenseDetails.*
  violationsourcetypeid: 'fSourceTypeId',
  violationsection: 'fSection',
  violationgroupid: 'fGroupId',
  primaryviolationdescription: 'fPrimary',
  speedmph: 'fSpeed',
  zonemph: 'fZone',
  speedbandid: 'fSpeedBandId',
  narrativeotherviolations: 'fOther',
  occurredattext: 'fOccurredAt',
  courtappearancedatetime: 'fAppearance',
  courtappearancelocationid: 'fAppearanceLocationId',
  defendantdemandedearlierhearing: 'fEarlierHearing',
  affidavitsigneddate: 'fAffidavitDate',
  complainantsignaturetext: 'fComplainantSig',
  defendantsignaturetext: 'fDefendantSig',
  receiptnumber: 'fReceipt',
  acceptedbondnotes: 'fBondNotes',
  // TexasDetails.*
  docketnumber: 'tDocket',
  pagenumber: 'tPage',
  violationflags: 'violationFlags',
};

/** The form's values for a stored citation. */
export function citationValues(c: Citation, zone: string): CitationFormValues {
  return {
    citationNum: c.citationNum ?? '',
    description: c.description ?? '',
    // A date-only citation starts empty, so a date is never saved with a midnight nobody entered.
    issueDate: c.issuedAtTimeUnknown ? '' : toWallInput(c.issueDate),
    issueDateChoice: storedChoice(c, zone),
    courtId: c.courtId ?? '',
    locationId: c.locationId ?? '',
    // Each correction gives its own reason: a read never fills it.
    correctionReason: '',
    fromMotorVehicleStop: yesNoText(c.fromMotorVehicleStop),
    // The SSN is only ever the mask the API returned.
    ...snapshotValues(c.atTimeOfName),
    ...partValues(c),
  };
}

const str = (v: string | number | null | undefined) => (v === null || v === undefined ? '' : String(v));

/** The officer, vehicle, offense, the state's form fields and the hand-ticked flags as the form holds them. */
function partValues(c: Citation): PartValues {
  const o = c.officerProfile;
  const v = c.vehicle;
  const f = c.offenseDetails;
  const t = c.texasDetails;
  return {
    oName: o?.officerName ?? '',
    oTitle: o?.title ?? '',
    oBadge: o?.badgeOrIdentifier ?? '',
    oUnit: o?.unitNumber ?? '',
    oSourceNameId: o?.sourceNameId ?? '',
    oSourceNameRecordNumber: str(o?.sourceNameRecordNumber),
    vPlateNumber: v?.plateNumber ?? '',
    vPlateStateId: v?.plateStateId ?? '',
    vPlateYear: str(v?.plateYear),
    vModelYear: str(v?.modelYear),
    vMake: v?.make ?? '',
    vStyle: v?.style ?? '',
    vColor: v?.color ?? '',
    vCommercial: v?.isCommercial ?? false,
    vHazmat: v?.carriesHazardousMaterial ?? false,
    fSourceTypeId: f?.violationSourceTypeId ?? '',
    fSection: f?.violationSection ?? '',
    fGroupId: f?.violationGroupId ?? '',
    fPrimary: f?.primaryViolationDescription ?? '',
    fSpeed: str(f?.speedMph),
    fZone: str(f?.zoneMph),
    fSpeedBandId: f?.speedBandId ?? '',
    fOther: f?.narrativeOtherViolations ?? '',
    fOccurredAt: f?.occurredAtText ?? '',
    fAppearance: toWallInput(f?.courtAppearanceDateTime),
    fAppearanceLocationId: f?.courtAppearanceLocationId ?? '',
    fEarlierHearing: f?.defendantDemandedEarlierHearing ?? false,
    fAffidavitDate: wallClockParts(f?.affidavitSignedDate)?.date ?? '',
    fComplainantSig: f?.complainantSignatureText ?? '',
    fDefendantSig: f?.defendantSignatureText ?? '',
    fReceipt: f?.receiptNumber ?? '',
    fBondNotes: f?.acceptedBondNotes ?? '',
    tDocket: t?.docketNumber ?? '',
    tPage: t?.pageNumber ?? '',
    violationFlags: manualFlags(c).join(','),
  };
}

/** The flags ticked by hand, sorted: the form's value (a charge's flags are the server's, never edited here). */
export const manualFlags = (c: Pick<Citation, 'violationFlags'>) =>
  (c.violationFlags ?? [])
    .filter((f) => f.source !== 'Charge')
    .map((f) => f.key)
    .sort();

/** A whole number of at most `digits` digits, or blank. */
const whole = (value: string, digits: number) =>
  value.trim() === '' || new RegExp(`^\\d{1,${digits}}$`).test(value.trim());

/**
 * The parts' rules a typed value can be checked against: the widths of their columns, the officer's name once any of
 * the officer's fields is filled, speeds of 0 or more (whole numbers: the columns are integers), and the formats of the
 * years, dates and the appearance time. Every part is sent with every save, so these hold for its stored values too, as
 * the server's do.
 */
function partRules(v: PartValues, add: (path: keyof PartValues, message: string) => void) {
  for (const [field, width] of Object.entries(partWidths) as [keyof typeof partWidths, number][])
    if (v[field].length > width) add(field, `Must be ${width} characters or fewer.`);
  // The name record alone is not an officer (toPartRequests drops it with the rest), and it is hidden without name.read.
  const officerFilled = (['oTitle', 'oBadge', 'oUnit'] as const).some((f) => v[f].trim() !== '');
  if (officerFilled && !v.oName.trim()) add('oName', officerNameRequiredMessage);
  // GreaterThanOrEqualTo(0) on SpeedMph and ZoneMph; nine digits keep within the int column.
  if (!whole(v.fSpeed, 9)) add('fSpeed', 'Enter the speed as a whole number, 0 or more.');
  if (!whole(v.fZone, 9)) add('fZone', 'Enter the zone’s limit as a whole number, 0 or more.');
  // The years are integer columns with no rule on the server: whole numbers that fit the column, as the speeds.
  if (!whole(v.vPlateYear, 9)) add('vPlateYear', 'Enter the year as a number, such as 2026.');
  if (!whole(v.vModelYear, 9)) add('vModelYear', 'Enter the year as a number, such as 2019.');
  if (v.fAffidavitDate && !/^\d{4}-\d{2}-\d{2}$/.test(v.fAffidavitDate)) add('fAffidavitDate', 'Enter a date.');
  if (v.fAppearance && !wallClockParts(v.fAppearance)?.time) add('fAppearance', 'Enter a date and time.');
}

/** The snapshot's values as loaded, which decide whether it is sent (EditContext.loadedSnapshot). */
export const loadedSnapshotOf = (v: CitationFormValues) =>
  Object.fromEntries(snapshotFields.map((f) => [f, v[f]])) as Record<SnapshotField, string>;

/** Whether any of the snapshot's fields is changed. */
export const snapshotChanged = (changed: (field: SnapshotField) => boolean) => snapshotFields.some((f) => changed(f));

/** The defendant's change staged on the record (CitationEditing.tsx), sent with the save. */
export interface DefendantChange {
  /** Another name chosen as the defendant: the server links it and copies its details into the snapshot. */
  stagedId?: string | undefined;
  /** "Copy from the name record": the server copies the linked name's details into the snapshot afresh. */
  refresh?: boolean | undefined;
  /**
   * "Remove the defendant": no name record is linked any more. The details recorded stay, as the person was when cited
   * (the server only stops them naming the record they came from), so no snapshot is sent with it.
   */
  remove?: boolean | undefined;
}

/**
 * Whether the save must not be sent because the snapshot would land on another person: its fields were edited (or a
 * copy from the name record asked for) for the defendant the user started from, and the newest read names another.
 */
export function defendantMoved(
  latest: Citation,
  startedDefendantId: string | null | undefined,
  changed: (field: SnapshotField) => boolean,
  defendant: DefendantChange | undefined,
): boolean {
  if (defendant?.stagedId) return false;
  // A removal is of the defendant the user saw: one changed meanwhile is not removed unseen.
  const touched = snapshotChanged(changed) || Boolean(defendant?.refresh) || Boolean(defendant?.remove);
  return touched && (latest.defendantNameId ?? null) !== (startedDefendantId ?? null);
}

/**
 * Which of a repeated hour's two times a stored citation is, from its zone label, so it keeps it when opened and saved.
 * Undefined when the time is not in a repeated hour of the agency's zone, or the label cannot tell.
 */
function storedChoice(c: Citation, zone: string): CitationFormValues['issueDateChoice'] {
  if (c.issuedAtTimeUnknown) return undefined;
  const r = resolveLocal(toWallInput(c.issueDate), zone);
  if (r?.kind !== 'ambiguous' || !c.issuedAtZone) return undefined;
  const label = (instant: number) =>
    new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'short' })
      .formatToParts(instant)
      .find((p) => p.type === 'timeZoneName')?.value;
  if (label(r.earlier.instant) === c.issuedAtZone) return 'earlier';
  if (label(r.later.instant) === c.issuedAtZone) return 'later';
  return undefined;
}

/**
 * The date part of a read's date-time. A value that cannot be parsed goes back as read, so the server refuses it (400)
 * rather than the save clearing a date nobody changed.
 */
const calendar = (value: string | null | undefined) => wallClockParts(value)?.date || value || null;

/**
 * The PUT body. A save replaces every part it carries, and a part left out (null) is cleared: the officer, vehicle,
 * offense and court appearance, and the state's form fields would be deleted (CitationSupplementalDataWriter). So every
 * one of them goes back exactly as `latest` (the newest read) has it, and so does every own field the user did not
 * change, so a change another user made while this user's lock had lapsed is kept, not reverted.
 *
 * - The defendant: as read, unless another is staged, when the server links it and copies its details (no snapshot is
 *   sent, so an SSN mask never goes with a new defendant), or its removal, when none goes and no snapshot either (the
 *   details recorded stay). "Copy from the name record" sends `refreshAtTimeOfName` and
 *   no snapshot. Otherwise the snapshot is sent only when one of its fields is edited, every field then, the untouched
 *   ones as `latest` has them and the SSN as the read's mask (kept: the API turns it back into the stored number for
 *   the same defendant) or as typed; left out (null), the server keeps it (SaveCitationPageHandler).
 * - The officer, vehicle, offense (with the court appearance and acknowledgement) and the state's form fields: each
 *   part untouched goes back exactly as read; a part with a changed field goes back with that field as typed and every
 *   other as the newest read has it, and as null (deleted) only when every field of it is blank (toPartRequests).
 * - The violation flags ticked by hand, when changed; otherwise null, which keeps them. A charge's flags are the
 *   server's: it neither adds nor removes them for this list (CitationSupplementalDataWriter.ApplyViolationFlagsAsync).
 * - The time: untouched, exactly as read, with no choice and the time-unknown flag left as it is, so the citation keeps
 *   its time and zone. Changed, the wall time in the agency's zone with `entryTimeZoneId` and, in a repeated hour, the
 *   choice, and the time known.
 * - The incident and charge changes staged, as reconciled with the newest read of the links (citationLinks.ts); none
 *   when nothing is staged. A citation has no primary incident.
 * - The correction's reason, trimmed, only for a citation the newest read says is issued (the server ignores it on one
 *   not yet issued).
 */
export function toUpdateCitationRequest(
  values: CitationFormValues,
  latest: Citation,
  changed: (field: keyof CitationFormValues) => boolean,
  ctx: Pick<EditContext, 'zone' | 'modes'> & { earlierHearingWaives?: boolean | undefined },
  /** The version the edit began from (useEditBaseVersion): the server refuses a save over a newer one. */
  expectedVersion: string | null,
  /** The defendant's staged change; left out, the defendant goes back as read. */
  defendant?: DefendantChange,
  /** The staged link changes, reconciled (reconcileCitationLinks); left out, none. */
  links: CitationLinkChanges = noLinkChanges,
): UpdateCitationRequest {
  const defendantNameId = defendant?.remove ? null : (defendant?.stagedId ?? latest.defendantNameId ?? null);
  const newDefendant = defendantNameId !== (latest.defendantNameId ?? null);
  // Asked only of a defendant there is (the server refuses a copy without one).
  const refresh = !newDefendant && Boolean(defendant?.refresh) && defendantNameId !== null;
  const snapshotEdited = !newDefendant && !refresh && snapshotChanged(changed);
  // A changed choice alone re-sends the time on screen only while it is still the newest read's: answered for a time
  // another user has since replaced, it would put the old time back.
  const timeChanged =
    (changed('issueDate') && values.issueDate !== '') ||
    (changed('issueDateChoice') && !latest.issuedAtTimeUnknown && toWallInput(latest.issueDate) === values.issueDate);
  let issueDate = latest.issueDate;
  let issueDateChoice: number | null = null;
  if (timeChanged && values.issueDate) {
    issueDate = `${values.issueDate}:00`;
    const r = resolveLocal(values.issueDate, ctx.zone);
    // Sent only when the agency asks; otherwise its current setting applies on the server (an explicit choice wins).
    if (r?.kind === 'ambiguous' && (ctx.modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' && values.issueDateChoice)
      issueDateChoice = values.issueDateChoice === 'later' ? AmbiguousChoice.standard : AmbiguousChoice.daylight;
  }
  const text = (key: 'citationNum' | 'description', stored: string | null | undefined) =>
    changed(key) ? (values[key].trim() ? values[key] : null) : (stored ?? null);
  const id = (key: 'courtId' | 'locationId', stored: string | null | undefined) =>
    changed(key) ? values[key] || null : (stored ?? null);

  const parts = toPartRequests(values, latest, changed, ctx.earlierHearingWaives ?? true);
  return {
    issueDate,
    issueDateChoice,
    issueTimeUnknown: timeChanged ? false : null,
    entryTimeZoneId: ctx.zone,
    expectedVersion,
    citationNum: text('citationNum', latest.citationNum),
    description: text('description', latest.description),
    courtId: id('courtId', latest.courtId),
    locationId: id('locationId', latest.locationId),
    defendantNameId,
    atTimeOfName: snapshotEdited ? toSnapshotRequest(values, latest.atTimeOfName ?? undefined, changed) : null,
    refreshAtTimeOfName: refresh,
    ...parts,
    incidentIdsToAdd: links.incidentIdsToAdd,
    incidentIdsToRemove: links.incidentIdsToRemove,
    chargeIdsToAdd: links.chargeIdsToAdd,
    chargeIdsToRemove: links.chargeIdsToRemove,
    correctionReason: latest.isIssued && values.correctionReason.trim() ? values.correctionReason.trim() : null,
    // Null keeps the citation's answer.
    fromMotorVehicleStop: changed('fromMotorVehicleStop') ? yesNoValue(values.fromMotorVehicleStop) : null,
  } satisfies Required<UpdateCitationRequest>;
}

type Changed = (field: keyof CitationFormValues) => boolean;
type PartRequests = Pick<
  Required<UpdateCitationRequest>,
  'officerProfile' | 'vehicle' | 'offenseDetails' | 'texasDetails' | 'violationFlags'
>;

/**
 * A typed text, trimmed, and null when blank, as the classic page sends it (NullIfWhiteSpace): the server stores what
 * it is sent, so a stray space would stay on the printed citation and spoil a later search for the plate or badge.
 */
const textOrNull = (value: string) => value.trim() || null;
const numberOrNull = (value: string) => (value.trim() ? Number(value.trim()) : null);

/**
 * The parts a save sends beside the citation. The server replaces each part it is sent and deletes one sent as null
 * (CitationSupplementalDataWriter), so:
 * - a part none of whose fields changed goes back exactly as the newest read has it, a date-time to the second (an
 *   unchanged court appearance is not "entered", so it keeps its own zone: SaveCitationPageHandler);
 * - a part with a changed field is built from the newest read with each changed field as typed, so another user's
 *   change to a field this user did not touch is kept;
 * - such a part is null only when every one of its fields is then blank (as the classic page: HasVehicleData and the
 *   others), so clearing one field never deletes the rest.
 */
export function toPartRequests(
  values: CitationFormValues,
  latest: Citation,
  changed: Changed,
  /**
   * The state's law lets a demand for an earlier hearing lift the minimum days
   * (`citationMinimumWaivedOnEarlierHearingDemand`). Elsewhere the server keeps none, so a changed offense part sends
   * none, and a stored one (from before the agency's state changed) does not keep an otherwise blank part alive.
   */
  earlierHearingWaives = true,
): PartRequests {
  const any = (fields: readonly (keyof CitationFormValues)[]) => fields.some(changed);
  const o = latest.officerProfile;
  const v = latest.vehicle;
  const f = latest.offenseDetails;
  const t = latest.texasDetails;
  const text = (field: keyof PartValues & keyof CitationFormValues, stored: string | null | undefined) =>
    changed(field) ? textOrNull(values[field] as string) : (stored ?? null);
  const id = (field: keyof PartValues & keyof CitationFormValues, stored: string | null | undefined) =>
    changed(field) ? (values[field] as string) || null : (stored ?? null);
  const num = (field: keyof PartValues & keyof CitationFormValues, stored: number | null | undefined) =>
    changed(field) ? numberOrNull(values[field] as string) : (stored ?? null);
  const flag = (field: 'vCommercial' | 'vHazmat' | 'fEarlierHearing', stored: boolean | null | undefined) =>
    changed(field) ? values[field] : (stored ?? false);
  const blank = (part: Record<string, unknown>) =>
    Object.values(part).every((x) => x === null || x === false || x === '');

  let officerProfile: PartRequests['officerProfile'] = o
    ? {
        sourceNameId: o.sourceNameId ?? null,
        sourceNameRecordNumber: o.sourceNameRecordNumber ?? null,
        officerName: o.officerName,
        title: o.title ?? null,
        badgeOrIdentifier: o.badgeOrIdentifier ?? null,
        unitNumber: o.unitNumber ?? null,
      }
    : null;
  if (any(officerFields)) {
    // The name record and its number go together: both as chosen, or both as read.
    const source = changed('oSourceNameId') || changed('oSourceNameRecordNumber');
    const part = {
      sourceNameId: source ? values.oSourceNameId || null : (o?.sourceNameId ?? null),
      sourceNameRecordNumber: source
        ? numberOrNull(values.oSourceNameRecordNumber)
        : (o?.sourceNameRecordNumber ?? null),
      officerName: changed('oName') ? values.oName.trim() : (o?.officerName ?? ''),
      title: text('oTitle', o?.title),
      badgeOrIdentifier: text('oBadge', o?.badgeOrIdentifier),
      unitNumber: text('oUnit', o?.unitNumber),
    } satisfies Required<NonNullable<UpdateCitationRequest['officerProfile']>>;
    // No officer is left when every text is blank: a name record alone is not one (the server needs the name), and a
    // role without name.read, which cannot see it, could not otherwise remove the officer.
    officerProfile = blank({
      officerName: part.officerName,
      title: part.title,
      badgeOrIdentifier: part.badgeOrIdentifier,
      unitNumber: part.unitNumber,
    })
      ? null
      : part;
  }

  let vehicle: PartRequests['vehicle'] = v
    ? {
        plateNumber: v.plateNumber ?? null,
        plateStateId: v.plateStateId ?? null,
        plateYear: v.plateYear ?? null,
        modelYear: v.modelYear ?? null,
        make: v.make ?? null,
        style: v.style ?? null,
        color: v.color ?? null,
        isCommercial: v.isCommercial ?? false,
        carriesHazardousMaterial: v.carriesHazardousMaterial ?? false,
      }
    : null;
  if (any(vehicleFields)) {
    const part = {
      plateNumber: text('vPlateNumber', v?.plateNumber),
      plateStateId: id('vPlateStateId', v?.plateStateId),
      plateYear: num('vPlateYear', v?.plateYear),
      modelYear: num('vModelYear', v?.modelYear),
      make: text('vMake', v?.make),
      style: text('vStyle', v?.style),
      color: text('vColor', v?.color),
      isCommercial: flag('vCommercial', v?.isCommercial),
      carriesHazardousMaterial: flag('vHazmat', v?.carriesHazardousMaterial),
    } satisfies Required<NonNullable<UpdateCitationRequest['vehicle']>>;
    vehicle = blank(part) ? null : part;
  }

  let offenseDetails: PartRequests['offenseDetails'] = f
    ? {
        violationSourceTypeId: f.violationSourceTypeId ?? null,
        violationSection: f.violationSection ?? null,
        violationGroupId: f.violationGroupId ?? null,
        primaryViolationDescription: f.primaryViolationDescription ?? null,
        speedMph: f.speedMph ?? null,
        zoneMph: f.zoneMph ?? null,
        speedBandId: f.speedBandId ?? null,
        narrativeOtherViolations: f.narrativeOtherViolations ?? null,
        occurredAtText: f.occurredAtText ?? null,
        // Exactly as read: an unchanged appearance is not "entered", so it keeps its own zone (SaveCitationPageHandler).
        courtAppearanceDateTime: f.courtAppearanceDateTime ?? null,
        courtAppearanceLocationId: f.courtAppearanceLocationId ?? null,
        defendantDemandedEarlierHearing: f.defendantDemandedEarlierHearing ?? false,
        // The read gives a date-time; the save takes a date.
        affidavitSignedDate: calendar(f.affidavitSignedDate),
        complainantSignatureText: f.complainantSignatureText ?? null,
        defendantSignatureText: f.defendantSignatureText ?? null,
        receiptNumber: f.receiptNumber ?? null,
        acceptedBondNotes: f.acceptedBondNotes ?? null,
      }
    : null;
  if (any(offenseFields)) {
    const part = {
      violationSourceTypeId: id('fSourceTypeId', f?.violationSourceTypeId),
      violationSection: text('fSection', f?.violationSection),
      violationGroupId: id('fGroupId', f?.violationGroupId),
      primaryViolationDescription: text('fPrimary', f?.primaryViolationDescription),
      speedMph: num('fSpeed', f?.speedMph),
      zoneMph: num('fZone', f?.zoneMph),
      speedBandId: id('fSpeedBandId', f?.speedBandId),
      narrativeOtherViolations: text('fOther', f?.narrativeOtherViolations),
      occurredAtText: text('fOccurredAt', f?.occurredAtText),
      // A changed appearance is the time on the clock as typed, entered in the save's zone (the agency's); an
      // unchanged one exactly as read, so it keeps the zone it was entered in.
      courtAppearanceDateTime: changed('fAppearance')
        ? values.fAppearance
          ? `${values.fAppearance}:00`
          : null
        : (f?.courtAppearanceDateTime ?? null),
      courtAppearanceLocationId: id('fAppearanceLocationId', f?.courtAppearanceLocationId),
      defendantDemandedEarlierHearing:
        earlierHearingWaives && flag('fEarlierHearing', f?.defendantDemandedEarlierHearing),
      affidavitSignedDate: changed('fAffidavitDate') ? values.fAffidavitDate || null : calendar(f?.affidavitSignedDate),
      complainantSignatureText: text('fComplainantSig', f?.complainantSignatureText),
      defendantSignatureText: text('fDefendantSig', f?.defendantSignatureText),
      receiptNumber: text('fReceipt', f?.receiptNumber),
      acceptedBondNotes: text('fBondNotes', f?.acceptedBondNotes),
    } satisfies Required<NonNullable<UpdateCitationRequest['offenseDetails']>>;
    offenseDetails = blank(part) ? null : part;
  }

  let texasDetails: PartRequests['texasDetails'] = t
    ? { docketNumber: t.docketNumber ?? null, pageNumber: t.pageNumber ?? null }
    : null;
  if (any(stateFormFields)) {
    const part = {
      docketNumber: text('tDocket', t?.docketNumber),
      pageNumber: text('tPage', t?.pageNumber),
    } satisfies Required<NonNullable<UpdateCitationRequest['texasDetails']>>;
    texasDetails = blank(part) ? null : part;
  }

  return {
    officerProfile,
    vehicle,
    offenseDetails,
    texasDetails,
    // The whole list ticked by hand, once changed; null keeps the flags as they are.
    violationFlags: changed('violationFlags')
      ? (values.violationFlags.split(',').filter(Boolean) as NonNullable<UpdateCitationRequest['violationFlags']>)
      : null,
  };
}

/* ---------------------------------------------------------------------------------------------------------------- */
/* A new citation (PR 6): one POST, which since #382 takes the defendant, place, court and charges too.               */
/* ---------------------------------------------------------------------------------------------------------------- */

export const newCitationSchema = (ctx: TimeCheck & { defendantRequired?: boolean }) =>
  z
    .object({
      timeUnknown: z.boolean(),
      // A date and time (datetime-local), or only a date when the time is unknown.
      issueDate: z.string(),
      issueDateChoice: z.enum(['earlier', 'later']).optional(),
      citationNum: max(citationNumMaxLength, 'Citation number'),
      description: max(descriptionMaxLength, 'Description'),
      // The defendant's name record, chosen in the name search; optional, as on the classic page.
      defendantNameId: z.string(),
      courtId: z.string(),
      locationId: z.string(),
      /** From a motor vehicle stop (1.17, A5): 'yes', 'no' or '' while not answered. */
      fromMotorVehicleStop: z.string(),
    })
    .superRefine((v, issues) => {
      const add = (path: 'issueDate' | 'issueDateChoice' | 'defendantNameId', message: string) =>
        issues.addIssue({ code: 'custom', path: [path], message });
      // The court is not asked for, even where the agency requires one: a new citation is pending, saved without one,
      // and the screen warns; issuing refuses it without one (usability item 7, "warn, don't block, on drafts").
      // The create accepts none ("or leave it out"), but a citation with no defendant is blank on every list, so the form
      // asks for one where the role can search and create names (so one can always be had); other roles are left as the server allows.
      if (ctx.defendantRequired && !v.defendantNameId) add('defendantNameId', 'Choose the defendant.');
      checkIssueDate(v.issueDate, v.issueDateChoice, v.timeUnknown, ctx, add);
    });

export type NewCitationValues = z.infer<ReturnType<typeof newCitationSchema>>;

export const newCitationLabels: Record<keyof NewCitationValues, string> = {
  timeUnknown: 'Time unknown',
  issueDate: 'Issue date and time',
  issueDateChoice: 'Which time',
  citationNum: 'Citation number',
  description: 'Description',
  defendantNameId: 'Defendant',
  courtId: 'Court',
  locationId: 'Location',
  fromMotorVehicleStop: 'From a motor vehicle stop',
};

/** CreateCitationCommandValidator's names, lower-cased last segment. */
export const newCitationServerFields: Record<string, keyof NewCitationValues> = {
  issuedate: 'issueDate',
  issuedatechoice: 'issueDateChoice',
  issuetimeunknown: 'timeUnknown',
  citationnum: 'citationNum',
  description: 'description',
  defendantnameid: 'defendantNameId',
  courtid: 'courtId',
  locationid: 'locationId',
  frommotorvehiclestop: 'fromMotorVehicleStop',
};

/** The form's starting values: now, on the agency's clock. "Create and start another" keeps the court and place. */
export const newCitationDefaults = (
  zone: string,
  now = Date.now(),
  keep?: Pick<NewCitationValues, 'courtId' | 'locationId'>,
): NewCitationValues => ({
  timeUnknown: false,
  issueDate: toLocalInput(now, zone),
  issueDateChoice: undefined,
  citationNum: '',
  description: '',
  defendantNameId: '',
  courtId: keep?.courtId ?? '',
  locationId: keep?.locationId ?? '',
  fromMotorVehicleStop: '',
});

/** What is chosen beside the form: the incidents (by record number, as the create takes them) and the charges. */
export interface NewCitationPicks {
  incidents: { id: string; recordNumber: number; incidentNum: string }[];
  chargeIds: string[];
}

export function toCreateCitationRequest(
  v: NewCitationValues,
  picks: NewCitationPicks,
  zone: string,
  modes: TimeModes,
): CreateCitationRequest {
  let choice: number | null = null;
  if (!v.timeUnknown && v.issueDateChoice) {
    const r = resolveLocal(v.issueDate, zone);
    if (r?.kind === 'ambiguous' && (modes?.ambiguousLocalTime ?? 'Ask') === 'Ask')
      choice = v.issueDateChoice === 'later' ? AmbiguousChoice.standard : AmbiguousChoice.daylight;
  }
  return {
    // The time on the clock in the zone sent beside it; a date alone (midnight) when the time of day is unknown.
    issueDate: v.timeUnknown ? `${v.issueDate}T00:00:00` : `${v.issueDate}:00`,
    issueTimeUnknown: v.timeUnknown,
    issueDateChoice: choice,
    entryTimeZoneId: zone,
    // Blank: the agency's format assigns one.
    citationNum: v.citationNum.trim() || null,
    description: v.description.trim() ? v.description : null,
    defendantNameId: v.defendantNameId || null,
    courtId: v.courtId || null,
    locationId: v.locationId || null,
    incidentRecordNumbers: picks.incidents.map((i) => i.recordNumber),
    chargeIds: picks.chargeIds,
    fromMotorVehicleStop: yesNoValue(v.fromMotorVehicleStop),
  } satisfies Required<CreateCitationRequest>;
}

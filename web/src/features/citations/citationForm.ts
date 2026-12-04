// The citation's own details as a form, on the record (Modify, or "Correct issued citation…") and on the new-citation
// screen, and how their values become the API's bodies (Documents/specs/web-citations.md, "Record", "Times", "New
// citation"). The server stays the authority: each rule names the validator it mirrors, and only the rules a typed value
// can be checked against without the server are mirrored here.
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
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return add('issueDate', 'Enter the date of the offence.');
    // Only the date is stored (midnight), so only the date is compared with today's on the agency's clock.
    if (value > toLocalInput(t.now, t.zone).slice(0, 10)) add('issueDate', futureMessage);
    return;
  }
  if (!value) return add('issueDate', 'Enter the date and time of the offence.');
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
  /** Whether the agency requires a court (GET /picklists/Court/setting): the save refuses a citation without one. */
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
      // The defendant as recorded on the citation (the snapshot, prefixed `s`, as the arrest's): never the name record.
      ...snapshotShape,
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
  ...snapshotLabels,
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
  // The snapshot's (AtTimeOfName.FirstName → firstname). Its two addresses share `address`, so their errors go to the
  // summary, which quotes the message.
  ...snapshotServerFields,
  // The date of death is not on this screen: its rule (after the date of birth) is shown on the date of birth.
  deceaseddate: 'sDateOfBirth',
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
    // The SSN is only ever the mask the API returned.
    ...snapshotValues(c.atTimeOfName),
  };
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
  const touched = snapshotChanged(changed) || Boolean(defendant?.refresh);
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
 *   sent, so an SSN mask never goes with a new defendant). "Copy from the name record" sends `refreshAtTimeOfName` and
 *   no snapshot. Otherwise the snapshot is sent only when one of its fields is edited, every field then, the untouched
 *   ones as `latest` has them and the SSN as the read's mask (kept: the API turns it back into the stored number for
 *   the same defendant) or as typed; left out (null), the server keeps it (SaveCitationPageHandler).
 * - The violation flags as null, which keeps them: not edited on this screen yet (spec, PR 4).
 * - The time: untouched, exactly as read, with no choice and the time-unknown flag left as it is, so the citation keeps
 *   its time and zone. Changed, the wall time in the agency's zone with `entryTimeZoneId` and, in a repeated hour, the
 *   choice, and the time known.
 * - No incident or charge changes (spec, PR 5).
 * - The correction's reason, trimmed, only for a citation the newest read says is issued (the server ignores it on one
 *   not yet issued).
 */
export function toUpdateCitationRequest(
  values: CitationFormValues,
  latest: Citation,
  changed: (field: keyof CitationFormValues) => boolean,
  ctx: Pick<EditContext, 'zone' | 'modes'>,
  /** The version the edit began from (useEditBaseVersion): the server refuses a save over a newer one. */
  expectedVersion: string | null,
  /** The defendant's staged change; left out, the defendant goes back as read. */
  defendant?: DefendantChange,
): UpdateCitationRequest {
  const defendantNameId = defendant?.stagedId ?? latest.defendantNameId ?? null;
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

  const offense = latest.offenseDetails;
  const vehicle = latest.vehicle;
  const officer = latest.officerProfile;
  const state = latest.texasDetails;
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
    violationFlags: null,
    officerProfile: officer
      ? ({
          sourceNameId: officer.sourceNameId ?? null,
          sourceNameRecordNumber: officer.sourceNameRecordNumber ?? null,
          officerName: officer.officerName,
          title: officer.title ?? null,
          badgeOrIdentifier: officer.badgeOrIdentifier ?? null,
          unitNumber: officer.unitNumber ?? null,
        } satisfies Required<NonNullable<UpdateCitationRequest['officerProfile']>>)
      : null,
    vehicle: vehicle
      ? ({
          plateNumber: vehicle.plateNumber ?? null,
          plateStateId: vehicle.plateStateId ?? null,
          plateYear: vehicle.plateYear ?? null,
          modelYear: vehicle.modelYear ?? null,
          make: vehicle.make ?? null,
          style: vehicle.style ?? null,
          color: vehicle.color ?? null,
          isCommercial: vehicle.isCommercial ?? false,
          carriesHazardousMaterial: vehicle.carriesHazardousMaterial ?? false,
        } satisfies Required<NonNullable<UpdateCitationRequest['vehicle']>>)
      : null,
    offenseDetails: offense
      ? ({
          violationSourceTypeId: offense.violationSourceTypeId ?? null,
          violationSection: offense.violationSection ?? null,
          violationGroupId: offense.violationGroupId ?? null,
          primaryViolationDescription: offense.primaryViolationDescription ?? null,
          speedMph: offense.speedMph ?? null,
          zoneMph: offense.zoneMph ?? null,
          speedBandId: offense.speedBandId ?? null,
          narrativeOtherViolations: offense.narrativeOtherViolations ?? null,
          occurredAtText: offense.occurredAtText ?? null,
          // Exactly as read: an unchanged appearance is not "entered", so it keeps its own zone (SaveCitationPageHandler).
          courtAppearanceDateTime: offense.courtAppearanceDateTime ?? null,
          courtAppearanceLocationId: offense.courtAppearanceLocationId ?? null,
          defendantDemandedEarlierHearing: offense.defendantDemandedEarlierHearing ?? false,
          // The read gives a date-time; the save takes a date.
          affidavitSignedDate: calendar(offense.affidavitSignedDate),
          complainantSignatureText: offense.complainantSignatureText ?? null,
          defendantSignatureText: offense.defendantSignatureText ?? null,
          receiptNumber: offense.receiptNumber ?? null,
          acceptedBondNotes: offense.acceptedBondNotes ?? null,
        } satisfies Required<NonNullable<UpdateCitationRequest['offenseDetails']>>)
      : null,
    texasDetails: state
      ? ({
          docketNumber: state.docketNumber ?? null,
          pageNumber: state.pageNumber ?? null,
        } satisfies Required<NonNullable<UpdateCitationRequest['texasDetails']>>)
      : null,
    incidentIdsToAdd: [],
    incidentIdsToRemove: [],
    chargeIdsToAdd: [],
    chargeIdsToRemove: [],
    correctionReason: latest.isIssued && values.correctionReason.trim() ? values.correctionReason.trim() : null,
  } satisfies Required<UpdateCitationRequest>;
}

/* ---------------------------------------------------------------------------------------------------------------- */
/* A new citation (PR 6): one POST, which since #382 takes the defendant, place, court and charges too.               */
/* ---------------------------------------------------------------------------------------------------------------- */

export const newCitationSchema = (ctx: TimeCheck & { courtRequired: boolean; defendantRequired?: boolean }) =>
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
    })
    .superRefine((v, issues) => {
      const add = (path: 'issueDate' | 'issueDateChoice' | 'courtId' | 'defendantNameId', message: string) =>
        issues.addIssue({ code: 'custom', path: [path], message });
      // The create does not check the court; the first save after it would refuse a citation without one where the
      // agency requires it (SaveCitationPageCommandValidator), so the form asks for it now (spec, "New citation").
      if (ctx.courtRequired && !v.courtId) add('courtId', 'Court is required.');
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
  } satisfies Required<CreateCitationRequest>;
}

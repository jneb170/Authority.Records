// The entry and correction form of a warrant: its values, the rules that need no server (each names what it mirrors),
// and the request body, typed from the contract so a renamed field breaks the type check. The server is the authority:
// WarrantDetailsValidator and the domain refuse what this lets through, and their 400 lands on the fields
// (serverField). Descriptors stay on the name record (D9): nothing about the person is typed here but the name and
// date of birth as written on the warrant.
import { z } from 'zod';
import type { Warrant, WarrantDetails, WarrantOptions } from './api';
import type { BondKind, Extradition, Level, StateFileOwner } from './labels';

// Column widths and limits (Modules.Records.Domain/Entities/Warrant.cs).
export const Limits = {
  warrantNumber: 50,
  courtCaseNumber: 50,
  courtName: 100,
  ori: 9,
  judgeName: 100,
  subjectName: 150,
  offenseText: 200,
  originalCaseNumber: 50,
  maxCounts: 99,
  maxCharges: 20,
  maxCautions: 10,
  bondNote: 300,
  cautionNote: 300,
  extraditionLimits: 200,
  ownerAgencyName: 100,
  notEnteredReason: 200,
  paperLocation: 100,
  notes: 2000,
  maxBond: 99_999_999.99,
} as const;

/** CMC 01, "other": the caution note is required with it (D12). */
export const otherCautionValue = '01';

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const text = (max: number, label: string) => z.string().max(max, `${label} can be at most ${max} characters.`);
// WarrantDetailsValidator.BeAnOri: nine letters and digits.
const ori = (label: string) =>
  z
    .string()
    .trim()
    .refine((v) => v === '' || /^[A-Za-z0-9]{9}$/.test(v), `${label} is nine letters and digits.`);

const charge = z.object({
  /** A charge of the agency's catalog, or null for one written out. */
  chargeId: z.string().nullable(),
  /** What the picker showed for the catalog charge; never sent. */
  chargeLabel: z.string(),
  /** The catalog charge's level ("Felony", "Misdemeanor"…); never sent: the warrant's level defaults from it. */
  chargeLevel: z.string(),
  offenseText: text(Limits.offenseText, 'The offense'),
  counts: z
    .string()
    .refine(
      (v) => /^\d{1,2}$/.test(v.trim()) && Number(v) >= 1 && Number(v) <= Limits.maxCounts,
      `Counts are a whole number from 1 to ${Limits.maxCounts}.`,
    ),
  // "The NCIC offense code is four digits."
  ncicOffenseCode: z
    .string()
    .trim()
    .refine((v) => v === '' || /^\d{4}$/.test(v), 'The NCIC offense code is four digits.'),
  originalCaseNumber: text(Limits.originalCaseNumber, 'The original case number'),
});
export type ChargeValues = z.infer<typeof charge>;

export const warrantFormSchema = z
  .object({
    // "The warrant's type is required."
    typeId: z.string().min(1, "Choose the warrant's type."),
    warrantNumber: z
      .string()
      .trim()
      .min(1, 'The warrant number is required.')
      .max(Limits.warrantNumber, `The warrant number can be at most ${Limits.warrantNumber} characters.`),
    courtCaseNumber: text(Limits.courtCaseNumber, 'The court case number'),
    issuingCourtName: z
      .string()
      .trim()
      .min(1, 'The issuing court is required.')
      .max(Limits.courtName, `The issuing court can be at most ${Limits.courtName} characters.`),
    issuingCourtOri: ori("The court's ORI"),
    issuingState: z
      .string()
      .trim()
      .refine((v) => v === '' || /^[A-Za-z]{2}$/.test(v), 'The issuing state is its two-letter code.'),
    judgeName: text(Limits.judgeName, 'The judge'),
    issuedOn: z.string().regex(isoDate, 'The issue date is required.'),
    receivedOn: z.string().regex(isoDate, 'The date received is required.'),
    expiresOn: z.string().refine((v) => v === '' || isoDate.test(v), 'Enter a date.'),
    // "The wanted person is required." The picker fills it.
    subject: z
      .object({ nameId: z.string(), nameLabel: z.string() })
      .nullable()
      .refine((s) => s !== null, 'Choose the wanted person from the name index.'),
    subjectNameAsOnWarrant: z
      .string()
      .trim()
      .min(1, 'The name as written on the warrant is required.')
      .max(Limits.subjectName, `The name as written can be at most ${Limits.subjectName} characters.`),
    subjectDateOfBirthOnWarrant: z.string().refine((v) => v === '' || isoDate.test(v), 'Enter a date.'),
    // Required in the body ([JsonRequired]): never the enumeration's first value by default (D10).
    level: z.string().refine((v) => v === 'Felony' || v === 'Misdemeanor', 'Choose felony or misdemeanor.'),
    // "A warrant needs at least one charge." "A warrant has at most 20 charges."
    charges: z
      .array(charge)
      .min(1, 'A warrant needs at least one charge.')
      .max(Limits.maxCharges, `A warrant has at most ${Limits.maxCharges} charges.`),
    bondKind: z.enum(['NotStated', 'NoBond', 'Amount']),
    bondAmount: z.string(),
    bondTypeId: z.string(),
    bondNote: text(Limits.bondNote, 'The bond note'),
    cautionIds: z.array(z.string()).max(Limits.maxCautions, `A warrant has at most ${Limits.maxCautions} cautions.`),
    cautionNote: text(Limits.cautionNote, 'The caution note'),
    // Required in the body ([JsonRequired]) and at entry (D13).
    extradition: z.string().min(1, 'Choose the extradition limits.'),
    extraditionLimits: text(Limits.extraditionLimits, 'The extradition limits'),
    stateFileOwner: z.enum(['ThisAgency', 'OtherAgency', 'NotEntered']),
    ownerAgencyName: text(Limits.ownerAgencyName, "The entering agency's name"),
    ownerAgencyOri: ori("The entering agency's ORI"),
    notEnteredReason: text(Limits.notEnteredReason, 'The reason'),
    paperLocation: text(Limits.paperLocation, "The paper's location"),
    notes: text(Limits.notes, 'Notes'),
  })
  .superRefine((v, ctx) => {
    // "The date received cannot be before the issue date." (a day's grace for a court in another zone, D7)
    if (isoDate.test(v.issuedOn) && isoDate.test(v.receivedOn) && v.receivedOn < dayBefore(v.issuedOn))
      ctx.addIssue({
        code: 'custom',
        path: ['receivedOn'],
        message: 'The date received cannot be before the issue date.',
      });
    // "A stated expiry date must be after the issue date."
    if (v.expiresOn && isoDate.test(v.issuedOn) && v.expiresOn <= v.issuedOn)
      ctx.addIssue({
        code: 'custom',
        path: ['expiresOn'],
        message: 'A stated expiry date must be after the issue date.',
      });
    // "Each charge is either chosen from the charge list or written out, one of them."
    v.charges.forEach((c, i) => {
      if (!c.chargeId && !c.offenseText.trim())
        ctx.addIssue({ code: 'custom', path: ['charges', i, 'offenseText'], message: 'Write out the offense.' });
    });
    // The bond amount, only with an amount: "in dollars and cents", above 0, at most 99,999,999.99.
    if (v.bondKind === 'Amount') {
      const amount = v.bondAmount.trim().replace(/[$,]/g, '');
      if (!/^\d+(\.\d{1,2})?$/.test(amount) || Number(amount) <= 0 || Number(amount) > Limits.maxBond)
        ctx.addIssue({
          code: 'custom',
          path: ['bondAmount'],
          message: 'Enter the amount in dollars and cents, above 0 and at most 99,999,999.99.',
        });
    }
    // "Each caution may be given once."
    if (new Set(v.cautionIds).size !== v.cautionIds.length)
      ctx.addIssue({ code: 'custom', path: ['cautionIds'], message: 'Each caution may be given once.' });
    // "Name the agency that enters the warrant in the state file."
    if (v.stateFileOwner === 'OtherAgency' && !v.ownerAgencyName.trim())
      ctx.addIssue({
        code: 'custom',
        path: ['ownerAgencyName'],
        message: 'Name the agency that enters the warrant in the state file.',
      });
    // "Say why the warrant is not entered in the state file."
    if (v.stateFileOwner === 'NotEntered' && !v.notEnteredReason.trim())
      ctx.addIssue({
        code: 'custom',
        path: ['notEnteredReason'],
        message: 'Say why the warrant is not entered in the state file.',
      });
  });

export type WarrantFormValues = z.input<typeof warrantFormSchema>;

/**
 * The schema with the rules that need the agency's lists: limits text with an extradition choice NCIC carries in its
 * remarks (`needsLimits`, D13), and a caution note with CMC 01, "other" (D12).
 */
export function warrantSchema(options: Pick<WarrantOptions, 'extradition' | 'cautions'>) {
  const needsLimits = new Set(options.extradition.filter((e) => e.needsLimits).map((e) => e.value as string));
  const other = new Set(options.cautions.filter((c) => c.value === otherCautionValue).map((c) => c.id));
  return warrantFormSchema.superRefine((v, ctx) => {
    if (needsLimits.has(v.extradition) && !v.extraditionLimits.trim())
      ctx.addIssue({
        code: 'custom',
        path: ['extraditionLimits'],
        message: 'Describe the extradition limits: NCIC carries them in its remarks for this choice.',
      });
    if (v.cautionIds.some((id) => other.has(id)) && !v.cautionNote.trim())
      ctx.addIssue({ code: 'custom', path: ['cautionNote'], message: 'Describe the caution: "other" needs a note.' });
  });
}

/** The day before a calendar date (yyyy-mm-dd), counted in UTC so no zone moves it. */
function dayBefore(date: string): string {
  const d = new Date(`${date}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() - 1);
  return d.toISOString().slice(0, 10);
}

export const emptyCharge = (): ChargeValues => ({
  chargeId: null,
  chargeLabel: '',
  chargeLevel: '',
  offenseText: '',
  counts: '1',
  ncicOffenseCode: '',
  originalCaseNumber: '',
});

/** A new warrant's form: received today, entered by this agency, the bond not stated (D11, D32). */
export function emptyWarrant(today: string): WarrantFormValues {
  return {
    typeId: '',
    warrantNumber: '',
    courtCaseNumber: '',
    issuingCourtName: '',
    issuingCourtOri: '',
    issuingState: '',
    judgeName: '',
    issuedOn: '',
    receivedOn: today,
    expiresOn: '',
    subject: null,
    subjectNameAsOnWarrant: '',
    subjectDateOfBirthOnWarrant: '',
    level: '',
    charges: [emptyCharge()],
    bondKind: 'NotStated',
    bondAmount: '',
    bondTypeId: '',
    bondNote: '',
    cautionIds: [],
    cautionNote: '',
    extradition: '',
    extraditionLimits: '',
    stateFileOwner: 'ThisAgency',
    ownerAgencyName: '',
    ownerAgencyOri: '',
    notEnteredReason: '',
    paperLocation: '',
    notes: '',
  };
}

/** The subject as the picker shows them: the name record's name, else its number, else the name as written. */
export function subjectLabel(s: Warrant['subject']): string {
  return s.displayName ?? (s.nameRecordNumber ? `Name #${s.nameRecordNumber}` : s.nameAsOnWarrant);
}

/** The form as the warrant stands, for a correction. */
export function warrantValues(w: Warrant): WarrantFormValues {
  return {
    typeId: w.typeId,
    warrantNumber: w.warrantNumber,
    courtCaseNumber: w.courtCaseNumber ?? '',
    issuingCourtName: w.issuingCourtName,
    issuingCourtOri: w.issuingCourtOri ?? '',
    issuingState: w.issuingState ?? '',
    judgeName: w.judgeName ?? '',
    issuedOn: w.issuedOn,
    receivedOn: w.receivedOn,
    expiresOn: w.expiresOn ?? '',
    subject: { nameId: w.subject.nameId, nameLabel: subjectLabel(w.subject) },
    subjectNameAsOnWarrant: w.subject.nameAsOnWarrant,
    subjectDateOfBirthOnWarrant: w.subject.dateOfBirthOnWarrant ?? '',
    level: w.level,
    charges: w.charges.map((c) => ({
      chargeId: c.chargeId,
      chargeLabel: c.chargeLabel ?? '',
      chargeLevel: c.offenseLevel ?? '',
      offenseText: c.offenseText ?? '',
      counts: String(c.counts),
      ncicOffenseCode: c.ncicOffenseCode ?? '',
      originalCaseNumber: c.originalCaseNumber ?? '',
    })),
    bondKind: w.bond.kind,
    bondAmount: w.bond.amount === null ? '' : w.bond.amount.toFixed(2),
    bondTypeId: w.bond.bondTypeId ?? '',
    bondNote: w.bond.note ?? '',
    cautionIds: w.cautions.map((c) => c.cautionId),
    cautionNote: w.cautionNote ?? '',
    extradition: w.extradition,
    extraditionLimits: w.extraditionLimits ?? '',
    stateFileOwner: w.stateFileOwner ?? 'ThisAgency',
    ownerAgencyName: w.ownerAgencyName ?? '',
    ownerAgencyOri: w.ownerAgencyOri ?? '',
    notEnteredReason: w.notEnteredReason ?? '',
    paperLocation: w.paperLocation ?? '',
    notes: w.notes ?? '',
  };
}

const blank = (v: string) => (v.trim() === '' ? null : v.trim());

/**
 * The warrant's details as the API takes them. Every field is sent (a save replaces every field). Fields that belong
 * to another choice (the bond's amount and type without an amount, the entering agency unless another agency enters
 * it) go as null, which the validator asks for.
 */
export function toDetails(v: WarrantFormValues): WarrantDetails {
  const bondKind = v.bondKind as BondKind;
  const owner = v.stateFileOwner as StateFileOwner;
  return {
    typeId: v.typeId,
    warrantNumber: v.warrantNumber.trim(),
    courtCaseNumber: blank(v.courtCaseNumber),
    issuingCourtName: v.issuingCourtName.trim(),
    issuingCourtOri: blank(v.issuingCourtOri)?.toUpperCase() ?? null,
    issuingState: blank(v.issuingState)?.toUpperCase() ?? null,
    judgeName: blank(v.judgeName),
    issuedOn: v.issuedOn,
    receivedOn: v.receivedOn,
    expiresOn: blank(v.expiresOn),
    subjectNameId: v.subject?.nameId ?? '',
    subjectNameAsOnWarrant: v.subjectNameAsOnWarrant.trim(),
    subjectDateOfBirthOnWarrant: blank(v.subjectDateOfBirthOnWarrant),
    level: v.level as Level,
    charges: v.charges.map((c) => ({
      chargeId: c.chargeId,
      offenseText: c.chargeId ? null : blank(c.offenseText),
      counts: Number(c.counts),
      ncicOffenseCode: blank(c.ncicOffenseCode),
      originalCaseNumber: blank(c.originalCaseNumber),
    })),
    bondKind,
    bondAmount: bondKind === 'Amount' ? Number(v.bondAmount.trim().replace(/[$,]/g, '')) : null,
    bondTypeId: bondKind === 'Amount' ? blank(v.bondTypeId) : null,
    bondNote: blank(v.bondNote),
    cautionIds: v.cautionIds,
    cautionNote: blank(v.cautionNote),
    extradition: v.extradition as Extradition,
    extraditionLimits: blank(v.extraditionLimits),
    stateFileOwner: owner,
    ownerAgencyName: owner === 'OtherAgency' ? blank(v.ownerAgencyName) : null,
    ownerAgencyOri: owner === 'OtherAgency' ? (blank(v.ownerAgencyOri)?.toUpperCase() ?? null) : null,
    notEnteredReason: owner === 'NotEntered' ? blank(v.notEnteredReason) : null,
    paperLocation: blank(v.paperLocation),
    notes: blank(v.notes),
  } satisfies WarrantDetails;
}

/**
 * Where a charge chosen from the catalog goes, and the line it makes: an empty written-out line (the form's first) takes
 * it, keeping the counts, NCIC offense code and original case number already typed there; otherwise a new line. The
 * index is the lines' length for a new line.
 */
export function withCatalogCharge(
  lines: readonly ChargeValues[],
  charge: { id: string; label: string; level: string },
): { index: number; line: ChargeValues } {
  const emptyAt = lines.findIndex((l) => !l.chargeId && !l.offenseText.trim());
  const base = emptyAt >= 0 ? (lines[emptyAt] as ChargeValues) : emptyCharge();
  return {
    index: emptyAt >= 0 ? emptyAt : lines.length,
    line: { ...base, chargeId: charge.id, chargeLabel: charge.label, chargeLevel: charge.level, offenseText: '' },
  };
}

/**
 * The level a warrant takes from its charges (D10): felony when any charge from the catalog is a felony, else
 * misdemeanor when any is chosen from the catalog; undefined when none is (the clerk chooses).
 */
export function levelFromCharges(charges: readonly ChargeValues[]): Level | undefined {
  // The picker gives the catalog's "Felony" or "Misdemeanor"; a level name ("FirstDegreeFelony", "StateJailFelony",
  // "ClassAMisdemeanor") reads the same way. A line whose level is unknown decides nothing.
  const levels = charges.filter((c) => c.chargeId && c.chargeLevel.trim()).map((c) => c.chargeLevel.toLowerCase());
  if (levels.length === 0) return undefined;
  return levels.some((l) => l.includes('felony')) ? 'Felony' : 'Misdemeanor';
}

/**
 * Where a server validation error lands: the validator's property names (`Details.WarrantNumber`,
 * `Details.Charges[1].OffenseText`) mapped to form fields; anything else goes to the summary.
 */
export function serverField(serverName: string): string | undefined {
  const name = serverName.replace(/^(Input\.)?Details\./i, '');
  const direct: Record<string, string> = {
    TypeId: 'typeId',
    WarrantNumber: 'warrantNumber',
    CourtCaseNumber: 'courtCaseNumber',
    IssuingCourtName: 'issuingCourtName',
    IssuingCourtOri: 'issuingCourtOri',
    IssuingState: 'issuingState',
    JudgeName: 'judgeName',
    IssuedOn: 'issuedOn',
    ReceivedOn: 'receivedOn',
    ExpiresOn: 'expiresOn',
    SubjectNameId: 'subject',
    SubjectNameAsOnWarrant: 'subjectNameAsOnWarrant',
    SubjectDateOfBirthOnWarrant: 'subjectDateOfBirthOnWarrant',
    Level: 'level',
    Charges: 'charges',
    BondKind: 'bondKind',
    BondAmount: 'bondAmount',
    BondTypeId: 'bondTypeId',
    BondNote: 'bondNote',
    CautionIds: 'cautionIds',
    CautionNote: 'cautionNote',
    Extradition: 'extradition',
    ExtraditionLimits: 'extraditionLimits',
    StateFileOwner: 'stateFileOwner',
    OwnerAgencyName: 'ownerAgencyName',
    OwnerAgencyOri: 'ownerAgencyOri',
    NotEnteredReason: 'notEnteredReason',
    PaperLocation: 'paperLocation',
    Notes: 'notes',
  };
  if (direct[name]) return direct[name];
  const line = /^Charges\[(\d+)\](?:\.(\w+))?$/.exec(name);
  if (line) {
    const field = {
      OffenseText: 'offenseText',
      Counts: 'counts',
      NcicOffenseCode: 'ncicOffenseCode',
      OriginalCaseNumber: 'originalCaseNumber',
    }[line[2] ?? ''];
    return `charges.${line[1]}.${field ?? 'offenseText'}`;
  }
  return undefined;
}

/**
 * The charge lines' errors as summary entries (`charges.1.counts`), each a link to its field with its own words
 * ("Charge 2, counts"): the error summary lists only the top-level entries it is given, so without these a refused
 * line far below Save would leave it empty and the focus where it was.
 */
export function chargeLineErrors(errors: { charges?: unknown }): {
  errors: Record<string, { message: string }>;
  labels: Record<string, string>;
} {
  const out = { errors: {} as Record<string, { message: string }>, labels: {} as Record<string, string> };
  const lines = errors.charges;
  if (!Array.isArray(lines)) return out;
  const words: Record<string, string> = {
    offenseText: 'offense',
    counts: 'counts',
    ncicOffenseCode: 'NCIC offense code',
    originalCaseNumber: 'original case number',
  };
  lines.forEach((line: unknown, i) => {
    if (!line || typeof line !== 'object') return;
    for (const [field, e] of Object.entries(line as Record<string, { message?: string } | undefined>)) {
      if (!e?.message) continue;
      const name = `charges.${i}.${field}`;
      out.errors[name] = { message: e.message };
      out.labels[name] = `Charge ${i + 1}, ${words[field] ?? field}`;
    }
  });
  return out;
}

/** The error summary's link text for each field of the warrant form (ErrorSummary, components/form.tsx). */
export const warrantLabels: Record<string, string> = {
  typeId: 'Type',
  warrantNumber: 'Warrant #',
  courtCaseNumber: 'Court case #',
  issuingCourtName: 'Issuing court',
  issuingCourtOri: 'Court ORI',
  issuingState: 'Issuing state',
  judgeName: 'Judge',
  issuedOn: 'Issued',
  receivedOn: 'Received',
  expiresOn: 'Stated expiry',
  subject: 'Wanted person',
  subjectNameAsOnWarrant: 'Name as on the warrant',
  subjectDateOfBirthOnWarrant: 'Date of birth as on the warrant',
  level: 'Level',
  charges: 'Charges',
  bondKind: 'Bond',
  bondAmount: 'Bond amount',
  bondTypeId: 'Bond type',
  bondNote: 'Bond note',
  cautionIds: 'Cautions',
  cautionNote: 'Caution note',
  extradition: 'Extradition',
  extraditionLimits: 'Extradition limits',
  stateFileOwner: 'Entered in the state file by',
  ownerAgencyName: 'Entering agency',
  ownerAgencyOri: "Entering agency's ORI",
  notEnteredReason: 'Why not entered',
  paperLocation: 'Where the paper is',
  notes: 'Notes',
};

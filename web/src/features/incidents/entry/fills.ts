// What the entry page fills in for the state report (roadmap 4.13, entry by type, E12 to E16, and "Vehicle burglary"),
// apart from the page so each rule has a test. Every answer here writes a field the report already has; the page lists as
// "filled in" only what these rules chose, and never an answer the officer gave. Bias and family violence are not here:
// they are asked and never filled in (E15), and so are a person's age, sex and race.
import type { components } from '../../../api/schema.gen';

export type FillKind = 'FromType' | 'FromEntries' | 'Usual';

/**
 * Every answer this page ever fills in, one row per rule. `Modules.Records.UI.Tests` reads these lines and fails where
 * the server's closed table (`FilledAnswerRules.All`) would refuse one, so keep each row on one line in this shape.
 */
export const fillTable = [
  { id: 'offense-type', answer: 'offense', kind: 'FromType', values: ['23F'] },
  { id: 'offense-items', answer: 'offense', kind: 'FromEntries', values: ['23F', '23G'] },
  { id: 'attempted', answer: '7', kind: 'FromEntries', values: ['A', 'C'] },
  // These from "Kind of place"; or the chosen place's own premise type, which is any code of the same list.
  { id: 'place', answer: '9', kind: 'FromEntries', values: ['13', '18', '20'] },
  { id: 'nothing-taken', answer: '14', kind: 'FromEntries', values: ['1'] },
  { id: 'victim-offenses', answer: '24', kind: 'FromEntries', values: ['23F', '23G'] },
  { id: 'victim-type', answer: '25', kind: 'FromEntries', values: ['I'] },
  { id: 'nobody-seen', answer: '36', kind: 'FromEntries', values: ['00'] },
  { id: 'not-using', answer: '8', kind: 'Usual', values: ['N'] },
  { id: 'not-cargo', answer: '2A', kind: 'Usual', values: ['N'] },
] as const;

export type FillRule = (typeof fillTable)[number]['id'];

/** The codes the rules name. The lists and their words come from the server (`GET /nibrs/code-lists`). */
export const codes = {
  theftFromVehicle: '23F',
  theftOfVehicleParts: '23G',
  attempted: 'A',
  completed: 'C',
  individual: 'I',
  lossNone: '1',
  notUsing: 'N',
  biasNone: '88',
  biasUnknown: '99',
  otherOrUnknownPlace: '25',
  /** Property description 38, Vehicle Parts/Accessories: the nearest there is to "attached to the car". */
  vehicleParts: '38',
} as const;

/** The offenses of this page that ask about cargo theft (data element 2A): a theft from a vehicle, not of its parts. */
export const asksCargoTheft = (offenseCode: string) => offenseCode === codes.theftFromVehicle;

/** The offenses this page files, and so the ones a charge of this pattern stands for (E3). */
const patternOffenses: readonly string[] = [codes.theftFromVehicle, codes.theftOfVehicleParts];
export const isPatternOffense = (offenseCode: string) => patternOffenses.includes(offenseCode);

/**
 * Whether a charge is of another offense for the state report: its NIBRS codes are known and hold none of this page's, as
 * the server says it of a type's own charges (`EntryTypeCharges.IsOutside`).
 */
export const chargeIsOutside = (charge: { nibrsCandidateCodes?: string | null; ucrCode: string }) => {
  const known = [...(charge.nibrsCandidateCodes ?? '').split(','), charge.ucrCode]
    .map((c) => c.trim().toUpperCase())
    .filter(Boolean);
  return known.length > 0 && !known.some((c) => patternOffenses.includes(c));
};

/**
 * Kinds of item (data element 15) that cannot be taken in this page's offenses (error 390): motor vehicles and structures.
 * A stolen vehicle is a vehicle on the report, with its VIN on its own record, so the page does not offer it as an item.
 */
const notTakenFromACar: ReadonlySet<string> = new Set([
  ...['03', '05', '24', '28', '37'],
  ...['29', '30', '31', '32', '33', '34', '35'],
]);
export const canBeTakenFromACar = (descriptionCode: string) => !notTakenFromACar.has(descriptionCode);

/** "Kind of place": each choice is one location type code (data element 9). "Other" opens the full list. */
export const kindsOfPlace = [
  { id: 'street', label: 'Street', locationType: '13' },
  { id: 'parkingLot', label: 'Parking lot or garage', locationType: '18' },
  { id: 'home', label: 'Home or driveway', locationType: '20' },
  { id: 'other', label: 'Other', locationType: undefined },
] as const;
export type KindOfPlace = '' | (typeof kindsOfPlace)[number]['id'];

export type WhoDidIt = '' | 'known' | 'seen' | 'nobody';
export const whoDidItChoices = [
  { id: 'known', label: 'We know who' },
  { id: 'seen', label: 'Someone was seen, but we don’t know who' },
  { id: 'nobody', label: 'Nobody saw anyone' },
] as const;

/** "Any sign the victim was chosen out of bias?" (E15): asked once per offense, nothing chosen ahead. */
export interface BiasAnswer {
  answer: '' | 'no' | 'yes' | 'unknown';
  /** With Yes: the kinds of bias, as codes of data element 8A. */
  kinds: string[];
}
export const noBiasAnswer: BiasAnswer = { answer: '', kinds: [] };

/** An item typed in under "What was taken". Nothing of it is saved until the report is. */
export interface StagedItem {
  ref: string;
  /** Property description (data element 15), from the agency's list. */
  descriptionCode: string;
  /** That description as the list words it. */
  descriptionLabel: string;
  make: string;
  model: string;
  color: string;
  /** Whole dollars as typed, or empty. */
  value: string;
  /** "Was it attached to the car?" */
  attached: boolean;
  /**
   * The serial number as marked on the item, where the officer has it. With one the item can be told apart, so it is
   * compared with the items on file and a duplicate question can come back for it (E21). Left out or empty: no number.
   */
  serialNumber?: string | undefined;
  /** The item on file, once its question was answered "Use this one": it takes the place of what was typed. */
  propertyItemId?: string | undefined;
  recordNumber?: number | undefined;
  /** The answer to this item's duplicate question: every record shown was checked and is another item. */
  review?: { reviewedMatchItemIds: string[]; notDuplicateReason: string | null } | undefined;
  /** Other new items of the page the officer said are another item. */
  differentFromRefs?: readonly string[] | undefined;
}

/** "Was it attached to the car?" as the page answers it ahead: Yes for vehicle parts, No for the rest (the officer can change either). */
export const attachedAhead = (descriptionCode: string) => descriptionCode === codes.vehicleParts;

/** The answers the officer gave in place of one the page would fill in. A key that is present is theirs, whatever it holds. */
export interface OwnAnswers {
  attempted?: string;
  locationType?: string;
  cargoTheft?: boolean;
  /** Alcohol, drugs, a computer, or none (data element 8): asked where someone was seen or is known. */
  suspectedOfUsing?: string[];
}

/** What the vehicle burglary page holds beyond when, where and who. */
export interface VehicleBurglaryAnswers {
  kindOfPlace: KindOfPlace;
  /** With "Other": the location type chosen from the full list. */
  otherLocationType: string;
  whoDidIt: WhoDidIt;
  anythingTaken: '' | 'yes' | 'no';
  items: readonly StagedItem[];
  /** By offense code. */
  bias: Readonly<Record<string, BiasAnswer>>;
  own: OwnAnswers;
}

export const noVehicleBurglaryAnswers: VehicleBurglaryAnswers = {
  kindOfPlace: '',
  otherLocationType: '',
  whoDidIt: '',
  anythingTaken: '',
  items: [],
  bias: {},
  own: {},
};

/** What the rest of the page says, as far as the rules read it. */
export interface FillContext {
  /** The chosen place's own premise type, which goes before the page's question. */
  placePremiseType: string | undefined;
  /** `nibrsReportsCargoTheft` of the agency. */
  reportsCargoTheft: boolean;
  /** The people in a victim's role, by the page's key. */
  victimRefs: readonly string[];
  /** The people in a suspect's role, by the page's key: named, or described and not identified. */
  suspectRefs: readonly string[];
  /** Every charge on the page is of another offense (`chargeIsOutside`): no offense is filled in, nor what hangs on one (E3). */
  noOffense?: boolean | undefined;
}

/** One answer the page filled in, as the block shows it and the request lists it. */
export interface Filled {
  rule: FillRule;
  answer: string;
  /** The entry it is on: an offense's or a victim's key; left out for the report and the unknown offender. */
  ref?: string;
  value: string;
  kind: FillKind;
}

interface OffenseRequest {
  ref: string;
  offenseCode: string;
  details: components['schemas']['IncidentOffenseDetails'];
  propertyLoss: string | null;
}
type VictimRequest = components['schemas']['StartReportVictimRequest'];
type OffenderRequest = components['schemas']['StartReportOffenderRequest'];

/** The state report's part of the one save, with the list of what was filled in. */
export interface StateAnswers {
  offenses: OffenseRequest[];
  victims: VictimRequest[];
  offenders: OffenderRequest[];
  unknownOffender: boolean;
  cargoTheft: boolean | null;
  filled: Filled[];
}

export const offenseRef = (code: string) => `offense-${code}`;
export const victimRef = (personRef: string) => `victim-${personRef}`;

/** Whether the report's cargo answer is one the page fills in: the agency reports it and an offense asks it (E16). */
export const cargoAsked = (offenseCodes: readonly string[], ctx: Pick<FillContext, 'reportsCargoTheft'>) =>
  ctx.reportsCargoTheft && offenseCodes.some(asksCargoTheft);

/** The offenses of a vehicle burglary: 23G for what was attached, 23F for the rest, 23F alone while nothing is listed. */
export function vehicleBurglaryOffenses(a: Pick<VehicleBurglaryAnswers, 'anythingTaken' | 'items'>): string[] {
  const items = a.anythingTaken === 'yes' ? a.items : [];
  const offenses = [
    ...(items.some((i) => !i.attached) ? [codes.theftFromVehicle] : []),
    ...(items.some((i) => i.attached) ? [codes.theftOfVehicleParts] : []),
  ];
  return offenses.length > 0 ? offenses : [codes.theftFromVehicle];
}

/**
 * The location type the page fills in: the place's own, else the choice of "Kind of place". With "Other" the officer
 * chooses the code itself from the full list, so it is their answer and nothing is filled in (never 25 by itself).
 */
export function filledLocationType(
  a: Pick<VehicleBurglaryAnswers, 'kindOfPlace'>,
  ctx: Pick<FillContext, 'placePremiseType'>,
): string | undefined {
  if (ctx.placePremiseType) return ctx.placePremiseType;
  return kindsOfPlace.find((k) => k.id === a.kindOfPlace)?.locationType;
}

const biasCodes = (bias: BiasAnswer | undefined): string[] =>
  bias?.answer === 'no'
    ? [codes.biasNone]
    : bias?.answer === 'unknown'
      ? [codes.biasUnknown]
      : bias?.answer === 'yes'
        ? [...bias.kinds]
        : [];

/**
 * The vehicle burglary page's answers for the state report. An answer the officer chose (`own`) is sent as theirs and is
 * not on the list, also when it holds what the page would have filled in: the list never compares values.
 */
export function vehicleBurglaryState(a: VehicleBurglaryAnswers, ctx: FillContext): StateAnswers {
  const offenseCodes = ctx.noOffense ? [] : vehicleBurglaryOffenses(a);
  const byItems = a.anythingTaken === 'yes' && a.items.length > 0;
  const filled: Filled[] = [];

  const attemptedFilled =
    a.anythingTaken === 'yes' ? codes.completed : a.anythingTaken === 'no' ? codes.attempted : undefined;
  const attempted = 'attempted' in a.own ? a.own.attempted : attemptedFilled;
  const placeFilled = filledLocationType(a, ctx);
  const placeChosen = a.kindOfPlace === 'other' ? a.otherLocationType : undefined;
  const locationType = 'locationType' in a.own ? a.own.locationType : (placeFilled ?? placeChosen);
  const nobody = a.whoDidIt === 'nobody';
  const usingFilled = nobody && !('suspectedOfUsing' in a.own);
  const using = usingFilled ? [codes.notUsing] : [...(a.own.suspectedOfUsing ?? [])];

  const offenses = offenseCodes.map((code) => {
    const ref = offenseRef(code);
    filled.push({
      rule: byItems ? 'offense-items' : 'offense-type',
      answer: 'offense',
      ref,
      value: code,
      kind: byItems ? 'FromEntries' : 'FromType',
    });
    if (attemptedFilled && !('attempted' in a.own))
      filled.push({ rule: 'attempted', answer: '7', ref, value: attemptedFilled, kind: 'FromEntries' });
    if (placeFilled && !('locationType' in a.own))
      filled.push({ rule: 'place', answer: '9', ref, value: placeFilled, kind: 'FromEntries' });
    if (usingFilled) filled.push({ rule: 'not-using', answer: '8', ref, value: codes.notUsing, kind: 'Usual' });
    // Nothing taken: the offense's own answer of None. What was taken is the items', and nothing of an item is listed.
    const nothingTaken = a.anythingTaken === 'no';
    if (nothingTaken)
      filled.push({ rule: 'nothing-taken', answer: '14', ref, value: codes.lossNone, kind: 'FromEntries' });
    return {
      ref,
      offenseCode: code,
      details: {
        attemptedCompleted: attempted || null,
        locationType: locationType || null,
        offenderSuspectedOfUsing: using,
        biasMotivations: biasCodes(a.bias[code]),
      },
      propertyLoss: nothingTaken ? codes.lossNone : null,
    };
  });

  // A victim is the victim of an offense, so with none there is no victim to file either: both wait for the NIBRS part.
  const victims = (ctx.noOffense ? [] : ctx.victimRefs).map((personRef) => {
    const ref = victimRef(personRef);
    filled.push({ rule: 'victim-offenses', answer: '24', ref, value: offenseCodes.join(','), kind: 'FromEntries' });
    filled.push({ rule: 'victim-type', answer: '25', ref, value: codes.individual, kind: 'FromEntries' });
    return { ref, personRef, details: { victimType: codes.individual, offenseCodes: [...offenseCodes] } };
  });

  // "Nobody saw anyone" is the unknown offender (00), and only that answer: a person seen is an offender with a number.
  if (nobody) filled.push({ rule: 'nobody-seen', answer: '36', value: '00', kind: 'FromEntries' });
  const offenders = nobody
    ? []
    : ctx.suspectRefs.map((personRef) => ({ ref: `offender-${personRef}`, personRef, details: {} }));

  // The cargo answer goes with the last offense that asks it (E13), the officer's own included: the report takes none then.
  let cargoTheft: boolean | null = null;
  if (cargoAsked(offenseCodes, ctx)) {
    if ('cargoTheft' in a.own) cargoTheft = a.own.cargoTheft ?? null;
    else {
      cargoTheft = false;
      filled.push({ rule: 'not-cargo', answer: '2A', value: 'N', kind: 'Usual' });
    }
  }

  return { offenses, victims, offenders, unknownOffender: nobody, cargoTheft, filled };
}

/**
 * Whether the officer has answered anything that is saved on an offense. With no offense on the page (E3) none of it is
 * saved, and the page says so.
 */
export const answersAboutOffense = (a: Pick<VehicleBurglaryAnswers, 'kindOfPlace' | 'bias' | 'own'>): boolean =>
  a.kindOfPlace !== '' || Object.keys(a.own).length > 0 || Object.values(a.bias).some((b) => b.answer !== '');

/** The offenses whose bias question is not answered: they hold "Save and submit", never "Save as draft" (E15). */
export const biasUnanswered = (
  a: Pick<VehicleBurglaryAnswers, 'anythingTaken' | 'items' | 'bias'>,
  ctx: Pick<FillContext, 'noOffense'> = {},
): string[] =>
  (ctx.noOffense ? [] : vehicleBurglaryOffenses(a)).filter((code) => {
    const bias = a.bias[code];
    return !bias || bias.answer === '' || (bias.answer === 'yes' && bias.kinds.length === 0);
  });

// What the entry page fills in for the state report (roadmap 4.13, entry by type, E12 to E16, "Vehicle burglary" and "Theft"),
// apart from the page so each rule has a test. Every answer here writes a field the report already has; the page lists as
// "filled in" only what these rules chose, and never an answer the officer gave. Bias and family violence are not here:
// they are asked and never filled in (E15), and so are a person's age, sex and race, a robbery, and what kind of victim an
// organization is.
import type { components } from '../../../api/schema.gen';

/** The patterns of a crime that have a page, by the server's name for each. */
export type Crime = 'VehicleBurglary' | 'Theft';

export type FillKind = 'FromType' | 'FromEntries' | 'Usual';

/**
 * Every answer this page ever fills in, one row per rule. `Modules.Records.UI.Tests` reads these lines and fails where
 * the server's closed table (`FilledAnswerRules.All`) would refuse one, so keep each row on one line in this shape.
 */
export const fillTable = [
  { id: 'offense-type', answer: 'offense', kind: 'FromType', values: ['23F'] },
  { id: 'offense-items', answer: 'offense', kind: 'FromEntries', values: ['23F', '23G'] },
  // A theft's one offense: the kind the type chose ahead, or the officer's answer to "What kind of theft?".
  // prettier-ignore
  { id: 'theft-type', answer: 'offense', kind: 'FromType', values: ['23A', '23B', '23C', '23D', '23E', '23F', '23G', '23H'] },
  // prettier-ignore
  { id: 'theft-kind', answer: 'offense', kind: 'FromEntries', values: ['23A', '23B', '23C', '23D', '23E', '23F', '23G', '23H'] },
  { id: 'attempted', answer: '7', kind: 'FromEntries', values: ['A', 'C'] },
  // These from "Kind of place"; or the chosen place's own premise type, which is any code of the same list.
  { id: 'place', answer: '9', kind: 'FromEntries', values: ['13', '18', '20'] },
  { id: 'place-store', answer: '9', kind: 'FromEntries', values: ['07', '08', '12', '24'] },
  { id: 'nothing-taken', answer: '14', kind: 'FromEntries', values: ['1'] },
  { id: 'victim-offenses', answer: '24', kind: 'FromEntries', values: ['23F', '23G'] },
  { id: 'victim-theft', answer: '24', kind: 'FromEntries', values: ['23A', '23B', '23C', '23D', '23E', '23H'] },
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

/** The offenses of these pages that ask about cargo theft (data element 2A). */
const cargoTheftOffenses: readonly string[] = ['23D', '23F', '23H'];
export const asksCargoTheft = (offenseCode: string) => cargoTheftOffenses.includes(offenseCode);

/** "What kind of theft?": each kind is one offense, by the server's name for it, the commonest first. */
export const kindsOfTheft = [
  { id: 'Shoplifting', offense: '23C' },
  { id: 'Other', offense: '23H' },
  { id: 'FromBuilding', offense: '23D' },
  { id: 'FromVehicle', offense: '23F' },
  { id: 'VehiclePart', offense: '23G' },
  { id: 'FromPocket', offense: '23A' },
  { id: 'PurseSnatched', offense: '23B' },
  { id: 'CoinMachine', offense: '23E' },
] as const;
export type KindOfTheft = (typeof kindsOfTheft)[number]['id'];

/** The offenses that also ask whether force or a threat was used: with a Yes it is a robbery, and not this offense. */
const besideRobbery: readonly string[] = ['23A', '23B', '23C'];

/** The offenses each page files, and so the ones a charge of its pattern stands for (E3). */
const offensesOf: Record<Crime, readonly string[]> = {
  VehicleBurglary: [codes.theftFromVehicle, codes.theftOfVehicleParts],
  Theft: kindsOfTheft.map((k) => k.offense),
};
export const isPatternOffense = (offenseCode: string, crime: Crime) => offensesOf[crime].includes(offenseCode);
/** Whether it is an offense any of these pages files. */
export const isTheft = (offenseCode: string) => isPatternOffense(offenseCode, 'Theft');

/**
 * Whether a charge is of another offense for the state report: its NIBRS codes are known and hold none of this page's, as
 * the server says it of a type's own charges (`EntryTypeCharges.IsOutside`).
 */
export const chargeIsOutside = (charge: { nibrsCandidateCodes?: string | null; ucrCode: string }, crime: Crime) => {
  const known = [...(charge.nibrsCandidateCodes ?? '').split(','), charge.ucrCode]
    .map((c) => c.trim().toUpperCase())
    .filter(Boolean);
  return known.length > 0 && !known.some((c) => isPatternOffense(c, crime));
};

/**
 * Kinds of item (data element 15) that cannot be taken in these offenses (error 390, `NibrsIncidentCheck.IllogicalDescriptions`):
 * motor vehicles and structures in none of them. A stolen vehicle is a vehicle on the report, with its VIN on its own record, so
 * the page does not offer it as an item.
 */
const motorVehicles: readonly string[] = ['03', '05', '24', '28', '37'];
const structures: readonly string[] = ['29', '30', '31', '32', '33', '34', '35'];
/** And what nobody carries out of a shop; the second list, what nobody carries in a pocket or a purse either. */
const notFromAShop: readonly string[] = ['01', '12', '15', '18', '39'];
const norFromAPocket: readonly string[] = ['04', '66', '78'];
const alsoNotTakenIn: Readonly<Record<string, readonly string[]>> = {
  '23A': [...notFromAShop, ...norFromAPocket],
  '23B': [...notFromAShop, ...norFromAPocket],
  '23C': notFromAShop,
};
export const canBeTaken = (descriptionCode: string, offenseCodes: readonly string[] = []) =>
  ![...motorVehicles, ...structures].includes(descriptionCode) &&
  (offenseCodes.length === 0 || offenseCodes.some((code) => !alsoNotTakenIn[code]?.includes(descriptionCode)));

/** "Kind of place": each choice is one location type code (data element 9). "Other" opens the full list. */
export const kindsOfPlace = [
  { id: 'street', label: 'Street', locationType: '13' },
  { id: 'parkingLot', label: 'Parking lot or garage', locationType: '18' },
  { id: 'home', label: 'Home or driveway', locationType: '20' },
  { id: 'departmentStore', label: 'Department or discount store', locationType: '08' },
  { id: 'grocery', label: 'Grocery store', locationType: '12' },
  { id: 'convenienceStore', label: 'Convenience store', locationType: '07' },
  { id: 'specialtyStore', label: 'Other store', locationType: '24' },
  { id: 'other', label: 'Other', locationType: undefined },
] as const;
export type KindOfPlace = '' | (typeof kindsOfPlace)[number]['id'];
const storeTypes: readonly string[] = ['07', '08', '12', '24'];
const stores: readonly KindOfPlace[] = ['departmentStore', 'grocery', 'convenienceStore', 'specialtyStore'];

/**
 * The choices a page offers: a shop's for what was taken from a shop, else a home, a street and a parking lot. One answered
 * already stays among them, so an answer that is saved is always seen, also after the kind of theft was changed.
 */
export const placesOffered = (offenseCodes: readonly string[], chosen: KindOfPlace) => {
  const offered: readonly KindOfPlace[] = offenseCodes.includes('23C') ? stores : ['street', 'parkingLot', 'home'];
  return kindsOfPlace.filter((k) => offered.includes(k.id) || k.id === 'other' || k.id === chosen);
};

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
  /** The calendar date it was recovered, `yyyy-mm-dd`, for an item somebody has got back already; left out or empty: not recovered. */
  recoveredOn?: string | undefined;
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

/**
 * What a crime's page holds beyond when, where and who. The same for every pattern, so an answer the officer gave is kept
 * when they change the type (E10): each page asks its own of them, and files nothing it does not ask.
 */
export interface CrimeAnswers {
  /** "What kind of theft?", where the type has not chosen one. */
  kindOfTheft: '' | KindOfTheft;
  /** "Was any force or threat used, or did the victim resist?" */
  force: '' | 'yes' | 'no';
  /** What kind of victim an organization is (data element 25), by the page's key for it: chosen, never filled in. */
  victimTypes: Readonly<Record<string, string>>;
  kindOfPlace: KindOfPlace;
  /** With "Other": the location type chosen from the full list. */
  otherLocationType: string;
  whoDidIt: WhoDidIt;
  /** "Was anything taken?", or a theft's "Did they get away with anything?". */
  anythingTaken: '' | 'yes' | 'no';
  items: readonly StagedItem[];
  /** By `biasKey`: a vehicle burglary's by offense code, a theft's one answer under one key whatever kind it is. */
  bias: Readonly<Record<string, BiasAnswer>>;
  own: OwnAnswers;
}

export const noCrimeAnswers: CrimeAnswers = {
  kindOfTheft: '',
  force: '',
  victimTypes: {},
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
  /** Those of them that are organizations. */
  organizationRefs?: readonly string[] | undefined;
  /** The people in a suspect's role, by the page's key: named, or described and not identified. */
  suspectRefs: readonly string[];
  /** Every charge on the page is of another offense (`chargeIsOutside`): no offense is filled in, nor what hangs on one (E3). */
  noOffense?: boolean | undefined;
  /** The kind of theft the type chose ahead. */
  typeKind?: string | null | undefined;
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
export function vehicleBurglaryOffenses(a: Pick<CrimeAnswers, 'anythingTaken' | 'items'>): string[] {
  const items = a.anythingTaken === 'yes' ? a.items : [];
  const offenses = [
    ...(items.some((i) => !i.attached) ? [codes.theftFromVehicle] : []),
    ...(items.some((i) => i.attached) ? [codes.theftOfVehicleParts] : []),
  ];
  return offenses.length > 0 ? offenses : [codes.theftFromVehicle];
}

/** The offense of a theft: of the kind the type chose ahead, else of the officer's answer; none until one of them says. */
export function theftOffenses(a: Pick<CrimeAnswers, 'kindOfTheft'>, ctx: Pick<FillContext, 'typeKind'>): string[] {
  const kind = kindsOfTheft.find((k) => k.id === ctx.typeKind) ?? kindsOfTheft.find((k) => k.id === a.kindOfTheft);
  return kind ? [kind.offense] : [];
}

type OffenseAnswers = Pick<CrimeAnswers, 'kindOfTheft' | 'anythingTaken' | 'items'>;

/** The offenses the page is about, whether or not it may file them (`whyNoOffense`). */
export const crimeOffenses = (crime: Crime, a: OffenseAnswers, ctx: Pick<FillContext, 'typeKind'>): string[] =>
  crime === 'Theft' ? theftOffenses(a, ctx) : vehicleBurglaryOffenses(a);

/**
 * Whether the page asks about force or a threat: what tells these thefts from a robbery. Once answered it stays in view, also
 * where the kind of theft or the type is corrected afterwards: a Yes makes any of them a robbery, and is never dropped unsaid.
 */
export const asksForce = (crime: Crime, offenseCodes: readonly string[], force: CrimeAnswers['force']) =>
  force !== '' || (crime === 'Theft' && offenseCodes.some((code) => besideRobbery.includes(code)));

/**
 * Why the page fills in no offense, or undefined where it fills one in: a charge of another offense (E3), a theft whose kind
 * nobody has said, or force or a threat, which makes it a robbery. That one is never filled in.
 */
export function whyNoOffense(
  crime: Crime,
  a: OffenseAnswers & Pick<CrimeAnswers, 'force'>,
  ctx: Pick<FillContext, 'typeKind' | 'noOffense'>,
): 'charge' | 'kind' | 'force' | undefined {
  const offenseCodes = crimeOffenses(crime, a, ctx);
  if (offenseCodes.length === 0) return 'kind';
  if (a.force === 'yes') return 'force';
  return ctx.noOffense ? 'charge' : undefined;
}

/** Where the bias answer of an offense is kept: a theft is one offense, so its answer stays when its kind is corrected. */
export const biasKey = (crime: Crime, offenseCode: string) => (crime === 'Theft' ? 'theft' : offenseCode);

/**
 * The answers after "Change type" on the page (E10): every one the officer gave stays. A bias answer moves to the offense in
 * place of the one it was given for, as on a draft: the first to the first. It is moved, not copied, so a theft's answer is
 * there only while a theft was the last crime the page asked about, also where a type that is no crime came between.
 */
export function answersAfterChange(a: CrimeAnswers, to: Crime | undefined): CrimeAnswers {
  if (!to) return a;
  const { theft, ...others } = a.bias;
  if (to === 'Theft') {
    const was = vehicleBurglaryOffenses(a).find((code) => a.bias[code]?.answer);
    const given = was === undefined ? undefined : a.bias[was];
    if (theft?.answer || was === undefined || !given) return a;
    return {
      ...a,
      bias: { ...Object.fromEntries(Object.entries(others).filter(([code]) => code !== was)), theft: given },
    };
  }
  const [now] = vehicleBurglaryOffenses(a);
  return theft?.answer && now !== undefined ? { ...a, bias: { ...others, [now]: theft } } : a;
}

/**
 * The location type the page fills in: the place's own, else the choice of "Kind of place". With "Other" the officer
 * chooses the code itself from the full list, so it is their answer and nothing is filled in (never 25 by itself).
 */
export function filledLocationType(
  a: Pick<CrimeAnswers, 'kindOfPlace'>,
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
 * A crime page's answers for the state report. An answer the officer chose (`own`) is sent as theirs and is not on the
 * list, also when it holds what the page would have filled in: the list never compares values.
 */
export function crimeState(crime: Crime, a: CrimeAnswers, ctx: FillContext): StateAnswers {
  const offenseCodes = whyNoOffense(crime, a, ctx) ? [] : crimeOffenses(crime, a, ctx);
  const offenseRule = (): Pick<Filled, 'rule' | 'kind'> => {
    if (crime === 'Theft')
      return ctx.typeKind ? { rule: 'theft-type', kind: 'FromType' } : { rule: 'theft-kind', kind: 'FromEntries' };
    return a.anythingTaken === 'yes' && a.items.length > 0
      ? { rule: 'offense-items', kind: 'FromEntries' }
      : { rule: 'offense-type', kind: 'FromType' };
  };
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
    filled.push({ ...offenseRule(), answer: 'offense', ref, value: code });
    if (attemptedFilled && !('attempted' in a.own))
      filled.push({ rule: 'attempted', answer: '7', ref, value: attemptedFilled, kind: 'FromEntries' });
    if (placeFilled && !('locationType' in a.own))
      filled.push({
        rule: storeTypes.includes(placeFilled) ? 'place-store' : 'place',
        answer: '9',
        ref,
        value: placeFilled,
        kind: 'FromEntries',
      });
    if (usingFilled) filled.push({ rule: 'not-using', answer: '8', ref, value: codes.notUsing, kind: 'Usual' });
    // Nothing taken: the offense's own answer of None. What was taken is the items', and nothing of an item is listed. None
    // goes with an attempt alone (error 081), so it is not filled in beside another answer the officer chose.
    const nothingTaken = a.anythingTaken === 'no' && (!attempted || attempted === codes.attempted);
    if (nothingTaken)
      filled.push({ rule: 'nothing-taken', answer: '14', ref, value: codes.lossNone, kind: 'FromEntries' });
    return {
      ref,
      offenseCode: code,
      details: {
        attemptedCompleted: attempted || null,
        locationType: locationType || null,
        offenderSuspectedOfUsing: using,
        biasMotivations: biasCodes(a.bias[biasKey(crime, code)]),
      },
      propertyLoss: nothingTaken ? codes.lossNone : null,
    };
  });

  // A victim is the victim of an offense, so with none there is no victim to file either: both wait for the NIBRS part. An
  // organization is one of the kind the officer chose, and is filed once they have: the state report takes none without it.
  const victims = (offenseCodes.length === 0 ? [] : ctx.victimRefs).flatMap((personRef) => {
    const ref = victimRef(personRef);
    const organization = ctx.organizationRefs?.includes(personRef) === true;
    const victimType = organization ? a.victimTypes[personRef] : codes.individual;
    if (!victimType) return [];
    const rule = offenseCodes.every((code) => isPatternOffense(code, 'VehicleBurglary'))
      ? 'victim-offenses'
      : 'victim-theft';
    filled.push({ rule, answer: '24', ref, value: offenseCodes.join(','), kind: 'FromEntries' });
    if (!organization)
      filled.push({ rule: 'victim-type', answer: '25', ref, value: codes.individual, kind: 'FromEntries' });
    return [{ ref, personRef, details: { victimType, offenseCodes: [...offenseCodes] } }];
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
export const answersAboutOffense = (a: Pick<CrimeAnswers, 'kindOfPlace' | 'bias' | 'own' | 'victimTypes'>): boolean =>
  a.kindOfPlace !== '' ||
  Object.keys(a.own).length > 0 ||
  Object.keys(a.victimTypes).length > 0 ||
  Object.values(a.bias).some((b) => b.answer !== '');

/** A question that is asked and never filled in: it holds "Save and submit" until it is answered, never "Save as draft". */
export type OpenQuestion =
  { ask: 'kind' } | { ask: 'force' } | { ask: 'victimType'; personRef: string } | { ask: 'bias'; offenseCode: string };

/** The questions not answered yet, in the page's order. With a charge of another offense, or a robbery, none hangs on an offense. */
export function openQuestions(crime: Crime, a: CrimeAnswers, ctx: FillContext): OpenQuestion[] {
  const why = whyNoOffense(crime, a, ctx);
  if (why === 'kind') return [{ ask: 'kind' }];
  if (why) return [];
  const offenseCodes = crimeOffenses(crime, a, ctx);
  return [
    ...(a.force === '' && asksForce(crime, offenseCodes, a.force) ? [{ ask: 'force' } as const] : []),
    ...ctx.victimRefs
      .filter((ref) => ctx.organizationRefs?.includes(ref) && !a.victimTypes[ref])
      .map((personRef) => ({ ask: 'victimType' as const, personRef })),
    ...offenseCodes
      .filter((code) => {
        const bias = a.bias[biasKey(crime, code)];
        return !bias || bias.answer === '' || (bias.answer === 'yes' && bias.kinds.length === 0);
      })
      .map((offenseCode) => ({ ask: 'bias' as const, offenseCode })),
  ];
}

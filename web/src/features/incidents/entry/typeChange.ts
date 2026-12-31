// What "Change type" does to a draft (roadmap 4.13, entry by type, E10), worked out before it is asked for so the dialog can
// say it: what comes off is only what a type put on and nobody has changed since, which the report itself lists; what goes on
// is what the new type fills in, by the entry page's own rules (fills.ts). The server checks both, and says what it did.
import type { components } from '../../../api/schema.gen';
import type { IncidentNibrs } from '../nibrs/api';
import type { EntryChoice } from './api';
import {
  asksTaken,
  attachedAhead,
  crimeOffenses,
  isMotorVehicle,
  isPatternOffense,
  isTheft,
  itemGoesWith,
  noCrimeAnswers,
  robberyBeside,
  whyNoOffense,
  type Crime,
  type CrimeAnswers,
  type StagedItem,
} from './fills';
import { foundDescriptions, foundRoleValues, isChargeOfNothingFound, kindsFound, type KindFound } from './found';
import { entryPattern } from './patterns';
import { isChargeOfAnother, isOtherVehicle, kindOfDescription, vehicleTheft } from './stolenVehicle';

export type TypeChangeResult = components['schemas']['IncidentEntryTypeChangeDto'];

/**
 * What the dialog asks where the new type leaves it open: the kind of theft, assault or fraud, whether a theft was a robbery, and
 * whether whoever took a vehicle was ever allowed to use it, and what was found.
 */
export type TypeAnswers = Pick<
  CrimeAnswers,
  'kindOfTheft' | 'whatTheyDid' | 'kindOfFraud' | 'force' | 'hadPermission'
> & {
  /** What was found, for a change to drugs or a weapon; left out until it is answered, and then the report's own say it. */
  kindsFound?: readonly KindFound[] | undefined;
};

/** The type the report has now: all of it where the list for entry holds it, and its pattern alone where it does not. */
export type TypeNow = Pick<EntryChoice, 'pattern'> & Partial<Pick<EntryChoice, 'putsChargeOn' | 'charges'>>;

export interface TypeChange {
  removeOffenses: { id: string; code: string; name: string }[];
  removeCharges: { id: string; name: string }[];
  addCodes: string[];
  addCharge: { id: string; name: string } | undefined;
  /** What the officer added or changed, or the new type fills in too: it stays as it is. */
  keptOffenses: { id: string; code: string; name: string }[];
  keptCharges: { id: string; name: string }[];
  /** Why the new type fills in no offense, where it is one that would. */
  why: ReturnType<typeof whyNoOffense>;
  /** The new type's offense goes on, and a robbery belongs beside it, which nothing fills in (`robberyBeside`). */
  robberyBeside: boolean;
  /**
   * The report has stolen items and, once it is an assault or vandalism, no offense that takes them: the loss goes with the theft, and the
   * items stay on the report until somebody takes them off.
   */
  itemsWithNoOffense: boolean;
  /** The report has a stolen item of a kind that neither the new type's theft nor another offense takes: a burglary's truck, on a theft. */
  itemsOfAnotherKind: boolean;
  /** The same of what was damaged: the report has damaged items and, once it is another crime, no vandalism (290). */
  damageWithNoOffense: boolean;
  /** And of what was seized: drugs on the report with no 35A, or drug equipment with no 35B, also on a change to drugs or a weapon. */
  seizedWithNoOffense: boolean;
}

/** A property segment's type of loss 7, Stolen. */
const stolenLoss = '7';
/** Robbery. */
const robbery = '120';
/** And 4, Destroyed, damaged or vandalized. */
const damagedLoss = '4';

/** The report's stolen items as the rules read them: by their kind alone, which answers "attached to the car" ahead. */
const itemsOf = (nibrs: Pick<IncidentNibrs, 'property'>): StagedItem[] =>
  (nibrs.property?.segments ?? [])
    .filter((s) => s.lossType === stolenLoss)
    .flatMap((s) => s.descriptions)
    .map(({ code }) => ({
      ref: code,
      descriptionCode: code,
      descriptionLabel: '',
      make: '',
      model: '',
      color: '',
      value: '',
      attached: attachedAhead(code),
    }));

/** Whether the report names or describes an offender: somebody was there, so a stolen vehicle asks about force and permission. */
export const offenderKnown = (nibrs: Pick<IncidentNibrs, 'offenders'>) => nibrs.offenders.some((o) => !o.isUnknown);

/**
 * The kind of vehicle the report's stolen items are, for a change to a stolen vehicle: a motor vehicle's before a trailer's. With neither
 * nobody has said, and the type's own offense goes on.
 */
const vehicleKindOf = (items: readonly StagedItem[]) => {
  const all = items.map((i) => i.descriptionCode);
  return kindOfDescription(all.find(isMotorVehicle) ?? all.find(isOtherVehicle) ?? '');
};

/** A thing of that kind, as the rules read one: which kinds there are is all a change of type asks. */
const foundOfKind = (kind: KindFound): StagedItem => ({
  ref: kind,
  descriptionCode: kind === 'weapon' ? '' : foundDescriptions[kind],
  descriptionLabel: '',
  make: '',
  model: '',
  color: '',
  value: '',
  attached: false,
  ...(kind === 'drug' && { drug: { typeId: '', typeCode: '', measurementId: '', measurementCode: '', amount: '' } }),
  ...(kind === 'weapon' && { weapon: '90' }),
});

/** What the report already says was found: seized drugs and drug equipment, and the offenses of each kind. */
export const kindsOnReport = (nibrs: Pick<IncidentNibrs, 'offenses' | 'property'>): KindFound[] => {
  const seized = (nibrs.property?.segments ?? [])
    .filter((s) => s.lossType === foundRoleValues.seized)
    .flatMap((s) => s.descriptions.map((d) => d.code));
  return kindsFound
    .filter(
      (k) =>
        nibrs.offenses.some((o) => o.offenseCode === k.offense) ||
        (k.id !== 'weapon' && seized.includes(foundDescriptions[k.id])),
    )
    .map((k) => k.id);
};

/** Whether a charge on the report is of another offense for the state report (E3): its codes are known, and none is this crime's. */
const isOutside = (charge: IncidentNibrs['charges'][number], crime: Crime) =>
  (charge.mappedCodeCount > 0 || charge.groupACandidates.length > 0) &&
  !charge.groupACandidates.some((o) => isPatternOffense(o.code, crime));

export function typeChange(
  nibrs: Pick<IncidentNibrs, 'offenses' | 'offenders' | 'charges' | 'property' | 'filledAnswers' | 'filledChargeIds'>,
  to: Pick<EntryChoice, 'pattern' | 'kind' | 'putsChargeOn' | 'charges'>,
  asked: TypeAnswers,
  from?: TypeNow,
): TypeChange {
  const crime = entryPattern(to.pattern)?.crime;
  const items = itemsOf(nibrs);
  const vehicleKind = vehicleKindOf(items);
  const own = to.putsChargeOn ? to.charges[0] : undefined;
  const { kindsFound: saidFound, ...said_ } = asked;
  const found = (saidFound ?? kindsOnReport(nibrs)).map(foundOfKind);
  // A stolen trailer takes no motor vehicle's charge, and a weapon no drug's, as on the entry page.
  const isOfAnother =
    own !== undefined &&
    ((crime === 'StolenVehicle' && isChargeOfAnother(own, { vehicleKind, ownMotor: '' })) ||
      (crime === 'DrugsOrWeapon' && isChargeOfNothingFound(own, { found })));
  const charge = isOfAnother ? undefined : own;
  const typesOwn = (chargeId: string) => (nibrs.filledChargeIds ?? []).includes(chargeId);
  const [removed, kept] = [nibrs.charges, nibrs.charges].map((all, at) =>
    all.filter((c) => (typesOwn(c.chargeId) && c.chargeId !== charge?.id) === (at === 0)),
  ) as [IncidentNibrs['charges'], IncidentNibrs['charges']];
  // The charge the report's type puts on, and the report has not: the officer took it off, and it stays off under any type
  // that names it, the report's own included.
  const takenOff = from?.putsChargeOn ? from.charges?.[0]?.id : undefined;
  const addCharge =
    charge && charge.id !== takenOff && !kept.some((c) => c.chargeId === charge.id) ? charge : undefined;

  const answers = {
    ...noCrimeAnswers,
    ...said_,
    found,
    items,
    anythingTaken: items.length > 0 ? 'yes' : '',
    vehicleKind,
    whoDidIt: offenderKnown(nibrs) ? 'known' : '',
  } as const;
  // With every charge the report then has of another offense, the new type fills in none, as on the entry page.
  const noOffense =
    crime !== undefined &&
    kept.length + (addCharge ? 1 : 0) > 0 &&
    kept.every((c) => isOutside(c, crime)) &&
    (!addCharge || addCharge.outsidePattern);
  const ctx = { typeKind: to.kind, noOffense };
  const why = crime && whyNoOffense(crime, answers, ctx);
  // Between two types of a theft from a car, the report's own offenses hold what the officer said was attached to it, which an
  // item on file does not say.
  const asNow =
    crime === 'VehicleBurglary' && entryPattern(from?.pattern ?? '')?.crime === crime
      ? [...new Set(nibrs.offenses.map((o) => o.offenseCode))].filter((code) => isPatternOffense(code, crime))
      : [];
  const codes = !crime || why ? [] : asNow.length > 0 ? asNow : crimeOffenses(crime, answers, ctx);

  const untouched = new Set(
    (nibrs.filledAnswers?.answers ?? []).filter((a) => a.answer === 'offense').map((a) => a.entryId),
  );
  const goes = (o: IncidentNibrs['offenses'][number]) => untouched.has(o.id) && !codes.includes(o.offenseCode);
  const said = (o: IncidentNibrs['offenses'][number]) => ({ id: o.id, code: o.offenseCode, name: o.offenseName });
  const named = (c: IncidentNibrs['charges'][number]) => ({ id: c.chargeId, name: c.offenseName });
  const keptOffenses = nibrs.offenses.filter((o) => !goes(o));
  // An offense of no page here may take any kind of item: nothing is said of what it takes.
  const mayTake = (offenseCode: string, item: StagedItem) =>
    offenseCode === vehicleTheft
      ? isMotorVehicle(item.descriptionCode)
      : isTheft(offenseCode) || isPatternOffense(offenseCode, 'Burglary')
        ? itemGoesWith(item.descriptionCode, [offenseCode])
        : !isPatternOffense(offenseCode, 'Assault') &&
          !isPatternOffense(offenseCode, 'Vandalism') &&
          !isPatternOffense(offenseCode, 'DrugsOrWeapon');
  const after = [...codes, ...keptOffenses.map((o) => o.offenseCode)];
  const damaged = (nibrs.property?.segments ?? []).some((s) => s.lossType === damagedLoss && s.descriptions.length > 0);
  return {
    removeOffenses: nibrs.offenses.filter(goes).map(said),
    removeCharges: removed.map(named),
    addCodes: codes.filter((code) => !nibrs.offenses.some((o) => o.offenseCode === code)),
    addCharge: addCharge && { id: addCharge.id, name: addCharge.name },
    keptOffenses: keptOffenses.map(said),
    keptCharges: kept.map(named),
    why,
    robberyBeside: robberyBeside(crime, answers) && !nibrs.offenses.some((o) => o.offenseCode === robbery),
    itemsWithNoOffense:
      crime !== undefined &&
      !asksTaken(crime) &&
      crime !== 'StolenVehicle' &&
      items.length > 0 &&
      keptOffenses.every((o) => isPatternOffense(o.offenseCode, crime)),
    itemsOfAnotherKind:
      (asksTaken(crime) || crime === 'StolenVehicle') &&
      codes.length > 0 &&
      items.some((item) => !after.some((code) => mayTake(code, item))),
    damageWithNoOffense:
      crime !== undefined &&
      crime !== 'Vandalism' &&
      damaged &&
      !keptOffenses.some((o) => isPatternOffense(o.offenseCode, 'Vandalism')),
    seizedWithNoOffense:
      crime !== undefined &&
      kindsOnReport({ offenses: [], property: nibrs.property }).some(
        (kind) => !after.includes(kindsFound.find((k) => k.id === kind)?.offense ?? ''),
      ),
  };
}

/** The state report's answers by the number of their data element, as the report's own editor words them. */
const elementWords: Record<string, string> = {
  '7': 'attempted or completed',
  '8': 'what the offender is suspected of using',
  '8A': 'bias',
  '9': 'the kind of place',
  '10': 'premises entered',
  '11': 'how they got in',
  '12': 'the criminal activity',
  '13': 'the weapon or force',
  '14': 'the property answer',
  '20': 'the drug types',
  '24': 'which victims it is connected to',
};

const listed = (words: readonly string[]) =>
  words.length < 2 ? words.join('') : `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;

/** What the server did, a sentence each: never more than its answer says, whatever the dialog had listed. */
export function changedLines(
  result: TypeChangeResult,
  before: Pick<IncidentNibrs, 'offenses' | 'charges'>,
  to: Pick<EntryChoice, 'charges'>,
): string[] {
  const code = (id: string) => before.offenses.find((o) => o.id === id)?.offenseCode;
  const chargeName = (id: string) =>
    before.charges.find((c) => c.chargeId === id)?.offenseName ?? to.charges.find((c) => c.id === id)?.name;
  const names = (offenseIds: readonly string[], chargeIds: readonly string[]) =>
    [...offenseIds.map(code), ...chargeIds.map(chargeName)].filter((name) => name !== undefined);
  const line = (verb: string, all: readonly string[]) => (all.length > 0 ? [`${verb}: ${listed(all)}.`] : []);
  return [
    ...line('Taken off', names(result.removedOffenseIds, result.removedChargeIds)),
    ...line('Put on', [...result.addedOffenses.map((o) => o.offenseCode), ...names([], result.addedChargeIds)]),
    ...line('Kept, since somebody changed it meanwhile', names(result.keptOffenseIds, result.keptChargeIds)),
    ...result.answersLeftBehind.map(
      (left) =>
        `Your answers that went with ${left.offenseCode}, and are on no other offense: ${listed(left.elements.map((e) => elementWords[e] ?? `data element ${e}`))}.`,
    ),
    ...(result.addedOffenses.length > 0
      ? [
          `Check ${listed(result.addedOffenses.map((o) => o.offenseCode))} in the NIBRS part: ${
            result.removedOffenseIds.length > 0
              ? 'what was filled in on the old offense is asked again there'
              : 'what else it needs is asked there'
          }.`,
        ]
      : []),
  ];
}

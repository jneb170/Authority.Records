// What the entry page fills in for the state report (roadmap 4.13, entry by type, E12 to E16, "Vehicle burglary", "Theft",
// "Vandalism" and, with assault.ts, burglary.ts, found.ts, fraud.ts and stolenVehicle.ts, "Assault or family violence", "Burglary", "Drugs or weapon found",
// "Fraud or identity theft" and "Stolen vehicle"),
// apart from the page so each rule has a test. Every answer here writes a field
// the report already has; the page lists as "filled in" only what these rules chose, and never an answer the officer gave. Bias
// and family violence are not here: they are asked and never filled in (E15), and so are a person's age, sex and race, a
// robbery, the circumstances of an aggravated assault, and what kind of victim an organization is.
import type { components } from '../../../api/schema.gen';
import {
  asksCircumstances,
  asksWeaponAndInjury,
  kindsOfAssault,
  noAssaultAnswers,
  relationshipOf,
  weaponCodes,
  type AssaultAnswers,
} from './assault';
import { countsPremises, methodOf, noBurglaryAnswers, type BurglaryAnswers } from './burglary';
import {
  activityOf,
  foundOffenses,
  kindsFound,
  noFoundAnswers,
  weaponsOf,
  type DrugFound,
  type FoundAnswers,
} from './found';
import { fraudOf, kindsOfFraud, noFraudAnswers, type FraudAnswers } from './fraud';
import { noVehicleAnswers, vehicleOffenses, vehicleTheft, type VehicleAnswers } from './stolenVehicle';

/** The patterns of a crime that have a page, by the server's name for each. */
export type Crime =
  'VehicleBurglary' | 'Theft' | 'Assault' | 'Vandalism' | 'Burglary' | 'Fraud' | 'StolenVehicle' | 'DrugsOrWeapon';

/**
 * The crimes that list what was lost: an assault has nothing, a stolen vehicle's page has the vehicle and nothing else, and what was
 * found (`found`) is nobody's loss and has a list of its own.
 */
export type ListingCrime = Exclude<Crime, 'Assault' | 'StolenVehicle' | 'DrugsOrWeapon'>;
export const listsItems = (crime: ItemsOf | undefined): crime is ListingCrime =>
  crime !== undefined &&
  crime !== 'Assault' &&
  crime !== 'StolenVehicle' &&
  crime !== 'DrugsOrWeapon' &&
  crime !== 'FoundProperty';

/** Whose items a page lists: a crime's, or those of a report of found property, which is no crime and nobody's loss. */
export type ItemsOf = Crime | 'FoundProperty';

/** Those that ask what was taken: vandalism asks what was damaged. */
export type TakingCrime = Exclude<ListingCrime, 'Vandalism'>;
export const asksTaken = (crime: ItemsOf | undefined): crime is TakingCrime =>
  listsItems(crime) && crime !== 'Vandalism';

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
  // An assault's one offense, in the same two ways; every assault is completed.
  { id: 'assault-type', answer: 'offense', kind: 'FromType', values: ['13A', '13B', '13C'] },
  { id: 'assault-kind', answer: 'offense', kind: 'FromEntries', values: ['13A', '13B', '13C'] },
  { id: 'assault-completed', answer: '7', kind: 'FromType', values: ['C'] },
  // One offense each, by the type alone. A theft inside a burglary is no second offense, a vehicle taken in one among it.
  { id: 'burglary-type', answer: 'offense', kind: 'FromType', values: ['220'] },
  { id: 'vandalism-type', answer: 'offense', kind: 'FromType', values: ['290'] },
  // A fraud's one offense, as a theft's: of the type's kind, or of the answer to "What kind of fraud?".
  // prettier-ignore
  { id: 'fraud-type', answer: 'offense', kind: 'FromType', values: ['26A', '26B', '26C', '26D', '26E', '26F', '26G'] },
  // prettier-ignore
  { id: 'fraud-kind', answer: 'offense', kind: 'FromEntries', values: ['26A', '26B', '26C', '26D', '26E', '26F', '26G'] },
  // A stolen vehicle's: 240 by the type, 23H for a kind that is no motor vehicle, and either by the answer about its motor.
  { id: 'vehicle-type', answer: 'offense', kind: 'FromType', values: ['240'] },
  { id: 'vehicle-kind', answer: 'offense', kind: 'FromEntries', values: ['240', '23H'] },
  // What was found: 35A with a drug on the list, 35B with drug equipment, 520 with a weapon; two or three of them may stand.
  { id: 'found-offense', answer: 'offense', kind: 'FromEntries', values: ['35A', '35B', '520'] },
  { id: 'attempted', answer: '7', kind: 'FromEntries', values: ['A', 'C'] },
  // These from "Kind of place"; or the chosen place's own premise type, which is any code of the same list.
  { id: 'place', answer: '9', kind: 'FromEntries', values: ['13', '18', '20'] },
  { id: 'place-store', answer: '9', kind: 'FromEntries', values: ['07', '08', '12', '24'] },
  { id: 'place-building', answer: '9', kind: 'FromEntries', values: ['05', '14', '19'] },
  { id: 'place-online', answer: '9', kind: 'FromEntries', values: ['58'] },
  { id: 'entry-method', answer: '11', kind: 'FromEntries', values: ['F', 'N'] },
  { id: 'nothing-taken', answer: '14', kind: 'FromEntries', values: ['1'] },
  { id: 'victim-offenses', answer: '24', kind: 'FromEntries', values: ['23F', '23G'] },
  { id: 'victim-theft', answer: '24', kind: 'FromEntries', values: ['23A', '23B', '23C', '23D', '23E', '23H'] },
  { id: 'victim-assault', answer: '24', kind: 'FromEntries', values: ['13A', '13B', '13C'] },
  { id: 'victim-burglary', answer: '24', kind: 'FromEntries', values: ['220'] },
  { id: 'victim-vandalism', answer: '24', kind: 'FromEntries', values: ['290'] },
  // prettier-ignore
  { id: 'victim-fraud', answer: '24', kind: 'FromEntries', values: ['26A', '26B', '26C', '26D', '26E', '26F', '26G'] },
  { id: 'victim-vehicle', answer: '24', kind: 'FromEntries', values: ['240', '23H'] },
  { id: 'victim-found', answer: '24', kind: 'FromEntries', values: ['35A', '35B', '520'] },
  // The victim of those three is society, by their definition: nobody on the page is (errors 080 and 465).
  { id: 'victim-society', answer: '25', kind: 'FromType', values: ['S'] },
  // The weapon found, on 520 alone: its plain words are in found.ts.
  // prettier-ignore
  { id: 'weapon-found', answer: '13', kind: 'FromEntries', values: ['12', '13', '14', '15', '11', '20', '30', '60', '90'] },
  // The page's plain words for each are in assault.ts. Several codes go in one value, joined with commas.
  { id: 'weapon', answer: '13', kind: 'FromEntries', values: ['99', '40', '85', '20', '12', '30', '35'] },
  { id: 'injury', answer: '33', kind: 'FromEntries', values: ['N', 'M', 'B', 'L', 'I', 'U', 'T', 'G', 'O'] },
  // prettier-ignore
  { id: 'relationship', answer: '35', kind: 'FromEntries', values: ['SE', 'BG', 'XS', 'XR', 'PA', 'CH', 'SB', 'OF', 'CO', 'FR', 'NE', 'AQ', 'ST', 'RU'] },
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
  burglary: '220',
  vandalism: '290',
  attempted: 'A',
  completed: 'C',
  individual: 'I',
  society: 'S',
  lossNone: '1',
  notUsing: 'N',
  biasNone: '88',
  biasUnknown: '99',
  otherOrUnknownPlace: '25',
  /** "Online": the internet itself was the place. */
  cyberspace: '58',
  /** Property description 38, Vehicle Parts/Accessories: the nearest there is to "attached to the car". */
  vehicleParts: '38',
} as const;

/** The offenses of these pages that ask about cargo theft (data element 2A). */
// prettier-ignore
const cargoTheftOffenses: readonly string[] = ['220', '23D', '23F', '23H', '240', '26A', '26B', '26C', '26E', '26F', '26G'];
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
  Assault: [...new Set(kindsOfAssault.map((k) => k.offense))],
  Vandalism: [codes.vandalism],
  Burglary: [codes.burglary],
  Fraud: kindsOfFraud.map((k) => k.offense),
  StolenVehicle: [vehicleTheft, '23H'],
  DrugsOrWeapon: kindsFound.map((k) => k.offense),
};
export const isPatternOffense = (offenseCode: string, crime: Crime) => offensesOf[crime].includes(offenseCode);
/** The offenses a page's items are held to: of what it files now, or, before a kind was said, of any it could file. */
export const itemOffenses = (crime: Crime, offenseCodes: readonly string[]) =>
  offenseCodes.length > 0 ? offenseCodes : offensesOf[crime];
/** Whether it is a theft of any kind, one from a car among them. */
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
 * motor vehicles and structures in no theft. A stolen vehicle is a vehicle on the report, with its VIN on its own record, so
 * a theft's page does not offer it as an item. A vehicle taken in a burglary is one of the burglary's items.
 */
const motorVehicles: readonly string[] = ['03', '05', '24', '28', '37'];
const structures: readonly string[] = ['29', '30', '31', '32', '33', '34', '35'];
/** And what nobody carries out of a shop; the second list, what nobody carries in a pocket or a purse either. */
const notFromAShop: readonly string[] = ['01', '12', '15', '18', '39'];
const norFromAPocket: readonly string[] = ['04', '66', '78'];
const notInATheft: readonly string[] = [...motorVehicles, ...structures];
const notTakenIn: Readonly<Record<string, readonly string[]>> = {
  '23A': [...notInATheft, ...notFromAShop, ...norFromAPocket],
  '23B': [...notInATheft, ...notFromAShop, ...norFromAPocket],
  '23C': [...notInATheft, ...notFromAShop],
  '220': structures,
  // Anything can be damaged: a car, a home, a shop's window.
  '290': [],
  // And anything can be got by a lie, a car or a home among it: the state's table refuses nothing to a fraud.
  ...Object.fromEntries(kindsOfFraud.map((k) => [k.offense, []])),
};
/** Whether an item of that kind goes with one of these offenses; with none of them known, as in any theft. */
export const itemGoesWith = (descriptionCode: string, offenseCodes: readonly string[] = []) =>
  offenseCodes.length === 0
    ? !notInATheft.includes(descriptionCode)
    : offenseCodes.some((code) => !(notTakenIn[code] ?? notInATheft).includes(descriptionCode));
/** A vehicle's VIN and plate are on its own record, never on an item; a building has neither make nor number. */
export const isMotorVehicle = (descriptionCode: string) => motorVehicles.includes(descriptionCode);
export const isStructure = (descriptionCode: string) => structures.includes(descriptionCode);

/** "Kind of place": each choice is one location type code (data element 9). "Other" opens the full list. */
export const kindsOfPlace = [
  { id: 'street', label: 'Street', locationType: '13' },
  { id: 'parkingLot', label: 'Parking lot or garage', locationType: '18' },
  { id: 'home', label: 'Home or driveway', locationType: '20' },
  { id: 'online', label: 'Online', locationType: '58' },
  { id: 'departmentStore', label: 'Department or discount store', locationType: '08' },
  { id: 'grocery', label: 'Grocery store', locationType: '12' },
  { id: 'convenienceStore', label: 'Convenience store', locationType: '07' },
  { id: 'specialtyStore', label: 'Other store', locationType: '24' },
  { id: 'office', label: 'Office or other business', locationType: '05' },
  { id: 'hotel', label: 'Hotel or motel room', locationType: '14' },
  { id: 'storage', label: 'Rented storage unit', locationType: '19' },
  { id: 'other', label: 'Other', locationType: undefined },
] as const;
export type KindOfPlace = '' | (typeof kindsOfPlace)[number]['id'];
const storeTypes: readonly string[] = ['07', '08', '12', '24'];
const buildingTypes: readonly string[] = ['05', '14', '19'];
/** Where a fraud is: online, or where the victim was when they were lied to. */
const fraudPlaces: readonly KindOfPlace[] = ['home', 'online', 'office', 'specialtyStore'];
/** Of the offenses of these pages, those the state takes at "Online" (error 205): a threat, damage, drugs or a weapon, and a fraud. */
// prettier-ignore
const onlineOffenses: readonly string[] = ['13C', '290', '35A', '35B', '520', '26A', '26B', '26C', '26D', '26E', '26F', '26G'];
/** Those done with a phone, a computer or an account whoever did it: by wire or phone, and by breaking into one. */
const computerOffenses: readonly string[] = ['26E', '26G'];
/**
 * Whether a phone or computer was used to do it (data element 8, C), as its offense or "Online" says. The usual answer, that nobody
 * seen is suspected of using anything, would then be wrong: the question is asked, and never answered for the officer.
 */
export const usedComputer = (offenseCode: string, locationType: string | null | undefined) =>
  computerOffenses.includes(offenseCode) || locationType === codes.cyberspace;
/** The same of "Used it" said of drugs or of their equipment (data element 12, U): whoever it was used drugs, seen or not. */
export const usedDrugs = (offenseCode: string, activities: readonly string[] | null | undefined) =>
  (offenseCode === '35A' || offenseCode === '35B') && (activities ?? []).includes('U');

/**
 * Whether the state report takes that kind of place for these offenses. "Online" said of a fraud is not filed on the theft the report
 * is changed to: the kind of place is asked again.
 */
export const takesPlace = (locationType: string | undefined, offenseCodes: readonly string[]) =>
  locationType !== codes.cyberspace || offenseCodes.some((code) => onlineOffenses.includes(code));
/** Where a burglary is: a building, so no street and no parking lot. */
const buildings: readonly KindOfPlace[] = ['home', 'office', 'convenienceStore', 'specialtyStore', 'hotel', 'storage'];
const stores: readonly KindOfPlace[] = ['departmentStore', 'grocery', 'convenienceStore', 'specialtyStore'];

/**
 * The choices a page offers: a shop's for what was taken from a shop, buildings for a burglary, "Online" among a fraud's, else a
 * home, a street and a parking lot. One answered already stays among them, so an answer that is saved is always seen, also after the
 * type or the kind of theft was changed; "Online" does not stay where the state does not take it. A garage or a shed at a home is the home (location type 20), and its driveway is no building.
 */
export const placesOffered = (crime: Crime, offenseCodes: readonly string[], chosen: KindOfPlace) => {
  const burglary = crime === 'Burglary';
  const fraud = crime === 'Fraud';
  const offered = burglary
    ? buildings
    : fraud
      ? fraudPlaces
      : offenseCodes.includes('23C')
        ? stores
        : (['street', 'parkingLot', 'home'] as readonly KindOfPlace[]);
  return kindsOfPlace
    .filter(
      (k) =>
        offered.includes(k.id) ||
        k.id === 'other' ||
        (k.id === chosen && takesPlace(k.locationType, itemOffenses(crime, offenseCodes))),
    )
    .map((k) =>
      k.id !== 'home' || !(burglary || fraud)
        ? k
        : { ...k, label: burglary ? 'Home, or its garage or shed' : 'The victim’s home' },
    );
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
  /** Of a drug found: which, and how much. */
  drug?: DrugFound | undefined;
  /** Of a weapon found: its code (data element 13). */
  weapon?: string | undefined;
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
export interface CrimeAnswers extends AssaultAnswers, BurglaryAnswers, FoundAnswers, FraudAnswers, VehicleAnswers {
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
  /** "What was damaged", with what it will cost as the value: a list of its own, since nothing taken is damaged by a change of type. */
  damaged: readonly StagedItem[];
  /** The items of a report of found property, which is no crime. Never what was found on somebody: that is `found`, drugs and weapons. */
  foundProperty: readonly StagedItem[];
  /** By `biasKey`: a vehicle burglary's by offense code, a theft's one answer under one key whatever kind it is. */
  bias: Readonly<Record<string, BiasAnswer>>;
  own: OwnAnswers;
}

export const noCrimeAnswers: CrimeAnswers = {
  ...noAssaultAnswers,
  ...noBurglaryAnswers,
  ...noFoundAnswers,
  ...noFraudAnswers,
  ...noVehicleAnswers,
  kindOfTheft: '',
  force: '',
  victimTypes: {},
  kindOfPlace: '',
  otherLocationType: '',
  whoDidIt: '',
  anythingTaken: '',
  items: [],
  damaged: [],
  foundProperty: [],
  bias: {},
  own: {},
};

/** Where each page keeps the items it lists: those that were damaged, found on somebody, found with no crime, or taken. */
const listOf = (of: ItemsOf) =>
  of === 'Vandalism'
    ? 'damaged'
    : of === 'DrugsOrWeapon'
      ? 'found'
      : of === 'FoundProperty'
        ? 'foundProperty'
        : 'items';

/** The items this page lists, whether or not they are saved. */
export const itemsHeld = (of: ItemsOf, a: Pick<CrimeAnswers, 'items' | 'damaged' | 'found' | 'foundProperty'>) =>
  a[listOf(of)];

/** The answers with that list in place of the one this page lists. */
export const withItems = (of: ItemsOf, a: CrimeAnswers, items: readonly StagedItem[]): CrimeAnswers => ({
  ...a,
  [listOf(of)]: items,
});

/**
 * Whether anything of a crime's page is answered: a report of no crime keeps it on the page and saves none of it. By what the answers
 * hold: a duplicate question answered, or an item taken off again, leaves a new list with nothing in it.
 */
export const holdsCrime = (a: CrimeAnswers) =>
  (Object.keys(noCrimeAnswers) as (keyof CrimeAnswers)[]).some(
    (key) => key !== 'foundProperty' && JSON.stringify(a[key]) !== JSON.stringify(noCrimeAnswers[key]),
  );

/** "Was anything taken?" as it stands: nobody took anything from where they did not get in. */
export const takenAnswer = (
  crime: TakingCrime,
  a: Pick<CrimeAnswers, 'anythingTaken' | 'gotIn'>,
): CrimeAnswers['anythingTaken'] => (crime === 'Burglary' && a.gotIn === 'no' ? 'no' : a.anythingTaken);

/** Whether the page puts items on the report as it is answered now: those of a "yes", and always what was damaged or found. */
export const savesItems = (crime: ItemsOf, a: Pick<CrimeAnswers, 'anythingTaken' | 'gotIn'>) =>
  crime === 'Vandalism' ||
  crime === 'DrugsOrWeapon' ||
  crime === 'FoundProperty' ||
  (asksTaken(crime) && takenAnswer(crime, a) === 'yes');

/** Whether the page was told that nothing was got away with: of a stolen vehicle, that nobody took it. */
export const nobodyGotAnything = (
  crime: Crime | undefined,
  a: Pick<CrimeAnswers, 'anythingTaken' | 'gotIn' | 'tookVehicle'>,
) => (crime === 'StolenVehicle' ? a.tookVehicle === 'no' : asksTaken(crime) && takenAnswer(crime, a) === 'no');

/** The items the one save puts on the report. */
export const itemsSaved = (
  crime: ItemsOf,
  a: Pick<CrimeAnswers, 'anythingTaken' | 'gotIn' | 'items' | 'damaged' | 'found' | 'foundProperty'>,
): readonly StagedItem[] => (savesItems(crime, a) ? itemsHeld(crime, a) : []);

/**
 * Whether anything of a theft is answered that an assault, vandalism and a stolen vehicle do not ask, and so do not save: the kind,
 * what was taken, the force and the cargo answer but on a stolen vehicle, which has both, or, on an assault, attempted or completed.
 * What is the same question on both, such as the kind of place, is not.
 */
export const holdsTheft = (
  a: Pick<CrimeAnswers, 'kindOfTheft' | 'force' | 'anythingTaken' | 'items' | 'own'>,
  crime: Exclude<Crime, TakingCrime>,
): boolean =>
  a.kindOfTheft !== '' ||
  (crime !== 'StolenVehicle' && a.force !== '') ||
  a.anythingTaken !== '' ||
  a.items.length > 0 ||
  (crime === 'Assault' && 'attempted' in a.own) ||
  (crime !== 'StolenVehicle' && 'cargoTheft' in a.own);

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
  /** The kind of theft, of assault or of fraud the type chose ahead. */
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
export const offenderRef = (personRef: string) => `offender-${personRef}`;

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

/** The offense of an assault, in the same way: of the type's kind, else of the answer to "What did they do?". */
export function assaultOffenses(a: Pick<CrimeAnswers, 'whatTheyDid'>, ctx: Pick<FillContext, 'typeKind'>): string[] {
  const kind = kindsOfAssault.find((k) => k.id === ctx.typeKind) ?? kindsOfAssault.find((k) => k.id === a.whatTheyDid);
  return kind ? [kind.offense] : [];
}

type OffenseAnswers = Pick<
  CrimeAnswers,
  'kindOfTheft' | 'kindOfFraud' | 'whatTheyDid' | 'anythingTaken' | 'items' | 'vehicleKind' | 'ownMotor' | 'found'
>;

/** The offenses the page is about, whether or not it may file them (`whyNoOffense`). */
export const crimeOffenses = (crime: Crime, a: OffenseAnswers, ctx: Pick<FillContext, 'typeKind'>): string[] => {
  switch (crime) {
    case 'Theft':
      return theftOffenses(a, ctx);
    case 'Assault':
      return assaultOffenses(a, ctx);
    case 'VehicleBurglary':
      return vehicleBurglaryOffenses(a);
    case 'Vandalism':
      return [codes.vandalism];
    case 'Burglary':
      return [codes.burglary];
    case 'Fraud': {
      const kind = fraudOf(a, ctx.typeKind);
      return kind ? [kind.offense] : [];
    }
    case 'StolenVehicle':
      return vehicleOffenses(a);
    case 'DrugsOrWeapon':
      return foundOffenses(a);
  }
};

/**
 * Whether the page asks about force or a threat: what tells these thefts from a robbery. Once answered it stays in view, also
 * where the kind of theft or the type is corrected afterwards: a Yes means a robbery on any of them, and is never dropped unsaid.
 * An assault does not ask it, since force is what an assault is, nor does vandalism: what was taken is on neither page. A stolen
 * vehicle's page asks it once somebody was there: a vehicle taken from a person by force is a robbery (120) and no 240.
 */
export const asksForce = (
  crime: Crime,
  offenseCodes: readonly string[],
  force: CrimeAnswers['force'],
  whoDidIt: WhoDidIt = '',
) =>
  crime === 'StolenVehicle'
    ? force !== '' || whoDidIt === 'known' || whoDidIt === 'seen'
    : asksTaken(crime) &&
      (force !== '' || (crime === 'Theft' && offenseCodes.some((code) => besideRobbery.includes(code))));

/**
 * Whether the page asks if whoever took the vehicle was ever allowed to use it: of somebody known. With a Yes the manual counts no
 * vehicle theft (it may be embezzlement, 270, or no crime of Group A), so no offense is filled in.
 */
export const asksPermission = (crime: Crime | undefined, a: Pick<CrimeAnswers, 'whoDidIt'>) =>
  crime === 'StolenVehicle' && a.whoDidIt === 'known';

/**
 * Whether a robbery belongs beside what the page files (ruled 31 December 2026): force or a threat against somebody, in a burglary.
 * They are two offenses, and one victim may have both (error 478 names no such pair), so the burglary is filed. The robbery is never
 * filled in: the page says that it is owed, and what it needs.
 */
export const robberyBeside = (crime: Crime | undefined, a: Pick<CrimeAnswers, 'force'>) =>
  crime === 'Burglary' && a.force === 'yes';

/**
 * Why the page fills in no offense, or undefined where it fills one in: a charge of another offense (E3), a theft, an assault or a
 * fraud whose kind nobody has said, a page with nothing found on its list, a stolen vehicle whose motor nobody has said, force or a threat, which makes a theft a robbery, or a
 * vehicle taken by somebody who once had permission. Neither of these two is ever filled in.
 */
export function whyNoOffense(
  crime: Crime,
  a: OffenseAnswers & Pick<CrimeAnswers, 'force' | 'whoDidIt' | 'hadPermission'>,
  ctx: Pick<FillContext, 'typeKind' | 'noOffense'>,
): 'charge' | 'kind' | 'force' | 'permission' | undefined {
  const offenseCodes = crimeOffenses(crime, a, ctx);
  // Before the kind: with either of these two, no kind of vehicle makes it an offense of this page.
  const vehicle = crime === 'StolenVehicle';
  if (vehicle && a.force === 'yes') return 'force';
  if (asksPermission(crime, a) && a.hadPermission === 'yes') return 'permission';
  if (offenseCodes.length === 0) return 'kind';
  if (a.force === 'yes' && asksTaken(crime) && !robberyBeside(crime, a)) return 'force';
  return ctx.noOffense ? 'charge' : undefined;
}

/** The crimes that are one offense whatever kind it is: their bias answer is kept under one key, so it stays when the kind is corrected. */
const oneOffense: Partial<Record<Crime, string>> = {
  Theft: 'theft',
  Assault: 'assault',
  Vandalism: 'vandalism',
  Burglary: 'burglary',
  Fraud: 'fraud',
  StolenVehicle: 'stolenVehicle',
  // Up to three offenses of one stop, with society as the victim of each: one answer serves them all.
  DrugsOrWeapon: 'drugsOrWeapon',
};

/** Where the bias answer of an offense is kept. */
export const biasKey = (crime: Crime, offenseCode: string) => oneOffense[crime] ?? offenseCode;
/** The offenses bias is asked of: each that has an answer of its own, and the first of those that share one. */
export const biasAskedOf = (crime: Crime, offenseCodes: readonly string[]) =>
  offenseCodes.filter((code, at) => offenseCodes.findIndex((o) => biasKey(crime, o) === biasKey(crime, code)) === at);

/**
 * The answers after "Change type" on the page (E10): every one the officer gave stays. A bias answer moves to the offense in
 * place of the one it was given for, as on a draft: the first to the first. It is moved, not copied, so an answer is under a
 * crime's own key only while that was the last crime the page asked about, also where a type that is no crime came between.
 */
export function answersAfterChange(a: CrimeAnswers, to: Crime | undefined): CrimeAnswers {
  if (!to) return a;
  const own = oneOffense[to];
  const target = own ?? vehicleBurglaryOffenses(a)[0];
  if (target === undefined || (own && a.bias[own]?.answer)) return a;
  const keys = [...Object.values(oneOffense), ...(own ? vehicleBurglaryOffenses(a) : [])];
  const was = keys.find((key) => key !== target && a.bias[key]?.answer);
  const given = was === undefined ? undefined : a.bias[was];
  if (was === undefined || !given) return a;
  return {
    ...a,
    bias: { ...Object.fromEntries(Object.entries(a.bias).filter(([key]) => key !== was)), [target]: given },
  };
}

/**
 * The location type the page fills in: the place's own, else the choice of "Kind of place". "Online" goes before the place's own: the
 * report still has the place, where the victim lives say, and it is not where a fraud on the internet was. With "Other" the officer
 * chooses the code itself from the full list, so it is their answer and nothing is filled in (never 25 by itself).
 */
export function filledLocationType(
  a: Pick<CrimeAnswers, 'kindOfPlace'>,
  ctx: Pick<FillContext, 'placePremiseType'>,
  offenseCodes: readonly string[],
): string | undefined {
  const said = kindsOfPlace.find((k) => k.id === a.kindOfPlace)?.locationType;
  const chosen = takesPlace(said, offenseCodes) ? said : undefined;
  return chosen === codes.cyberspace ? chosen : ctx.placePremiseType || chosen;
}

/** Whether the officer's own location type stands: not one these offenses do not take, given before the type was changed. */
const ownLocationType = (a: Pick<CrimeAnswers, 'own'>, offenseCodes: readonly string[]) =>
  'locationType' in a.own && takesPlace(a.own.locationType, offenseCodes);

/** The location type as the state report gets it: the officer's own, else what the page fills in, else the one chosen under "Other". */
export const locationTypeOf = (
  a: Pick<CrimeAnswers, 'kindOfPlace' | 'otherLocationType' | 'own'>,
  ctx: Pick<FillContext, 'placePremiseType'>,
  offenseCodes: readonly string[],
): string | undefined =>
  ownLocationType(a, offenseCodes)
    ? a.own.locationType
    : (filledLocationType(a, ctx, offenseCodes) ?? (a.kindOfPlace === 'other' ? a.otherLocationType : undefined));

/** Whether the page asks how many rooms or units: of a burglary, at a kind of place where the state counts them. */
export const asksPremises = (
  crime: Crime | undefined,
  a: Pick<CrimeAnswers, 'kindOfPlace' | 'otherLocationType' | 'own'>,
  ctx: Pick<FillContext, 'placePremiseType'>,
) => crime === 'Burglary' && countsPremises(locationTypeOf(a, ctx, [codes.burglary]));

/** Attempted or completed, as the page fills it in: every assault is completed, and so is damage that is listed, or something that was found. */
function filledAttempted(crime: Crime, a: CrimeAnswers): string | undefined {
  const said = { yes: codes.completed, no: codes.attempted, '': undefined };
  switch (crime) {
    case 'Assault':
      return codes.completed;
    case 'Vandalism':
      return a.damaged.length > 0 ? codes.completed : undefined;
    case 'Burglary':
      return said[a.gotIn];
    case 'StolenVehicle':
      return said[a.tookVehicle];
    case 'DrugsOrWeapon':
      return a.found.length > 0 ? codes.completed : undefined;
    default:
      return said[a.anythingTaken];
  }
}

const biasCodes = (bias: BiasAnswer | undefined): string[] =>
  bias?.answer === 'no'
    ? [codes.biasNone]
    : bias?.answer === 'unknown'
      ? [codes.biasUnknown]
      : bias?.answer === 'yes'
        ? [...bias.kinds]
        : [];

const placeRule = (locationType: string): FillRule =>
  locationType === codes.cyberspace
    ? 'place-online'
    : storeTypes.includes(locationType)
      ? 'place-store'
      : buildingTypes.includes(locationType)
        ? 'place-building'
        : 'place';

const victimRules = {
  Assault: 'victim-assault',
  Burglary: 'victim-burglary',
  Vandalism: 'victim-vandalism',
  Fraud: 'victim-fraud',
  StolenVehicle: 'victim-vehicle',
  DrugsOrWeapon: 'victim-found',
} as const;

/**
 * A crime page's answers for the state report. An answer the officer chose (`own`) is sent as theirs and is not on the
 * list, also when it holds what the page would have filled in: the list never compares values.
 */
export function crimeState(crime: Crime, a: CrimeAnswers, ctx: FillContext): StateAnswers {
  const offenseCodes = whyNoOffense(crime, a, ctx) ? [] : crimeOffenses(crime, a, ctx);
  const isAssault = crime === 'Assault';
  const offenseRule = (): Pick<Filled, 'rule' | 'kind'> => {
    if (isAssault)
      return ctx.typeKind ? { rule: 'assault-type', kind: 'FromType' } : { rule: 'assault-kind', kind: 'FromEntries' };
    if (crime === 'Burglary') return { rule: 'burglary-type', kind: 'FromType' };
    if (crime === 'Vandalism') return { rule: 'vandalism-type', kind: 'FromType' };
    if (crime === 'Theft')
      return ctx.typeKind ? { rule: 'theft-type', kind: 'FromType' } : { rule: 'theft-kind', kind: 'FromEntries' };
    if (crime === 'Fraud')
      return ctx.typeKind ? { rule: 'fraud-type', kind: 'FromType' } : { rule: 'fraud-kind', kind: 'FromEntries' };
    if (crime === 'StolenVehicle')
      return offenseCodes.includes(vehicleTheft) && a.vehicleKind !== 'Other'
        ? { rule: 'vehicle-type', kind: 'FromType' }
        : { rule: 'vehicle-kind', kind: 'FromEntries' };
    if (crime === 'DrugsOrWeapon') return { rule: 'found-offense', kind: 'FromEntries' };
    return a.anythingTaken === 'yes' && a.items.length > 0
      ? { rule: 'offense-items', kind: 'FromEntries' }
      : { rule: 'offense-type', kind: 'FromType' };
  };
  const filled: Filled[] = [];

  const attemptedFilled = filledAttempted(crime, a);
  const attemptedIsOwn = !isAssault && 'attempted' in a.own;
  const attempted = attemptedIsOwn ? a.own.attempted : attemptedFilled;
  const usesWeapons = isAssault && asksWeaponAndInjury(offenseCodes);
  const weapons = usesWeapons ? weaponCodes(a) : [];
  const placeFilled = filledLocationType(a, ctx, offenseCodes);
  const locationType = locationTypeOf(a, ctx, offenseCodes);
  const method = crime === 'Burglary' ? methodOf(a) : '';
  const premises = asksPremises(crime, a, ctx) ? Number(a.premisesEntered) : 0;
  const nobody = a.whoDidIt === 'nobody';
  const usingFilled =
    nobody &&
    !('suspectedOfUsing' in a.own) &&
    !offenseCodes.some((code) => usedComputer(code, locationType) || usedDrugs(code, activityOf(a, code)));
  const using = usingFilled ? [codes.notUsing] : [...(a.own.suspectedOfUsing ?? [])];

  const offenses = offenseCodes.map((code) => {
    const ref = offenseRef(code);
    filled.push({ ...offenseRule(), answer: 'offense', ref, value: code });
    if (isAssault)
      filled.push({ rule: 'assault-completed', answer: '7', ref, value: codes.completed, kind: 'FromType' });
    else if (attemptedFilled && !attemptedIsOwn)
      filled.push({ rule: 'attempted', answer: '7', ref, value: attemptedFilled, kind: 'FromEntries' });
    // One picked from the state's full list makes the whole answer the officer's.
    if (weapons.length > 0 && !a.otherWeapon)
      filled.push({ rule: 'weapon', answer: '13', ref, value: weapons.join(','), kind: 'FromEntries' });
    const found = code === '520' ? weaponsOf(a) : [];
    if (found.length > 0)
      filled.push({ rule: 'weapon-found', answer: '13', ref, value: found.join(','), kind: 'FromEntries' });
    if (placeFilled && !ownLocationType(a, offenseCodes))
      filled.push({
        rule: placeRule(placeFilled),
        answer: '9',
        ref,
        value: placeFilled,
        kind: 'FromEntries',
      });
    if (method) filled.push({ rule: 'entry-method', answer: '11', ref, value: method, kind: 'FromEntries' });
    if (usingFilled) filled.push({ rule: 'not-using', answer: '8', ref, value: codes.notUsing, kind: 'Usual' });
    // Nothing taken: the offense's own answer of None. What was taken is the items', and nothing of an item is listed. None
    // goes with an attempt alone (error 081), so it is not filled in beside another answer the officer chose; on a burglary it
    // goes with a completed one too, where they got in and took nothing.
    const nothingTaken =
      nobodyGotAnything(crime, a) && (crime === 'Burglary' || !attempted || attempted === codes.attempted);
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
        ...(method && { methodOfEntry: method }),
        ...(premises > 0 && { premisesEntered: premises }),
        ...(usesWeapons && { weapons: weapons.map((code) => ({ code, automatic: false })) }),
        ...(crime === 'DrugsOrWeapon' && { criminalActivities: activityOf(a, code) }),
        ...(found.length > 0 && { weapons: found.map((code) => ({ code, automatic: false })) }),
      },
      propertyLoss: nothingTaken ? codes.lossNone : null,
    };
  });

  // "Nobody saw anyone" is the unknown offender (00), and only that answer: a person seen is an offender with a number.
  const offenderRefs = nobody ? [] : ctx.suspectRefs;

  // A victim is the victim of an offense, so with none there is no victim to file either: both wait for the NIBRS part. An
  // organization is one of the kind the officer chose, and is filed once they have: the state report takes none without it.
  // Of drugs or a weapon it is society alone, whoever the page has: one entry, of no person.
  const isSociety = crime === 'DrugsOrWeapon';
  const society: VictimRequest[] = [];
  if (isSociety && offenseCodes.length > 0) {
    const ref = victimRef('society');
    filled.push({ rule: 'victim-found', answer: '24', ref, value: offenseCodes.join(','), kind: 'FromEntries' });
    filled.push({ rule: 'victim-society', answer: '25', ref, value: codes.society, kind: 'FromType' });
    society.push({ ref, details: { victimType: codes.society, offenseCodes: [...offenseCodes] } });
  }
  const people = (isSociety || offenseCodes.length === 0 ? [] : ctx.victimRefs).flatMap((personRef) => {
    const ref = victimRef(personRef);
    const organization = ctx.organizationRefs?.includes(personRef) === true;
    // An assault is a crime against a person: a business is not the victim of one.
    if (organization && isAssault) return [];
    const victimType = organization ? a.victimTypes[personRef] : codes.individual;
    if (!victimType) return [];
    const rule =
      crime === 'Theft' || crime === 'VehicleBurglary'
        ? offenseCodes.every((code) => isPatternOffense(code, 'VehicleBurglary'))
          ? 'victim-offenses'
          : 'victim-theft'
        : victimRules[crime];
    filled.push({ rule, answer: '24', ref, value: offenseCodes.join(','), kind: 'FromEntries' });
    if (!organization)
      filled.push({ rule: 'victim-type', answer: '25', ref, value: codes.individual, kind: 'FromEntries' });
    const details = { victimType, offenseCodes: [...offenseCodes] };
    if (!isAssault) return [{ ref, personRef, details }];

    const injuries = usesWeapons ? [...(a.injuries[personRef] ?? [])] : [];
    if (injuries.length > 0)
      filled.push({ rule: 'injury', answer: '33', ref, value: injuries.join(','), kind: 'FromEntries' });
    const known = offenderRefs.flatMap((suspect, at) => {
      // Somebody who is both cannot be related to themselves: that is the officer's to say, in the NIBRS part.
      const said = suspect === personRef ? undefined : relationshipOf(a, personRef, suspect);
      return said ? [{ ...said, offenderRef: offenderRef(suspect), number: String(at + 1).padStart(2, '0') }] : [];
    });
    // As the report stores them: each suspect's number, which the save gives in the order they are sent, with the code.
    if (known.length > 0 && known.every((k) => k.plain))
      filled.push({
        rule: 'relationship',
        answer: '35',
        ref,
        value: known.map((k) => k.number + k.code).join(','),
        kind: 'FromEntries',
      });
    const circumstances = asksCircumstances(offenseCodes) ? [...(a.circumstances[personRef] ?? [])] : [];
    return [
      {
        ref,
        personRef,
        details: { ...details, injuries, circumstances },
        relationships: known.map((k) => ({ offenderRef: k.offenderRef, code: k.code })),
      },
    ];
  });

  if (nobody) filled.push({ rule: 'nobody-seen', answer: '36', value: '00', kind: 'FromEntries' });
  const offenders = offenderRefs.map((personRef) => ({ ref: offenderRef(personRef), personRef, details: {} }));

  // The cargo answer goes with the last offense that asks it (E13), the officer's own included: the report takes none then.
  let cargoTheft: boolean | null = null;
  if (cargoAsked(offenseCodes, ctx)) {
    if ('cargoTheft' in a.own) cargoTheft = a.own.cargoTheft ?? null;
    else {
      cargoTheft = false;
      filled.push({ rule: 'not-cargo', answer: '2A', value: 'N', kind: 'Usual' });
    }
  }

  return { offenses, victims: [...society, ...people], offenders, unknownOffender: nobody, cargoTheft, filled };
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
  | { ask: 'familyViolence' }
  | { ask: 'kind' }
  | { ask: 'force' }
  | { ask: 'permission' }
  | { ask: 'premises' }
  | { ask: 'activity'; offenseCode: string }
  | { ask: 'victimType'; personRef: string }
  | { ask: 'bias'; offenseCode: string };

/** The questions not answered yet, in the page's order. With a charge of another offense, or a robbery, none hangs on an offense. */
export function openQuestions(crime: Crime, a: CrimeAnswers, ctx: FillContext): OpenQuestion[] {
  const why = whyNoOffense(crime, a, ctx);
  const permission = asksPermission(crime, a) && a.hadPermission === '' ? [{ ask: 'permission' } as const] : [];
  if (why === 'kind') return [{ ask: 'kind' }];
  if (why) return [];
  const offenseCodes = crimeOffenses(crime, a, ctx);
  return [
    ...permission,
    ...(a.force === '' && asksForce(crime, offenseCodes, a.force, a.whoDidIt) ? [{ ask: 'force' } as const] : []),
    ...(asksPremises(crime, a, ctx) && a.premisesEntered === '' ? [{ ask: 'premises' } as const] : []),
    ...(crime === 'DrugsOrWeapon'
      ? offenseCodes
          .filter((code) => activityOf(a, code).length === 0)
          .map((offenseCode) => ({ ask: 'activity' as const, offenseCode }))
      : []),
    ...ctx.victimRefs
      .filter(
        (ref) =>
          crime !== 'Assault' &&
          crime !== 'DrugsOrWeapon' &&
          ctx.organizationRefs?.includes(ref) &&
          !a.victimTypes[ref],
      )
      .map((personRef) => ({ ask: 'victimType' as const, personRef })),
    ...biasAskedOf(crime, offenseCodes)
      .filter((code) => {
        const bias = a.bias[biasKey(crime, code)];
        return !bias || bias.answer === '' || (bias.answer === 'yes' && bias.kinds.length === 0);
      })
      .map((offenseCode) => ({ ask: 'bias' as const, offenseCode })),
  ];
}

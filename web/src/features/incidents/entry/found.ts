// What the page of drugs or a weapon found asks beyond what every crime's does (roadmap 4.13, entry by type, "Drugs or weapon found"):
// each thing that was found, and what they were doing with it. Apart from the page and from fills.ts, which works out the state
// report's answers from these. The offenses follow the list both ways: a thing taken off takes its offense with it.
import type { StagedItem } from './fills';
import { factLimits } from '../../property/reportFacts';

/** What was found, each kind with its one offense. A robbery, an assault or a theft on the same stop is none of these. */
export const kindsFound = [
  { id: 'drug', offense: '35A' },
  { id: 'equipment', offense: '35B' },
  { id: 'weapon', offense: '520' },
] as const;
export type KindFound = (typeof kindsFound)[number]['id'];

/** The property descriptions (data element 15) of a drug and of drug equipment. A weapon's own is in `weaponsFound`. */
export const foundDescriptions = { drug: '10', equipment: '11' } as const;

/** What a kind is called on the page, before it is listed. */
export const foundLabels: Readonly<Record<KindFound, string>> = {
  drug: 'Drugs',
  equipment: 'Drug equipment',
  weapon: 'A weapon',
};

/**
 * "What kind of weapon?": each is one code of the weapon (data element 13), with the property description its item has, and how a
 * sentence says one. The commonest first.
 */
export const weaponsFound = [
  { code: '12', label: 'Handgun', description: '13', words: 'handgun' },
  { code: '13', label: 'Rifle', description: '13', words: 'rifle' },
  { code: '14', label: 'Shotgun', description: '13', words: 'shotgun' },
  { code: '15', label: 'Other firearm', description: '13', words: 'firearm' },
  { code: '11', label: 'Firearm, kind not known', description: '13', words: 'firearm' },
  { code: '20', label: 'Knife or other blade', description: '80', words: 'knife or other blade' },
  { code: '30', label: 'Club, knuckles or other blunt object', description: '80', words: 'club or other blunt object' },
  { code: '60', label: 'Explosive', description: '49', words: 'explosive' },
  { code: '90', label: 'Another weapon', description: '80', words: 'weapon' },
] as const;
const firearm = '13';
/** A firearm is told apart by its make, model and serial number; nothing of the kind is asked of any other weapon. */
export const isFirearmFound = (weapon: string) =>
  weaponsFound.some((w) => w.code === weapon && w.description === firearm);

/** Data element 13 takes no more than this many, and 12 the same for each offense. */
export const mostCodes = 3;

/** "What were they doing with it?" (data element 12), in plain words: the officer's answer, and never filled in. */
export const activityChoices = [
  { code: 'P', label: 'Had it, or hid it' },
  { code: 'U', label: 'Used it' },
  { code: 'D', label: 'Sold it or gave it out' },
  { code: 'T', label: 'Moved it from place to place' },
] as const;
/** The rest of them, one press away. */
export const otherActivities = [
  { code: 'B', label: 'Bought or received it' },
  { code: 'C', label: 'Grew or made it' },
  { code: 'O', label: 'Ran a place for it, or helped others with it' },
  { code: 'E', label: 'Used a child for it' },
] as const;
/** What is asked for each offense. */
export const activityQuestions: Readonly<Record<string, string>> = {
  '35A': 'What were they doing with the drugs?',
  '35B': 'What were they doing with the drug equipment?',
  '520': 'What were they doing with the weapon?',
};

/** Where the page's part and each of its questions stand: a question that holds "Save and submit" takes the focus. */
export const foundTitleId = 'entry-found-title';
export const activityId = (offenseCode: string) => `entry-activity-${offenseCode}`;

/** The measure (data element 22) of an amount nobody knows yet. */
export const notMeasured = 'XX';
/** "Number of plants", and the drugs the state report counts that way (data element 22, error 367): the save refuses it of any other. */
export const plantsMeasure = 'NP';
export const plantDrugs: readonly string[] = ['E', 'G', 'K'];
/** Whether that measure is one for that drug; with no drug chosen yet, every measure is. */
export const measureFits = (measureCode: string | undefined, drugCode: string | undefined) =>
  measureCode !== plantsMeasure || drugCode === undefined || plantDrugs.includes(drugCode);
/** More than three kinds at once (data element 20): the page lists each drug, and the state's own report counts them. */
export const overThreeKinds = 'X';

/** A drug of the list, with its amount as typed and its two choices of the agency's lists. */
export interface DrugFound {
  typeId: string;
  typeCode: string;
  measurementId: string;
  measurementCode: string;
  /** Empty with the measure "not reported". */
  amount: string;
}

/** What the page holds beyond what every crime's does. Kept when the type is changed, and filed by this page alone. */
export interface FoundAnswers {
  found: readonly StagedItem[];
  /** By offense: what they were doing with it. */
  activities: Readonly<Record<string, readonly string[]>>;
}
export const noFoundAnswers: FoundAnswers = { found: [], activities: {} };

const activitiesOf = (a: Pick<FoundAnswers, 'activities'>, offenseCode: string) => a.activities[offenseCode] ?? [];
/** Whether any of it is answered: another type of report keeps it on the page and saves none. */
export const holdsFound = (a: FoundAnswers) =>
  a.found.length > 0 || Object.values(a.activities).some((codes) => codes.length > 0);

export const kindOfFound = (item: Pick<StagedItem, 'drug' | 'weapon'>): KindFound =>
  item.drug ? 'drug' : item.weapon ? 'weapon' : 'equipment';

/** The offenses of what is listed, in the order of `kindsFound`; none until something is. */
export const foundOffenses = (a: Pick<FoundAnswers, 'found'>): string[] =>
  kindsFound.filter((k) => a.found.some((i) => kindOfFound(i) === k.id)).map((k) => k.offense);

/**
 * Whether the type's own charge is of none of what is listed: "possession of marijuana" where only a weapon was found. The type then
 * does not put it on, as on a stolen trailer (`isChargeOfAnother`). One whose offenses are not known, or are of no kind here, goes on.
 */
export const isChargeOfNothingFound = (
  charge: { nibrsCodes: readonly string[]; outsidePattern?: boolean | undefined },
  a: Pick<FoundAnswers, 'found'>,
) => {
  const offenses = foundOffenses(a);
  return (
    offenses.length > 0 &&
    !charge.outsidePattern &&
    charge.nibrsCodes.length > 0 &&
    !charge.nibrsCodes.some((code) => offenses.includes(code))
  );
};

/** The weapons for the state report, each kind once: two handguns are one answer. */
export const weaponsOf = (a: Pick<FoundAnswers, 'found'>): string[] =>
  [...new Set(a.found.map((i) => i.weapon).filter((code) => code !== undefined))].slice(0, mostCodes);

/** What they were doing with what an offense is about, as the state report gets it. */
export const activityOf = (a: Pick<FoundAnswers, 'activities'>, offenseCode: string): string[] => [
  ...activitiesOf(a, offenseCode),
];

/** An answer of an offense ticked or unticked; the fourth one is not taken. */
export const withActivity = (
  a: Pick<FoundAnswers, 'activities'>,
  offenseCode: string,
  code: string,
  on: boolean,
): FoundAnswers['activities'] => {
  const now = activitiesOf(a, offenseCode).filter((c) => c !== code);
  return { ...a.activities, [offenseCode]: on && now.length < mostCodes ? [...now, code] : now };
};

/** The answers with that shorter list: the last thing of a kind takes what they were doing with it along, as it takes its offense. */
export const withoutFound = (a: FoundAnswers, found: readonly StagedItem[]): FoundAnswers => {
  const offenses = foundOffenses({ found });
  return {
    found,
    activities: Object.fromEntries(Object.entries(a.activities).filter(([code]) => offenses.includes(code))),
  };
};

/** The agency's property roles what was found goes on the report in (`PropertyInvolvementRoles`, by their value). */
export const foundRoleValues = { seized: '6', evidence: 'EVIDENCE' } as const;
export interface FoundRoleIds {
  seized: string | undefined;
  evidence: string | undefined;
}
/**
 * Drugs and drug equipment are Seized, which the state report takes with their offenses. A weapon is Evidence, always: 520 takes no
 * property (error 081), so one listed as seized would be refused as soon as the drugs beside it were taken off.
 */
export const foundRoleId = (item: Pick<StagedItem, 'drug' | 'weapon'>, roles: FoundRoleIds) =>
  item.weapon ? roles.evidence : roles.seized;

/** The role the agency's list lacks for something listed, in words; undefined where it has them all. */
export const missingFoundRole = (found: readonly StagedItem[], roles: FoundRoleIds): string | undefined => {
  if (found.some((i) => !i.weapon) && !roles.seized) return 'seized property';
  return found.some((i) => i.weapon) && !roles.evidence ? 'evidence' : undefined;
};

/** One thing being typed in and not yet on the list: it holds the save, as an item does on the other pages. */
export interface TypedFound {
  kind: KindFound;
  drugTypeId: string;
  amount: string;
  measurementId: string;
  /** "Amount not known yet". */
  notWeighed: boolean;
  weapon: string;
  make: string;
  model: string;
  serialNumber: string;
  value: string;
}
export const emptyFound = (kind: KindFound): TypedFound => ({
  kind,
  drugTypeId: '',
  amount: '',
  measurementId: '',
  notWeighed: false,
  weapon: '',
  make: '',
  model: '',
  serialNumber: '',
  value: '',
});
/** Drug equipment has nothing that must be typed, so its open fields alone hold the save: it looks entered. */
export const holdsTypedFound = (typed: TypedFound | undefined) =>
  typed !== undefined &&
  (typed.kind === 'equipment' ||
    typed.notWeighed ||
    [
      typed.drugTypeId,
      typed.amount,
      typed.measurementId,
      typed.weapon,
      typed.make,
      typed.model,
      typed.serialNumber,
      typed.value,
    ].some((v) => v.trim() !== ''));

/** What is wrong with an amount, by the drug lines' own rule (reportFacts.ts); it is never guessed. */
export function amountProblem(amount: string): string | undefined {
  const typed = amount.trim();
  if (typed === '') return 'Enter how much there was, or tick “Amount not known yet”.';
  if (!/^\d{1,9}(\.\d{1,3})?$/.test(typed) || Number(typed) <= 0 || Number(typed) > factLimits.drugQuantityMax)
    return 'The amount is a number above 0 with at most three decimals.';
  return undefined;
}

/** A drug in the words of a sentence, by its code (data element 20): the state's list words a class, with examples. */
const drugWords: Readonly<Record<string, string>> = {
  A: 'crack cocaine',
  B: 'cocaine',
  C: 'hashish',
  D: 'heroin',
  E: 'marijuana',
  F: 'morphine',
  G: 'opium',
  H: 'a narcotic',
  I: 'LSD',
  J: 'PCP',
  K: 'a hallucinogen',
  L: 'amphetamine or methamphetamine',
  M: 'a stimulant',
  N: 'barbiturates',
  O: 'a depressant',
  U: 'a drug of a kind not known',
};
/** One and several of each measure (data element 22). */
const measureWords: Readonly<Record<string, readonly [string, string]>> = {
  GM: ['gram', 'grams'],
  KG: ['kilogram', 'kilograms'],
  OZ: ['ounce', 'ounces'],
  LB: ['pound', 'pounds'],
  FO: ['fluid ounce', 'fluid ounces'],
  GL: ['gallon', 'gallons'],
  LT: ['liter', 'liters'],
  ML: ['milliliter', 'milliliters'],
  DU: ['dosage unit', 'dosage units'],
  NP: ['plant', 'plants'],
};

/** "2.5 grams of marijuana", or "marijuana" where the amount is not known. */
export function drugInWords(drug: Pick<DrugFound, 'typeCode' | 'measurementCode' | 'amount'>): string {
  const what = drugWords[drug.typeCode] ?? 'a drug';
  const measure = measureWords[drug.measurementCode];
  const amount = Number(drug.amount);
  if (!measure || drug.amount.trim() === '' || !Number.isFinite(amount)) return what;
  return `${amount.toLocaleString('en-US', { maximumFractionDigits: 3 })} ${measure[amount === 1 ? 0 : 1]} of ${what}`;
}
/** Whether a drug's words say how much there was. */
export const isMeasured = (drug: Pick<DrugFound, 'measurementCode' | 'amount'> | undefined) =>
  drug !== undefined && measureWords[drug.measurementCode] !== undefined && drug.amount.trim() !== '';
/** Whether a drug's words take "were". */
export const isSeveral = (drug: Pick<DrugFound, 'measurementCode' | 'amount'>) =>
  isMeasured(drug) && Number(drug.amount) !== 1;

/** Several of those whose words do not just take an "s". */
const severalOf: Readonly<Record<string, string>> = {
  'knife or other blade': 'knives or other blades',
  'club or other blunt object': 'clubs or other blunt objects',
};

/** A weapon in the words of a sentence, by its code; never by its serial number (E18, rule 5). */
export const weaponWords = (code: string, several = false): string => {
  const words = weaponsFound.find((w) => w.code === code)?.words ?? 'weapon';
  return several ? (severalOf[words] ?? `${words}s`) : words;
};

/** What the list calls it, from its code: the record of one on file says "Firearms" alone. */
export const weaponLabel = (code: string): string => weaponsFound.find((w) => w.code === code)?.label ?? 'Weapon';

/** Something found, as a sentence reads it: what the page or a saved draft holds of it, and no number that tells it apart. */
export type FoundWords =
  | ({ kind: 'drug' } & Pick<DrugFound, 'typeCode' | 'measurementCode' | 'amount'>)
  | { kind: 'equipment' }
  | { kind: 'weapon'; code: string; make: string; model: string };

/** The commonest kinds of drug first, then the agency's list in its own order. */
export const drugsFirst: readonly string[] = ['E', 'L', 'B', 'A', 'D', 'K'];

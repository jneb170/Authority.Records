// An assault's own rules (roadmap 4.13, entry by type, "Assault or family violence"), pure and apart from the page: the offense
// from "What did they do?", and which of the page's plain answers is which code of the state report: the weapon or force (13),
// the injury (33) and what the victim is to each suspect (35). The officer chooses the class: nothing here works it out from
// an injury or a weapon, and the NIBRS check says where they disagree. Family violence is no part of it: that is asked and
// never filled in, preset or derived (E15), and nothing here reads or sets the state's indicator.

/** "What did they do?": each kind is one offense, by the server's name for it. */
export const kindsOfAssault = [
  { id: 'Threat', offense: '13C' },
  { id: 'HitPushedOrGrabbed', offense: '13B' },
  { id: 'ChokedOrSeriousRisk', offense: '13A' },
  { id: 'WeaponOrSeriousInjury', offense: '13A' },
] as const;
export type KindOfAssault = (typeof kindsOfAssault)[number]['id'];

export const aggravatedAssault = '13A';
export const simpleAssault = '13B';

/** The assaults that ask the weapon or force (13) and the injury (33); a threat (13C) takes neither. */
const weaponAndInjuryOffenses: readonly string[] = ['13A', '13B'];
export const asksWeaponAndInjury = (offenseCodes: readonly string[]) =>
  offenseCodes.some((code) => weaponAndInjuryOffenses.includes(code));
/** The one that asks the circumstances (31). */
export const asksCircumstances = (offenseCodes: readonly string[]) => offenseCodes.includes(aggravatedAssault);

/** One plain choice and the code it is. */
export interface CodedChoice {
  code: string;
  label: string;
}

/** The choice that opens the state's own full list: what is chosen there is the officer's own answer, never filled in. */
export const fromFullList = 'other';

/** "How does the victim know them?": what the victim is to the suspect, the way round the state asks it (35). */
export const waysKnown: readonly CodedChoice[] = [
  { code: 'SE', label: 'Husband or wife' },
  { code: 'BG', label: 'Boyfriend or girlfriend' },
  { code: 'XS', label: 'Former husband or wife' },
  { code: 'XR', label: 'Former boyfriend or girlfriend' },
  { code: 'PA', label: 'The victim is their parent' },
  { code: 'CH', label: 'The victim is their child' },
  { code: 'SB', label: 'Brother or sister' },
  { code: 'OF', label: 'Other family' },
  { code: 'CO', label: 'They live together, not as a couple' },
  { code: 'FR', label: 'Friend' },
  { code: 'NE', label: 'Neighbor' },
  { code: 'AQ', label: 'Acquaintance' },
  { code: 'ST', label: 'Stranger' },
  { code: 'RU', label: 'Nobody knows' },
];

/** "Was {victim} hurt?": every value of 33, in the page's words. */
export const injuriesAsked: readonly CodedChoice[] = [
  { code: 'N', label: 'No injury' },
  { code: 'M', label: 'Minor injury: a bruise, a scrape, a small cut' },
  { code: 'B', label: 'Broken bones' },
  { code: 'L', label: 'Deep cut' },
  { code: 'I', label: 'Internal injury, possible' },
  { code: 'U', label: 'Knocked out, or passed out' },
  { code: 'T', label: 'Lost teeth' },
  { code: 'G', label: 'Gunshot wound' },
  { code: 'O', label: 'Another serious injury' },
];

/** "Was a weapon or force used?": the commonest of 13; the rest are in the state's full list. */
export const weaponsAsked: readonly CodedChoice[] = [
  { code: '99', label: 'None' },
  { code: '40', label: 'Hands, fists, feet or teeth' },
  { code: '85', label: 'Choking, strangling or smothering' },
  { code: '20', label: 'Knife or something sharp' },
  { code: '12', label: 'Handgun' },
  { code: '30', label: 'Something heavy or blunt' },
  { code: '35', label: 'A vehicle' },
];

/** The codes that say there was none: chosen, any other goes. */
const noneCodes: readonly string[] = ['99', 'N'];
export const saysNone = (code: string) => noneCodes.includes(code);
/** As many of each as the state report takes. */
export const mostWeapons = 3;
export const mostInjuries = 5;
export const mostCircumstances = 2;

/** The codes ticked after one box is ticked or taken off: "None" stands alone, and no more than the state report takes. */
export function withCode(now: readonly string[], code: string, on: boolean, most: number): string[] {
  const others = now.filter((c) => c !== code);
  if (!on) return others;
  if (saysNone(code)) return [code];
  const kept = others.filter((c) => !saysNone(c));
  return kept.length < most ? [...kept, code] : kept;
}

/** What an assault's page holds beyond what every crime's does. Kept when the type is changed, and filed by an assault alone. */
export interface AssaultAnswers {
  /** "What did they do?", where the type has not chosen one. */
  whatTheyDid: '' | KindOfAssault;
  /** "How does the victim know them?", by `pairKey`: a code of `waysKnown`, or `fromFullList`. */
  known: Readonly<Record<string, string>>;
  /** With `fromFullList`: the code chosen there. */
  knownOther: Readonly<Record<string, string>>;
  /** By the victim's key: codes of 33. */
  injuries: Readonly<Record<string, readonly string[]>>;
  /** Codes of `weaponsAsked`. */
  weapons: readonly string[];
  /** One more from the state's full list, or empty. */
  otherWeapon: string;
  /** By the victim's key: codes of 31, always the officer's own. */
  circumstances: Readonly<Record<string, readonly string[]>>;
}

export const noAssaultAnswers: AssaultAnswers = {
  whatTheyDid: '',
  known: {},
  knownOther: {},
  injuries: {},
  weapons: [],
  otherWeapon: '',
  circumstances: {},
};

/** Whether any of them is answered: another type of report keeps them on the page and saves none. */
export const holdsAssault = (a: AssaultAnswers) =>
  a.whatTheyDid !== '' ||
  a.otherWeapon !== '' ||
  a.weapons.length > 0 ||
  Object.values(a.known).some(Boolean) ||
  [...Object.values(a.injuries), ...Object.values(a.circumstances)].some((codes) => codes.length > 0);

/**
 * The answers about the victims on the page that these offenses do not ask, in the page's words: a threat takes no injury and
 * no weapon, and only an aggravated assault takes what led to it. They stay on the page and are not saved, which it says.
 */
export function notAskedOf(
  a: AssaultAnswers,
  offenseCodes: readonly string[],
  victimRefs: readonly string[],
): string[] {
  const holds = (of: Readonly<Record<string, readonly string[]>>) =>
    victimRefs.some((ref) => (of[ref]?.length ?? 0) > 0);
  const takesHarm = asksWeaponAndInjury(offenseCodes);
  return [
    ...(!takesHarm && holds(a.injuries) ? ['whether somebody was hurt'] : []),
    ...(!takesHarm && weaponCodes(a).length > 0 ? ['the weapon or force'] : []),
    ...(!asksCircumstances(offenseCodes) && holds(a.circumstances) ? ['what led to it'] : []),
  ];
}

export const pairKey = (victimRef: string, suspectRef: string) => `${victimRef} ${suspectRef}`;

/** What the victim is to that suspect, as a code of 35; undefined while nobody has said. */
export function relationshipOf(
  a: Pick<AssaultAnswers, 'known' | 'knownOther'>,
  victimRef: string,
  suspectRef: string,
): { code: string; plain: boolean } | undefined {
  const key = pairKey(victimRef, suspectRef);
  const plain = a.known[key];
  const code = plain === fromFullList ? a.knownOther[key] : plain;
  return code ? { code, plain: plain !== fromFullList } : undefined;
}

/** The weapons or force as the state report gets them, the officer's pick from the full list last. */
export const weaponCodes = (a: Pick<AssaultAnswers, 'weapons' | 'otherWeapon'>): string[] => [
  ...a.weapons,
  ...(a.otherWeapon && !a.weapons.includes(a.otherWeapon) ? [a.otherWeapon] : []),
];

/**
 * The answers with an entry that went into another one, as the same record on file: what was said of it is said of that one,
 * unless that has an answer of its own (`joinedVictimTypes`' rule).
 */
export function joinedAssault(
  a: AssaultAnswers,
  people: readonly { ref: string; joined?: readonly string[] | undefined }[],
): AssaultAnswers {
  const into = new Map(people.flatMap((p) => (p.joined ?? []).map((ref) => [ref, p.ref] as const)));
  if (into.size === 0) return a;
  const now = (ref: string) => into.get(ref) ?? ref;
  // One taken back is no answer: an empty choice, or a list with every box taken off again.
  const moved = <T extends string | readonly string[]>(
    all: Readonly<Record<string, T>>,
    keyOf: (key: string) => string,
  ) => {
    // Moved, not copied: a later save must not bring back what the officer has taken off since.
    const next: Record<string, T> = Object.fromEntries(Object.entries(all).filter(([key]) => keyOf(key) === key));
    for (const [key, value] of Object.entries(all)) if (!next[keyOf(key)]?.length) next[keyOf(key)] = value;
    return next;
  };
  const pair = (key: string) => key.split(' ').map(now).join(' ');
  return {
    ...a,
    known: moved(a.known, pair),
    knownOther: moved(a.knownOther, pair),
    injuries: moved(a.injuries, now),
    circumstances: moved(a.circumstances, now),
  };
}

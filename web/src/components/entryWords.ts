// The words for an agency's "What happened?" list (roadmap 4.13, entry by type): its two groups, and the patterns, kinds and
// optional parts as the server names them. The Entry types screen and the officer's entry pages both say them, so they live
// here. Which patterns, kinds and parts there are is read from the server and never listed here: a name without words is
// shown spelt out ("FromBuilding" as "From building"), so one added on the server shows before its words are written.

/** The two groups of the list, in the order an officer sees them. */
export const groups = [
  { id: 'Crime', label: 'What happened?' },
  { id: 'NoCrime', label: 'No crime, but worth a report' },
] as const;

/** A name spelt out: "SuspectVehicle" as "Suspect vehicle". */
export function spelt(name: string) {
  const words = name
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/([A-Z])([A-Z][a-z])/g, '$1 $2')
    .toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

const patternWords: Record<string, string> = {
  Theft: 'Theft',
  VehicleBurglary: 'Vehicle burglary',
  Assault: 'Assault or family violence',
  Vandalism: 'Vandalism',
  Burglary: 'Burglary',
  StolenVehicle: 'Stolen vehicle',
  DrugsOrWeapon: 'Drugs or weapon found',
  Fraud: 'Fraud or identity theft',
  MissingPerson: 'Missing person or runaway',
  FoundProperty: 'Found property',
  WelfareCheck: 'Welfare check',
  Information: 'Other information report',
};

/** The kinds in the entry page's words (the specification's "What each pattern asks"), by pattern and the kind's code. */
const kindWordsByPattern: Record<string, Record<string, string>> = {
  Theft: {
    Shoplifting: 'From a shop’s shelves',
    FromBuilding: 'From inside a building',
    FromVehicle: 'From a car',
    VehiclePart: 'A part of a car',
    FromPocket: 'From a pocket',
    PurseSnatched: 'A purse or bag snatched',
    CoinMachine: 'From a coin machine',
    Other: 'Anything else, a yard or a porch among them',
  },
  Assault: {
    Threat: 'Threatened, with no weapon shown and no attack',
    HitPushedOrGrabbed: 'Hit, pushed or grabbed, with no weapon and no serious injury',
    ChokedOrSeriousRisk: 'Choked or strangled, or did something that could have caused a serious injury',
    WeaponOrSeriousInjury: 'Used or showed a weapon, or caused a serious injury',
  },
  Fraud: {
    FalseStory: 'A trick or false story',
    CardOrCashMachine: 'A card or a cash machine',
    Impersonation: 'Pretending to be someone',
    BenefitClaim: 'A benefit claim',
    WireOrPhone: 'By wire or phone',
    IdentityUsed: 'Somebody’s identity used',
    AccountBrokenInto: 'A computer or account broken into',
  },
};

const partWords: Record<string, string> = {
  VictimVehicle: 'The vehicle it was taken from',
  SuspectVehicle: 'Suspect vehicle',
  Witness: 'Witness',
  Files: 'Photographs and files',
  Evidence: 'Evidence',
  Arrest: 'Arrest',
  Pseudonym: 'The victim’s choice of a pseudonym',
};

export const patternLabel = (pattern: string) => patternWords[pattern] ?? spelt(pattern);
export const partLabel = (part: string) => partWords[part] ?? spelt(part);
export const groupLabel = (group: string) => groups.find((g) => g.id === group)?.label ?? spelt(group);

/** A kind in the entry page's words, without its code: "From a shop’s shelves". */
export const kindWords = (pattern: string | undefined, code: string) =>
  kindWordsByPattern[pattern ?? '']?.[code] ?? spelt(code);

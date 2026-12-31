// The patterns that have an entry page (roadmap 4.13, entry by type, "What each pattern asks"). A type on any other
// pattern opens the blank report until its page is built, so the list never leads to a page that is not there.
import type { Crime } from './fills';

export interface EntryPattern {
  /** Under the narrative: the usual facts that have no field of their own (E8). */
  narrativeHint: string;
  /** A crime pattern: its own questions, the block "For the state report" and the sentences. */
  crime?: Crime;
  /** What that crime is called in a sentence, with its article: "is not a vehicle burglary for the state report" (E3). A type has its own name. */
  crimeName?: string;
  /** The page's own words for the two occurred times. */
  whenLabels?: { occurredOn: string; occurredTo: string };
  /** What waits for the saved report, in the line that ends the page. */
  addedAfter?: string;
}

const pages: Record<string, EntryPattern> = {
  // A theft of any kind but one from a car, which has its own page: where, when, from whom, what they got away with.
  Theft: {
    narrativeHint: 'How it was done, any cameras, who you spoke to, and what you did.',
    crime: 'Theft',
    crimeName: 'a theft',
    whenLabels: { occurredOn: 'When it happened, or last seen', occurredTo: 'Found missing' },
    addedAfter: 'A suspect’s vehicle, files and evidence are added after the first save.',
  },
  // An assault of any kind, family violence or not: the family violence question first, then who, what was done, when and where.
  Assault: {
    narrativeHint: 'What was said and done, the injuries you saw, who you spoke to, and what you did.',
    crime: 'Assault',
    crimeName: 'an assault',
    addedAfter:
      'Photographs and files, an arrest, evidence, a vehicle, and the victim’s choice of a pseudonym are added after the first save.',
  },
  // Damage to anybody's property: where, when, whose, what was damaged and what it will cost.
  Vandalism: {
    narrativeHint: 'What was done and with what, any cameras, who you spoke to, and what you did.',
    crime: 'Vandalism',
    crimeName: 'vandalism',
    whenLabels: { occurredOn: 'When it happened, or last seen fine', occurredTo: 'Found damaged' },
    addedAfter:
      'Photographs and files, a suspect’s vehicle, the damaged car’s own record and evidence are added after the first save.',
  },
  // A building entered to commit a crime in it: whether they got in and how, where, when, who, what was taken.
  Burglary: {
    narrativeHint: 'Where and how they got in, any alarm or cameras, who you spoke to, and what you did.',
    crime: 'Burglary',
    crimeName: 'a burglary',
    whenLabels: { occurredOn: 'Last seen fine', occurredTo: 'Found' },
    addedAfter: 'A suspect’s vehicle, a taken vehicle’s own record, files and evidence are added after the first save.',
  },
  // Something got by a lie: what kind it was, who lost what, when it happened and when it was found out.
  Fraud: {
    narrativeHint:
      'What they were told and how, how it was paid, who you spoke to, and what you did. Leave out full account and card numbers.',
    crime: 'Fraud',
    crimeName: 'a fraud',
    whenLabels: { occurredOn: 'When it happened, or began', occurredTo: 'Found out' },
    addedAfter: 'Statements, messages and other files, and evidence are added after the first save.',
  },
  // A vehicle taken, or tried for: which one, whether it was taken and found, where from, when, and whether they were ever allowed to use it.
  StolenVehicle: {
    narrativeHint:
      'Whether it was locked, where the keys are, who else may use it and any payments owed on it, any cameras or tracker, and what you did.',
    crime: 'StolenVehicle',
    crimeName: 'a stolen vehicle',
    whenLabels: { occurredOn: 'Last seen', occurredTo: 'Found missing' },
    addedAfter:
      'The stolen status on the vehicle’s own record, statements and other files are added after the first save. This page enters nothing in the state or national files.',
  },
  // Drugs, drug equipment or a weapon that was found: what, who had it, when and where. The arrest and the evidence come with the save.
  DrugsOrWeapon: {
    narrativeHint:
      'Why you were there and why you searched, where each thing was, what was said, any field test, and what you did.',
    crime: 'DrugsOrWeapon',
    crimeName: 'a drug or weapon offense',
    whenLabels: { occurredOn: 'When it was found', occurredTo: 'Until' },
    addedAfter:
      'The arrest and taking the evidence in come after the first save, and so do a vehicle, files, and any other offense on the same stop, such as a theft or an assault.',
  },
  // "Today's short form, with the header": a description, when, where, who.
  Information: { narrativeHint: 'In your own words, with who you spoke to.' },
  // A theft from a car: where, when, who, what was taken. How they got in has no field, so the hint asks for it.
  VehicleBurglary: {
    narrativeHint: 'How they got in, any cameras, who you spoke to, and what you did.',
    crime: 'VehicleBurglary',
    crimeName: 'a vehicle burglary',
    whenLabels: { occurredOn: 'Last seen fine', occurredTo: 'Found' },
    addedAfter: 'The car it was taken from, a suspect’s vehicle, files and evidence are added after the first save.',
  },
};

/** The patterns that have a page, by the server's name for each. */
export const patternsWithPage: readonly string[] = Object.keys(pages);

export const entryPattern = (pattern: string): EntryPattern | undefined => pages[pattern];

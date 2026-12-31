// The patterns that have an entry page (roadmap 4.13, entry by type, "What each pattern asks"). A type on any other
// pattern, one this version does not know, opens the blank report: the list never leads to a page that is not there.
import type { Crime } from './fills';
import type { NoCrime } from './noCrime';

export interface EntryPattern {
  /** Under the narrative: the usual facts that have no field of their own (E8). */
  narrativeHint: string;
  /** A crime pattern: its own questions, the block "For the state report" and the sentences. */
  crime?: Crime;
  /** A pattern of no crime with words, roles or a list of its own; Information has none. */
  noCrime?: NoCrime;
  /** What that crime is called in a sentence, with its article: "is not a vehicle burglary for the state report" (E3). A type has its own name. */
  crimeName?: string;
  /** The page's own words for the two occurred times. */
  whenLabels?: { occurredOn: string; occurredTo: string };
  /** And their help, where the usual words speak of a crime and of what the state report takes. */
  whenHelps?: { occurredOn: string; occurredTo: string };
  /** And for the parts about the people and about the time and the place, where a page of no crime asks for somebody or somewhere in particular. */
  whoTitle?: string;
  whenTitle?: string;
  /** Family violence is one press away, as it is on every crime's page but an assault's, which asks it first. */
  offersViolence?: boolean;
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
  // Somebody missing, a runaway among them: who, when and where they were last seen, and who reported it. No offense. The page never
  // says that anybody was entered in the state or national files: it cannot know.
  MissingPerson: {
    narrativeHint:
      'How the person who reported it knows them, where they may have gone and with whom, any phone or vehicle, medical needs, who saw them last, who you spoke to, and what you did.',
    noCrime: 'MissingPerson',
    whoTitle: 'Who is missing, and who reported it',
    whenTitle: 'When and where they were last seen',
    whenLabels: { occurredOn: 'Last seen', occurredTo: 'Noticed missing' },
    whenHelps: {
      occurredOn: 'The last time anybody saw them, as near as it is known. Leave it blank where nobody can say.',
      // The server takes no second time without the first (Incident.EnsureTimesInOrder).
      occurredTo:
        'When somebody first knew that they were gone, if that was later. With “Last seen” blank, it goes in the narrative instead.',
    },
    addedAfter:
      'A photograph and other files, a vehicle, and the rest of what is known of them, on their name record, are added after the first save. This page enters nobody in the state or national files.',
  },
  // Something found and handed over or picked up: what, where and when, and who found it. No offense, and nobody's loss.
  FoundProperty: {
    narrativeHint:
      'How it was found, what is in it or on it, what you did to find its owner, and what you did with it. Leave out full account and card numbers.',
    noCrime: 'FoundProperty',
    whoTitle: 'Who found it, if they gave a name',
    whenTitle: 'When and where it was found',
    whenLabels: { occurredOn: 'When it was found', occurredTo: 'Until' },
    whenHelps: {
      occurredOn:
        'When the finder came across it, which is before they reported it. When you picked it up goes in the narrative.',
      occurredTo: 'Only where it was found over a stretch of time. Leave it blank when it was found at one time.',
    },
    addedAfter: 'Taking it in, photographs and files, and a vehicle come after the first save.',
  },
  // Somebody checked on: who, who asked, where and when. How it ended is the narrative.
  WelfareCheck: {
    narrativeHint:
      'Why the check was asked for, when you got there and how you found them, who you spoke to, any help you called, and how it ended.',
    noCrime: 'WelfareCheck',
    whoTitle: 'Who was checked on, and who asked',
    whenTitle: 'When and where',
    // The check comes after it was asked for, and no time of the form may follow "Reported on" from the start: so neither asks for it.
    whenLabels: { occurredOn: 'Last heard from', occurredTo: 'Became worried' },
    whenHelps: {
      occurredOn:
        'The last time anybody saw or heard from them, if whoever asked can say. Leave it blank otherwise. When you got there goes in the narrative.',
      occurredTo:
        'When somebody first became worried, if that is known. With “Last heard from” blank, it goes in the narrative instead.',
    },
    offersViolence: true,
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

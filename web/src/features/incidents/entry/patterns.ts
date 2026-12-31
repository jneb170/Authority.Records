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

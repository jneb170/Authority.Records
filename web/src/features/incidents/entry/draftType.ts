// The one word the header of a draft takes from the type it began from (roadmap 4.13, entry by type, E5: a draft's screen reads it).
// Here, not in the header's words, because only entry reads the type (EntryTypeAccessTests).
import type { Incident } from '../api';

/** The patterns that are no crime, so a draft begun from one owes no offense. */
const noCrimePatterns: readonly string[] = ['MissingPerson', 'FoundProperty', 'WelfareCheck', 'Information'];

/** Whether a draft began from a type that is a crime: it owes an offense, whoever is on it. Never past Draft. */
export function isCrimeDraft(incident: Pick<Incident, 'entryType'>): boolean {
  return Boolean(incident.entryType) && noCrimeDraftName(incident) === undefined;
}

/** The type's name on a draft begun from a type that is no crime; undefined otherwise, and always past Draft. */
export function noCrimeDraftName(incident: Pick<Incident, 'entryType'>): string | undefined {
  const type = incident.entryType;
  return type && noCrimePatterns.includes(type.pattern) ? type.name : undefined;
}

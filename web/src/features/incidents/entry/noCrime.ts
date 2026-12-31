// The three patterns of no crime that have words and rules of their own (roadmap 4.13, entry by type, "The four that are no crime"):
// a missing person, found property and a welfare check. The fourth, Information, is the page's short form and has none. Apart from the
// page so each rule has a test. Nothing here files anything for the state report, and nothing says that an entry was made in the
// state or national files: this product neither makes one nor knows of it.
import type { components } from '../../../api/schema.gen';
import { ageOn } from '../../../time/wallClock';
import type { StagedPerson } from './startRequest';

export type NoCrime = 'MissingPerson' | 'FoundProperty' | 'WelfareCheck';

export type MissingPersonEntryLaw = components['schemas']['MissingPersonEntryLaw'];

/** The roles of a person who is missing, by the value the agency's list holds for each: a runaway is a missing child too. */
export const missingRoleValues: readonly string[] = ['MissingPerson', 'Runaway'];
/** Whoever told the officer; and somebody the report is about in no other role, as whoever was checked on is. */
export const reportedByRole = 'ReportingParty';
export const checkedOnRole = 'Involved';
/** The role of found property on a report (`PropertyInvolvementRole`): no loss for the state report. */
export const foundItemRole = 'FOUND';

/** The roles each page gives in one press, the one it is about first. */
export const noCrimeRoles: Readonly<Record<NoCrime, readonly { label: string; values: readonly string[] }[]>> = {
  MissingPerson: [
    { label: 'Missing', values: ['MissingPerson'] },
    { label: 'Runaway', values: ['Runaway'] },
    { label: 'Parent or guardian, and reported it', values: ['ParentGuardian', reportedByRole] },
    { label: 'Reported it', values: [reportedByRole] },
  ],
  FoundProperty: [
    { label: 'Reported it', values: [reportedByRole] },
    { label: 'Owner', values: ['Owner'] },
  ],
  WelfareCheck: [
    { label: 'Checked on', values: [checkedOnRole] },
    { label: 'Asked for the check', values: [reportedByRole] },
  ],
};

/**
 * What is commonest to be found, by its property description (data element 15), in the order the list begins with: a purse or wallet,
 * a phone, a bicycle, money, jewelry, a firearm, identity documents, a card.
 */
export const foundFirst: readonly string[] = ['25', '75', '04', '20', '17', '13', '65', '09'];

/** The date of birth the page holds of somebody, `yyyy-mm-dd`; undefined where it has none. */
const bornOn = (p: Pick<StagedPerson, 'nameId' | 'fresh' | 'filedBirth'>) =>
  (p.nameId ? (p.filedBirth ?? p.fresh?.dateOfBirth) : p.fresh?.dateOfBirth) || undefined;

/** Which article a missing person's report is under: by their age, or either while an age is not known or two of them differ. */
export type ArticleOf = 'child' | 'adult' | 'either';

/**
 * By the age of everybody missing on the day the report was received, a calendar date on the agency's clock. The role decides nothing:
 * a child who left by choice is a missing child too.
 */
export function articleOf(
  law: Pick<MissingPersonEntryLaw, 'adultAge'>,
  missing: readonly Pick<StagedPerson, 'nameId' | 'fresh' | 'filedBirth'>[],
  receivedOn: string,
): ArticleOf {
  const isChild = missing.map((p) => {
    const age = ageOn(bornOn(p), receivedOn);
    return age === undefined ? undefined : age < law.adultAge;
  });
  if (isChild.length === 0 || isChild.some((c) => c === undefined)) return 'either';
  if (isChild.every((c) => c === true)) return 'child';
  return isChild.every((c) => c === false) ? 'adult' : 'either';
}

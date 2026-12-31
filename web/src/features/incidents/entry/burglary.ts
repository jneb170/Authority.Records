// What a burglary's page asks beyond what every crime's does (roadmap 4.13, entry by type, "Burglary"): whether they got in, how, and
// how many rooms or units where the state counts them. Apart from the page and from fills.ts, which works out the state report's
// answers from these.

/** Method of entry, data element 11. */
export const entryCodes = { force: 'F', noForce: 'N' } as const;
export type MethodOfEntry = '' | (typeof entryCodes)[keyof typeof entryCodes];

/** "How did they get in?" */
export const waysIn = [
  { id: entryCodes.force, label: 'By force: something broken, pried or picked, or a key they had no right to' },
  { id: entryCodes.noForce, label: 'Without force: an unlocked door or window' },
] as const;

/** "Did they use force?", where they did not get in: a kicked door that held is force too. */
export const forceTried = [
  { id: entryCodes.force, label: 'Yes' },
  { id: entryCodes.noForce, label: 'No' },
] as const;

/** The kinds of place where the state counts the rooms or units entered (data element 10): a hotel and rented storage. */
const premisesCounted: readonly string[] = ['14', '19'];
export const countsPremises = (locationType: string | undefined) =>
  locationType !== undefined && premisesCounted.includes(locationType);

/** What a burglary's page holds beyond what every crime's does. Kept when the type is changed, and filed by a burglary alone. */
export interface BurglaryAnswers {
  /** "Did they get in?": attempted or completed (data element 7). */
  gotIn: '' | 'yes' | 'no';
  /** "How did they get in?", or "Did they use force?" where they did not: one fact, under either question. */
  methodOfEntry: MethodOfEntry;
  /** How many rooms or units, from 1 to 99 (data element 10), or empty: the officer's own, never filled in. */
  premisesEntered: string;
}

export const noBurglaryAnswers: BurglaryAnswers = { gotIn: '', methodOfEntry: '', premisesEntered: '' };

/** Whether any of them is answered: another type of report keeps them on the page and saves none. */
export const holdsBurglary = (a: BurglaryAnswers) =>
  a.gotIn !== '' || a.methodOfEntry !== '' || a.premisesEntered !== '';

/** The method of entry as the state report gets it: nothing until the page was told whether they got in, which its question hangs on. */
export const methodOf = (a: BurglaryAnswers): MethodOfEntry => (a.gotIn === '' ? '' : a.methodOfEntry);

/** A number of rooms or units as it is typed: at most two digits, and never none of them. */
export const premisesTyped = (text: string) => text.replace(/\D/g, '').replace(/^0+/, '').slice(0, 2);

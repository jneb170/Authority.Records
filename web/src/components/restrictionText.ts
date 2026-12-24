// What the restrictions panel calls each mark and says of it (RestrictionsPanel.tsx). Which marks a record carries, and
// who opens it, are the server's (RestrictionCategories in the application project).

/** The marks a person puts on a record and lifts. The others are worked out (Juvenile) or follow a court's order. */
export const byHand = ['Sensitive', 'Internal'] as const;

export const isByHand = (category: string) => (byHand as readonly string[]).includes(category);

/**
 * Whether the mark always limits who at the agency opens the record. An order of nondisclosure is about giving it to the
 * public; an agency may choose to limit its own people by it too (the setting NondisclosureAccess), which is said beside it.
 */
export const limitsReaders = (category: string) => category !== 'Nondisclosed';

/** The marks that limit who opens a record by its reader's role: a court's order has rules of its own. */
const byRole = ['Juvenile', ...byHand] as const;

/**
 * Who can open a record that carries these marks, for the start of the dialog; undefined where a court order decides, or
 * where no mark limits it. `listed` for a record that has a list (a mark put on by hand): the list, or what is said in its place, follows.
 */
export function whoOpens(categories: readonly string[], listed: boolean): string | undefined {
  const limits = categories.filter((c) => (byRole as readonly string[]).includes(c));
  if (limits.length === 0 || categories.includes('Sealed') || categories.includes('HeldForCourtOrder'))
    return undefined;
  const roles = `People whose role opens ${markNames(limits)} records`;
  return listed
    ? `${roles}, whoever wrote or worked on it, and the people and units on its list:`
    : `${roles}, and whoever wrote or worked on it.`;
}

/** What a court's order adds to who can open the record, for the forms that say who will; undefined where there is none. */
export function courtNote(categories: readonly string[]): string | undefined {
  if (categories.includes('Sealed') || categories.includes('HeldForCourtOrder'))
    return 'A court order limits it further: a part in the record, or a place on its list, is not enough.';
  if (categories.includes('Nondisclosed')) return 'Your agency may also limit who opens records under a court order.';
  return undefined;
}

const labels: Record<string, string> = {
  HeldForCourtOrder: 'Held for a court order',
  Nondisclosed: 'Restricted from the public',
};

/** The mark's name on screen; one this page does not know yet is shown as the server names it. */
export const markLabel = (category: string) => labels[category] ?? category;

/** Marks in a sentence: "Sensitive", "Sensitive and Internal". */
export const markNames = (categories: readonly string[]) =>
  new Intl.ListFormat('en-US', { type: 'conjunction' }).format(categories.map(markLabel));

/** Marks to choose from: "Internal", "Sensitive or Internal". */
export const markChoice = (categories: readonly string[]) =>
  new Intl.ListFormat('en-US', { type: 'disjunction' }).format(categories.map(markLabel));

/** Why a record carries a mark no person puts on it. */
export function whyCarried(category: string): string | undefined {
  if (category === 'Juvenile') return 'Worked out from the people on the record. Nobody marks or lifts it.';
  if (category === 'Nondisclosed')
    return 'By a court order, not from here. Your agency may also limit who opens such records.';
  if (category === 'Sealed' || category === 'HeldForCourtOrder') return 'By a court order, not from here.';
  return undefined;
}

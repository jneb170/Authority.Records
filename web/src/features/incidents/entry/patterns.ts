// The patterns that have an entry page (roadmap 4.13, entry by type, "What each pattern asks"). A type on any other
// pattern opens the blank report until its page is built, so the list never leads to a page that is not there.
export interface EntryPattern {
  /** Under the narrative: the usual facts that have no field of their own (E8). */
  narrativeHint: string;
}

const pages: Record<string, EntryPattern> = {
  // "Today's short form, with the header": a description, when, where, who.
  Information: { narrativeHint: 'In your own words, with who you spoke to.' },
};

export const entryPattern = (pattern: string): EntryPattern | undefined => pages[pattern];

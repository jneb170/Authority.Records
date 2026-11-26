// Search terms that must never travel in a URL. An SSN or licence number typed into a search box would be kept in
// the browser's history, the address bar and the server's request logs; the Names API takes identifier searches as
// a POST for the same reason (POST /api/v1/names/matches). Checks are by shape only, never the SSA's numbering rules
// (Documents/specs/web-arrests.md, "List").

/** An SSN shape, dashes or spaces optional, anywhere in the term. */
export function looksLikeSsn(term: string | null | undefined): boolean {
  return /\d{3}[- ]?\d{2}[- ]?\d{4}/.test(term ?? '');
}

/**
 * For a search by a person's name: an SSN shape, or an unbroken run of five or more digits (a licence, FBI or local
 * number), as the Names list decides it (looksLikeIdentifier in features/names/nameDisplay.ts). A name holds neither.
 */
export function looksLikeIdentifier(term: string | null | undefined): boolean {
  return looksLikeSsn(term) || /\d{5,}/.test(term ?? '');
}

/** A name search term to send and to put in the URL: undefined when blank or shaped like an identifier. */
export function safeNameTerm(term: string | null | undefined): string | undefined {
  if (!term?.trim() || looksLikeIdentifier(term)) return undefined;
  return term;
}

/** What a name search box says when it keeps an identifier-shaped term back. */
export const identifierNotSearched =
  'Search by name. An SSN or licence number is never searched here, because it would be kept in the address.';

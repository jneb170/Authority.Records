// Narrows a long option list (the NCIC vehicle and gun makes run to thousands, with names up to 200 characters) to
// the few that match what was typed, best first, so the list renders only those. SelectField uses it once a list is
// longer than `longListSize`.

/** From this many options a SelectField filters as you type and shows only the best matches. */
export const longListSize = 200;

/** How many matches a long list shows at once. */
export const shownMatches = 50;

export interface FilterOption {
  id: string;
  label: string;
}

/** The options prepared once per list: lower-cased label and id, so each keystroke only compares. */
export interface PreparedOption<T extends FilterOption> {
  option: T;
  id: string;
  label: string;
}

export function prepareOptions<T extends FilterOption>(options: readonly T[]): PreparedOption<T>[] {
  return options.map((option) => ({ option, id: option.id.toLowerCase(), label: option.label.toLowerCase() }));
}

/**
 * How well an option matches the typed text, lower first: the code itself, the label's start (the code, where the
 * label shows it), the start of a word in the label ("ford" in "FORD · FORD MOTOR CO"), then anywhere in it. Null
 * when it does not match.
 */
function rank(o: PreparedOption<FilterOption>, query: string): number | null {
  if (o.id === query) return 0;
  if (o.label.startsWith(query)) return 1;
  const at = o.label.indexOf(query);
  if (at < 0) return null;
  return /[\s\-·/(]/.test(o.label.charAt(at - 1)) ? 2 : 3;
}

export interface FilterResult<T> {
  /** The matches to show, best first, list order within a rank. */
  shown: T[];
  /** How many options match in all. */
  total: number;
}

/**
 * The options matching `query` (case ignored), best first and at most `limit` of them. An empty query matches every
 * option, in list order.
 */
export function filterOptions<T extends FilterOption>(
  prepared: readonly PreparedOption<T>[],
  query: string,
  limit = shownMatches,
): FilterResult<T> {
  const q = query.trim().toLowerCase();
  if (!q) return { shown: prepared.slice(0, limit).map((p) => p.option), total: prepared.length };
  const ranked: { rank: number; option: T }[] = [];
  for (const p of prepared) {
    const r = rank(p, q);
    if (r !== null) ranked.push({ rank: r, option: p.option });
  }
  // A stable sort: list order within a rank.
  ranked.sort((a, b) => a.rank - b.rank);
  return { shown: ranked.slice(0, limit).map((r) => r.option), total: ranked.length };
}

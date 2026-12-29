// The command palette's choices (roadmap 2.5): the screens the signed-in user's own navigation shows, for a typed
// record number the record types that have a by-number route, and, once 3 letters or digits are typed, "Search all
// records" (roadmap 1.14, D20) with the term for the search screen's history state; and the sections of the record that
// is open (roadmap 1.23, D18); and, before anything is typed, the records the user opened lately (5.1), which the server
// listed. Pure, so it is tested without a screen. Nothing here
// decides access: it only offers entries the navigation already offers (`visibleNavigation`) and sections already on
// the page, so the palette never shows a screen the sidebar hides, and the server still refuses what it must. The one entry
// the navigation does not hold, a new report, is for somebody the list of incidents gives its New button.
import type { NavSection } from './navigation';
import type { ScreenSection } from './screenSections';

export interface PaletteLink {
  key: string;
  label: string;
  /** A route in this app. */
  to: string;
  kind: 'screen' | 'record' | 'search';
  /** For the search item: the term, which goes in the history entry's state, never the URL (#342). */
  term?: string;
}

/** A section of the open screen, by its heading's id. */
export interface PaletteSection {
  key: string;
  label: string;
  kind: 'section';
  sectionId: string;
}

/** A record the user opened lately (roadmap 5.1), as the Recent panel names it. */
export interface PaletteRecent {
  key: string;
  label: string;
  /** The kind of record, and what tells it from others. */
  note: string;
  to: string;
  kind: 'recent';
}

export type PaletteItem = PaletteLink | PaletteSection | PaletteRecent;

/** The search screen's route, and its key in the history entry's typed search (features/search/listSearch.ts). */
export const searchAll = { to: '/search', list: 'search' } as const;

/** Letters and digits a term needs before the palette offers to search for it (SearchTermReader.MinimumCharacters). */
export const searchMinimumCharacters = 3;

/** The longest term the search takes (SearchTermReader.MaxLength): the palette does not offer a longer one. */
export const searchMaxLength = 100;

/** Record types with a `/app/<area>/by-number/{n}` route, by the area's navigation route. */
export const byNumberTypes = [
  { area: '/incidents', singular: 'incident', numberName: 'ID' },
  { area: '/arrests', singular: 'arrest', numberName: 'number' },
  { area: '/citations', singular: 'citation', numberName: 'number' },
  { area: '/names', singular: 'name', numberName: 'number' },
  { area: '/locations', singular: 'location', numberName: 'number' },
  { area: '/protection-orders', singular: 'protection order', numberName: 'number' },
  { area: '/warrants', singular: 'warrant', numberName: 'number' },
  { area: '/field-contacts', singular: 'field contact', numberName: 'number' },
] as const;

/** The number's longest form: more digits would not survive as a JavaScript number (as the by-number screens check). */
export const recordNumberPattern = /^\d{1,15}$/;

/** Where a new report starts (roadmap 4.13, entry by type, E7): "What happened?". */
export const newReport = { to: '/incidents/start', label: 'New incident report' } as const;

/**
 * The choices for what is typed; before anything is typed, the user's recent records first. Then: screens, with a new
 * report last among them for somebody who may write one, or the records with a typed number; then the open screen's
 * sections (after them, so that Enter opens the screen it always did where one has the section's name); then the search.
 */
export function paletteItems(
  sections: readonly NavSection[],
  text: string,
  onThisScreen: readonly ScreenSection[] = [],
  recent: readonly PaletteRecent[] = [],
  startsReports = false,
): PaletteItem[] {
  const query = text.trim();
  const entries = sections.flatMap((s) => s.entries).filter((e) => e.to);
  const items: PaletteItem[] = query ? [] : [...recent];
  if (recordNumberPattern.test(query)) {
    const number = String(Number(query));
    for (const type of byNumberTypes)
      if (entries.some((e) => e.to === type.area))
        items.push({
          key: `record:${type.area}`,
          label: `Open ${type.singular} ${type.numberName} ${number}`,
          to: `${type.area}/by-number/${number}`,
          kind: 'record',
        });
    return [...items, ...searchItem(entries, query)];
  }
  const needle = query.toLowerCase();
  for (const entry of entries)
    if (entry.to && (!needle || entry.label.toLowerCase().includes(needle)))
      items.push({ key: `screen:${entry.to}`, label: entry.label, to: entry.to, kind: 'screen' });
  if (startsReports && newReport.label.toLowerCase().includes(needle))
    items.push({ key: `screen:${newReport.to}`, label: newReport.label, to: newReport.to, kind: 'screen' });
  for (const { id, label } of onThisScreen)
    if (!needle || label.toLowerCase().includes(needle))
      items.push({ key: `section:${id}`, label, kind: 'section', sectionId: id });
  return [...items, ...searchItem(entries, query)];
}

/**
 * "Search all records for "…"", after the screen and record-number items, once the term has 3 letters or digits, for a
 * user whose navigation offers the search screen (records.read). The server still checks the term and every read.
 */
function searchItem(entries: readonly { to?: string | undefined }[], query: string): PaletteLink[] {
  if (!entries.some((e) => e.to === searchAll.to)) return [];
  if ((query.match(/[\p{L}\p{N}]/gu) ?? []).length < searchMinimumCharacters || query.length > searchMaxLength)
    return [];
  return [{ key: 'search', label: `Search all records for “${query}”`, to: searchAll.to, kind: 'search', term: query }];
}

/**
 * Is the key Cmd+K on a Mac, Ctrl+K elsewhere (and nothing else with it)? Ctrl+K stays the Mac's own "delete to the end
 * of the line" in a text field.
 */
export function isPaletteKey(
  event: Pick<KeyboardEvent, 'key' | 'ctrlKey' | 'metaKey' | 'altKey' | 'shiftKey'>,
  mac = isMac(),
) {
  const modifier = mac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey;
  return event.key.toLowerCase() === 'k' && modifier && !event.altKey && !event.shiftKey;
}

/** How the shortcut is shown in a <kbd>. */
export const paletteHint = (mac: boolean) => (mac ? '⌘ K' : 'Ctrl K');

export const isMac = () =>
  typeof navigator !== 'undefined' && /mac|iphone|ipad/i.test(navigator.platform || navigator.userAgent);

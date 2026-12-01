// The command palette's choices (roadmap 2.5): the screens the signed-in user's own navigation shows, and, for a typed
// record number, the record types that have a by-number route. Pure, so it is tested without a screen. Nothing here
// decides access: it only offers entries the navigation already offers (`visibleNavigation`), so the palette never
// shows a screen the sidebar hides, and the server still refuses what it must.
import type { NavSection } from './navigation';

export interface PaletteItem {
  key: string;
  label: string;
  /** A route in this app. */
  to: string;
  kind: 'screen' | 'record';
}

/** Record types with a `/app/<area>/by-number/{n}` route, by the area's navigation route. */
export const byNumberTypes = [
  { area: '/incidents', singular: 'incident', numberName: 'ID' },
  { area: '/arrests', singular: 'arrest', numberName: 'number' },
  { area: '/citations', singular: 'citation', numberName: 'number' },
  { area: '/protection-orders', singular: 'protection order', numberName: 'number' },
  { area: '/warrants', singular: 'warrant', numberName: 'number' },
] as const;

/** The number's longest form: more digits would not survive as a JavaScript number (as the by-number screens check). */
export const recordNumberPattern = /^\d{1,15}$/;

export function paletteItems(sections: readonly NavSection[], text: string): PaletteItem[] {
  const query = text.trim();
  const entries = sections.flatMap((s) => s.entries).filter((e) => e.to);
  const items: PaletteItem[] = [];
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
    return items;
  }
  const needle = query.toLowerCase();
  for (const entry of entries)
    if (entry.to && (!needle || entry.label.toLowerCase().includes(needle)))
      items.push({ key: `screen:${entry.to}`, label: entry.label, to: entry.to, kind: 'screen' });
  return items;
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

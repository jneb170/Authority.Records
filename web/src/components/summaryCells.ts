// What the headers of several records say alike (roadmap 4.13): words of their cells, over answers the server already gave.
import { areaLine, type PlacedArea } from '../api/areaText';
import type { Location } from '../api/lookups';
import { locationLine, locationSub } from './LocationPicker';
import type { SummaryCell } from './RecordSummary';
import type { Source } from './sourceState';

export const cannotRead = 'Could not be read';

/** The first line of a text, cut at a word when it is longer than a headline. */
export function firstLine(text: string, longest = 100): string {
  const line = text.trim().split(/\s*[\r\n]+\s*/)[0] ?? '';
  if (line.length <= longest) return line;
  const cut = line.slice(0, longest);
  return `${cut.slice(0, cut.lastIndexOf(' ') > longest / 2 ? cut.lastIndexOf(' ') : longest)}…`;
}

/**
 * Where, from the record's location; undefined when it has none, and no cell when it is not asked for. `areas` are the report's own (roadmap
 * 1.12, D20): the beat it was in on its day, said only beside the address it follows from.
 */
export function whereCell(
  location: Source<Location> | undefined,
  areas?: readonly PlacedArea[],
): SummaryCell | undefined {
  if (!location) return { label: 'Where', lines: ['No location yet'], muted: true };
  switch (location.status) {
    case 'notRead':
      return undefined;
    case 'notAllowed':
      return { label: 'Where', lines: ['Your role cannot read locations'], muted: true };
    case 'loading':
      return { label: 'Where', loading: true };
    case 'failed':
      return { label: 'Where', lines: [cannotRead], muted: true };
    case 'read': {
      const { data } = location;
      const place = data.commonPlaceName || data.placeDescription;
      const line = locationLine(data);
      return {
        label: 'Where',
        lines: [line || place || 'No address'],
        notes: [locationSub(data), line ? place : undefined, areaLine(areas)].filter((note): note is string =>
          Boolean(note),
        ),
      };
    }
  }
}

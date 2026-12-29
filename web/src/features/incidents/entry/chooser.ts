// The rules of the "What happened?" list (roadmap 4.13, entry by type, E7), apart from the screen so each has a test: the
// two groups in the agency's order, which types take the keys 1 to 9, and what typing leaves on the list.
import { groups } from '../../../components/entryWords';
import type { EntryChoice } from './api';

/** How many types take a number key: the first nine of the agency's order. */
export const numberedTypes = 9;

export interface ListedType {
  type: EntryChoice;
  /** "1" to "9" for the first nine of the whole list, whatever was typed since: a key keeps its type. */
  key: string | undefined;
}

export interface ListedGroup {
  id: string;
  label: string;
  types: ListedType[];
}

/**
 * The list as the screen shows it. The server sends the types in the agency's order, the first group's before the
 * second's; a group this file has no words for comes last under its own name, so a type is never left off.
 */
export function listTypes(types: readonly EntryChoice[], typed = ''): ListedGroup[] {
  const known: readonly { id: string; label: string }[] = groups;
  const others = [...new Set(types.map((t) => t.group))]
    .filter((g) => !known.some((k) => k.id === g))
    .map((g) => ({ id: g, label: g }));
  const ordered = [...known, ...others].flatMap((g) => types.filter((t) => t.group === g.id));
  const keys = new Map(ordered.slice(0, numberedTypes).map((t, at) => [t.id, String(at + 1)]));
  const words = typed.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const fits = (t: EntryChoice) => {
    const text = `${t.name} ${t.hint}`.toLowerCase();
    return words.every((w) => text.includes(w));
  };
  return [...known, ...others]
    .map((g) => ({
      ...g,
      types: ordered.filter((t) => t.group === g.id && fits(t)).map((type) => ({ type, key: keys.get(type.id) })),
    }))
    .filter((g) => g.types.length > 0);
}

/** The type a number key starts, while nothing is typed in the box: a digit typed after a letter is part of a word. */
export function typeForKey(types: readonly EntryChoice[], key: string, typed: string): EntryChoice | undefined {
  if (typed !== '' || !/^[1-9]$/.test(key)) return undefined;
  return listTypes(types)
    .flatMap((g) => g.types)
    .find((t) => t.key === key)?.type;
}

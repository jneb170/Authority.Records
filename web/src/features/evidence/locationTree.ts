// The agency's storage locations as a tree (roadmap 1.11, D10). The API lists them parents before children with each one's
// depth; these are the relations the locations' page and a count's scan field ask of that list.
import type { EvidenceLocation } from './api';

/** EvidenceStorageLocation.MaxDepth: the levels the tree has at most. */
export const maxLevels = 6;

/** The location and every one beneath it, in the list's order. */
export function subtreeOf(id: string, all: readonly EvidenceLocation[]): EvidenceLocation[] {
  const inside = new Set([id]);
  // Parents come before their children, but a child whose parent is not listed starts a tree of its own: one pass is enough.
  return all.filter((l) => {
    if (l.id === id) return true;
    if (!l.parentId || !inside.has(l.parentId)) return false;
    inside.add(l.id);
    return true;
  });
}

export const childrenOf = (id: string | null, all: readonly EvidenceLocation[]) =>
  all.filter((l) => (l.parentId !== null && all.some((p) => p.id === l.parentId) ? l.parentId : null) === id);

/**
 * Where a location may be moved: any location in use that is not itself, not beneath it, not where it is, and leaves the tree
 * within its levels. The server checks the same, and what the location holds, which the list does not say.
 */
export function moveTargets(location: EvidenceLocation, all: readonly EvidenceLocation[]): EvidenceLocation[] {
  const own = subtreeOf(location.id, all);
  const ownIds = new Set(own.map((l) => l.id));
  const height = Math.max(...own.map((l) => l.depth)) - location.depth;
  return all.filter(
    (l) => l.isActive && !ownIds.has(l.id) && l.id !== location.parentId && l.depth + 1 + height <= maxLevels - 1,
  );
}

/** A location's fields as its form holds them. */
export interface LocationFields {
  code: string;
  name: string;
  kind: string;
  use: string;
  address: string;
  order: string;
}

export const fieldsOf = (l: EvidenceLocation): LocationFields => ({
  code: l.code,
  name: l.name,
  kind: String(l.kind),
  use: l.isTemporary ? 'locker' : 'storage',
  address: l.address ?? '',
  order: String(l.sortOrder),
});

/**
 * What a form holds after someone else changed the location: what the user typed stays, and every field they left alone takes the
 * saved value, so saving again does not undo the other change.
 */
export function mergeFields(typed: LocationFields, before: LocationFields, saved: LocationFields): LocationFields {
  const merged = { ...typed };
  for (const key of Object.keys(typed) as (keyof LocationFields)[])
    if (typed[key] === before[key]) merged[key] = saved[key];
  return merged;
}

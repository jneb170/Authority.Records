// What a layer's boundary versions say in words, and what follows from their dates. The server decides which version is in force and refuses
// what may not be; this only words it and fills in what the person would otherwise look up (AreaLayerVersion.cs).
import { areaKindLabels } from '../../api/areaText';
import { formatDate } from '../admin/dates';
import type { AreaLayer, AreaVersion } from './api';

export const count = (n: number, one: string, many = `${one}s`) =>
  `${n.toLocaleString('en-US')} ${n === 1 ? one : many}`;

export const kindLabel = (kind: string) => areaKindLabels[kind] ?? kind;

export const isDraft = (v: Pick<AreaVersion, 'status'>) => v.status === 'Draft';

/** The days a version is in force on, in words. Not its status: an active one may be dated ahead. */
export function versionDays(v: AreaVersion): string {
  const from = formatDate(v.effectiveOn);
  if (isDraft(v)) return `Draft, from ${from}`;
  if (v.replacedByVersionId) return `Replaced, was to be from ${from}`;
  if (v.inForceToday)
    return v.inForceThrough
      ? `In force from ${from} through ${formatDate(v.inForceThrough)}`
      : `In force since ${from}`;
  return v.inForceThrough ? `${from} through ${formatDate(v.inForceThrough)}` : `Starts on ${from}`;
}

/** The version the page shows: the one asked for, else the one in force, else the latest. */
export const shownVersion = (versions: readonly AreaVersion[], asked: string | undefined) =>
  versions.find((v) => v.id === asked) ?? versions.find((v) => v.inForceToday) ?? versions[0];

/** The version already put in force from the draft's own date, whose place the draft takes. */
export const replacedBy = (draft: AreaVersion, versions: readonly AreaVersion[]) =>
  versions.find(
    (v) => v.id !== draft.id && !isDraft(v) && !v.replacedByVersionId && v.effectiveOn === draft.effectiveOn,
  );

/** Whether no other boundaries of the layer apply from an earlier day: such ones also place the reports older than they are (D21). */
export const isFirst = (v: AreaVersion, versions: readonly AreaVersion[]) =>
  !versions.some((o) => o.id !== v.id && !isDraft(o) && !o.replacedByVersionId && o.effectiveOn < v.effectiveOn);

const earliestDay = '1900-01-01';

/**
 * The days whose reports go by a version just put in force, for the re-derive it offers. The first boundaries also place the reports
 * older than they are (D21), so theirs begin at the earliest day there is.
 */
export function reportDays(
  v: AreaVersion,
  versions: readonly AreaVersion[],
  today: string,
): { from: string; to: string } {
  return { from: isFirst(v, versions) ? earliestDay : v.effectiveOn, to: v.inForceThrough ?? today };
}

/** The codes a draft adds to the boundaries in force and those it no longer has, as people count them. */
export function codeChanges(draft: readonly { code: string }[], inForce: readonly { code: string }[]) {
  const key = (a: { code: string }) => a.code.toUpperCase();
  const [mine, theirs] = [new Set(draft.map(key)), new Set(inForce.map(key))];
  const codes = (from: readonly { code: string }[], other: Set<string>) =>
    byCode(from.filter((a) => !other.has(key(a)))).map((a) => a.code);
  return { added: codes(draft, theirs), gone: codes(inForce, mine) };
}

/** As people count codes: 2 before 11. */
export const byCode = <T extends { code: string }>(areas: readonly T[]) =>
  [...areas].sort((a, b) => a.code.localeCompare(b.code, undefined, { numeric: true }));

/** The layers another may be within: not itself, nor one that is within it, however far down. */
export function possibleParents(layers: readonly AreaLayer[], layer: Pick<AreaLayer, 'id'> | undefined) {
  if (!layer) return [...layers];
  const isWithin = (l: AreaLayer): boolean => {
    const seen = new Set<string>();
    for (
      let at: AreaLayer | undefined = l;
      at && !seen.has(at.id);
      at = layers.find((x) => x.id === at?.parentLayerId)
    ) {
      if (at.id === layer.id) return true;
      seen.add(at.id);
    }
    return false;
  };
  return layers.filter((l) => !isWithin(l));
}

/** Whether a layer has boundaries, for the list. */
export function layerState(layer: AreaLayer): string {
  if (layer.inForceVersionId) return 'In force';
  return layer.versions > 0 ? 'Not in force yet' : 'No boundaries yet';
}

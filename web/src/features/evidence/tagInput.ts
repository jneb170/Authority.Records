// What a tag field reads: a bag's tag, or a storage location's label (roadmap 1.11, D3 and D10). A keyboard-wedge scanner
// types the barcode's text and then Enter, as a person does; a pasted list holds several. A tag is 4 to 30 letters, digits and
// dashes, matched in any letter case (EvidenceTags); a location's label encodes "LOC:" and its code (1 to 20 of the same,
// EvidenceStorageLocation.LabelBarcode), so a scan of a shelf is never taken for a tag.

/** The prefix a location label's barcode carries before the code. */
export const locationPrefix = 'LOC:';

export type Scan =
  | { kind: 'tag'; tag: string }
  | { kind: 'location'; code: string }
  | { kind: 'invalid'; text: string; message: string };

const tagShape = /^[A-Z0-9-]{4,30}$/;
const codeShape = /^[A-Z0-9-]{1,20}$/;

/** One scan or typed entry, upper-cased; undefined for nothing but spaces. */
export function readScan(text: string): Scan | undefined {
  const trimmed = text.trim();
  if (!trimmed) return undefined;
  const upper = trimmed.toUpperCase();
  if (upper.startsWith(locationPrefix)) {
    const code = upper.slice(locationPrefix.length).trim();
    return codeShape.test(code)
      ? { kind: 'location', code }
      : {
          kind: 'invalid',
          text: trimmed,
          message: `${trimmed} is not a location label: LOC: and a code of letters, digits and dashes.`,
        };
  }
  return tagShape.test(upper)
    ? { kind: 'tag', tag: upper }
    : { kind: 'invalid', text: trimmed, message: `${trimmed} is not a tag: 4 to 30 letters, digits and dashes.` };
}

/** Every entry in pasted or typed text: tags and labels hold no spaces, so spaces, commas, semicolons and lines part them. */
export function readScans(text: string): Scan[] {
  return text
    .split(/[\s,;]+/)
    .map(readScan)
    .filter((s): s is Scan => s !== undefined);
}

/** The tags of a list in the order first scanned, each once (a bag scanned twice is one item). */
export function addTags(list: readonly string[], tags: readonly string[]): string[] {
  const next = [...list];
  for (const tag of tags) if (!next.includes(tag)) next.push(tag);
  return next;
}

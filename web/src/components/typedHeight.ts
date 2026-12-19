// A person's height as an officer types it (backlog-react-usability item 9), in one box on every screen that takes
// one (a name, its description history, the name list's search, an arrest's or citation's copy of the person): 510 or
// 5'10" (NCIC's HGT shape, feet then two digits of inches), 5-10, 5 10, 5 ft 10 in, or 70 (inches). The API keeps
// inches (1 to 120, the validators' InclusiveBetween), so a form keeps what was typed and reads it with heightInches;
// on leaving the box an understood height is shown back as 5'10", which is how 70 is seen to mean 5'10".

/** The validators' bounds (NameDetailsRules, NameSnapshotInputValidator, the name search's height range). */
export const minHeightInches = 1;
export const maxHeightInches = 120;

export const heightNotUnderstood = 'Type a height such as 510, 5-10, 5\'10" or 70 (inches).';
export const heightOutOfRange = 'Height must be from 1 inch to 10 feet.';

const feetMark = /^(?:'|ft\.?|feet|foot)$/;
const inchMark = /^(?:"|in\.?|inch|inches)$/;

/**
 * Inches for a height as typed, or undefined when it is blank or not one. Bounds are not checked here (heightError):
 *
 * - one digit is feet (5 → 5'0"); two digits are inches (70 → 5'10"); three digits are feet then inches (510, 600),
 *   except after a 0, where they are inches as a licence's barcode encodes them (AAMVA, 070 → 5'10");
 * - feet and inches with a mark or a gap between them: 5'10", 5' 10, 5-10, 5 10, 5/10, 5ft10in, 5 feet 10 inches;
 * - feet alone with a mark (6', 6 ft) or inches alone with one (70", 70 in).
 *
 * Inches after feet are 0 to 11. Prime marks (′ ″), curly quotes and two apostrophes for inches are read as ' and ".
 */
export function parseHeight(text: string): number | undefined {
  const t = text
    .trim()
    .toLowerCase()
    .replace(/[′‘’`´]/g, "'")
    .replace(/[″“”]|''/g, '"');
  if (!t) return undefined;
  if (/^\d+$/.test(t)) {
    if (t.length === 1) return Number(t) * 12;
    if (t.length === 2) return Number(t);
    // 070 is inches, as a licence's barcode encodes it (AAMVA, "070 IN"); no person is 0 feet and some inches.
    if (t.length === 3) return t.startsWith('0') ? Number(t) : feetAndInches(Number(t[0]), Number(t.slice(1)));
    return undefined;
  }
  // Feet, a mark or gap, then inches with an optional mark; or one number with its mark.
  const match = /^(\d{1,3})\s*([a-z.]+|['"/-]|\s)?\s*(?:(\d{1,2})\s*([a-z.]+|")?)?$/.exec(t);
  if (!match) return undefined;
  const [, first, mark = '', second, secondMark = ''] = match;
  const firstMark = mark.trim();
  if (second === undefined) {
    if (first === undefined) return undefined;
    if (feetMark.test(firstMark) && first.length <= 2) return Number(first) * 12;
    if (inchMark.test(firstMark)) return Number(first);
    return undefined;
  }
  if (first === undefined || first.length > 2) return undefined;
  if (secondMark && !inchMark.test(secondMark)) return undefined;
  if (firstMark && !feetMark.test(firstMark) && !['-', '/'].includes(firstMark)) return undefined;
  return feetAndInches(Number(first), Number(second));
}

function feetAndInches(feet: number, inches: number): number | undefined {
  return inches > 11 ? undefined : feet * 12 + inches;
}

/** Why a height as typed cannot be saved, or undefined when it can (blank included: height is never required). */
export function heightError(text: string): string | undefined {
  if (!text.trim()) return undefined;
  const inches = parseHeight(text);
  if (inches === undefined) return heightNotUnderstood;
  if (inches < minHeightInches || inches > maxHeightInches) return heightOutOfRange;
  return undefined;
}

/** The inches to send for a height as typed: null when blank (or, never sent past heightError, not understood). */
export function heightInches(text: string): number | null {
  return parseHeight(text) ?? null;
}

/** A stored height in a form's box, as 5'10" (typed back the same way); "" when there is none. */
export function heightText(inches: number | null | undefined): string {
  if (inches === null || inches === undefined) return '';
  return `${Math.floor(inches / 12)}'${inches % 12}"`;
}

/** What the box shows once left: an understood height as 5'10", anything else as typed. */
export function shownHeight(text: string): string {
  const inches = parseHeight(text);
  return inches === undefined ? text : heightText(inches);
}

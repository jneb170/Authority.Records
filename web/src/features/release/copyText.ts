// What a release copy will print, worked out from the workbench's read and the clerk's decisions, for the workbench's
// review and its preview (Documents/specs/1.19-records-release.md, D15 to D18). Each function mirrors the server's
// own, so the screen shows what the issue will draw: `mergeSpans` and `applySpans` are ReleaseSpanFinder.Merge and
// .Apply (Modules.Records.Domain/Common/ReleaseSpans.cs), and `composePreview` is ReleaseCopyReport.Compose
// (Modules.Records.Application/Release/Copies/ReleaseCopyReport.cs). The server still decides: the issue rebuilds the
// copy from the record and refuses anything that changed, and the stored PDF is the record of what left.
import type { ReleaseCopy, ReleaseCopyElement, ReleaseReason } from './api';

/** A part of a free text the copy withholds: the system's (mandatory) or the clerk's. */
export interface TextSpan {
  start: number;
  length: number;
  reasonCode: string;
  /** The pseudonym printed in brackets in place of a victim's name; null for a withheld part. */
  replacement: string | null;
  /** What `[Withheld: …]` prints. */
  citation: string;
  mandatory: boolean;
}

/** The citation the copy prints for a code the clerk may choose, from the copy's reasons; the code itself if unknown. */
export function citationFor(reasons: readonly ReleaseReason[], code: string): string {
  return reasons.find((r) => r.code === code)?.printedCitation ?? code;
}

/** The system's spans, then the clerk's, as the server lists them before merging (the order breaks ties). */
export function spansOf(element: ReleaseCopyElement, reasons: readonly ReleaseReason[]): TextSpan[] {
  return [
    ...element.mandatorySpans.map((s) => ({
      start: s.start,
      length: s.length,
      reasonCode: s.reasonCode,
      replacement: s.replacement,
      citation: s.printedCitation || citationFor(reasons, s.reasonCode),
      mandatory: true,
    })),
    ...element.clerkSpans.map((s) => ({
      start: s.start,
      length: s.length,
      reasonCode: s.reasonCode,
      replacement: null,
      citation: citationFor(reasons, s.reasonCode),
      mandatory: false,
    })),
  ];
}

/**
 * Overlapping or touching spans as one run each (ReleaseSpanFinder.Merge): a run is mandatory if any part is, keeps the
 * mandatory part's reason (else the first's), and keeps a pseudonym only when every part shares it.
 */
export function mergeSpans(spans: readonly TextSpan[]): TextSpan[] {
  const sorted = spans
    .filter((s) => s.length > 0)
    .map((s, i) => ({ s, i }))
    .sort((a, b) => a.s.start - b.s.start || b.s.length - a.s.length || a.i - b.i)
    .map((x) => x.s);
  const result: TextSpan[] = [];
  for (const span of sorted) {
    const last = result[result.length - 1];
    if (last && span.start <= last.start + last.length) {
      const end = Math.max(last.start + last.length, span.start + span.length);
      const keepLast = last.mandatory || !span.mandatory;
      result[result.length - 1] = {
        start: last.start,
        length: end - last.start,
        reasonCode: keepLast ? last.reasonCode : span.reasonCode,
        citation: keepLast ? last.citation : span.citation,
        replacement: last.replacement !== null && last.replacement === span.replacement ? last.replacement : null,
        mandatory: last.mandatory || span.mandatory,
      };
    } else result.push(span);
  }
  return result;
}

/** What a merged run prints: the pseudonym in brackets, or `[Withheld: citation]`. */
export const placeholderOf = (span: Pick<TextSpan, 'replacement' | 'citation'>) =>
  span.replacement !== null ? `[${span.replacement}]` : `[Withheld: ${span.citation}]`;

/** A run of the copy's text: the record's own words, or a placeholder the copy prints in place of a withheld part. */
export interface TextPart {
  text: string;
  placeholder: boolean;
}

/** The text as the copy prints it, in parts, so the screen can set the copy's own placeholders apart from the record's brackets. */
export function applySpanParts(text: string, merged: readonly TextSpan[]): TextPart[] {
  const parts: TextPart[] = [];
  let at = 0;
  for (const span of merged) {
    if (span.start < at || span.start + span.length > text.length) continue;
    if (span.start > at) parts.push({ text: text.slice(at, span.start), placeholder: false });
    parts.push({ text: placeholderOf(span), placeholder: true });
    at = span.start + span.length;
  }
  if (at < text.length) parts.push({ text: text.slice(at), placeholder: false });
  return parts;
}

/** The text as the copy prints it (ReleaseSpanFinder.Apply). Spans must be merged first; a span outside is dropped. */
export function applySpans(text: string, merged: readonly TextSpan[]): string {
  return applySpanParts(text, merged)
    .map((p) => p.text)
    .join('');
}

/** A piece of the record's text for the review: plain text, or a run the copy withholds or replaces. */
export type TextPiece =
  { kind: 'text'; start: number; text: string } | { kind: 'span'; start: number; text: string; span: TextSpan };

/** The record's text cut at the merged runs, each piece with its offset, for showing what the copy withholds. */
export function pieces(text: string, spans: readonly TextSpan[]): TextPiece[] {
  const out: TextPiece[] = [];
  let at = 0;
  for (const span of mergeSpans(spans)) {
    if (span.start < at || span.start + span.length > text.length) continue;
    if (span.start > at) out.push({ kind: 'text', start: at, text: text.slice(at, span.start) });
    out.push({ kind: 'span', start: span.start, text: text.slice(span.start, span.start + span.length), span });
    at = span.start + span.length;
  }
  if (at < text.length) out.push({ kind: 'text', start: at, text: text.slice(at) });
  return out;
}

/**
 * Every whole-word, case-insensitive occurrence of `words` in `text`, as spans to withhold: the keyboard's way to
 * withhold a part (the mouse may select it instead). Nothing for blank words.
 */
export function findOccurrences(text: string, words: string): { start: number; length: number }[] {
  const needle = words.trim();
  if (!needle) return [];
  const escaped = needle.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s+');
  // Whole words where the typed text starts or ends with a letter or digit; as typed otherwise ("$240").
  const before = /^[\p{L}\p{N}]/u.test(needle) ? '(?<![\\p{L}\\p{N}])' : '';
  const after = /[\p{L}\p{N}]$/u.test(needle) ? '(?![\\p{L}\\p{N}])' : '';
  const pattern = new RegExp(`${before}${escaped}${after}`, 'giu');
  const found: { start: number; length: number }[] = [];
  for (const m of text.matchAll(pattern)) if (m[0].length > 0) found.push({ start: m.index, length: m[0].length });
  return found;
}

// ----- The preview ---------------------------------------------------------------------------------------------------

/**
 * A block of the preview. `placeholder` marks a value that is wholly the copy's own placeholder, and `parts` a text's
 * runs, so the screen styles only what the copy puts in place of withheld matter, never the record's own brackets.
 */
export type PreviewBlock =
  | { kind: 'field'; label: string; value: string; undecided?: boolean; placeholder?: boolean }
  | { kind: 'text'; label: string; text: string; undecided?: boolean; placeholder?: boolean; parts?: TextPart[] };

export interface PreviewSection {
  title: string;
  blocks: PreviewBlock[];
}

export interface Preview {
  /** "Incident 26-004512" when the number is included, else "Incident report" (D18). */
  heading: string;
  sections: PreviewSection[];
  /** D17: the protected line, once, when anything was withheld for a protected person. */
  protectedLine: string | undefined;
  /** D17: every other withheld item and part, by its label and citation. */
  withheld: { label: string; citation: string }[];
  /** Elements still undecided: the issue refuses until there are none. */
  undecided: number;
}

/** An element counts as decided only while its decision still stands (`changedSinceDecided` puts it back). */
export const isDecided = (e: ReleaseCopyElement) => e.decision !== null && !e.changedSinceDecided;

/**
 * Printed among the section's fields, not as a text below them (ReleaseElement.IsField): a value, and any address, so that where
 * an address stands never says that it has a word of a protected person's name in it.
 */
const isField = (e: ReleaseCopyElement) => !e.isFreeText || e.key.endsWith('.contact');

/**
 * The copy as its decisions would print it (ReleaseCopyReport.Compose). An undecided element is shown as such, where the
 * issue would refuse; everything else is what the issue draws from the same read, the record unchanged.
 */
export function composePreview(copy: ReleaseCopy): Preview {
  const protectedCode = copy.protectedReasonCode;
  const sections: PreviewSection[] = [];
  const withheld: Preview['withheld'] = [];
  // What the law withholds and the reader cannot open has no element: the copy prints the one line for it all the same.
  let protectedWithheld = copy.withholdsUnseen;
  let undecided = 0;

  for (const section of copy.sections) {
    const blocks: PreviewBlock[] = [];
    const texts: PreviewBlock[] = [];
    let anyIncluded = false;
    for (const element of section.elements) {
      // A part the reader cannot read (D22): its value never reaches the screen, and only someone who can read it issues.
      // Included, it is printed where it stands; withheld, it goes on the list like any other item (below).
      if (element.protection === 'Unreadable' && isDecided(element) && element.decision === 'Included') {
        anyIncluded = true;
        blocks.push({ kind: 'field', label: element.label, value: '[A part you cannot read]', placeholder: true });
        continue;
      }
      if (!isDecided(element)) {
        undecided++;
        const block = { label: element.label, undecided: true, placeholder: true };
        if (isField(element)) blocks.push({ kind: 'field', value: '[Not decided yet]', ...block });
        else texts.push({ kind: 'text', text: '[Not decided yet]', ...block });
        continue;
      }
      if (element.decision !== 'Included') {
        // One the law withholds that is not recorded yet is shown there too; it is on the list once recorded, where the
        // agency cites its own law for it.
        if (element.reasonCode === protectedCode || element.protectionPending) {
          protectedWithheld = true; // not printed in place: the one line covers it
          continue;
        }
        const citation = element.printedCitation ?? citationFor(copy.reasons, element.reasonCode ?? '');
        withheld.push({ label: element.label, citation });
        if (isField(element))
          blocks.push({ kind: 'field', label: element.label, value: `[Withheld: ${citation}]`, placeholder: true });
        else texts.push({ kind: 'text', label: element.label, text: `[Withheld: ${citation}]`, placeholder: true });
        continue;
      }

      anyIncluded = true;
      if (!element.isFreeText) {
        blocks.push({ kind: 'field', label: element.label, value: element.value ?? '' });
        continue;
      }
      const spans = spansOf(element, copy.reasons);
      for (const span of spans) {
        if (span.reasonCode === protectedCode) {
          protectedWithheld = true;
          continue;
        }
        withheld.push({ label: `${element.label}, part`, citation: span.citation });
      }
      const parts = applySpanParts(element.value ?? '', mergeSpans(spans));
      const text = parts.map((p) => p.text).join('');
      if (isField(element)) blocks.push({ kind: 'field', label: element.label, value: text });
      else texts.push({ kind: 'text', label: element.label, text, parts });
    }
    // A section with nothing included is not printed (never "none", D17); its withheld items are on the list.
    if (anyIncluded || [...blocks, ...texts].some((b) => b.undecided))
      sections.push({ title: section.title, blocks: [...blocks, ...texts] });
  }

  const number = copy.sections.flatMap((s) => s.elements).find((e) => e.key === 'incident.number');
  return {
    heading:
      number && isDecided(number) && number.decision === 'Included'
        ? `Incident ${copy.incidentNumber}`
        : 'Incident report',
    sections,
    protectedLine: protectedWithheld ? copy.protectedLine : undefined,
    withheld,
    undecided,
  };
}

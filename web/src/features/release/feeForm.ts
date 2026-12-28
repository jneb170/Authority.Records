// The estimate form's values and its conversions (Documents/specs/3.4-letters-and-fees.md, part "Fees"). A clerk types
// dollars, hours in quarters and minutes; the server takes whole cents, quarter hours and seconds, and works out every
// amount. Nothing here multiplies by a rate.
import { z } from 'zod';
import type { ReleaseFeeLineEntry, ReleaseFeeStatement, SaveFeeStatementBody } from './api';
import { feeLineKinds } from './labels';

/** ReleaseFees.NoteMaxLength, ReleaseFeeStatements.TextMaxLength, ReleaseFees.MaxLines, MaxQuantity and MaxCostCents. */
const noteMax = 200;
const textMax = 500;
export const maxLines = 40;
const maxQuantity = 1_000_000;
const maxCents = 100_000_000;

/** Whole cents as money: "$1,234.50", "-$10.00". */
export function money(cents: number): string {
  const text = (Math.abs(cents) / 100).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  return `${cents < 0 ? '-' : ''}$${text}`;
}

/** Cents as a field takes them back: "1234.50". */
export const dollars = (cents: number) => (cents / 100).toFixed(2);

/** What was typed as money in whole cents: "12", "12.5", "$1,200.00". Undefined when it is not an amount. */
export function toCents(text: string): number | undefined {
  const m = /^\$?\s*(\d{1,3}(?:,\d{3})+|\d+)?(?:\.(\d{1,2}))?$/.exec(text.trim());
  if (!m || (m[1] === undefined && m[2] === undefined)) return undefined;
  const cents = Number((m[1] ?? '0').replace(/,/g, '')) * 100 + Number((m[2] ?? '0').padEnd(2, '0'));
  return Number.isSafeInteger(cents) && cents <= maxCents ? cents : undefined;
}

const unitOf = (kind: string) => feeLineKinds.find((k) => k.id === kind)?.unit;

/** What the server takes for a line's typed amount, or why it is not one. */
export function readAmount(kind: string, text: string): { quantity: number; costCents?: number } | { error: string } {
  const typed = text.trim().replace(/,(?=\d{3}\b)/g, '');
  const unit = unitOf(kind);
  if (unit === 'cost') {
    const cents = toCents(text);
    return cents ? { quantity: 0, costCents: cents } : { error: 'Give dollars and cents, such as 4.50.' };
  }
  const number = /^\d*\.?\d+$|^\d+\.$/.test(typed) ? Number(typed) : NaN;
  if (!(number > 0)) return { error: unit === 'count' ? 'Give how many, above none.' : 'Give the time, above none.' };
  const quantity = unit === 'hours' ? number * 4 : unit === 'minutes' ? Math.round(number * 60) : number;
  if (!Number.isInteger(quantity))
    return { error: unit === 'hours' ? 'Give hours in quarters, such as 1.25.' : 'Give a whole number.' };
  if (quantity === 0) return { error: 'Give the time, above none.' };
  return quantity > maxQuantity ? { error: 'That is more than a statement holds.' } : { quantity };
}

/** A stored line's amount as the form takes it back. */
export function amountText(line: {
  kind: string;
  quantity: number;
  amountCents: number;
  /** What was typed for a line at cost: the law may have charged less, or nothing. */
  costCents?: number | null | undefined;
}): string {
  const unit = unitOf(line.kind);
  if (unit === 'cost') return dollars(line.costCents ?? line.amountCents);
  if (unit === 'hours') return String(line.quantity / 4);
  // To the second, so a value nobody changed is sent back as it was stored.
  if (unit === 'minutes') return String(Number((line.quantity / 60).toFixed(3)));
  return String(line.quantity);
}

const lineSchema = z.object({ kind: z.string(), amount: z.string(), purpose: z.string(), note: z.string() });
export type FeeLineValues = z.infer<typeof lineSchema>;

/** A line nobody filled in: it is left out, so the lines a new estimate starts with cost nothing to ignore. */
export const isEmptyLine = (l: FeeLineValues) => !l.amount.trim() && !l.note.trim();

export const feeSchema = z
  .object({
    lines: z.array(lineSchema),
    separateBuildings: z.boolean(),
    lessCostlyWay: z.string().trim().max(textMax, `At most ${textMax} characters.`),
    combined: z.array(z.string()),
  })
  .superRefine((v, ctx) => {
    v.lines.forEach((line, i) => {
      if (isEmptyLine(line)) return;
      const add = (field: keyof FeeLineValues, message: string) =>
        ctx.addIssue({ code: 'custom', path: ['lines', i, field], message });
      const read = readAmount(line.kind, line.amount);
      if ('error' in read) add('amount', read.error);
      if (line.note.trim().length > noteMax) add('note', `At most ${noteMax} characters.`);
      if (line.kind === 'OtherLaw' && !line.note.trim()) add('note', 'Name the law that sets this charge.');
    });
    if (v.lines.every(isEmptyLine))
      ctx.addIssue({ code: 'custom', path: ['lines', 0, 'amount'], message: 'Fill in at least one line.' });
  });
export type FeeValues = z.infer<typeof feeSchema>;

export const newLine = (kind: string): FeeLineValues => ({
  kind,
  amount: '',
  purpose: kind === 'Labor' ? 'LocateAndCopy' : '',
  note: '',
});

/**
 * What the form opens with: the statement being changed; else the last estimate, since the final charge and an updated
 * estimate are mostly the same lines; else the two lines nearly every request has.
 */
export function feeValues(from: ReleaseFeeStatement | undefined): FeeValues {
  const lines = (from?.lines ?? [])
    .filter((l) => unitOf(l.kind)) // the overhead is worked out, never typed
    .map((l) => ({ kind: l.kind, amount: amountText(l), purpose: l.purpose ?? '', note: l.note ?? '' }));
  return {
    lines: lines.length > 0 ? lines : [newLine('StandardPage'), newLine('Labor')],
    separateBuildings: from?.separateBuildingsOrRemoteStorage ?? false,
    lessCostlyWay: from?.lessCostlyWay ?? '',
    combined: from?.combinedRequestIds ?? [],
  };
}

export function toFeeBody(v: FeeValues): Omit<SaveFeeStatementBody, 'expectedVersion'> {
  const lines = v.lines
    .filter((l) => !isEmptyLine(l))
    .map((l): ReleaseFeeLineEntry => {
      const read = readAmount(l.kind, l.amount);
      if ('error' in read) throw new Error(read.error); // the schema refused it before
      return {
        kind: l.kind,
        quantity: read.quantity,
        costCents: read.costCents,
        purpose: l.kind === 'Labor' && l.purpose ? l.purpose : undefined,
        note: l.note.trim() || undefined,
      };
    });
  return {
    lines,
    separateBuildingsOrRemoteStorage: v.separateBuildings,
    lessCostlyWay: v.lessCostlyWay || undefined,
    combinedRequestIds: v.combined,
  };
}

/** The server names a line's field "Lines[2].Note"; its quantity and its cost are the form's one amount. */
export function feeServerField(name: string): string | undefined {
  const m = /^lines\[(\d+)\]\.(\w+)$/i.exec(name);
  if (m) {
    const field = { quantity: 'amount', costcents: 'amount', note: 'note', purpose: 'purpose', kind: 'kind' }[
      (m[2] ?? '').toLowerCase()
    ];
    return field && `lines.${m[1]}.${field}`;
  }
  return name.toLowerCase() === 'lesscostlyway' ? 'lessCostlyWay' : undefined;
}

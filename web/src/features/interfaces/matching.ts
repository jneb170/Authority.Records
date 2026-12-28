// The field mapper's rules in the browser (roadmap 1G.0 PR 7, D37; specification, "Mapping and crosswalks"): the fixed list of
// changes in words, what each needs before it can be saved, the change a field starts with, and what a line says in a
// sentence. The server holds the rules (InterfaceMappingChange.Problem, InterfaceMappingRunner.Problems) and says which changes
// can make a field (`changes`); what is checked here is only what would otherwise be a refusal of the whole save.
import { zoneLabel } from '../../time/zoneLabels';
import type {
  ChangeKind,
  DatePattern,
  FieldKind,
  LetterCase,
  MappingLine,
  OurField,
  UnitConversion,
} from './mappingApi';

export const changeLabels: Record<ChangeKind, string> = {
  Copy: 'Copy as it is',
  Combine: 'Combine fields',
  Split: 'Take a part',
  DateTime: 'Read a date and time',
  Units: 'Change the units',
  CaseAndSpacing: 'Tidy case and spacing',
  Constant: 'Fixed value when empty',
  Crosswalk: 'Match its codes',
};

export const patternLabels: Record<Exclude<DatePattern, 'Unspecified'>, string> = {
  Iso8601: '2026-12-21T14:30 (ISO 8601)',
  MonthDayYear24Hour: '12/21/2026 14:30',
  MonthDayYear12Hour: '12/21/2026 2:30 PM',
  Compact: '20261221143000 or 202612211430',
  UnixSeconds: 'Seconds since 1970 (1798000000)',
};

export const conversionLabels: Record<Exclude<UnitConversion, 'Unspecified'>, string> = {
  FeetAndInchesToInches: 'Feet and inches to inches',
  CentimetersToInches: 'Centimeters to inches',
  KilogramsToPounds: 'Kilograms to pounds',
};

export const caseLabels: Record<LetterCase, string> = {
  AsGiven: 'As it is',
  Upper: 'UPPER CASE',
  Lower: 'lower case',
  Title: 'Title Case',
};

/** InterfaceMappingChange's limits. */
export const limits = { separator: 10, constant: 500, combine: 10, position: 1000, fieldName: 200 };

/** What a field of ours holds, in a few words. */
export function kindText(field: OurField): string {
  const texts: Record<FieldKind, string> = {
    Text: `Text, up to ${field.maxLength.toLocaleString('en-US')} characters`,
    Instant: 'Date and time',
    WholeNumber:
      field.minimum !== null && field.maximum !== null
        ? `Whole number, ${field.minimum} to ${field.maximum}`
        : 'Whole number',
    Code: 'One of our codes',
  };
  return texts[field.kind];
}

/** Their fields a line reads. */
export const reads = (line: MappingLine): string[] => line.from ?? [];

const clock = String.raw`(?<h>\d{1,2}):(?<min>\d{2})(:(?<s>\d{2}))?`;
const shapes: [DatePattern, RegExp][] = [
  [
    'Iso8601',
    /^(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})[T ](?<h>\d{2}):(?<min>\d{2})(:(?<s>\d{2})(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})?$/,
  ],
  ['MonthDayYear24Hour', new RegExp(String.raw`^(?<m>\d{1,2})/(?<d>\d{1,2})/(?<y>\d{4}) ${clock}$`)],
  [
    'MonthDayYear12Hour',
    new RegExp(String.raw`^(?<m>\d{1,2})/(?<d>\d{1,2})/(?<y>\d{4}) ${clock} (?<half>[AP]M)$`, 'i'),
  ],
  ['Compact', /^(?<y>\d{4})(?<m>\d{2})(?<d>\d{2})(?<h>\d{2})(?<min>\d{2})(?<s>\d{2})?$/],
  ['UnixSeconds', /^\d{9,10}$/],
];

/** Whether a shape reads a value as a date there is: 21/12/2026 has the shape of month, day, year, and is none. */
function readsAs(shape: RegExp, example: string): boolean {
  const match = shape.exec(example.trim());
  if (!match) return false;
  if (!match.groups) return true;
  const { y, m, d, h, min, s = '0', half } = match.groups;
  const [year, month, day, hour] = [Number(y), Number(m), Number(d), Number(h)];
  const date = new Date(Date.UTC(year, month - 1, day));
  return (
    date.getUTCMonth() === month - 1 &&
    date.getUTCDate() === day &&
    (half ? hour >= 1 && hour <= 12 : hour <= 23) &&
    Number(min) <= 59 &&
    Number(s) <= 59
  );
}

/** The first named pattern that reads every example, as "suggest matches" does on the server; undefined when none does. */
export function guessPattern(examples: readonly string[]): DatePattern | undefined {
  if (!examples.length) return undefined;
  return shapes.find(([, shape]) => examples.every((e) => readsAs(shape, e)))?.[0];
}

/** The change a field takes when one of their fields is first chosen for it. */
export function firstLine(field: OurField, from: string, examples: readonly string[]): MappingLine {
  if (field.kind === 'Instant')
    return { to: field.key, change: 'DateTime', from: [from], pattern: guessPattern(examples) ?? null };
  return { to: field.key, change: field.kind === 'Code' ? 'Crosswalk' : 'Copy', from: [from] };
}

/** The line reading another of their fields, its change kept where it reads one; a date's pattern is read again from the new one. */
export function readFrom(field: OurField, line: MappingLine | undefined, from: string, examples: readonly string[]) {
  if (!line || line.change === 'Combine') return firstLine(field, from, examples);
  if (line.change === 'DateTime')
    // Kept only where there is no example to say otherwise: one that reads none of them is asked for again.
    return {
      ...line,
      from: [from],
      pattern: examples.length ? (guessPattern(examples) ?? null) : (line.pattern ?? null),
    };
  return { ...line, from: [from] };
}

/** What a line still lacks before the draft can be saved, or undefined. */
export function lineProblem(field: OurField, line: MappingLine): string | undefined {
  const from = reads(line);
  const hasControl = (s: string) => /\p{Cc}/u.test(s);
  if (line.change === 'Combine') {
    if (from.filter(Boolean).length < 2 || from.some((f) => !f)) return 'Choose two or more fields to combine.';
    if (from.length > limits.combine) return `Combine at most ${limits.combine} fields.`;
  } else if (line.change !== 'Constant' && !from[0]?.trim()) return 'Choose the field it is made from.';
  if (from.some((f) => f.length > limits.fieldName || hasControl(f)))
    return `Their field’s name is at most ${limits.fieldName} characters.`;
  if (hasControl(line.separator ?? '')) return 'The separator cannot hold a tab or a line break.';

  const isPosition = (n: number | null | undefined) =>
    typeof n === 'number' && Number.isInteger(n) && n >= 1 && n <= limits.position;
  switch (line.change) {
    case 'Split':
      if (line.start != null || line.length != null)
        return isPosition(line.start) && isPosition(line.length)
          ? undefined
          : `The first character and how many are each 1 to ${limits.position}.`;
      if (!line.separator) return 'Enter the separator between the parts.';
      return isPosition(line.part) ? undefined : `The part is a number from 1 to ${limits.position}.`;
    case 'DateTime':
      return line.pattern && line.pattern !== 'Unspecified' ? undefined : 'Choose how its dates are written.';
    case 'Units':
      return line.conversion && line.conversion !== 'Unspecified' ? undefined : 'Choose the units to change from.';
    case 'CaseAndSpacing':
      return (line.case ?? 'AsGiven') !== 'AsGiven' || line.collapseSpaces || line.removePunctuation
        ? undefined
        : 'Choose a case, or what to tidy.';
    case 'Constant':
      return constantProblem(field, line.value ?? '');
    default:
      return undefined;
  }
}

function constantProblem(field: OurField, value: string): string | undefined {
  const v = value.trim();
  if (!v) return 'Enter the fixed value.';
  if (/\p{Cc}/u.test(value)) return 'The fixed value cannot hold a tab or a line break.';
  if (field.kind === 'Code')
    return field.codes.some((c) => c.value.toLowerCase() === v.toLowerCase()) ? undefined : 'Choose one of our codes.';
  if (field.kind === 'WholeNumber') {
    const n = Number(v);
    const fits = /^[+-]?\d+$/.test(v) && n >= (field.minimum ?? -(2 ** 31)) && n <= (field.maximum ?? 2 ** 31 - 1);
    return fits ? undefined : `Enter a ${kindText(field).toLowerCase()}.`;
  }
  const most = Math.min(field.maxLength, limits.constant);
  return v.length > most ? `At most ${most} characters.` : undefined;
}

const quoted = (s: string | null | undefined) => (s === ' ' ? 'a space' : s ? `“${s}”` : 'nothing');

/** The change in a sentence, without naming their field, which the row shows beside it. */
export function describeChange(field: OurField, line: MappingLine): string {
  switch (line.change) {
    case 'Combine':
      return `Combined, with ${quoted(line.separator ?? ' ')} between`;
    case 'Split':
      return line.start != null || line.length != null
        ? `${line.length ?? '?'} characters from character ${line.start ?? '?'}`
        : `Part ${line.part ?? '?'} between ${quoted(line.separator)}`;
    case 'DateTime': {
      const pattern = line.pattern && line.pattern !== 'Unspecified' ? patternLabels[line.pattern] : undefined;
      if (!pattern) return changeLabels.DateTime;
      return `Written as ${pattern}${line.timeZoneId ? `, in ${zoneLabel(line.timeZoneId)} time` : ''}`;
    }
    case 'Units':
      return line.conversion && line.conversion !== 'Unspecified'
        ? conversionLabels[line.conversion]
        : changeLabels.Units;
    case 'CaseAndSpacing':
      return (
        [
          (line.case ?? 'AsGiven') !== 'AsGiven' && caseLabels[line.case ?? 'AsGiven'],
          line.collapseSpaces && 'extra spaces removed',
          line.removePunctuation && 'punctuation removed',
        ]
          .filter(Boolean)
          .join(', ') || changeLabels.CaseAndSpacing
      );
    case 'Constant': {
      const label = field.codes.find((c) => c.value === line.value)?.label ?? line.value;
      return reads(line).length ? `${quoted(label)} when theirs is empty` : `Always ${quoted(label)}`;
    }
    default:
      return changeLabels[line.change];
  }
}

/** The settings a line has beside its fields, so two lines compare and one is sent with nothing left over from another change. */
export function clean(line: MappingLine): MappingLine {
  const { to, change } = line;
  const from = reads(line);
  switch (change) {
    case 'Combine':
      return { to, change, from, separator: line.separator ?? ' ' };
    case 'Split':
      return line.start != null || line.length != null
        ? { to, change, from, start: line.start ?? null, length: line.length ?? null }
        : { to, change, from, separator: line.separator ?? null, part: line.part ?? null };
    case 'DateTime':
      return { to, change, from, pattern: line.pattern ?? null, timeZoneId: line.timeZoneId || null };
    case 'Units':
      return { to, change, from, conversion: line.conversion ?? null };
    case 'CaseAndSpacing':
      return {
        to,
        change,
        from,
        case: line.case ?? 'AsGiven',
        collapseSpaces: line.collapseSpaces ?? false,
        removePunctuation: line.removePunctuation ?? false,
      };
    case 'Constant':
      return { to, change, from: from.filter(Boolean), value: line.value ?? '' };
    default:
      return { to, change, from };
  }
}

export type Lines = ReadonlyMap<string, MappingLine>;

export const linesOf = (lines: readonly MappingLine[]): Lines => new Map(lines.map((l) => [l.to, clean(l)]));

/** Whether two sets of lines say the same, whatever order they are in. */
export function sameLines(a: Lines, b: Lines): boolean {
  return a.size === b.size && [...a].every(([to, line]) => JSON.stringify(b.get(to)) === JSON.stringify(line));
}

/** The lines as they are saved, in our fields' order; one for a field the type no longer has is left out, as it makes nothing. */
export const toRequest = (fields: readonly OurField[], lines: Lines): MappingLine[] =>
  fields.flatMap((f) => lines.get(f.key) ?? []);

/** Our fields nothing makes yet that a mapping cannot go live without: the required ones, and those needed by one that is made. */
export const missingRequired = (fields: readonly OurField[], lines: Lines): OurField[] =>
  fields.filter((f) => !lines.has(f.key) && (f.required || (f.requiredWith !== null && lines.has(f.requiredWith))));

/** The content type a sample goes as, by its name first (Windows calls a CSV an Excel file); undefined for one the server does not take. */
export function sampleContentType(file: Pick<File, 'name' | 'type'>): string | undefined {
  const byName: Record<string, string> = {
    csv: 'text/csv',
    txt: 'text/plain',
    json: 'application/json',
    xml: 'application/xml',
  };
  const extension = /\.([a-z0-9]+)$/i.exec(file.name)?.[1]?.toLowerCase();
  if (extension) return byName[extension];
  return Object.values(byName).includes(file.type) ? file.type : undefined;
}

/** InterfaceFileLimits.Sample.MaxBytes. */
export const sampleMaxBytes = 1024 * 1024;

export function sampleFileProblem(file: File): string | undefined {
  if (!sampleContentType(file)) return 'Choose a CSV, JSON or XML file.';
  if (file.size === 0) return 'This file is empty.';
  if (file.size > sampleMaxBytes) return 'A sample is at most 1 MB: a few items are enough.';
  return undefined;
}

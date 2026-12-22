// Matching codes in the browser (roadmap 1G.0 PR 7; D9): the values that still need an answer, from messages and from the
// sample; the answers a value can take, as one list of choices; and the request a choice becomes. An answer is one of our
// codes or says something else on purpose; nothing falls back to "other".
import type { components } from '../../api/schema.gen';
import type { Crosswalk, CrosswalkEntry, Disposition, Preview } from './mappingApi';

/** A value of theirs with no answer yet: met by a message (it has an entry), found in the sample, or both. */
export interface Unanswered {
  key: string;
  theirValue: string;
  entry: CrosswalkEntry | undefined;
  /** How many of the sample's items carry it; 0 where only messages did. */
  inSample: number;
}

/** One value of theirs, as the server matches it: trimmed, whatever its case (InterfaceCrosswalkEntry.MatchKeyOf). */
export const matchKey = (value: string) => value.trim().toUpperCase();

/** A row's key across the page's lists. */
export const rowKey = (listKey: string, value: string) => `${listKey}|${matchKey(value)}`;

export function unansweredOf(list: Crosswalk, inSample: Preview['unmatchedCodes']): Unanswered[] {
  const rows = new Map<string, Unanswered>();
  for (const entry of list.entries)
    if (entry.disposition === 'NoneYet' && entry.theirValue !== null) {
      const key = rowKey(list.listKey, entry.theirValue);
      rows.set(key, { key, theirValue: entry.theirValue, entry, inSample: 0 });
    }
  // A preview read before an answer was saved still lists the value: the crosswalk is the newer of the two.
  const answered = new Set(
    list.entries.flatMap((e) =>
      e.disposition !== 'NoneYet' && e.theirValue !== null ? [rowKey(list.listKey, e.theirValue)] : [],
    ),
  );
  for (const code of inSample) {
    if (code.listKey !== list.listKey) continue;
    const key = rowKey(list.listKey, code.theirValue);
    if (answered.has(key)) continue;
    const row = rows.get(key);
    rows.set(
      key,
      row
        ? { ...row, inSample: code.items }
        : { key, theirValue: code.theirValue, entry: undefined, inSample: code.items },
    );
  }
  // What holds the most messages first, then what the sample holds most of.
  return [...rows.values()].sort(
    (a, b) =>
      (b.entry?.timesHeld ?? 0) - (a.entry?.timesHeld ?? 0) ||
      b.inSample - a.inSample ||
      a.theirValue.localeCompare(b.theirValue),
  );
}

const codePrefix = 'code:';

const answerLabels: Record<Exclude<Disposition, 'MapTo'>, string> = {
  NoneYet: 'No answer yet',
  Unknown: 'Unknown, on purpose',
  NotRecorded: 'Not recorded, on purpose',
  SkipMessage: 'Skip messages with this code',
  RejectRow: 'Reject the row',
};

/** The choices for one value: our codes, then the answers that are none of them. `keep` is an answer now given that is no longer offered. */
export function choicesOf(list: Crosswalk, keep?: Pick<CrosswalkEntry, 'disposition' | 'ourValue' | 'ourLabel'>) {
  const codes = list.answers.includes('MapTo')
    ? list.ourCodes.map((c) => ({ id: `${codePrefix}${c.value}`, label: c.label }))
    : [];
  if (keep?.disposition === 'MapTo' && keep.ourValue && !codes.some((c) => c.id === `${codePrefix}${keep.ourValue}`))
    codes.push({ id: `${codePrefix}${keep.ourValue}`, label: `${keep.ourLabel ?? keep.ourValue} (no longer offered)` });
  const others = list.answers
    .filter((a): a is Exclude<Disposition, 'MapTo'> => a !== 'MapTo')
    .map((a) => ({ id: a as string, label: answerLabels[a] }));
  const none = others.filter((o) => o.id === 'NoneYet');
  return [...none, ...codes, ...others.filter((o) => o.id !== 'NoneYet')];
}

export const choiceOf = (entry: Pick<CrosswalkEntry, 'disposition' | 'ourValue'> | undefined): string =>
  !entry ? 'NoneYet' : entry.disposition === 'MapTo' ? `${codePrefix}${entry.ourValue ?? ''}` : entry.disposition;

/** An answer in words. */
export const answerText = (entry: CrosswalkEntry): string =>
  entry.disposition === 'MapTo' ? (entry.ourLabel ?? entry.ourValue ?? '') : answerLabels[entry.disposition];

/** A choice made on the page and not saved yet, with the revision of the entry it was made on. */
export interface Staged {
  key: string;
  listKey: string;
  theirValue: string;
  choice: string;
  expectedRevision: number | null;
}

export function answerRequest(s: Staged): components['schemas']['SetInterfaceCrosswalkEntryRequest'] {
  const isCode = s.choice.startsWith(codePrefix);
  return {
    theirValue: s.theirValue,
    disposition: isCode ? 'MapTo' : (s.choice as Disposition),
    ourValue: isCode ? s.choice.slice(codePrefix.length) : null,
    expectedRevision: s.expectedRevision,
  };
}

/** InterfaceCrosswalkEntry.TheirValueMaxLength. */
export const valueMaxLength = 100;

/** What is wrong with a value typed to be added, or undefined. */
export function valueProblem(value: string, list: Crosswalk): string | undefined {
  if (!value.trim()) return 'Enter their code.';
  if (/\p{Cc}/u.test(value.trim())) return 'A code cannot hold a tab or a line break.';
  if (list.entries.some((e) => e.theirValue !== null && matchKey(e.theirValue) === matchKey(value)))
    return 'This code is already on the list.';
  return undefined;
}

/**
 * What an answer in a list decides beyond the code itself, where that is not plain from the choices (D11): a call's type says
 * who may see the call (CallForServiceMessage.CallTypes).
 */
export const listNotes: Record<string, string> = {
  'call-type':
    'This decides who sees each call. Any answer but “Everyone who reads calls” keeps the call to people who may see juvenile records.',
};

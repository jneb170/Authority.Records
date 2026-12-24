// The words the review queue shows for the engine's values. The generated types make a missing one a type error.
import type { NoDraft, Refusal, Rejection, SuggestionItem, SuggestionKind, SuggestionStatus, View } from './api';

export const viewLabels: Record<View, string> = {
  Open: 'Waiting',
  Accepted: 'Accepted',
  Rejected: 'Rejected',
  Undone: 'Undone',
  Settled: 'No answer needed',
};

export const emptyViews: Record<View, string> = {
  Open: 'Nothing waits for you.',
  Accepted: 'Nothing was accepted yet.',
  Rejected: 'Nothing was rejected yet.',
  Undone: 'No accept was undone.',
  Settled: 'None. What dispatch took back, or a report made needless, is listed here.',
};

export const kindLabels: Record<SuggestionKind, string> = {
  NewReport: 'New report',
  ReportChange: 'Change to a report',
};

export const statusLabels: Record<SuggestionStatus, string> = {
  Waiting: 'Waiting',
  BeingAccepted: 'Being accepted',
  Accepted: 'Accepted',
  Rejected: 'Rejected',
  Undone: 'Undone',
  Withdrawn: 'No answer needed',
};

export const rejectionLabels: Record<Rejection, string> = {
  NoReportNeeded: 'No report is needed',
  AlreadyReported: 'A report already covers it',
  DuplicateCall: 'It is a second call about the same event',
  OtherAgency: 'It belongs to another agency',
  ReportStands: 'The report is right as it stands',
  WrongInformation: 'Dispatch’s information is wrong',
};

/** Why the last accept did not go through, for whoever looks at it next. */
export const refusalLabels: Record<Refusal, string> = {
  NotPermitted: 'their role may not change the report',
  Locked: 'someone else was editing the report',
  WaitingForReview: 'the report was waiting for a supervisor’s review',
  NeedsAmendment: 'the report is approved, so it changes only by an amendment',
  ChangedMeanwhile: 'the report had changed meanwhile',
  NotValid: 'a value was not valid',
  LimitReached: 'the demo’s limit for new records was reached',
  RuleRefused: 'one of the report’s rules refused it',
};

/**
 * Why no draft was started by itself, in an agency that has them started (D17): short, for a row of the queue. The server sends
 * `NotMade` for `OfficerCannotStart` too, so that it hints at neither a colleague's access nor a report the reader may not see.
 */
export const noDraftLabels: Record<NoDraft, string> = {
  OfficerNotMatched: 'No draft started: no officer we know',
  OfficerCannotStart: 'No draft started',
  ReportMayExist: 'No draft started: a report may exist',
  CallTooOld: 'No draft started: an old call',
  NotMade: 'No draft started',
};

const notMade =
  'No draft could be started for the first officer dispatch lists. They may not be active here, may not write reports or may not see this kind of call, or something else got in the way. Accept it to start the draft yourself, then name its reporting officer.';

/** The same in a sentence that says what to do about it, for the open one. */
export const noDraftReasons: Record<NoDraft, string> = {
  OfficerNotMatched:
    'Dispatch names no officer who is matched to a person here. Accept it to start the draft yourself, then name its reporting officer.',
  OfficerCannotStart: notMade,
  ReportMayExist:
    'A report has this call’s number, or the call’s report was deleted or voided. Check before you start another.',
  CallTooOld: 'The call is older than your agency has drafts started for.',
  NotMade: notMade,
};

/** The suggestion's own field names (CallForServiceMessage). */
export const fieldNames = {
  callNumber: 'call-number',
  received: 'received-at',
  address: 'address',
  place: 'place-name',
  city: 'city',
} as const;

const fieldLabels: Record<string, string> = {
  [fieldNames.callNumber]: 'call number',
  [fieldNames.received]: 'time received',
  [fieldNames.address]: 'address',
  [fieldNames.place]: 'place',
  [fieldNames.city]: 'city',
};

/** "Address, time received": what a change is about. Fields this release has no word for are left to the panel. */
export function changedText(fields: readonly string[]): string {
  const words = fields.flatMap((f) => fieldLabels[f] ?? []);
  const text = words.join(', ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export const reportName = (r: { incidentNum: string | null; recordNumber: number | null }) =>
  r.incidentNum || (r.recordNumber ? `ID ${r.recordNumber}` : 'the report');

/** How long it has waited, in the largest unit that says it: "12 min", "3 h", "2 days". */
export function waitedFor(sinceUtcMs: number, now: number): string {
  const minutes = Math.max(0, Math.floor((now - sinceUtcMs) / 60_000));
  if (minutes < 1) return 'under 1 min';
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h`;
  const days = Math.floor(hours / 24);
  return days === 1 ? '1 day' : `${days} days`;
}

/** The same, as a screen reader should say it. */
export const waitedForSpoken = (text: string) =>
  text
    .replace(/(\d+) min$/, (_, n) => `${n} ${n === '1' ? 'minute' : 'minutes'}`)
    .replace(/(\d+) h$/, (_, n) => `${n} ${n === '1' ? 'hour' : 'hours'}`);

/** "Theft, call 26-041877": one suggestion's name, wherever it is shown. */
export const titleOf = (s: Pick<SuggestionItem, 'callType' | 'callNumber'>) => `${s.callType}, call ${s.callNumber}`;

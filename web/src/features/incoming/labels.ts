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
  // A kind or status a later release stored: the queue leaves such a row out, so these are only for completeness.
  Unknown: 'From a later version',
};

export const statusLabels: Record<SuggestionStatus, string> = {
  Waiting: 'Waiting',
  BeingAccepted: 'Being accepted',
  Accepted: 'Accepted',
  Rejected: 'Rejected',
  Undone: 'Undone',
  Withdrawn: 'No answer needed',
  Unknown: 'From a later version',
};

export const rejectionLabels: Record<Rejection, string> = {
  // What a later release stored and this one cannot name.
  AnotherReason: 'Another reason',
  NoReportNeeded: 'No report is needed',
  AlreadyReported: 'A report already covers it',
  DuplicateCall: 'It is a second call about the same event',
  OtherAgency: 'It belongs to another agency',
  ReportStands: 'The report is right as it stands',
  WrongInformation: 'Dispatch’s information is wrong',
};

/** Why the last accept did not go through, for whoever looks at it next. */
export const refusalLabels: Record<Refusal, string> = {
  AnotherReason: 'something else got in the way',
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
 * Why it was not answered by itself, on a connection whose rule for that kind of incoming data is on (roadmap 1G.0 PR 22): short, for
 * a row of the queue. The server sends `NotMade` for `OfficerCannotStart` and `UploaderCannotChange` too, so that it hints at
 * neither a colleague's access nor a report the reader may not see.
 */
const noDraftLabels: Record<NoDraft, string> = {
  OfficerNotMatched: 'No draft started: no officer we know',
  OfficerCannotStart: 'No draft started',
  ReportMayExist: 'No draft started: a report may exist',
  CallTooOld: 'No draft started: an old call',
  NotMade: 'No draft started',
  PlaceToChoose: 'Not changed: choose the place',
  ReportLocked: 'Not changed: report was being edited',
  ReportInReview: 'Not changed: report was in review',
  ReportApproved: 'Not changed: report was approved',
  ReportFinished: 'Not changed: report is closed',
  ReportDiffers: 'Not changed: report says something else',
  ValueNotValid: 'Not changed: a value is not valid',
  DecidedBefore: 'Not changed: a person decided before',
  UploaderCannotChange: 'Not changed automatically',
  ReportRestricted: 'Not changed: report is restricted',
  CallAboutChild: 'Not changed: call may be about a child',
  LargeChange: 'Not changed: a large change of a time',
  NumberInUse: 'Not changed: the number is in use',
  CorrectedOften: 'Not changed: corrected often',
  CallMayRepeat: 'No draft started: may repeat a call',
};

const notMade =
  'No draft could be started for the first officer dispatch lists. They may not be active here, may have no name on their account, may not write reports or may not see this kind of call, or something else got in the way. Accept it to start the draft yourself, then name its reporting officer.';

/** The same in a sentence that says what to do about it, for the open one. */
const noDraftReasons: Record<NoDraft, string> = {
  OfficerNotMatched:
    'Dispatch names no officer who is matched to a person here. Accept it to start the draft yourself, then name its reporting officer.',
  OfficerCannotStart: notMade,
  ReportMayExist:
    'A report has this call’s number, or the call’s report was deleted or voided. Check before you start another.',
  CallTooOld: 'The call is older than your agency has drafts started for.',
  NotMade: notMade,
  PlaceToChoose: 'Dispatch corrected the address, and a person always chooses the place. Choose it below, then accept.',
  ReportLocked: 'Someone was editing the report when this came. Accept it once they are done.',
  ReportInReview: 'The report was waiting for a supervisor’s review when this came.',
  ReportApproved: 'The report was approved before this came, so a person decides whether it still changes.',
  ReportFinished: 'The report was closed before this came, so a person decides whether it still changes.',
  ReportDiffers: 'The report no longer says what dispatch said before. Compare the two, then accept or reject it.',
  ValueNotValid: 'The report cannot hold one of the values, such as a time in the future. Check it before you accept.',
  DecidedBefore:
    'Someone rejected, undid or changed an earlier correction from dispatch to this report, so a person decides on this one too.',
  UploaderCannotChange: 'Something got in the way. Accept or reject it yourself.',
  ReportRestricted:
    'The report is restricted, so nothing from dispatch goes into it by itself. Someone who may see it decides.',
  CallAboutChild:
    'This call’s type, or that of another call its report is linked to, is about a child or is not answered in the connection’s codes any more, so a person decides what goes into the report.',
  LargeChange:
    'The corrected time is further from the report’s than this connection lets through by itself. That is more often a wrong date than a correction: check it before you accept.',
  NumberInUse:
    'Another call or report of about the same time has the corrected number. Check which is right before you accept.',
  CorrectedOften:
    'Dispatch’s corrections went into this report three times in a day already. A value that keeps changing is not settled: check it before you accept.',
  CallMayRepeat:
    'A draft was started for the same officer at the same address within half an hour of this call. It may be the same event: check before you start another.',
};

type Left = Pick<SuggestionItem, 'kind' | 'noDraft'>;

/** Why the engine left this one to a person: for its row, and in full for the open one. Undefined where it was not asked. */
export function leftLabel({ kind, noDraft }: Left): string | undefined {
  if (!noDraft) return undefined;
  return kind === 'ReportChange' && noDraft === 'NotMade' ? 'Not changed automatically' : noDraftLabels[noDraft];
}

export function leftReason({ kind, noDraft }: Left): { title: string; text: string } | undefined {
  if (!noDraft) return undefined;
  if (kind === 'NewReport') return { title: 'No draft was started automatically', text: noDraftReasons[noDraft] };
  return {
    title: 'The report was not changed automatically',
    text: noDraft === 'NotMade' ? 'Something got in the way. Accept or reject it yourself.' : noDraftReasons[noDraft],
  };
}

/** Accepted by the engine and not by a person (D17): a draft it started for an officer, or a change it made to a report. */
export const isAutomatic = (s: Pick<SuggestionItem, 'status' | 'answeredBy' | 'draftedFor' | 'kind'>) =>
  (s.status === 'Accepted' || s.status === 'Undone') &&
  !s.answeredBy &&
  (s.kind === 'ReportChange' || Boolean(s.draftedFor));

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

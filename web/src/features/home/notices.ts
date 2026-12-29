// What a notification says (roadmap 4.4): one sentence, with the record's number and who did it as the values in it. Pure, so it is
// tested without a screen. A kind this page does not know yet (a server one release ahead) still leads to its record.
import { formatCalendarDate } from '../incidents/people';
import type { Notice } from './noticesApi';

/** A piece of the sentence: the app's words, or a value (the record, a name, a date). */
export interface Piece {
  text: string;
  value?: true;
}

const recordWords: Record<string, string> = {
  Incident: 'Report',
  Arrest: 'Arrest report',
  FieldContact: 'Field contact',
  Case: 'Case',
  InterfaceConnection: 'Interface connection',
};

/** "Report 26-004512"; within a sentence the kind is in lower case. */
function record(notice: Notice, first: boolean): Piece[] {
  const word = recordWords[notice.recordType] ?? 'Record';
  return [{ text: first ? word : word.toLowerCase() }, { text: notice.identifier, value: true }];
}

/** Who did it, left out where the account has no name. */
const by = (notice: Notice, word = 'by'): Piece[] =>
  notice.byName ? [{ text: word }, { text: notice.byName, value: true }] : [];

/** The day a task is due, without the year it is in. */
const dayOf = (date: string, today: string) => {
  const day = formatCalendarDate(date) ?? date;
  return date.slice(0, 4) === today.slice(0, 4) ? day.replace(/, \d{4}$/, '') : day;
};

const sentences: Record<string, (notice: Notice, today: string) => Piece[]> = {
  Returned: (n) => [...record(n, true), { text: 'was returned to you' }, ...by(n)],
  Approved: (n) => [...record(n, true), { text: 'was approved' }, ...by(n)],
  BackForReview: (n) => [...record(n, true), { text: 'you returned was sent in again' }, ...by(n)],
  SupplementReturned: (n) => [{ text: 'Your supplement on' }, ...record(n, false), { text: 'was returned' }, ...by(n)],
  SupplementApproved: (n) => [{ text: 'Your supplement on' }, ...record(n, false), { text: 'was approved' }, ...by(n)],
  SupplementBackForReview: (n) => [
    { text: 'The supplement you returned on' },
    ...record(n, false),
    { text: 'was sent in again' },
    ...by(n),
  ],
  ReopenApproved: (n) => [{ text: 'Your request to reopen' }, ...record(n, false), { text: 'was approved' }, ...by(n)],
  ReopenDeclined: (n) => [{ text: 'Your request to reopen' }, ...record(n, false), { text: 'was declined' }, ...by(n)],
  CaseAssigned: (n) => [...record(n, true), { text: 'was assigned to you' }, ...by(n)],
  CaseRequestApproved: (n) => [{ text: 'Your request on' }, ...record(n, false), { text: 'was approved' }, ...by(n)],
  CaseRequestReturned: (n) => [{ text: 'Your request on' }, ...record(n, false), { text: 'was returned' }, ...by(n)],
  TaskAssigned: (n, today) => [
    { text: 'You have a task on' },
    ...record(n, false),
    ...by(n, 'from'),
    ...(n.dueOn ? [{ text: 'due' }, { text: dayOf(n.dueOn, today), value: true as const }] : []),
  ],
  TaskDone: (n) => [{ text: 'The task you gave on' }, ...record(n, false), { text: 'was done' }, ...by(n)],
  // Roadmap 1G.0 PR 23: told to who may start it again. The record is the connection, by its name; its page says why.
  AcceptanceStopped: (n) => [
    { text: 'Automatic acceptance of incoming data stopped on' },
    { text: n.identifier, value: true },
    { text: 'and waits for someone to start it again' },
  ],
};

/** @param today The agency's day ("2026-12-27"), for a due date that needs no year. */
export const noticePieces = (notice: Notice, today: string): Piece[] =>
  sentences[notice.kind]?.(notice, today) ?? [{ text: 'Something changed on' }, ...record(notice, false)];

export const noticeText = (notice: Notice, today: string) =>
  noticePieces(notice, today)
    .map((p) => p.text)
    .join(' ');

// What an accept sends (AcceptSuggestionCommand), worked out from the reviewer's choices without the screen: dispatch's
// value goes unsent, the reviewer's own is sent, and keeping the report's sends the report's. The server checks it all
// again; what is checked here is only what the reviewer can be told before asking.
import type { AgencySettings } from '../../api/agency';
import { resolveLocal } from '../../time/zonedTime';
import { instantIso, localValue } from '../incidents/incidentForm';
import type { AcceptRequest, AcceptValues, Suggestion } from './api';
import { fieldNames } from './labels';

/** Whose value is saved: dispatch's, the report's as it stands, or one the reviewer enters. */
export type Whose = 'theirs' | 'ours' | 'own';
type Twice = 'earlier' | 'later' | undefined;

/** The place is a stored location the reviewer picks, never dispatch's text (D14). */
export type PlaceChoice =
  | { kind: 'unset' }
  /** A new report with no place yet, or a changed one keeping its own. */
  | { kind: 'keep' }
  | { kind: 'suggested'; locationId: string }
  | { kind: 'other'; locationId: string | null };

export interface AcceptForm {
  callNumber: { whose: Whose; own: string };
  /** `own` is a time on the agency's clock, with which of the two it is in an hour the clocks repeat. */
  reportedOn: { whose: Whose; own: string; ownTwice: Twice };
  place: PlaceChoice;
}

export type FormField = keyof AcceptForm;
export type FormProblems = Partial<Record<FormField | 'form', string>>;

type Zone = Pick<AgencySettings, 'timeZoneId' | 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

export const valueOf = (s: Suggestion, field: string) => s.values.find((v) => v.field === field);

/** What the suggestion is about. A new report has all three; a change only those dispatch changed. */
export function partsOf(s: Suggestion): Record<FormField, boolean> {
  if (s.suggestion.kind === 'NewReport') return { callNumber: true, reportedOn: true, place: true };
  const has = (field: string) => valueOf(s, field) !== undefined;
  return {
    callNumber: has(fieldNames.callNumber),
    reportedOn: has(fieldNames.received),
    place: has(fieldNames.address) || has(fieldNames.place) || has(fieldNames.city),
  };
}

/** Dispatch's place as one line, of the parts it sent; `earlier` is what it said before the change. */
export function theirPlace(s: Suggestion, which: 'value' | 'earlier' = 'value'): string | undefined {
  const parts = [fieldNames.place, fieldNames.address, fieldNames.city].map((f) => valueOf(s, f)?.[which]);
  return parts.filter(Boolean).join(', ') || undefined;
}

/** The time dispatch received the call, as the suggestion proposes it. */
export const theirReceived = (s: Suggestion) =>
  valueOf(s, fieldNames.received)?.value ?? (s.suggestion.kind === 'NewReport' ? s.suggestion.callReceivedUtc : null);

export const theirNumber = (s: Suggestion) => valueOf(s, fieldNames.callNumber)?.value ?? s.suggestion.callNumber;

export function startingForm(s: Suggestion, zone: string): AcceptForm {
  const received = localValue(theirReceived(s) ?? s.report?.reportedOnUtc, zone);
  return {
    callNumber: { whose: 'theirs', own: theirNumber(s) },
    reportedOn: { whose: 'theirs', own: received.local, ownTwice: received.choice },
    place: { kind: s.suggestion.kind === 'NewReport' ? 'keep' : 'unset' },
  };
}

const sameTwice = (a: Twice, b: Twice) => (a ?? '') === (b ?? '');

/** The reviewer's own value where it is one; an own value that says what dispatch says is dispatch's. */
function ownNumber(s: Suggestion, form: AcceptForm): string | undefined {
  const own = form.callNumber.own.trim();
  return form.callNumber.whose === 'own' && own !== theirNumber(s) ? own : undefined;
}

function ownTime(s: Suggestion, form: AcceptForm, zone: Zone): string | undefined {
  if (form.reportedOn.whose !== 'own') return undefined;
  const theirs = localValue(theirReceived(s), zone.timeZoneId);
  if (form.reportedOn.own === theirs.local && sameTwice(form.reportedOn.ownTwice, theirs.choice)) return undefined;
  return instantIso(form.reportedOn.own, form.reportedOn.ownTwice, zone.timeZoneId, zone) ?? undefined;
}

export const chosenPlace = (place: PlaceChoice): string | null =>
  place.kind === 'suggested' || place.kind === 'other' ? place.locationId : null;

/** What is missing or cannot be, by field; empty when it can be sent. */
export function problemsOf(s: Suggestion, form: AcceptForm, zone: Zone): FormProblems {
  const parts = partsOf(s);
  const problems: FormProblems = {};
  if (parts.callNumber && form.callNumber.whose === 'own') {
    const own = form.callNumber.own.trim();
    if (!own) problems.callNumber = 'Enter the call number.';
    else if (own.length > 30) problems.callNumber = 'Must be 30 characters or fewer.';
  }
  if (parts.reportedOn && form.reportedOn.whose === 'own') {
    const r = form.reportedOn.own ? resolveLocal(form.reportedOn.own, zone.timeZoneId) : undefined;
    if (!r) problems.reportedOn = 'Enter a date and time.';
    else if (r.kind === 'nonexistent' && zone.nonexistentLocalTime === 'Reject')
      problems.reportedOn = 'That time does not exist: the clocks went forward.';
    else if (r.kind === 'ambiguous' && zone.ambiguousLocalTime === 'Ask' && !form.reportedOn.ownTwice)
      problems.reportedOn = 'Choose which of the two times you mean.';
  }
  if (parts.place) {
    if (form.place.kind === 'unset') problems.place = 'Choose the place, or keep the report’s.';
    else if (form.place.kind === 'other' && !form.place.locationId) problems.place = 'Find the place and choose it.';
  }
  if (Object.keys(problems).length === 0 && s.suggestion.kind === 'ReportChange' && !changesAnything(s, form, zone))
    problems.form = 'This would leave the report as it is. Reject the suggestion instead.';
  return problems;
}

/** Whether a change would save anything the report does not hold already. */
function changesAnything(s: Suggestion, form: AcceptForm, zone: Zone): boolean {
  const { report } = s;
  if (!report) return true;
  const parts = partsOf(s);
  const minute = (iso: string | null) => (iso ? localValue(iso, zone.timeZoneId) : { local: '', choice: undefined });
  if (parts.callNumber && form.callNumber.whose !== 'ours') {
    const next = ownNumber(s, form) ?? theirNumber(s);
    if (next !== report.callNumber) return true;
  }
  if (parts.reportedOn && form.reportedOn.whose !== 'ours') {
    const next = minute(ownTime(s, form, zone) ?? theirReceived(s));
    const now = minute(report.reportedOnUtc);
    if (next.local && (next.local !== now.local || !sameTwice(next.choice, now.choice))) return true;
  }
  const place = parts.place ? chosenPlace(form.place) : null;
  return place !== null && place !== report.locationId;
}

/** The request for the form as it stands. `problemsOf` has nothing against it. */
export function acceptRequest(s: Suggestion, form: AcceptForm, zone: Zone): AcceptRequest {
  const parts = partsOf(s);
  const isChange = s.suggestion.kind === 'ReportChange';
  const values: AcceptValues = {};
  if (parts.callNumber) {
    const own = form.callNumber.whose === 'ours' ? s.report?.callNumber : ownNumber(s, form);
    if (own) values.callNumber = own;
  }
  if (parts.reportedOn) {
    const own = form.reportedOn.whose === 'ours' ? s.report?.reportedOnUtc : ownTime(s, form, zone);
    if (own) values.reportedOn = own;
  }
  if (parts.place) {
    const place = chosenPlace(form.place);
    if (place) values.locationId = place;
    else if (isChange) values.keepPlace = true;
  }
  return {
    revision: s.suggestion.revision,
    ...(Object.keys(values).length > 0 && { values }),
    ...(isChange && s.report && { expectedVersion: s.report.version }),
  };
}

export const isDirty = (form: AcceptForm, started: AcceptForm) => JSON.stringify(form) !== JSON.stringify(started);

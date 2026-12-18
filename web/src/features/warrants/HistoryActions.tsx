// What happens to a warrant, recorded from its page (Documents/specs/1.16-warrants.md, D5, D15 to D19, D21, D25, D31,
// D33): confirmations, attempts, a locate and service (warrant.serve; a confirmation also warrant.recall), a recall or
// quash (warrant.recall or warrant.write) and the other closings (warrant.write), the second-party check and validation
// (warrant.validate), the state file entries, the links and the withdrawal of an entry recorded in error
// (warrant.write), sealing (warrant.confidential), and deleting a warrant entered in error (warrant.delete). What happens to
// the warrant never waits on the edit lock (D26); the links and the seal do (they are facts of the record), so they are
// not offered while another user holds it. The buttons only mirror what the server allows; the server checks everything, and its field
// errors land on the dialog's fields. The warrant is read again afterwards, so the page shows what the server has.
import { useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../../layout/actionSlot';
import { api, unwrap } from '../../api/client';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import dialogStyles from '../../components/ConfirmDialog.module.css';
import { DateTimeField } from '../../components/DateTimeField';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { resolveLocal, toLocalInput, toOffsetIso } from '../../time/zonedTime';
import { historyCalls, warrantKeys, type Warrant, type WarrantOptions, type WithdrawableKind } from './api';
import {
  cancelReasonLabel,
  closingKinds,
  closingLabel,
  confirmationOutcomeLabel,
  confirmationOutcomes,
  confirmedWith,
  confirmedWithLabel,
  methodLabel,
  methods,
  sourceLabel,
  sources,
  stateFileKindLabel,
  stateFileKinds,
  validationContactLabel,
  validationContacts,
  validationOutcomeLabel,
  type StatusKind,
} from './labels';
import styles from './warrants.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

export type ActionKind =
  | 'confirmation'
  | 'attempt'
  | 'locate'
  | 'service'
  | 'status'
  | 'check'
  | 'validation'
  | 'stateFile'
  | 'links'
  | 'withdraw'
  | 'seal'
  | 'unseal'
  | 'delete';

export const titles: Record<ActionKind, string> = {
  confirmation: 'Record a confirmation',
  attempt: 'Record a service attempt',
  locate: 'Record a locate',
  service: 'Record service',
  status: 'Record a recall or other closing',
  check: 'Record the second-party check',
  validation: 'Record a validation',
  stateFile: 'Record a state file entry',
  links: 'Link an incident, citation or case',
  withdraw: 'Withdraw an entry',
  seal: 'Seal the warrant',
  unseal: 'Unseal the warrant',
  delete: 'Delete the warrant',
};

const done: Record<ActionKind, string> = {
  confirmation: 'Confirmation recorded.',
  attempt: 'Service attempt recorded.',
  locate: 'Locate recorded.',
  service: 'Service recorded.',
  status: 'Closing recorded.',
  check: 'Second-party check recorded.',
  validation: 'Validation recorded.',
  stateFile: 'State file entry recorded.',
  links: 'Links saved.',
  withdraw: 'Entry withdrawn.',
  seal: 'Warrant sealed.',
  unseal: 'Warrant unsealed.',
  delete: 'Warrant deleted.',
};

/** Whether anything is recorded on the warrant: a delete is refused once anything is (D25). */
export function hasHistory(w: Warrant): boolean {
  const h = w.history;
  return (
    h.confirmations.length +
      h.attempts.length +
      h.locates.length +
      h.services.length +
      h.statusEntries.length +
      h.checks.length +
      h.validations.length +
      h.stateFileEntries.length >
    0
  );
}

/** The entries a caller may withdraw that still stand (a check is never withdrawn, D17; a validation needs validate). */
export function withdrawable(w: Warrant, canWrite: boolean, canValidate: boolean) {
  const h = w.history;
  const open = <T extends { withdrawal: unknown }>(entries: T[]) => entries.filter((e) => !e.withdrawal);
  return [
    ...(canWrite
      ? [
          ...open(h.confirmations).map((e) => ({
            id: `confirmations:${e.id}`,
            label: `Confirmation: ${confirmationOutcomeLabel(e.outcome).toLowerCase()}`,
          })),
          ...open(h.attempts).map((e) => ({
            id: `attempts:${e.id}`,
            label: `Service attempt: ${e.resultLabel ?? ''}`,
          })),
          ...open(h.locates).map((e) => ({ id: `locate:${e.id}`, label: `Locate: held by ${e.holdingAgency}` })),
          ...open(h.services).map((e) => ({ id: `service:${e.id}`, label: `Service: ${methodLabel(e.method)}` })),
          ...open(h.statusEntries).map((e) => ({
            id: `status:${e.id}`,
            label: `${closingLabel(e.kind)}, effective ${e.effectiveOn}`,
          })),
          ...open(h.stateFileEntries).map((e) => ({
            id: `state-file:${e.id}`,
            label: `State file: ${stateFileKindLabel(e.kind).toLowerCase()} ${e.on}`,
          })),
        ]
      : []),
    ...(canWrite && canValidate
      ? open(h.validations).map((e) => ({
          id: `validations:${e.id}`,
          label: `Validation of ${e.validatedOn}: ${validationOutcomeLabel(e.outcome).toLowerCase()}`,
        }))
      : []),
  ];
}

/** The actions the caller's permissions and the warrant's state allow, mirroring the server's rules (it decides). */
export function availableActions(
  w: Warrant,
  has: (permission: string) => boolean,
  userId: string | undefined = undefined,
): ActionKind[] {
  // Another user editing the facts holds the lock the links, the seal and the delete need (EnsureCanModify).
  const lockedByOther = w.isLocked && w.lockedByUserId !== null && w.lockedByUserId !== userId;
  // One closing stands; on a served warrant a late recall is the only closing, and one already standing ends that (D5).
  const lateRecallStands = w.attention.includes('served-after-recall');
  const active = w.status === 'Active';
  const serve = has(Permissions.warrantServe);
  const recall = has(Permissions.warrantRecall);
  const write = has(Permissions.warrantWrite);
  const validate = has(Permissions.warrantValidate);
  const ours = w.stateFileOwner === 'ThisAgency';
  const reads =
    has(Permissions.incidentRead) ||
    has(Permissions.citationRead) ||
    // A case is readable only with incident.read too (RecordAccess.CanReadCases), so case.read alone offers nothing to link.
    (has(Permissions.caseRead) && has(Permissions.incidentRead));
  return [
    // A confirmation is recorded whatever the status (the court may say a closed warrant stands, or not).
    ...(serve || recall ? (['confirmation'] as const) : []),
    ...(active && serve ? (['attempt'] as const) : []),
    // One locate stands at a time: a second is refused until the first is withdrawn (D33).
    ...(active && serve && !w.history.locates.some((l) => !l.withdrawal) ? (['locate'] as const) : []),
    ...(active && serve ? (['service'] as const) : []),
    // A recall may still be recorded on a served warrant, as a late recall (D5).
    ...((active || (w.status === 'Served' && !lateRecallStands)) && (recall || write) ? (['status'] as const) : []),
    ...(active && ours && validate && w.attention.includes('check-pending') ? (['check'] as const) : []),
    ...(active && ours && validate ? (['validation'] as const) : []),
    ...(write ? (['stateFile'] as const) : []),
    ...(write && reads && !lockedByOther ? (['links'] as const) : []),
    ...(write && withdrawable(w, write, validate).length > 0 ? (['withdraw'] as const) : []),
    ...(write && has(Permissions.warrantConfidential) && !lockedByOther
      ? ([w.isSealed ? 'unseal' : 'seal'] as const)
      : []),
    // The delete, too, is refused while another user holds the lock (SoftDeleteWarrantHandler).
    ...(has(Permissions.warrantDelete) && !hasHistory(w) && !lockedByOther ? (['delete'] as const) : []),
  ];
}

export function HistoryActions({
  warrant,
  options,
  timeZoneId,
  timeModes,
}: {
  warrant: Warrant;
  options: WarrantOptions;
  timeZoneId: string;
  /** The agency's clock-change settings for the times typed in the dialogs. */
  timeModes?: TimeModes;
}) {
  const user = useCurrentUser();
  const [open, setOpen] = useState<ActionKind>();
  const [message, setMessage] = useState<string>();
  const kinds = availableActions(warrant, (p) => hasPermission(user, p), user.userId);
  if (kinds.length === 0) return null;

  return (
    <section className={styles.card} aria-labelledby="warrant-actions">
      <h2 id="warrant-actions" className={styles.cardTitle}>
        Record what happened
      </h2>
      {message && (
        <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
          {message}
        </StatusMessage>
      )}
      <div className={styles.actions}>
        {kinds.map((k) => (
          <Button key={k} variant={k === 'delete' ? 'quiet' : 'secondary'} onPress={() => setOpen(k)}>
            {titles[k]}
          </Button>
        ))}
      </div>
      {open && (
        <EntryDialog
          kind={open}
          warrant={warrant}
          options={options}
          timeZoneId={timeZoneId}
          timeModes={timeModes}
          userId={user.userId}
          canValidate={hasPermission(user, Permissions.warrantValidate)}
          recallOnly={!hasPermission(user, Permissions.warrantWrite)}
          onClose={() => setOpen(undefined)}
          onDone={(extra) => {
            setMessage([done[open], extra].filter(Boolean).join(' '));
            setOpen(undefined);
          }}
        />
      )}
    </section>
  );
}

export type Values = Record<string, string>;

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const localDateTime = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/;
const blank = (v: string | undefined) => (v === undefined || v.trim() === '' ? null : v.trim());

function initial(kind: ActionKind, w: Warrant, today: string, now: string): Values {
  switch (kind) {
    case 'confirmation':
      return { confirmedAt: now, with: 'Court', outcome: 'Confirmed' };
    case 'attempt':
      return { attemptedAt: now, resultId: '' };
    case 'locate':
      return { heldSince: today };
    case 'service':
      return { servedAt: now, method: '', confirmationId: '' };
    case 'status':
      return {
        kind: w.status === 'Served' ? 'Recalled' : '',
        effectiveOn: today,
        learnedOn: today,
        learnedFrom: 'Court',
        cancelReason: '',
      };
    case 'validation':
      return { validatedOn: today, contactKind: 'Court', outcome: 'StillValid' };
    case 'stateFile':
      return { kind: '', on: today };
    case 'links':
      return {
        incident: w.linkedIncident?.recordNumber != null ? String(w.linkedIncident.recordNumber) : '',
        citation: w.linkedCitation?.recordNumber != null ? String(w.linkedCitation.recordNumber) : '',
      };
    default:
      return {};
  }
}

/** What the screen checks before sending: what a person benefits from hearing first. The server checks all of it. */
function check(kind: ActionKind, v: Values): Values {
  const e: Values = {};
  const date = (name: string, what: string) => {
    if (!blank(v[name])) e[name] = `${what} is required.`;
    else if (!isoDate.test(v[name] ?? '')) e[name] = 'Enter a date.';
  };
  const instant = (name: string, what: string) => {
    if (!blank(v[name])) e[name] = `${what} is required.`;
    else if (!localDateTime.test(v[name] ?? '')) e[name] = 'Enter a date and time.';
  };
  const choose = (name: string, what: string) => {
    if (!blank(v[name])) e[name] = `Choose ${what}.`;
  };
  const required = (name: string, message: string) => {
    if (!blank(v[name])) e[name] = message;
  };
  const number = (name: string, what: string, isRequired: boolean) => {
    if (isRequired && !blank(v[name])) e[name] = `${what} is required.`;
    // Fifteen digits at most: every such number is exact in JavaScript, so the record looked up is the one typed.
    else if (blank(v[name]) && !/^\d{1,15}$/.test(v[name]?.trim() ?? '')) e[name] = 'Enter a record number.';
  };
  const by = (name: string) => {
    if (v.byMe !== 'true' && !blank(v[name])) e[name] = 'Say who, or tick that it was you.';
  };
  switch (kind) {
    case 'confirmation':
      instant('confirmedAt', 'When');
      break;
    case 'attempt':
      instant('attemptedAt', 'When');
      choose('resultId', 'the result');
      by('byText');
      break;
    case 'locate':
      required('holdingAgency', 'Name the agency holding the person.');
      date('heldSince', 'Held since');
      break;
    case 'service':
      instant('servedAt', 'When');
      choose('method', 'how it was served');
      if (v.method === 'Arrested') number('arrest', 'The arrest', true);
      if (v.method === 'Other') required('note', 'Say how it was served.');
      by('byText');
      break;
    case 'status':
      choose('kind', 'what happened');
      date('effectiveOn', 'The effective date');
      date('learnedOn', 'The date learned');
      if (v.kind === 'Cancelled') choose('cancelReason', 'the reason');
      if (v.kind === 'Superseded') number('superseding', 'The later warrant', true);
      break;
    case 'validation':
      date('validatedOn', 'The date');
      break;
    case 'stateFile':
      choose('kind', 'what was done');
      date('on', 'The date');
      by('byText');
      break;
    case 'links':
      number('incident', 'The incident', false);
      number('citation', 'The citation', false);
      number('caseIncident', 'The incident', false);
      break;
    case 'withdraw':
      choose('entry', 'the entry');
      required('reason', 'Say why it is withdrawn.');
      break;
    case 'seal':
    case 'delete':
      required('reason', kind === 'seal' ? 'Say why it is sealed.' : 'Say why it is deleted.');
      break;
  }
  return e;
}

class NotFound extends Error {
  constructor(
    readonly field: string,
    message: string,
  ) {
    super(message);
  }
}

type Found = Map<string, string>;
type ByNumber = 'warrants' | 'arrests' | 'incidents' | 'citations' | 'case';

/**
 * A record's id from the number the user typed: one read, a View in the access audit, of the record the user named.
 * Remembered for the dialog's retries; a record the reader cannot see reads as not found. `case` is the case of the
 * incident with that number (a case has no number of its own).
 */
async function idOf(found: Found, type: ByNumber, n: string, field: string, what: string) {
  const recordNumber = Number(n.trim());
  if (!Number.isSafeInteger(recordNumber)) throw new NotFound(field, 'Enter a record number.');
  const key = `${type}:${recordNumber}`;
  const known = found.get(key);
  if (known) return known;
  const p = { params: { path: { recordNumber } } };
  try {
    const record: { id: string } =
      type === 'warrants'
        ? await unwrap(() => api.GET('/api/v1/warrants/by-number/{recordNumber}', p))
        : type === 'arrests'
          ? await unwrap(() => api.GET('/api/v1/arrests/by-number/{recordNumber}', p))
          : type === 'incidents'
            ? await unwrap(() => api.GET('/api/v1/incidents/by-number/{recordNumber}', p))
            : type === 'citations'
              ? await unwrap(() => api.GET('/api/v1/citations/by-number/{recordNumber}', p))
              : { id: (await unwrap(() => api.GET('/api/v1/incidents/by-number/{recordNumber}/case', p))).summary.id };
    found.set(key, record.id);
    return record.id;
  } catch (e) {
    if (e instanceof ApiProblem && (e.code === ProblemCodes.notFound || e.status === 404))
      throw new NotFound(field, `No ${what} #${n.trim()} that you can see.`);
    throw e;
  }
}

/** The agency's clock-change settings (ClientSettingsDto): how a time in a skipped or repeated hour is read. */
export interface TimeModes {
  ambiguousLocalTime?: string | null | undefined;
  nonexistentLocalTime?: string | null | undefined;
}

/** Whether the time typed falls in a repeated hour the agency asks about (its `ambiguousLocalTime` is Ask). */
export const needsOccurrence = (local: string | undefined, zone: string, modes: TimeModes) =>
  resolveLocal(local ?? '', zone)?.kind === 'ambiguous' && (modes.ambiguousLocalTime ?? 'Ask') === 'Ask';

/**
 * A local date and time typed in the agency's zone, as an instant with its offset (the API reads an offset or Z). A time
 * in the hour the clocks skip, or the hour they repeat, follows the agency's settings, as the incident and case forms
 * do: refused (the default) or moved past the gap; asked which one (the default, `${field}Choice`), the earlier
 * (AssumeDaylight) or the later (AssumeStandard).
 */
function instantOf(
  local: string | undefined,
  zone: string,
  field: string,
  modes: TimeModes = {},
  choice: string | undefined = undefined,
): string {
  const r = resolveLocal(local ?? '', zone);
  if (!r) throw new NotFound(field, 'Enter a date and time.');
  if (r.kind === 'exact') return toOffsetIso(r.instant, r.offset);
  if (r.kind === 'nonexistent') {
    if ((modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
      throw new NotFound(
        field,
        `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`,
      );
    return toOffsetIso(r.shifted.instant, r.shifted.offset);
  }
  const mode = modes.ambiguousLocalTime ?? 'Ask';
  const pick = mode === 'Ask' ? choice : mode === 'AssumeStandard' ? 'later' : 'earlier';
  if (pick !== 'earlier' && pick !== 'later')
    throw new NotFound(`${field}Choice`, 'Choose which of the two times you mean.');
  const at = pick === 'later' ? r.later : r.earlier;
  return toOffsetIso(at.instant, at.offset);
}

/** What the request answers that the user should read: a closing's state file reminder (D19). */
type Sent = { reminder?: string | null } | unknown;

async function send(
  kind: ActionKind,
  w: Warrant,
  v: Values,
  userId: string,
  timeZoneId: string,
  found: Found,
  modes: TimeModes = {},
): Promise<Sent> {
  const id = w.id;
  const byUser = v.byMe === 'true' ? userId : null;
  const byText = v.byMe === 'true' ? null : blank(v.byText);
  switch (kind) {
    case 'confirmation':
      return historyCalls.confirmation(id, {
        confirmedAt: instantOf(v.confirmedAt, timeZoneId, 'confirmedAt', modes, v.confirmedAtChoice),
        with: v.with as never,
        withWhom: blank(v.withWhom),
        outcome: v.outcome as never,
        note: blank(v.note),
      });
    case 'attempt':
      return historyCalls.attempt(id, {
        attemptedAt: instantOf(v.attemptedAt, timeZoneId, 'attemptedAt', modes, v.attemptedAtChoice),
        resultId: v.resultId ?? '',
        byUserId: byUser,
        byText,
        addressTried: blank(v.addressTried),
        note: blank(v.note),
      });
    case 'locate':
      return historyCalls.locate(id, {
        holdingAgency: blank(v.holdingAgency),
        heldSince: v.heldSince ?? '',
        holdingReference: blank(v.holdingReference),
        pickup: blank(v.pickup),
      });
    case 'service':
      return historyCalls.service(id, {
        method: v.method as never,
        servedAt: instantOf(v.servedAt, timeZoneId, 'servedAt', modes, v.servedAtChoice),
        arrestId: v.method === 'Arrested' ? await idOf(found, 'arrests', v.arrest ?? '', 'arrest', 'arrest') : null,
        byUserId: byUser,
        byText,
        place: blank(v.place),
        confirmationId: blank(v.confirmationId),
        note: blank(v.note),
      });
    case 'status':
      return historyCalls.status(id, {
        kind: v.kind as StatusKind,
        effectiveOn: v.effectiveOn ?? '',
        learnedOn: v.learnedOn ?? '',
        learnedFrom: v.learnedFrom as never,
        cancelReason: v.kind === 'Cancelled' ? (v.cancelReason as never) : null,
        supersededByWarrantId:
          v.kind === 'Superseded' ? await idOf(found, 'warrants', v.superseding ?? '', 'superseding', 'warrant') : null,
        note: blank(v.note),
      });
    case 'check':
      return historyCalls.check(id, { note: blank(v.note) });
    case 'validation':
      return historyCalls.validation(id, {
        validatedOn: v.validatedOn ?? '',
        contactKind: v.contactKind as never,
        contact: blank(v.contact),
        outcome: v.outcome as never,
        note: blank(v.note),
      });
    case 'stateFile':
      return historyCalls.stateFile(id, {
        kind: v.kind as never,
        on: v.on ?? '',
        byUserId: byUser,
        byText,
        number: blank(v.number),
        note: blank(v.note),
      });
    case 'links': {
      // A link left as it was is sent by the id the warrant already carries: no read of a record the user did not
      // name. A link the caller cannot see (null on the read) is kept by the server whatever is sent for it (D14).
      const linked = (number: string | undefined, current: { id: string; recordNumber: number | null } | null) =>
        current && blank(number) === String(current.recordNumber) ? current.id : undefined;
      const incidentId = blank(v.incident)
        ? (linked(v.incident, w.linkedIncident) ??
          (await idOf(found, 'incidents', v.incident ?? '', 'incident', 'incident')))
        : null;
      const citationId = blank(v.citation)
        ? (linked(v.citation, w.linkedCitation) ??
          (await idOf(found, 'citations', v.citation ?? '', 'citation', 'citation')))
        : null;
      // The case: kept unless another is named (by its incident's number), or "Remove the case link" is ticked.
      const caseId = blank(v.caseIncident)
        ? await idOf(found, 'case', v.caseIncident ?? '', 'caseIncident', 'case for incident')
        : v.removeCase === 'true'
          ? null
          : (w.linkedCase?.id ?? null);
      return historyCalls.links(id, { incidentId, citationId, caseId });
    }
    case 'withdraw': {
      const [entryKind, entryId] = (v.entry ?? '').split(':') as [WithdrawableKind, string];
      return historyCalls.withdraw(id, entryKind, entryId, v.reason?.trim() ?? '');
    }
    case 'seal':
      return historyCalls.seal(id, v.reason?.trim() ?? '');
    case 'unseal':
      return historyCalls.unseal(id);
    case 'delete':
      return historyCalls.remove(id, v.reason?.trim() ?? '');
  }
}

export function EntryDialog({
  kind,
  warrant,
  options,
  timeZoneId,
  timeModes = {},
  userId,
  canValidate,
  recallOnly,
  preset,
  known,
  onClose,
  onDone,
}: {
  kind: ActionKind;
  warrant: Warrant;
  options: WarrantOptions;
  timeZoneId: string;
  timeModes?: TimeModes | undefined;
  userId: string;
  canValidate: boolean;
  /** Without warrant.write, a closing is a recall or a quash only (D23). */
  recallOnly: boolean;
  /** Values the dialog opens with over its defaults: the arrest page's service names its arrest (ArrestWarrants.tsx). */
  preset?: Values | undefined;
  /** Records whose ids the caller already has, by `${type}:${recordNumber}`, so they are not read again by number. */
  known?: readonly (readonly [string, string])[] | undefined;
  onClose: () => void;
  onDone: (extra?: string) => void;
}) {
  // Open only while shown: its fields count as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const sessionUser = useCurrentUser();
  // The server links a case only for a reader of cases and incidents (RecordAccess.CanReadCases), as the Links card shows it.
  const canLinkCase =
    hasPermission(sessionUser, Permissions.caseRead) && hasPermission(sessionUser, Permissions.incidentRead);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  // The agency's today and now, never the browser's, taken once when the dialog opens.
  const [v, setV] = useState<Values>(() => {
    const now = toLocalInput(Date.now(), timeZoneId).slice(0, 16);
    return { byMe: 'true', ...initial(kind, warrant, now.slice(0, 10), now), ...preset };
  });
  const [errors, setErrors] = useState<Values>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const found = useRef<Found>(new Map(known));
  const set = (name: string) => (value: string) => setV((x) => ({ ...x, [name]: value }));
  const formId = `warrant-${kind}`;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const missing = check(kind, v);
    setErrors(missing);
    setProblem(undefined);
    if (Object.keys(missing).length > 0 || busy) return;
    setBusy(true);
    try {
      const result = await send(kind, warrant, v, userId, timeZoneId, found.current, timeModes);
      if (kind === 'delete') {
        queryClient.removeQueries({ queryKey: warrantKeys.detail(warrant.id) });
        await queryClient.invalidateQueries({ queryKey: warrantKeys.all });
        await navigate({ to: '/warrants', search: {} });
        return;
      }
      await queryClient.invalidateQueries({ queryKey: warrantKeys.all });
      const reminder =
        typeof result === 'object' && result !== null && 'reminder' in result && typeof result.reminder === 'string'
          ? result.reminder
          : undefined;
      onDone(reminder);
    } catch (e) {
      if (e instanceof NotFound) setErrors({ [e.field]: e.message });
      else if (e instanceof ApiProblem && e.problem.errors) {
        // The validator's names (`Input.ServedAt`) on the dialog's fields; what has no field is said above the buttons.
        const placed: Values = {};
        const rest: string[] = [];
        for (const [name, messages] of Object.entries(e.problem.errors)) {
          const key = Object.keys(fieldNames).find((f) => fieldNames[f] === serverFieldKey(name));
          if (key) placed[key] = messages[0] ?? '';
          else rest.push(...messages);
        }
        setErrors(placed);
        if (rest.length > 0) setProblem(new ApiProblem(e.status, { ...e.problem, detail: rest.join(' ') }));
      } else setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  const text = (
    name: string,
    label: string,
    extra: { description?: string; multiline?: boolean; maxLength?: number; mono?: boolean; isRequired?: boolean } = {},
  ) => (
    <TextField
      id={`${formId}-${name}`}
      label={label}
      value={v[name] ?? ''}
      onChange={set(name)}
      error={errors[name]}
      {...extra}
    />
  );
  const date = (name: string, label: string) => (
    <TextField
      id={`${formId}-${name}`}
      label={label}
      type="date"
      isRequired
      value={v[name] ?? ''}
      onChange={set(name)}
      error={errors[name]}
    />
  );
  const instant = (name: string, label: string) => (
    <>
      <DateTimeField
        id={`${formId}-${name}`}
        label={label}
        timeZone={timeZoneId}
        isRequired
        description={`In the agency's time zone (${timeZoneId}).`}
        value={v[name] ?? ''}
        onChange={set(name)}
        error={errors[name]}
      />
      {needsOccurrence(v[name], timeZoneId, timeModes) && (
        <SelectField
          id={`${formId}-${name}Choice`}
          label="The clocks went back: which one?"
          isRequired
          options={[
            { id: '', label: 'Choose one' },
            { id: 'earlier', label: 'The first (before the clocks went back)' },
            { id: 'later', label: 'The second (after the clocks went back)' },
          ]}
          selectedKey={v[`${name}Choice`] ?? ''}
          onSelectionChange={set(`${name}Choice`)}
          error={errors[`${name}Choice`]}
        />
      )}
    </>
  );
  const select = (name: string, label: string, choices: { id: string; label: string }[], isRequired = true) => (
    <SelectField
      id={`${formId}-${name}`}
      label={label}
      isRequired={isRequired}
      options={choices}
      selectedKey={v[name] ?? ''}
      onSelectionChange={set(name)}
      error={errors[name]}
    />
  );
  const choose = (what: string, list: { id: string; label: string }[]) => [
    { id: '', label: `Choose ${what}` },
    ...list,
  ];
  const byWhom = (label: string, mine: string) => (
    <>
      <CheckboxField
        id={`${formId}-byMe`}
        label={mine}
        isSelected={v.byMe === 'true'}
        onChange={(on) => set('byMe')(String(on))}
      />
      {v.byMe !== 'true' && text('byText', label, { maxLength: 100, isRequired: true })}
    </>
  );
  const note = (max = 1000) => text('note', 'Note', { multiline: true, maxLength: max });

  const closings = (
    recallOnly || warrant.status === 'Served' ? (['Recalled', 'Quashed'] as StatusKind[]) : closingKinds
  )
    // On a served warrant only a late recall can be recorded (D5).
    .filter((k) => warrant.status !== 'Served' || k === 'Recalled');
  const confirmations = warrant.history.confirmations.filter((c) => !c.withdrawal);

  return (
    <ModalOverlay isOpen onOpenChange={(isOpen) => !isOpen && onClose()} isDismissable className={dialogStyles.overlay}>
      <Modal className={dialogStyles.modal}>
        <Dialog className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            {titles[kind]}
          </Heading>
          <form id={formId} onSubmit={(e) => void submit(e)} noValidate aria-label={titles[kind]}>
            {kind === 'confirmation' && (
              <>
                <p className={styles.note}>Before acting on the warrant: a record here is not probable cause.</p>
                <div className={styles.grid}>
                  {instant('confirmedAt', 'When')}
                  {select(
                    'with',
                    'With',
                    confirmedWith.map((c) => ({ id: c, label: confirmedWithLabel(c) })),
                  )}
                  {text('withWhom', 'Whom (name or office)', { maxLength: 100 })}
                  {select(
                    'outcome',
                    'Outcome',
                    confirmationOutcomes.map((o) => ({ id: o, label: confirmationOutcomeLabel(o) })),
                  )}
                </div>
                {note(500)}
              </>
            )}
            {kind === 'attempt' && (
              <>
                <div className={styles.grid}>
                  {instant('attemptedAt', 'When')}
                  {select(
                    'resultId',
                    'Result',
                    choose(
                      'the result',
                      options.attemptResults.map((r) => ({ id: r.id, label: r.label })),
                    ),
                  )}
                </div>
                {byWhom('Attempted by', 'I attempted it myself')}
                {text('addressTried', 'Address tried', { maxLength: 200 })}
                {note()}
              </>
            )}
            {kind === 'locate' && (
              <>
                <p className={styles.note}>
                  Another agency holds the person on this warrant. It stays active until pickup or a closing.
                </p>
                <div className={styles.grid}>
                  {text('holdingAgency', 'Holding agency', { maxLength: 100, isRequired: true })}
                  {date('heldSince', 'Held since')}
                  {text('holdingReference', 'Their reference', { maxLength: 50, mono: true })}
                </div>
                {text('pickup', 'Pickup or extradition', { maxLength: 300, multiline: true })}
              </>
            )}
            {kind === 'service' && (
              <>
                <div className={styles.grid}>
                  {instant('servedAt', 'Served at')}
                  {select(
                    'method',
                    'How',
                    choose(
                      'how',
                      methods.map((m) => ({ id: m, label: methodLabel(m) })),
                    ),
                  )}
                  {v.method === 'Arrested' &&
                    text('arrest', 'Arrest #', {
                      mono: true,
                      maxLength: 15,
                      isRequired: true,
                      description: "A finalized arrest of this warrant's subject.",
                    })}
                  {confirmations.length > 0 &&
                    select(
                      'confirmationId',
                      'Relied on the confirmation',
                      [
                        { id: '', label: 'None recorded' },
                        ...confirmations.map((c) => ({
                          id: c.id,
                          label: `${confirmationOutcomeLabel(c.outcome)} with ${confirmedWithLabel(c.with).toLowerCase()}`,
                        })),
                      ],
                      false,
                    )}
                </div>
                {byWhom('Served by', 'I served it myself')}
                {text('place', 'Where', { maxLength: 200 })}
                {note()}
              </>
            )}
            {kind === 'status' && (
              <>
                {warrant.status === 'Served' && (
                  <p className={styles.note}>
                    A recall effective on or before the service is recorded as a late recall: the warrant stays served
                    and is flagged for review of the arrest and release.
                  </p>
                )}
                <div className={styles.grid}>
                  {select(
                    'kind',
                    'What happened',
                    choose(
                      'what happened',
                      closings.map((k) => ({ id: k, label: closingLabel(k) })),
                    ),
                  )}
                  {date('effectiveOn', 'Effective on')}
                  {date('learnedOn', 'Learned on')}
                  {select(
                    'learnedFrom',
                    'Learned from',
                    sources.map((s) => ({ id: s, label: sourceLabel(s) })),
                  )}
                  {v.kind === 'Cancelled' &&
                    select(
                      'cancelReason',
                      'Reason',
                      choose(
                        'the reason',
                        (['EnteredInError', 'Duplicate'] as const).map((r) => ({ id: r, label: cancelReasonLabel(r) })),
                      ),
                    )}
                  {v.kind === 'Superseded' &&
                    text('superseding', 'The later warrant #', { mono: true, maxLength: 15, isRequired: true })}
                </div>
                {note(500)}
              </>
            )}
            {kind === 'check' && (
              <>
                <p className={styles.note}>
                  You compared the entry with the warrant itself. It must be someone other than whoever entered or last
                  changed it.
                </p>
                {note(500)}
              </>
            )}
            {kind === 'validation' && (
              <>
                <div className={styles.grid}>
                  {date('validatedOn', 'Validated on')}
                  {select(
                    'contactKind',
                    'Contacted',
                    validationContacts.map((c) => ({ id: c, label: validationContactLabel(c) })),
                  )}
                  {text('contact', 'Name or office', { maxLength: 100 })}
                  {select(
                    'outcome',
                    'Outcome',
                    (['StillValid', 'NoLongerValid'] as const).map((o) => ({
                      id: o,
                      label: validationOutcomeLabel(o),
                    })),
                  )}
                </div>
                {v.outcome === 'NoLongerValid' && (
                  <p className={styles.note}>
                    The warrant stays active until a closing is recorded, and reads "do not act on it" until then.
                  </p>
                )}
                {note(500)}
              </>
            )}
            {kind === 'stateFile' && (
              <>
                <p className={styles.note}>What an operator did in the state file. Nothing is sent from here.</p>
                <div className={styles.grid}>
                  {select(
                    'kind',
                    'What was done',
                    choose(
                      'what was done',
                      // Entered and Modified only where this agency keeps the entry (D32); the server refuses them elsewhere.
                      stateFileKinds
                        .filter((k) => warrant.stateFileOwner === 'ThisAgency' || (k !== 'Entered' && k !== 'Modified'))
                        .map((k) => ({ id: k, label: stateFileKindLabel(k) })),
                    ),
                  )}
                  {date('on', 'On')}
                  {text('number', 'Record number returned', { mono: true, maxLength: 15 })}
                </div>
                {byWhom('Done by', 'I did it myself')}
                {note(500)}
              </>
            )}
            {kind === 'links' && (
              <>
                <p className={styles.note}>
                  Leave a number blank to remove that link. A link to a record you cannot see is kept as it is.
                </p>
                <div className={styles.grid}>
                  {text('incident', 'Incident #', { mono: true, maxLength: 15 })}
                  {text('citation', 'Citation #', { mono: true, maxLength: 15 })}
                  {canLinkCase &&
                    text('caseIncident', 'Link the case of incident #', {
                      mono: true,
                      maxLength: 15,
                      description: warrant.linkedCase ? 'Blank keeps the case linked now.' : undefined,
                    })}
                </div>
                {canLinkCase && warrant.linkedCase && (
                  <CheckboxField
                    id={`${formId}-removeCase`}
                    label="Remove the case link"
                    isSelected={v.removeCase === 'true'}
                    onChange={(on) => set('removeCase')(String(on))}
                  />
                )}
              </>
            )}
            {kind === 'withdraw' && (
              <>
                {select('entry', 'Entry', choose('the entry', withdrawable(warrant, true, canValidate)))}
                {text('reason', 'Why it is withdrawn', { maxLength: 500, isRequired: true })}
                <p className={styles.note}>
                  A withdrawn entry stays in the history, marked, with your reason. Withdrawing a service or a closing
                  makes the warrant active again.
                </p>
              </>
            )}
            {kind === 'seal' && (
              <>
                <p className={styles.note}>
                  Only holders of the sealed-warrant permission will see its facts. What everyone else sees is the
                  agency's setting.
                </p>
                {text('reason', 'Why it is sealed', { maxLength: 500, isRequired: true })}
              </>
            )}
            {kind === 'unseal' && <p>Everyone who may read warrants will see this warrant again.</p>}
            {kind === 'delete' && (
              <>
                <p className={styles.note}>
                  Only a warrant entered in error, before anything is recorded on it. Once something is, record it as
                  cancelled instead.
                </p>
                {text('reason', 'Why it is deleted', { maxLength: 500, isRequired: true })}
              </>
            )}
            {problem !== undefined && (
              <ProblemMessage error={problem} action={`Could not ${titles[kind].toLowerCase()}`} />
            )}
            <div className={dialogStyles.actions}>
              <Button onPress={onClose}>Cancel</Button>
              <Button type="submit" variant="primary" isDisabled={busy}>
                {titles[kind]}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

/** The dialog's field names by the lower-cased last segment of the server's names (serverFieldKey). */
const fieldNames: Values = {
  confirmedAt: 'confirmedat',
  withWhom: 'withwhom',
  with: 'with',
  outcome: 'outcome',
  note: 'note',
  attemptedAt: 'attemptedat',
  resultId: 'resultid',
  byText: 'bytext',
  addressTried: 'addresstried',
  holdingAgency: 'holdingagency',
  heldSince: 'heldsince',
  holdingReference: 'holdingreference',
  pickup: 'pickup',
  servedAt: 'servedat',
  method: 'method',
  arrest: 'arrestid',
  place: 'place',
  confirmationId: 'confirmationid',
  kind: 'kind',
  effectiveOn: 'effectiveon',
  learnedOn: 'learnedon',
  learnedFrom: 'learnedfrom',
  cancelReason: 'cancelreason',
  superseding: 'supersededbywarrantid',
  validatedOn: 'validatedon',
  contactKind: 'contactkind',
  contact: 'contact',
  on: 'on',
  number: 'number',
  reason: 'reason',
  incident: 'incidentid',
  citation: 'citationid',
  caseIncident: 'caseid',
};

/** Exported for tests: instants a dialog sends, from the agency's local time. */
export const forTests = { instantOf, check, initial };

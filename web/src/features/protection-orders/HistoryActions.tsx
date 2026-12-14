// Adding to an order's history from its page (Documents/specs/1.18-protection-orders.md, D16 to D20): service (for
// holders of protection-order.serve), and for writers a modification, an expiry change, a custody notice, a
// termination, a related order, the linked incident and arrest, and the withdrawal of an entry recorded in error. Each
// is its own request, refused while another user holds the order's lock; the server checks everything, and its field
// errors land on the dialog's fields. The order is read again afterwards, so the history shows what the server has.
import { useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../../layout/actionSlot';
import { api, unwrap } from '../../api/client';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import dialogStyles from '../../components/ConfirmDialog.module.css';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { toLocalInput } from '../../time/zonedTime';
import { historyCalls, protectionOrderKeys, type ProtectionOrder, type ProtectionOrderOptions } from './api';
import {
  custodyKindLabel,
  expiryReasonLabel,
  outcomeLabel,
  relationLabel,
  sourceLabel,
  sources,
  terminationKindLabel,
} from './labels';
import styles from './protectionOrders.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

export type ActionKind =
  | 'service'
  | 'modification'
  | 'expiry'
  | 'custody'
  | 'termination'
  | 'related'
  | 'unlink'
  | 'links'
  | 'withdraw';

const titles: Record<ActionKind, string> = {
  service: 'Record service',
  modification: 'Record a modification',
  expiry: 'Change the expiry',
  custody: 'Record a custody notice',
  termination: 'Record a termination',
  related: 'Link a related order',
  unlink: 'Remove a related order link',
  links: 'Link an incident or arrest',
  withdraw: 'Withdraw an entry',
};

const done: Record<ActionKind, string> = {
  service: 'Service recorded.',
  modification: 'Modification recorded.',
  expiry: 'Expiry changed.',
  custody: 'Custody notice recorded.',
  termination: 'Termination recorded.',
  related: 'Related order linked.',
  unlink: 'Related order link removed.',
  links: 'Links saved.',
  withdraw: 'Entry withdrawn.',
};

/** The entries a writer may withdraw: service, modifications, custody notices and terminations not yet withdrawn. */
function withdrawable(order: ProtectionOrder) {
  const h = order.history;
  return [
    ...h.service
      .filter((e) => !e.withdrawal)
      .map((e) => ({ id: `service:${e.id}`, label: `Service, ${e.servedOn} (${outcomeLabel(e.outcome)})` })),
    ...h.modifications
      .filter((e) => !e.withdrawal)
      .map((e) => ({ id: `modification:${e.id}`, label: `Modification of ${e.modifiedOn}` })),
    ...h.custodyNotices
      .filter((e) => !e.withdrawal)
      .map((e) => ({ id: `custody:${e.id}`, label: `${custodyKindLabel(e.kind)}, ${e.occurredOn}` })),
    ...h.terminations
      .filter((e) => !e.withdrawal)
      .map((e) => ({
        id: `termination:${e.id}`,
        label: `${terminationKindLabel(e.kind)}, effective ${e.effectiveOn}`,
      })),
  ];
}

export function HistoryActions({
  order,
  options,
  timeZoneId,
}: {
  order: ProtectionOrder;
  options: ProtectionOrderOptions;
  timeZoneId: string;
}) {
  const user = useCurrentUser();
  const [open, setOpen] = useState<ActionKind>();
  const [message, setMessage] = useState<string>();
  // Mirrors the requests' [RequiresPermission]; the server decides.
  const canServe = hasPermission(user, Permissions.protectionOrderServe);
  const canWrite = hasPermission(user, Permissions.protectionOrderWrite);
  // The links are saved together, in one dialog with a field for each, so it is offered only to a reader of both. A
  // link the dialog shows blank because the record is restricted from the reader, or deleted, is kept by the server.
  const canLink =
    canWrite && hasPermission(user, Permissions.incidentRead) && hasPermission(user, Permissions.arrestRead);
  const kinds: ActionKind[] = [
    ...(canServe ? (['service'] as const) : []),
    ...(canWrite ? (['modification', 'expiry', 'custody', 'termination', 'related'] as const) : []),
    ...(canWrite && order.history.relatedOrders.length > 0 ? (['unlink'] as const) : []),
    ...(canLink ? (['links'] as const) : []),
    ...(canWrite && withdrawable(order).length > 0 ? (['withdraw'] as const) : []),
  ];
  if (kinds.length === 0) return null;

  return (
    <section className={styles.card} aria-labelledby="order-actions">
      <h2 id="order-actions" className={styles.cardTitle}>
        Add to the history
      </h2>
      {message && (
        <StatusMessage kind="success" dismissible onDismiss={() => setMessage(undefined)}>
          {message}
        </StatusMessage>
      )}
      <div className={styles.actions}>
        {kinds.map((k) => (
          <Button key={k} variant="secondary" onPress={() => setOpen(k)}>
            {titles[k]}
          </Button>
        ))}
      </div>
      {open && (
        <EntryDialog
          kind={open}
          order={order}
          options={options}
          timeZoneId={timeZoneId}
          userId={user.userId}
          onClose={() => setOpen(undefined)}
          onDone={() => {
            setMessage(done[open]);
            setOpen(undefined);
          }}
        />
      )}
    </section>
  );
}

type Values = Record<string, string>;

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const clock = /^([01]\d|2[0-3]):[0-5]\d$/;
const blank = (v: string | undefined) => (v === undefined || v.trim() === '' ? null : v.trim());
const time = (v: string | undefined) => (blank(v) ? `${blank(v)}:00` : null);

function initial(kind: ActionKind, order: ProtectionOrder, today: string): Values {
  switch (kind) {
    case 'service':
      return { outcome: 'Served', servedOn: today, modificationId: '' };
    case 'modification':
      return { receivedOn: today, receivedFrom: 'CourtOrClerk' };
    case 'expiry':
      return {
        kind: order.expiryKind,
        expiresOn: order.expiresOn ?? '',
        receivedOn: today,
        receivedFrom: 'CourtOrClerk',
      };
    case 'custody':
      return { receivedOn: today, receivedFrom: 'OtherAgency' };
    case 'termination':
      return { receivedOn: today, receivedFrom: 'CourtOrClerk' };
    case 'related':
      return { relation: 'Related' };
    case 'links':
      return {
        incident: order.linkedIncident ? String(order.linkedIncident.recordNumber) : '',
        arrest: order.linkedArrest ? String(order.linkedArrest.recordNumber) : '',
      };
    default:
      return {};
  }
}

/** What the screen checks before sending: what a person benefits from hearing first. The server checks all of it. */
function check(kind: ActionKind, v: Values): Values {
  const e: Values = {};
  const date = (name: string, what: string, required = true) => {
    if (required && !blank(v[name])) e[name] = `${what} is required.`;
    else if (blank(v[name]) && !isoDate.test(v[name] ?? '')) e[name] = 'Enter a date.';
  };
  const hhmm = (name: string) => {
    if (blank(v[name]) && !clock.test(v[name]?.trim() ?? '')) e[name] = 'Enter a time as HH:MM, 24-hour.';
  };
  const choose = (name: string, what: string) => {
    if (!blank(v[name])) e[name] = `Choose ${what}.`;
  };
  const number = (name: string, what: string, required: boolean) => {
    if (required && !blank(v[name])) e[name] = `${what} is required.`;
    // Fifteen digits at most: every such number is exact in JavaScript, so the record looked up is the one typed.
    else if (blank(v[name]) && !/^\d{1,15}$/.test(v[name]?.trim() ?? '')) e[name] = 'Enter a record number.';
  };
  switch (kind) {
    case 'service':
      date('servedOn', 'The date');
      hhmm('servedAtTime');
      if (v.byMe !== 'true' && !blank(v.servedByText)) e.servedByText = 'Say who served it, or tick "I served it".';
      break;
    case 'modification':
      date('modifiedOn', 'The date of the modification');
      date('receivedOn', 'The date received');
      break;
    case 'expiry':
      if (v.kind === 'Date') date('expiresOn', 'The new expiry date');
      hhmm('expiresAtTime');
      choose('reason', 'the reason');
      date('receivedOn', 'The date received');
      break;
    case 'custody':
      choose('kind', 'confined or released');
      date('occurredOn', 'The date');
      date('receivedOn', 'The date received');
      break;
    case 'termination':
      choose('kind', 'how it ended');
      date('effectiveOn', 'The effective date');
      date('receivedOn', 'The date received');
      number('superseding', 'The superseding order', false);
      break;
    case 'related':
      number('other', 'The other order', true);
      break;
    case 'links':
      number('incident', 'The incident', false);
      number('arrest', 'The arrest', false);
      break;
    case 'unlink':
      choose('link', 'the link');
      break;
    case 'withdraw':
      choose('entry', 'the entry');
      if (!blank(v.reason)) e.reason = 'Say why it is withdrawn.';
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

/**
 * A record's id from the number the user typed: one read, a View in the access audit, of the record the user named.
 * Remembered for the dialog's retries; a record the reader cannot see reads as not found.
 */
async function idOf(
  found: Found,
  type: 'protection-orders' | 'incidents' | 'arrests',
  n: string,
  field: string,
  what: string,
) {
  const recordNumber = Number(n.trim());
  if (!Number.isSafeInteger(recordNumber)) throw new NotFound(field, 'Enter a record number.');
  const key = `${type}:${recordNumber}`;
  const known = found.get(key);
  if (known) return known;
  try {
    const record =
      type === 'protection-orders'
        ? await unwrap(() =>
            api.GET('/api/v1/protection-orders/by-number/{recordNumber}', { params: { path: { recordNumber } } }),
          )
        : type === 'incidents'
          ? await unwrap(() =>
              api.GET('/api/v1/incidents/by-number/{recordNumber}', { params: { path: { recordNumber } } }),
            )
          : await unwrap(() =>
              api.GET('/api/v1/arrests/by-number/{recordNumber}', { params: { path: { recordNumber } } }),
            );
    const id = (record as { id: string }).id;
    found.set(key, id);
    return id;
  } catch (e) {
    if (e instanceof ApiProblem && (e.code === ProblemCodes.notFound || e.status === 404))
      throw new NotFound(field, `No ${what} #${n.trim()} that you can see.`);
    throw e;
  }
}

async function send(kind: ActionKind, order: ProtectionOrder, v: Values, userId: string, found: Found) {
  const id = order.id;
  switch (kind) {
    case 'service':
      return historyCalls.service(id, {
        modificationId: blank(v.modificationId),
        outcome: v.outcome as 'Served' | 'NotServed',
        servedOn: v.servedOn ?? '',
        servedAtTime: time(v.servedAtTime),
        methodId: blank(v.methodId),
        servedByUserId: v.byMe === 'true' ? userId : null,
        servedByText: v.byMe === 'true' ? null : blank(v.servedByText),
        place: blank(v.place),
        notes: blank(v.notes),
      });
    case 'modification':
      return historyCalls.modification(id, {
        modifiedOn: v.modifiedOn ?? '',
        receivedOn: v.receivedOn ?? '',
        receivedFrom: v.receivedFrom as never,
        summary: blank(v.summary),
        courtText: blank(v.courtText),
      });
    case 'expiry':
      return historyCalls.expiry(id, {
        expiry: {
          kind: v.kind as never,
          expiresOn: v.kind === 'Date' ? (v.expiresOn ?? null) : null,
          expiresAtTime: v.kind === 'Date' ? time(v.expiresAtTime) : null,
        },
        reason: v.reason as never,
        receivedOn: v.receivedOn ?? '',
        receivedFrom: v.receivedFrom as never,
        note: blank(v.note),
      });
    case 'custody':
      return historyCalls.custody(id, {
        kind: v.kind as never,
        occurredOn: v.occurredOn ?? '',
        receivedOn: v.receivedOn ?? '',
        receivedFrom: v.receivedFrom as never,
        note: blank(v.note),
      });
    case 'termination':
      return historyCalls.termination(id, {
        kind: v.kind as never,
        effectiveOn: v.effectiveOn ?? '',
        receivedOn: v.receivedOn ?? '',
        receivedFrom: v.receivedFrom as never,
        courtText: blank(v.courtText),
        supersedingOrderId: blank(v.superseding)
          ? await idOf(found, 'protection-orders', v.superseding ?? '', 'superseding', 'protection order')
          : null,
        note: blank(v.note),
      });
    case 'related':
      return historyCalls.related(id, {
        otherOrderId: await idOf(found, 'protection-orders', v.other ?? '', 'other', 'protection order'),
        kind: v.relation as never,
        note: blank(v.note),
      });
    case 'unlink':
      return historyCalls.unlinkRelated(id, v.link ?? '');
    case 'links': {
      // A link left as it was is sent by the id the order already carries: no read of a record the user did not name.
      const linked = (number: string | undefined, current: { id: string; recordNumber: number } | null) =>
        current && blank(number) === String(current.recordNumber) ? current.id : undefined;
      const incident = blank(v.incident)
        ? (linked(v.incident, order.linkedIncident) ??
          (await idOf(found, 'incidents', v.incident ?? '', 'incident', 'incident')))
        : null;
      const arrest = blank(v.arrest)
        ? (linked(v.arrest, order.linkedArrest) ?? (await idOf(found, 'arrests', v.arrest ?? '', 'arrest', 'arrest')))
        : null;
      return historyCalls.links(id, incident, arrest);
    }
    case 'withdraw': {
      const [entryKind, entryId] = (v.entry ?? '').split(':') as ['service', string];
      return historyCalls.withdraw(id, entryKind, entryId, v.reason?.trim() ?? '');
    }
  }
}

function EntryDialog({
  kind,
  order,
  options,
  timeZoneId,
  userId,
  onClose,
  onDone,
}: {
  kind: ActionKind;
  order: ProtectionOrder;
  options: ProtectionOrderOptions;
  timeZoneId: string;
  userId: string;
  onClose: () => void;
  onDone: () => void;
}) {
  // Open only while shown: its fields count as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const queryClient = useQueryClient();
  // The agency's today, never the browser's, taken once when the dialog opens.
  const [v, setV] = useState<Values>(() => ({
    byMe: 'true',
    ...initial(kind, order, toLocalInput(Date.now(), timeZoneId).slice(0, 10)),
  }));
  const [errors, setErrors] = useState<Values>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const found = useRef<Found>(new Map());
  const set = (name: string) => (value: string) => setV((x) => ({ ...x, [name]: value }));
  const formId = `order-${kind}`;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const missing = check(kind, v);
    setErrors(missing);
    setProblem(undefined);
    if (Object.keys(missing).length > 0) return;
    setBusy(true);
    try {
      await send(kind, order, v, userId, found.current);
      await queryClient.invalidateQueries({ queryKey: protectionOrderKeys.all });
      onDone();
    } catch (e) {
      if (e instanceof NotFound) setErrors({ [e.field]: e.message });
      else if (e instanceof ApiProblem && e.problem.errors) {
        // The validator's names (`Entry.ServedOn`) on the dialog's fields; what has no field is said above the buttons.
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
    extra: { description?: string; multiline?: boolean; maxLength?: number; mono?: boolean } = {},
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
  const date = (name: string, label: string, isRequired = true) => (
    <TextField
      id={`${formId}-${name}`}
      label={label}
      type="date"
      isRequired={isRequired}
      value={v[name] ?? ''}
      onChange={set(name)}
      error={errors[name]}
    />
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
  const received = (
    <div className={styles.grid}>
      {date('receivedOn', 'Received on')}
      {select(
        'receivedFrom',
        'Received from',
        sources.map((s) => ({ id: s, label: sourceLabel(s) })),
      )}
    </div>
  );
  const choose = (what: string, list: { id: string; label: string }[]) => [
    { id: '', label: `Choose ${what}` },
    ...list,
  ];

  return (
    <ModalOverlay isOpen onOpenChange={(isOpen) => !isOpen && onClose()} isDismissable className={dialogStyles.overlay}>
      <Modal className={dialogStyles.modal}>
        <Dialog className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            {titles[kind]}
          </Heading>
          <form id={formId} onSubmit={(e) => void submit(e)} noValidate aria-label={titles[kind]}>
            {kind === 'service' && (
              <>
                <div className={styles.grid}>
                  {select('outcome', 'Outcome', [
                    { id: 'Served', label: outcomeLabel('Served') },
                    { id: 'NotServed', label: outcomeLabel('NotServed') },
                  ])}
                  {date('servedOn', v.outcome === 'Served' ? 'Served on' : 'Attempted on')}
                  {text('servedAtTime', 'At (24-hour, HH:MM)', { mono: true, maxLength: 5 })}
                  {select(
                    'methodId',
                    'Method',
                    [
                      { id: '', label: 'Not recorded' },
                      ...options.serviceMethods.map((m) => ({ id: m.id, label: m.label })),
                    ],
                    false,
                  )}
                </div>
                <CheckboxField
                  id={`${formId}-byMe`}
                  label="I served it, or attempted it, myself"
                  isSelected={v.byMe === 'true'}
                  onChange={(on) => set('byMe')(String(on))}
                />
                {v.byMe !== 'true' && text('servedByText', 'Served by', { maxLength: 150 })}
                {text('place', 'Where', {
                  maxLength: 200,
                  description: "A protected person's address here is withheld from every other reader of the order.",
                })}
                {order.history.modifications.some((m) => !m.withdrawal) &&
                  select(
                    'modificationId',
                    'What was served',
                    [
                      { id: '', label: 'The order' },
                      ...order.history.modifications
                        .filter((m) => !m.withdrawal)
                        .map((m) => ({ id: m.id, label: `The modification of ${m.modifiedOn}` })),
                    ],
                    false,
                  )}
                {text('notes', 'Notes', { multiline: true, maxLength: 1000 })}
              </>
            )}
            {kind === 'modification' && (
              <>
                {date('modifiedOn', 'Modified on')}
                {received}
                {text('summary', 'What changed', { maxLength: 1000 })}
                {text('courtText', "The court's text", { maxLength: 200 })}
              </>
            )}
            {kind === 'expiry' && (
              <>
                <div className={styles.grid}>
                  {select('kind', 'Expiry', [
                    { id: 'Date', label: 'On a date' },
                    { id: 'NonExpiring', label: 'Does not expire' },
                    { id: 'NotStated', label: 'Not stated on the order' },
                  ])}
                  {v.kind === 'Date' && date('expiresOn', 'Expires on')}
                  {v.kind === 'Date' && text('expiresAtTime', 'At (24-hour, HH:MM)', { mono: true, maxLength: 5 })}
                </div>
                {select(
                  'reason',
                  'Reason',
                  choose(
                    'the reason',
                    (['CourtExtended', 'ReleasedFromConfinement', 'CourtSetDate', 'Correction', 'Other'] as const).map(
                      (r) => ({ id: r, label: expiryReasonLabel(r) }),
                    ),
                  ),
                )}
                {received}
                {text('note', 'Note', { multiline: true, maxLength: 1000 })}
              </>
            )}
            {kind === 'custody' && (
              <>
                <div className={styles.grid}>
                  {select(
                    'kind',
                    'Notice',
                    choose('one', [
                      { id: 'Confined', label: custodyKindLabel('Confined') },
                      { id: 'Released', label: custodyKindLabel('Released') },
                    ]),
                  )}
                  {date('occurredOn', 'On')}
                </div>
                {received}
                {text('note', 'Note', { multiline: true, maxLength: 1000 })}
              </>
            )}
            {kind === 'termination' && (
              <>
                <div className={styles.grid}>
                  {select(
                    'kind',
                    'How it ended',
                    choose(
                      'one',
                      (['Vacated', 'Dismissed', 'Rescinded', 'Superseded', 'Other'] as const).map((k) => ({
                        id: k,
                        label: terminationKindLabel(k),
                      })),
                    ),
                  )}
                  {date('effectiveOn', 'Effective on')}
                </div>
                {received}
                {text('superseding', 'Superseded by protection order # (optional)', { mono: true, maxLength: 15 })}
                {text('courtText', "The court's text", { maxLength: 200 })}
                {text('note', 'Note', { multiline: true, maxLength: 1000 })}
              </>
            )}
            {kind === 'related' && (
              <>
                {text('other', 'The other protection order #', { mono: true, maxLength: 15 })}
                {select(
                  'relation',
                  'This order',
                  (['Related', 'Supersedes', 'PartlySupersededBy', 'OtherSideOf'] as const).map((k) => ({
                    id: k,
                    label: relationLabel(k, false),
                  })),
                )}
                {text('note', 'Note', { maxLength: 500 })}
              </>
            )}
            {kind === 'unlink' &&
              select(
                'link',
                'Link',
                choose(
                  'the link',
                  order.history.relatedOrders.map((r) => ({
                    id: r.linkId,
                    label: `${relationLabel(r.kind, r.incoming)} ${r.otherRecordNumber === null ? 'an order you cannot see' : `order #${r.otherRecordNumber}`}`,
                  })),
                ),
              )}
            {kind === 'links' && (
              <>
                <p className={styles.note}>
                  Leave a number blank to remove that link. A link to a record you cannot see is kept as it is.
                </p>
                <div className={styles.grid}>
                  {text('incident', 'Incident #', { mono: true, maxLength: 15 })}
                  {text('arrest', 'Arrest #', { mono: true, maxLength: 15 })}
                </div>
              </>
            )}
            {kind === 'withdraw' && (
              <>
                {select('entry', 'Entry', choose('the entry', withdrawable(order)))}
                {text('reason', 'Why it is withdrawn', { maxLength: 500 })}
                <p className={styles.note}>
                  A withdrawn entry stays in the history, marked as withdrawn, with your reason.
                </p>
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
  servedOn: 'servedon',
  servedAtTime: 'servedattime',
  methodId: 'methodid',
  servedByText: 'servedbytext',
  place: 'place',
  notes: 'notes',
  modifiedOn: 'modifiedon',
  receivedOn: 'receivedon',
  receivedFrom: 'receivedfrom',
  summary: 'summary',
  courtText: 'courttext',
  expiresOn: 'expireson',
  expiresAtTime: 'expiresattime',
  reason: 'reason',
  note: 'note',
  kind: 'kind',
  occurredOn: 'occurredon',
  effectiveOn: 'effectiveon',
  superseding: 'supersedingorderid',
  other: 'otherorderid',
  relation: 'relation',
  incident: 'incidentid',
  arrest: 'arrestid',
};

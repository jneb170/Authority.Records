// The retention queue (roadmap 1.17 PRs 6a, 6b and 8b, D17, D19, D20), for whoever answers for how long contacts are kept
// (fieldcontact.manage). Contacts past their period that nothing keeps are on no other screen: here they are held or proposed for
// disposal, up to a page at once. The other tabs are the contacts on hold, the proposals to decide on (a second person confirms
// one, unless the agency lets one person do both) and the agency's record of what was disposed of. A row opens the contact from the
// queue (RetainedContactScreen), since its own page no longer does.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { CheckboxField, TextField } from '../../components/fields';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { formatDate } from '../evidence/display';
import type { Errors } from '../evidence/formErrors';
import { useFormSend } from '../evidence/useFormSend';
import { useFormValues } from '../evidence/useFormValues';
import {
  contactsChanged,
  fieldContactOptionsQuery,
  retentionCalls,
  retentionQueueQuery,
  type FieldContactListItem,
  type RetentionRow,
} from './api';
import { contactColumns, pickColumns } from './contactColumns';
import { ContactPages } from './ContactPages';
import { Disposals, type DisposalProblem } from './Disposals';
import { limits } from './fieldContactForm';
import { contactsText, numbersText, standing } from './labels';
import { useIsHere } from './useIsHere';
import type { RetentionParams, RetentionTab } from './retentionSearch';
import styles from './field-contacts.module.css';

const tabs: { key: RetentionTab; label: string }[] = [
  { key: 'expired', label: 'Past their period' },
  { key: 'held', label: 'On hold' },
  { key: 'proposed', label: 'Proposed for disposal' },
  { key: 'disposed', label: 'Disposed of' },
];

/** The longest code a disposal's schedule item takes (FieldContactDisposal.ScheduleItemMaxLength). */
const scheduleItemMax = 100;

export function FieldContactRetentionScreen({ params }: { params: RetentionParams }) {
  const navigate = useNavigate({ from: '/field-contacts/retention' });
  const { data: settings, error: settingsError } = useAgencySettings();
  // What was just done, said on the tab it led to.
  const [done, setDone] = useState<string>();
  // A refused confirmation or withdrawal, kept here so that it is still said when its tab was left before the answer came.
  const [problem, setProblem] = useState<DisposalProblem>();
  useEffect(() => {
    document.title = 'Retention of field contacts — Authority Records';
  }, []);
  // An answer that comes after the user went to another page does not bring them back here.
  const here = useIsHere();
  const go = (change: Partial<RetentionParams>) => {
    const next = { ...params, ...change };
    void navigate({
      search: {
        tab: next.tab === 'expired' ? undefined : next.tab,
        page: next.page === 1 ? undefined : next.page,
        size: next.size === 50 ? undefined : next.size,
      },
    });
  };
  const paging = {
    onPageChange: (page: number) => go({ page }),
    onPageSizeChange: (size: number) => go({ size, page: 1 }),
  };
  return (
    <>
      <PageHeader
        eyebrow="Field contacts"
        title="Retention"
        meta="Contacts past the time your agency keeps them, those on hold, and their disposal."
      />
      <ContactPages />
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
      <Tabs
        label="Retention"
        tabs={tabs}
        selectedKey={params.tab}
        onSelect={(tab) => {
          setDone(undefined);
          setProblem(undefined);
          go({ tab: tab as RetentionTab, page: 1 });
        }}
      >
        {settingsError && !settings ? (
          <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
        ) : !settings ? (
          <p aria-busy="true">Loading the queue…</p>
        ) : params.tab === 'expired' ? (
          <Expired
            // What was chosen on one page is not carried to another: a proposal is of what is on screen.
            key={`${params.page}-${params.size}`}
            params={params}
            settings={settings}
            paging={paging}
            onProposed={(count) => {
              if (!here()) return;
              setDone(
                `${contactsText(count)} proposed for disposal. Nothing is removed until the proposal is confirmed.`,
              );
              go({ tab: 'proposed', page: 1 });
            }}
          />
        ) : params.tab === 'held' ? (
          <Held params={params} settings={settings} paging={paging} />
        ) : (
          <Disposals
            key={params.tab}
            view={params.tab === 'proposed' ? 'Open' : 'Confirmed'}
            page={params.page}
            size={params.size}
            settings={settings}
            onDone={setDone}
            onProblem={setProblem}
            {...paging}
          />
        )}
      </Tabs>
    </>
  );
}

interface Paging {
  onPageChange: (page: number) => void;
  onPageSizeChange: (size: number) => void;
}

/** The columns of the contact itself, over a queue's row. */
function useContactColumns(settings: AgencySettings, ...ids: Parameters<typeof pickColumns>[1][]) {
  const { data: options } = useQuery(fieldContactOptionsQuery());
  const when = (at: string) => formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat);
  return pickColumns(contactColumns(options, when), ...ids).map((c): DataColumn<RetentionRow> => ({
    ...c,
    cell: (r) => c.cell(r.contact),
  }));
}

/** Said where a list leaves the status out: the queue has deleted contacts and drafts too, which are held and disposed of alike. */
const unusual = (c: FieldContactListItem) =>
  (c.isDeleted || c.status === 'Draft') && <strong className={styles.past}> {standing(c)}</strong>;

const rowHref = (r: RetentionRow) => `/app/field-contacts/retention/${r.contact.id}`;

function Expired({
  params,
  settings,
  paging,
  onProposed,
}: {
  params: RetentionParams;
  settings: AgencySettings;
  paging: Paging;
  onProposed: (count: number) => void;
}) {
  const { data, error, isFetching } = useQuery(retentionQueueQuery('Expired', params.page, params.size));
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const [proposing, setProposing] = useState(false);
  const rows = data?.contacts.items ?? [];
  // One on an open proposal is not offered again. What was chosen and has since left the queue is not sent.
  const free = rows.filter((r) => !r.disposalId).map((r) => r.contact);
  const picked = free.filter((c) => chosen.has(c.id));
  const pick = (ids: string[], on: boolean) =>
    setChosen((now) => new Set(on ? [...now, ...ids] : [...now].filter((id) => !ids.includes(id))));
  const contact = useContactColumns(settings, 'recordNumber', 'when', 'kind', 'person', 'place');
  const columns: DataColumn<RetentionRow>[] = [
    {
      id: 'choose',
      header: 'Choose',
      width: 6.5,
      wraps: true,
      cell: (r) =>
        r.disposalId ? (
          <Link
            className="standaloneLink"
            to="/field-contacts/retention"
            search={{ tab: 'proposed' }}
            // Else the row takes Enter for itself and opens the contact.
            onKeyDown={(e) => {
              if (e.key === 'Enter') e.stopPropagation();
            }}
          >
            Proposed
          </Link>
        ) : (
          <CheckboxField
            label={<span className="sr-only">Choose contact {r.contact.recordNumber}</span>}
            isSelected={chosen.has(r.contact.id)}
            onChange={(on) => pick([r.contact.id], on)}
          />
        ),
    },
    ...contact,
    {
      id: 'ended',
      header: 'Period ended',
      width: 9,
      wraps: true,
      cell: (r) => (
        <>
          {formatDate(r.periodEndsOn)}
          {unusual(r.contact)}
          {r.hold && <span className={styles.muted}> Its hold ran out on {formatDate(r.hold.reviewOn)}</span>}
        </>
      ),
    },
  ];
  const all = free.length > 0 && picked.length === free.length;
  return (
    <div className={styles.tabBody}>
      <p className={styles.note}>
        Nothing keeps these any more, and no other screen shows them. Open one to put it on hold, or choose those to
        dispose of.
      </p>
      {(data?.restrictedCount ?? 0) > 0 && (
        <StatusMessage kind="info">
          {contactsText(data?.restrictedCount ?? 0)} past {data?.restrictedCount === 1 ? 'its' : 'their'} period{' '}
          {data?.restrictedCount === 1 ? 'is' : 'are'} restricted from you and not listed. Ask somebody who may open{' '}
          {data?.restrictedCount === 1 ? 'it' : 'them'} to decide.
        </StatusMessage>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the retention queue" />
      ) : (
        <>
          {free.length > 0 && (
            <div className={styles.actions}>
              <Button
                onPress={() =>
                  pick(
                    free.map((c) => c.id),
                    !all,
                  )
                }
              >
                {all ? 'Choose none' : 'Choose all on this page'}
              </Button>
              <Button variant="primary" isDisabled={picked.length === 0} onPress={() => setProposing(true)}>
                {picked.length === 0 ? 'Propose disposal…' : `Propose disposal of ${picked.length}…`}
              </Button>
            </div>
          )}
          <Queue
            label="Field contacts past their period"
            columns={columns}
            rows={rows}
            isLoading={isFetching}
            empty={
              data?.restrictedCount
                ? 'No other field contact is past its period.'
                : 'No field contact is past its period.'
            }
            page={data?.contacts}
            paging={paging}
          />
        </>
      )}
      {proposing && <ProposeDialog contacts={picked} onCancel={() => setProposing(false)} onProposed={onProposed} />}
    </div>
  );
}

function Held({ params, settings, paging }: { params: RetentionParams; settings: AgencySettings; paging: Paging }) {
  const { data, error, isFetching } = useQuery(retentionQueueQuery('Held', params.page, params.size));
  const contact = useContactColumns(settings, 'recordNumber', 'when', 'person', 'place');
  const columns: DataColumn<RetentionRow>[] = [
    ...contact,
    {
      id: 'review',
      header: 'Decide again by',
      width: 11,
      wraps: true,
      cell: (r) =>
        r.hold && (
          <>
            {formatDate(r.hold.reviewOn)}
            {unusual(r.contact)}
            {!r.hold.isInForce && <strong className={styles.past}> Past: it keeps nothing any more</strong>}
          </>
        ),
    },
    { id: 'why', header: 'Why it is held', width: 13, cell: (r) => r.hold?.reason },
  ];
  if (error) return <ProblemMessage error={error} action="Could not load the contacts on hold" />;
  return (
    <div className={styles.tabBody}>
      <Queue
        label="Field contacts on hold"
        columns={columns}
        rows={data?.contacts.items ?? []}
        isLoading={isFetching}
        empty="No field contact is on hold."
        page={data?.contacts}
        paging={paging}
      />
    </div>
  );
}

function Queue({
  label,
  columns,
  rows,
  isLoading,
  empty,
  page,
  paging,
}: {
  label: string;
  columns: DataColumn<RetentionRow>[];
  rows: RetentionRow[];
  isLoading: boolean;
  empty: string;
  page: { pageNumber: number; pageSize: number; totalCount: number } | undefined;
  paging: Paging;
}) {
  return (
    <div className={styles.listCard}>
      <DataTable
        label={label}
        columns={columns}
        rows={rows}
        rowKey={(r) => r.contact.id}
        rowHref={rowHref}
        isLoading={isLoading}
        empty={empty}
      />
      {page && page.totalCount > 0 && (
        <Pager
          label={`${label}: pages`}
          page={page.pageNumber}
          pageSize={page.pageSize}
          totalCount={page.totalCount}
          {...paging}
        />
      )}
    </div>
  );
}

/** The schedule item is a code (letters, figures and - . / ( ) : #, with a figure among them): everybody who answers for retention sees it. */
export const isScheduleItem = (item: string) => /^[\p{L}\p{N} \-./():#]+$/u.test(item) && /\p{Nd}/u.test(item);

function ProposeDialog({
  contacts,
  onCancel,
  onProposed,
}: {
  contacts: FieldContactListItem[];
  onCancel: () => void;
  onProposed: (count: number) => void;
}) {
  const queryClient = useQueryClient();
  const form = useFormSend((key) => ({ scheduleitem: 'item', reason: 'reason' })[key]);
  const values = useFormValues({}, form.clear);
  const element = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(element);
  // What the dialog was opened for: a queue read again behind it does not change what is agreed to.
  const [asked] = useState(contacts);
  const submit = async () => {
    const found: Errors = {};
    const item = values.text('item');
    if (!item) found.item = 'Give the retention schedule item these field contacts are disposed of under.';
    else if (!isScheduleItem(item))
      found.item = 'Give its code: letters, figures and - . / ( ) : # only, with a figure among them.';
    if (!values.text('reason')) found.reason = 'Give the reason to dispose of these field contacts.';
    const sent = await form.send(
      found,
      () =>
        retentionCalls.propose(
          asked.map((c) => c.id),
          item,
          values.text('reason'),
        ),
      async () => {
        await contactsChanged(queryClient);
        onProposed(asked.length);
      },
    );
    if (sent) return;
    focusFirstInvalid();
    // Refused because one of them moved on (held, linked, proposed by somebody else): the queue behind says which are left.
    if (Object.keys(found).length === 0) await contactsChanged(queryClient);
  };
  return (
    <FormDialog isOpen title={`Propose disposal of ${contactsText(asked.length)}`} onCancel={onCancel}>
      <form
        ref={element}
        noValidate
        aria-label="Propose disposal"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          if (!form.busy) void submit();
        }}
      >
        <p className={styles.kept}>
          {numbersText(asked)}. Nothing is removed yet: the proposal waits until it is confirmed, by somebody else
          unless your agency lets one person do both.
        </p>
        <TextField
          label="Retention schedule item"
          isRequired
          description="Its code or number, as your agency’s retention schedule gives it."
          autoComplete="off"
          spellCheck={false}
          maxLength={scheduleItemMax}
          value={values.v('item')}
          onChange={values.set('item')}
          error={form.errors.item}
        />
        <TextField
          label="Reason"
          isRequired
          multiline
          rows={3}
          description="Name nobody here: the reason is kept when the contacts are gone."
          maxLength={limits.reason}
          value={values.v('reason')}
          onChange={values.set('reason')}
          error={form.errors.reason}
        />
        {form.other.length > 0 && <StatusMessage kind="error">{form.other.join(' ')}</StatusMessage>}
        {form.problem !== undefined && <ProblemMessage error={form.problem} action="Nothing was proposed" />}
        <div className={styles.actions}>
          <Button onPress={onCancel} isDisabled={form.busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isDisabled={form.busy}>
            Propose disposal
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

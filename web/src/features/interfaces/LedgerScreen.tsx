// What was sent (roadmap 1G.0 PR 14, D33): every record that left the agency through the interface engine and every one that was
// held back, in one table in order of time, so that a gap is never silent: a record held back keeps its place, hatched, with the reason. For holders of
// interface.audit, who may print it too. The monthly reports to the state stand among them (PR 16), and alone when they are chosen. Codes, days, the page and the open line are in the URL, never a record's number. Whoever may
// not know of court orders is told each time, whether or not there are any, that lines about them are left out.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Printer, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { DownloadPdfButton } from '../../components/DownloadButtons';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { focusAfterDialog, focusIfLost } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { formatDate } from '../admin/dates';
import { connectionsQuery } from './api';
import { DayField } from './DayField';
import {
  ledgerQuery,
  outcomeLabels,
  printLedger,
  reasonLabels,
  type LedgerChoices,
  type LedgerLine,
  type LedgerOutcome,
  type WithheldReason,
} from './ledger';
import { LedgerDrawer } from './LedgerDrawer';
import { LedgerOutcomeMark, LineRecord } from './LedgerParts';
import type { LedgerSearch } from './listSearch';
import { count } from './messages';
import { ReadProblem } from './ReadProblem';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

const pageSize = 50;
/** Among the connections to choose from: what a person sends to the state, by none of them. */
const stateReportsChoice = 'state-reports';
/** The longest "copy for" the output log keeps (RecordOutputs.RecipientMaxLength). */
const recipientMaxLength = 120;

export function LedgerScreen({ search }: { search: LedgerSearch }) {
  const user = useCurrentUser();
  const mayRead = hasPermission(user, Permissions.interfaceRead);
  const navigate = useNavigate({ from: '/admin/interfaces/ledger' });
  const { data: settings, error: settingsError } = useAgencySettings();
  const connections = useQuery({ ...connectionsQuery(true), enabled: mayRead });
  const [printing, setPrinting] = useState(false);
  const listSection = useRef<HTMLElement>(null);

  // What only a record can be asked for is not asked of the reports to the state, whatever the address says.
  const onlyStateReports = search.source === 'StateReports';
  const choices: LedgerChoices = {
    source: search.source,
    connection: onlyStateReports ? undefined : search.connection,
    outcome: onlyStateReports && search.outcome === 'Withheld' ? undefined : search.outcome,
    reason: onlyStateReports ? undefined : search.reason,
    from: search.from,
    to: search.to,
    sentBefore: !onlyStateReports && search.before === true,
  };
  const daysAreWrong = search.from !== undefined && search.to !== undefined && search.to < search.from;
  const [page, size] = [search.page ?? 1, search.size ?? pageSize];
  const list = useQuery({ ...ledgerQuery(choices, page, size), enabled: !daysAreWrong });
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  useEffect(() => {
    document.title = 'What was sent — Authority Records';
  }, []);

  const go = (change: Partial<LedgerSearch>) =>
    void navigate({ search: (prev: LedgerSearch) => ({ ...prev, ...change }), resetScroll: false });
  const choose = (change: Partial<LedgerSearch>) => go({ ...change, page: undefined, item: undefined });
  const isNarrowed =
    [choices.source, choices.connection, choices.outcome, choices.reason, choices.from, choices.to].some(
      (c) => c !== undefined,
    ) || choices.sentBefore;

  const chosen = connections.data?.find((c) => c.id === choices.connection);
  // Only a line of the page on show opens: the server has no read of one line alone.
  const open = search.item === undefined ? undefined : list.data?.items.find((l) => l.id === search.item);

  const columns: DataColumn<LedgerLine>[] = [
    {
      id: 'when',
      header: 'When',
      cell: (l) => (
        <Link
          to="/admin/interfaces/ledger"
          search={{ ...search, item: l.id }}
          resetScroll={false}
          className={styles.open}
        >
          {when(l.atUtc)}
        </Link>
      ),
      isRowHeader: true,
      phone: 'title',
      wraps: true,
      width: 11,
    },
    {
      id: 'outcome',
      header: 'What became of it',
      cell: (l) => <LedgerOutcomeMark outcome={l.outcome} />,
      phone: 'badge',
      width: 9.5,
    },
    { id: 'record', header: 'Record', cell: (l) => <LineRecord line={l} />, wraps: true, width: 9 },
    { id: 'to', header: 'To', cell: (l) => l.party, wraps: true, width: 10 },
    { id: 'message', header: 'Message', cell: (l) => l.messageType, wraps: true, width: 9 },
    { id: 'why', header: 'Why, or what was sent', cell: whyOrWhat, wraps: true, width: 14 },
  ];

  return (
    <>
      <nav aria-label="Breadcrumb" className={shared.breadcrumb}>
        {mayRead ? (
          <Link to="/admin/interfaces" search={{}}>
            Interfaces
          </Link>
        ) : (
          'Interfaces'
        )}
        {chosen && (
          <>
            {' '}
            /{' '}
            <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: chosen.id }}>
              {chosen.name}
            </Link>
          </>
        )}
      </nav>
      <PageHeader
        eyebrow="Interfaces"
        title="What was sent"
        meta="Every record that went to another system, every one that was held back, with the reason, and the monthly reports to the state"
        actions={
          <Button onPress={() => setPrinting(true)} isDisabled={daysAreWrong}>
            <Printer aria-hidden="true" />
            Print the list
          </Button>
        }
      />
      {settingsError && <ProblemMessage error={settingsError} action="Could not load your agency's settings" />}
      {connections.error && <ProblemMessage error={connections.error} action="Could not load the connections" />}
      <div className={styles.filters}>
        <SelectField
          label="Connection"
          options={[
            { id: '', label: 'All' },
            { id: stateReportsChoice, label: 'Monthly reports to the state' },
            ...(connections.data ?? []).map((c) => ({
              id: c.id,
              label: c.status === 'Retired' ? `${c.name} (retired)` : c.name,
            })),
          ]}
          selectedKey={onlyStateReports ? stateReportsChoice : (search.connection ?? '')}
          onSelectionChange={(id) =>
            choose(
              id === stateReportsChoice
                ? {
                    source: 'StateReports',
                    connection: undefined,
                    reason: undefined,
                    before: undefined,
                    outcome: search.outcome === 'Withheld' ? undefined : search.outcome,
                  }
                : { source: undefined, connection: id || undefined },
            )
          }
        />
        <SelectField
          label="What became of it"
          options={[
            { id: '', label: 'All' },
            ...optionsOf(outcomeLabels).filter((o) => !onlyStateReports || o.id !== 'Withheld'),
          ]}
          selectedKey={choices.outcome ?? ''}
          onSelectionChange={(id) => choose({ outcome: (id || undefined) as LedgerOutcome | undefined })}
        />
        {!onlyStateReports && (
          <SelectField
            label="Why it was held back"
            options={[{ id: '', label: 'All' }, ...optionsOf(reasonLabels)]}
            selectedKey={search.reason ?? ''}
            onSelectionChange={(id) => choose({ reason: (id || undefined) as WithheldReason | undefined })}
          />
        )}
        <DayField label="From" day={search.from} onDay={(from) => choose({ from })} />
        <DayField
          label="To"
          day={search.to}
          onDay={(to) => choose({ to })}
          error={daysAreWrong ? 'The last day is before the first.' : undefined}
        />
      </div>
      <div className={styles.filterLine}>
        {!onlyStateReports && (
          <CheckboxField
            label="Only held back after something was sent"
            description="The other system still has it: somebody may have to tell them."
            isSelected={choices.sentBefore}
            onChange={(only) => choose({ before: only || undefined })}
          />
        )}
        {isNarrowed && (
          <Button
            variant="quiet"
            onPress={() => {
              void navigate({ search: { size: search.size }, resetScroll: false });
              focusAfterDialog(() => listSection.current);
            }}
          >
            <X aria-hidden="true" />
            Show them all
          </Button>
        )}
      </div>

      <section ref={listSection} tabIndex={-1} aria-label="What was sent and held back" className={styles.listSection}>
        {list.data?.courtOrdersLeftOut && !onlyStateReports && (
          <p className={styles.note}>
            Lines about court orders are left out here, whether or not there are any: only who carries orders out and
            reads the register of them is shown every line. So a record that is not listed may still have been sent or
            held back.
          </p>
        )}
        <ReadProblem
          key={JSON.stringify([choices, page, size])}
          query={list}
          action="Could not load what was sent"
          focusAfter={() => listSection.current}
        />
        {!list.error && !daysAreWrong && (
          <>
            <DataTable
              label="What was sent and held back, the latest first"
              columns={columns}
              rows={list.data?.items ?? []}
              rowKey={(l) => l.id}
              isHatched={(l) => l.outcome === 'Withheld'}
              isLoading={!list.data}
              empty={
                isNarrowed
                  ? 'Nothing that you may see is like that.'
                  : 'Nothing that you may see has been sent or held back.'
              }
            />
            {list.data && list.data.totalCount > 0 && (
              <>
                <Pager
                  label="Pages of what was sent"
                  page={list.data.pageNumber}
                  pageSize={list.data.pageSize}
                  totalCount={list.data.totalCount}
                  onPageChange={(next) => go({ page: next, item: undefined })}
                  onPageSizeChange={(next) => choose({ size: next })}
                />
                <p className={styles.note}>
                  {onlyStateReports
                    ? 'A person sends these to the state and records that they did. When is the time of that record, and From and To go by the day they were sent on; for one that nobody has recorded, both are when its file was taken out.'
                    : 'A hatched line was held back: it was not sent.'}
                  {!onlyStateReports &&
                    list.data.items.some((l) => l.stateReport) &&
                    ' For a monthly report to the state, When is the time it was recorded as sent, and From and To go by the day it was sent on; for one that nobody has recorded, both are when its file was taken out.'}
                </p>
              </>
            )}
          </>
        )}
      </section>

      <PrintDialog
        isOpen={printing}
        choices={choices}
        isNarrowed={isNarrowed}
        onlyStateReports={onlyStateReports}
        tellsOfOrders={!onlyStateReports && list.data?.tellsOfCourtOrders !== false}
        total={list.isPlaceholderData ? undefined : list.data?.totalCount}
        onClose={() => setPrinting(false)}
      />
      {open && settings && (
        <LedgerDrawer
          key={open.id}
          line={open}
          when={when}
          mayRead={mayRead}
          isRetired={connections.data && connections.data.find((c) => c.id === open.connectionId)?.status === 'Retired'}
          courtOrdersLeftOut={list.data?.courtOrdersLeftOut !== false}
          onClose={() => {
            // The line it was opened from may have left the page: the focus has nowhere to go back to then.
            focusIfLost(() => listSection.current);
            go({ item: undefined });
          }}
        />
      )}
    </>
  );
}

const optionsOf = (labels: Record<string, string>) => Object.entries(labels).map(([id, label]) => ({ id, label }));

/** Why a record was held back, or how much of it left: "14 fields. A child's part of the record was left out". */
function whyOrWhat(l: LedgerLine): string {
  if (l.stateReport)
    return l.stateReport.sentOn
      ? `Sent on ${formatDate(l.stateReport.sentOn)}. ${l.stateReport.standing}`
      : l.stateReport.standing;
  const said = [...l.reasons.map((r) => r.label), ...l.changes];
  if (l.fields.length > 0) said.unshift(`${count(l.fields.length)} ${l.fields.length === 1 ? 'field' : 'fields'}`);
  if (l.sentBefore) said.push('Something about it was sent there before');
  return said.join('. ') || '—';
}

function PrintDialog({
  isOpen,
  choices,
  isNarrowed,
  onlyStateReports,
  tellsOfOrders,
  total,
  onClose,
}: {
  isOpen: boolean;
  choices: LedgerChoices;
  isNarrowed: boolean;
  onlyStateReports: boolean;
  /** The printing person reads the register of court orders, so the paper may give one as a reason. So it is said too while that is not known. */
  tellsOfOrders: boolean;
  total: number | undefined;
  onClose: () => void;
}) {
  const [recipient, setRecipient] = useState('');
  return (
    <FormDialog isOpen={isOpen} title="Print the list" onCancel={onClose}>
      <div className={shared.dialogForm}>
        <p className={shared.note}>
          {total === undefined ? 'All lines' : total === 1 ? '1 line' : `${count(total)} lines`}
          {isNarrowed ? ', as the list is narrowed now,' : ''} {total === 1 ? 'is' : 'are'} printed, not only this page,
          {onlyStateReports
            ? ' with what was recorded of each and never how many reports it holds.'
            : ' with the names of the fields that were sent and never what they said.'}{' '}
          The print log keeps that you printed it.
        </p>
        {tellsOfOrders && (
          <p className={shared.note}>
            <strong>It can name records that a court order seals, restricts or takes away.</strong> Give it only to
            someone who may know of them.
          </p>
        )}
        <TextField
          label="Copy for"
          description="Who the copy is for, such as an auditor. Printed on the paper and kept in the print log."
          value={recipient}
          onChange={setRecipient}
          maxLength={recipientMaxLength}
        />
        <DownloadPdfButton
          inline
          label="Print (PDF)"
          busyLabel="Preparing the list…"
          failure="Could not print the list"
          send={printLedger(choices, recipient.trim() || null)}
          fallbackName="interface-ledger.pdf"
        />
        <div className={shared.dialogActions}>
          <Button onPress={onClose}>Close</Button>
        </div>
      </div>
    </FormDialog>
  );
}

// The records of a connection that could not be sent, or wait (roadmap 1G.0 PR 14; GET .../deliveries/records): which they are, why, and
// "Send again" for one. Only for who both carries court orders out and reads the register of them, beside interface.read: that a named record waits or
// failed could tell anyone else of an order (the owner's ruling of 23 December 2026), so the server refuses them and the monitor offers them no link here.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { RotateCcw, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Tabs } from '../../components/Tabs';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { connectionQuery } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { deliveriesChanged, deliveriesQuery } from './deliveries';
import { UnderConnection } from './InterfaceParts';
import {
  deliveryRecordsQuery,
  recordAgainText,
  recordAgainTitle,
  sendRecordAgain,
  whyNotSentAgain,
  type DeliveryRecord,
  type DeliveryRecordsParams,
} from './ledger';
import { RecordLink } from './LedgerParts';
import type { DeliveryRecordsSearch } from './listSearch';
import { count } from './messages';
import { ReadProblem } from './ReadProblem';
import styles from './messages.module.css';

const pageSize = 50;

export function DeliveryRecordsScreen({
  connectionId,
  search,
}: {
  connectionId: string;
  search: DeliveryRecordsSearch;
}) {
  const user = useCurrentUser();
  const navigate = useNavigate({ from: '/admin/interfaces/connections/$connectionId/records' });
  const queryClient = useQueryClient();
  const { data: settings, error: settingsError } = useAgencySettings();
  const connection = useQuery(connectionQuery(connectionId));
  const stands = useQuery(deliveriesQuery(connectionId));
  const view = search.view ?? 'Failed';
  const params: DeliveryRecordsParams = {
    connection: connectionId,
    view,
    cause: view === 'Failed' ? search.cause : undefined,
    reason: view === 'Failed' ? search.reason : undefined,
    page: search.page ?? 1,
    size: search.size ?? pageSize,
  };
  const list = useQuery(deliveryRecordsQuery(params));
  const [asking, setAsking] = useState<DeliveryRecord>();
  const [sending, setSending] = useState<string>();
  const [ended, setEnded] = useState<{ sent: string } | { error: unknown }>();
  const outcome = useRef<HTMLDivElement>(null);
  const listSection = useRef<HTMLElement>(null);
  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  useEffect(() => {
    document.title = 'Records not sent — Authority Records';
  }, []);

  const go = (change: DeliveryRecordsSearch) => void navigate({ search: change, resetScroll: false });

  const send = async (record: DeliveryRecord) => {
    setAsking(undefined);
    if (sending) return;
    setSending(record.recordId);
    setEnded(undefined);
    try {
      await sendRecordAgain(connectionId, record.recordType, record.recordId);
      setEnded({ sent: record.recordNumber });
    } catch (error) {
      setEnded({ error });
    } finally {
      setSending(undefined);
      void deliveriesChanged(queryClient);
      focusAfterDialog(() => outcome.current);
    }
  };

  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (!connection.data) return <p role="status">Loading the connection…</p>;
  const sendAgain = stands.data?.connections.find((d) => d.connectionId === connectionId);
  const refusal = whyNotSentAgain(sendAgain, connection.data.status === 'Retired');
  const mayReplay = hasPermission(user, Permissions.interfaceReplay);
  const maySend = mayReplay && stands.data !== undefined;
  const isNarrowed = params.cause !== undefined || params.reason !== undefined;

  const columns: DataColumn<DeliveryRecord>[] = [
    {
      id: 'record',
      header: 'Record',
      cell: (r) => <RecordLink id={r.recordId} number={r.recordNumber} isVoided={r.recordVoided} />,
      isRowHeader: true,
      phone: 'title',
      wraps: true,
      width: 9,
    },
    { id: 'message', header: 'Message', cell: (r) => r.messageType, wraps: true, width: 9 },
    {
      id: 'since',
      header: view === 'Failed' ? 'Failed' : 'Waits since',
      cell: (r) => when(r.sinceUtc),
      wraps: true,
      width: 10,
    },
    {
      id: 'why',
      header: 'Why',
      cell: (r) => [r.causeLabel, r.reason].filter(Boolean).join('. ') || '—',
      wraps: true,
      width: 15,
    },
    { id: 'tries', header: 'Tries', cell: (r) => count(r.tries), align: 'end', width: 4 },
    ...(view === 'Waiting'
      ? [
          {
            id: 'next',
            header: 'Next try',
            cell: (r: DeliveryRecord) => (r.nextTryUtc ? when(r.nextTryUtc) : '—'),
            wraps: true,
            width: 10,
          },
        ]
      : []),
    ...(view === 'Failed' && maySend && refusal === null
      ? [
          {
            id: 'again',
            header: 'Send again',
            cell: (r: DeliveryRecord) => (
              <Button
                isPending={sending === r.recordId}
                isDisabled={sending !== undefined && sending !== r.recordId}
                aria-label={`Send again: ${r.recordNumber}`}
                onPress={() => setAsking(r)}
              >
                <RotateCcw aria-hidden="true" />
                Send again
              </Button>
            ),
            wraps: true,
            width: 9,
          },
        ]
      : []),
  ];

  return (
    <>
      <UnderConnection connection={connection.data} />
      <PageHeader
        eyebrow={connection.data.name}
        title="Records not sent"
        meta="Which records could not be sent and wait for a person, and which wait to go by themselves"
      />
      {settingsError && <ProblemMessage error={settingsError} action="Could not load your agency's settings" />}
      {mayReplay && stands.error && (
        <ProblemMessage error={stands.error} action="Could not see whether they can be sent again" />
      )}
      <div ref={outcome} tabIndex={-1} className={styles.notices}>
        {ended && 'error' in ended && (
          <ProblemMessage error={ended.error} action="Could not send it again" onDismiss={() => setEnded(undefined)} />
        )}
        {ended && 'sent' in ended && (
          <StatusMessage
            key={ended.sent}
            kind="success"
            title={recordAgainTitle(ended.sent, stands.data?.allHeldUpSinceUtc != null)}
            dismissible
            onDismiss={() => setEnded(undefined)}
          >
            <p>{recordAgainText(stands.data?.allHeldUpSinceUtc != null)}</p>
          </StatusMessage>
        )}
      </div>
      <section ref={listSection} tabIndex={-1} aria-label="Records not sent" className={styles.listSection}>
        <Tabs
          label="Records not sent"
          selectedKey={view}
          onSelect={(key) => go(key === 'Waiting' ? { view: 'Waiting', size: search.size } : { size: search.size })}
          tabs={[
            { key: 'Failed', label: 'Could not be sent' },
            { key: 'Waiting', label: 'Waiting' },
          ]}
        >
          {isNarrowed && (
            <div className={styles.narrowed}>
              <p>Only one cause{list.data?.items[0]?.reason ? `: ${list.data.items[0].reason}` : ''}</p>
              <Button
                variant="quiet"
                onPress={() => {
                  go({ size: search.size });
                  focusAfterDialog(() => listSection.current);
                }}
              >
                <X aria-hidden="true" />
                Show them all
              </Button>
            </div>
          )}
          <ReadProblem
            key={JSON.stringify(params)}
            query={list}
            action="Could not load the records"
            focusAfter={() => listSection.current}
          />
          {view === 'Failed' && maySend && refusal !== null && list.data && list.data.totalCount > 0 && (
            <p className={styles.note}>They cannot be sent again now. {refusal}</p>
          )}
          {!list.error && (
            <DataTable
              label={
                view === 'Failed'
                  ? 'Records that could not be sent, the longest first'
                  : 'Records that wait, the longest first'
              }
              columns={columns}
              rows={list.data?.items ?? []}
              rowKey={(r) => `${r.recordId} ${r.messageType}`}
              isLoading={!list.data}
              empty={view === 'Failed' ? 'No record that you may see failed.' : 'No record that you may see waits.'}
            />
          )}
          {list.data && list.data.totalCount > 0 && (
            <Pager
              label="Record pages"
              page={list.data.pageNumber}
              pageSize={list.data.pageSize}
              totalCount={list.data.totalCount}
              onPageChange={(page) => go({ ...search, page })}
              onPageSizeChange={(size) => go({ ...search, size, page: undefined })}
            />
          )}
        </Tabs>
      </section>
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking ? `Send ${asking.recordNumber} to ${connection.data.name} again?` : ''}
        confirmLabel="Send again"
        cancelLabel="Not now"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void send(asking)}
      >
        <p>
          It goes as it is now. What the other system still refuses fails again, and what may not leave is held back.
        </p>
      </ConfirmDialog>
    </>
  );
}

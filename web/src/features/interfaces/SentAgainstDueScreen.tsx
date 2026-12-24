// What a connection was sent against what is due (roadmap 1G.0 PR 15b, D21; GET …/sent-against-due): its live rule run over some days and
// compared with what the other system has. It finds what no change tells of: a mark or a name changed on the person's record alone, a
// corrected list, an order that was lifted, what a restored backup forgot. The most pressing comes first, each with what to do about it.
// Only for who carries court orders out and reads the register of them, beside interface.audit: a record that differs is one an order may hold
// (the owner's ruling of 23 December 2026), so the server refuses everyone else, and the monitor offers them no way here.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { RotateCcw } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { todayIn } from '../admin/dates';
import {
  canHelp,
  daysText,
  differenceText,
  fieldsText,
  headline,
  isSendable,
  restText,
  standingText,
} from './againstDue';
import { connectionQuery, type Connection } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { DaysForm } from './DaysForm';
import { deliveriesChanged, deliveriesQuery } from './deliveries';
import { UnderConnection } from './InterfaceParts';
import {
  recordAgainText,
  recordAgainTitle,
  sendAgainMostDays,
  sendRecordAgain,
  sentAgainstDueQuery,
  whyNotSentAgain,
  type DifferenceKind,
  type SentAgainstDue,
  type SentDifference,
} from './ledger';
import { RecordLink } from './LedgerParts';
import type { SentAgainstDueSearch } from './listSearch';
import { count } from './messages';
import { ReadProblem } from './ReadProblem';
import { addDays } from './traffic';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

const title = 'Check what was sent';

/** As long as what was sent is kept: within these days the page can say which fields differ. */
const daysAtFirst = 30;

export function SentAgainstDueScreen({ connectionId, search }: { connectionId: string; search: SentAgainstDueSearch }) {
  const connection = useQuery(connectionQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();
  const name = connection.data?.name;
  useEffect(() => {
    if (name) document.title = `${title}, ${name} — Authority Records`;
  }, [name]);
  if (connection.data && settings) {
    const to = search.to ?? (search.from ? addDays(search.from, daysAtFirst - 1) : todayIn(settings.timeZoneId));
    return (
      <Page
        connection={connection.data}
        from={search.from ?? addDays(to, 1 - daysAtFirst)}
        to={to}
        when={(utc) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}
      />
    );
  }
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading the connection…</p>;
}

function Page({
  connection,
  from,
  to,
  when,
}: {
  connection: Connection;
  from: string;
  to: string;
  when: (utc: string) => string;
}) {
  const navigate = useNavigate({ from: '/admin/interfaces/connections/$connectionId/check' });
  const query = useQuery(sentAgainstDueQuery(connection.id, from, to));
  const results = useRef<HTMLElement>(null);
  return (
    <>
      <UnderConnection connection={connection} />
      <PageHeader
        eyebrow={connection.name}
        title={title}
        meta={`What ${connection.name} was sent, against what the rule would send now`}
        actions={
          <Link className={shared.secondaryLink} to="/admin/interfaces/ledger" search={{ connection: connection.id }}>
            What was sent
          </Link>
        }
      />
      <DaysForm
        key={`${from} ${to}`}
        from={from}
        to={to}
        most={sendAgainMostDays}
        submitLabel="Check these days"
        isPending={query.isFetching}
        onShow={(a, b) =>
          a === from && b === to
            ? void query.refetch()
            : void navigate({ search: { from: a, to: b }, resetScroll: false })
        }
      />
      <section ref={results} tabIndex={-1} aria-label={daysText(from, to)} className={styles.answer}>
        <ReadProblem
          key={`${from} ${to}`}
          query={query}
          action="Could not compare what was sent"
          focusAfter={() => results.current}
        />
        {!query.data && !query.error && <p role="status">Comparing the arrests of these days…</p>}
        {query.data && !query.error && (
          <Answer key={query.dataUpdatedAt} connection={connection} answer={query.data} when={when} />
        )}
      </section>
    </>
  );
}

function Answer({
  connection,
  answer: r,
  when,
}: {
  connection: Connection;
  answer: SentAgainstDue;
  when: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const stands = useQuery(deliveriesQuery(connection.id));
  const [asking, setAsking] = useState<SentDifference>();
  const [sending, setSending] = useState<string>();
  // The comparison is not made again by itself: each is recorded. What was sent from it is marked on it instead.
  const [asked, setAsked] = useState<ReadonlySet<string>>(new Set());
  const [ended, setEnded] = useState<{ sent: string } | { error: unknown }>();
  const outcome = useRef<HTMLDivElement>(null);
  const allHeldUp = stands.data?.allHeldUpSinceUtc != null;
  const refusal = stands.data
    ? whyNotSentAgain(
        stands.data.connections.find((d) => d.connectionId === connection.id),
        connection.status === 'Retired',
      )
    : undefined;
  const mayReplay = hasPermission(user, Permissions.interfaceReplay);
  const maySend = mayReplay && refusal === null;

  const send = async (record: SentDifference) => {
    setAsking(undefined);
    if (sending) return;
    setSending(record.recordId);
    setEnded(undefined);
    try {
      await sendRecordAgain(connection.id, record.recordType, record.recordId);
      setAsked((before) => new Set(before).add(record.recordId));
      setEnded({ sent: record.recordNumber });
    } catch (error) {
      setEnded({ error });
    } finally {
      setSending(undefined);
      void deliveriesChanged(queryClient);
      focusAfterDialog(() => outcome.current);
    }
  };

  const head = headline(r, connection.name);
  const sendCell = (d: SentDifference) =>
    asked.has(d.recordId) ? (
      'Asked for'
    ) : canHelp(d) ? (
      <Button
        isPending={sending === d.recordId}
        isDisabled={sending !== undefined && sending !== d.recordId}
        aria-label={`Send again: ${d.recordNumber}`}
        onPress={() => setAsking(d)}
      >
        <RotateCcw aria-hidden="true" />
        Send again
      </Button>
    ) : (
      '—'
    );
  return (
    <>
      <StatusMessage kind={head.kind} title={head.title}>
        {r.ruleNumber === null ? (
          <p>
            <Link to="/admin/interfaces/connections/$connectionId/rules" params={{ connectionId: connection.id }}>
              See what is sent
            </Link>
          </p>
        ) : (
          r.compared > 0 && <p>{restText(r)}</p>
        )}
      </StatusMessage>
      {ended && (
        <div ref={outcome} tabIndex={-1} className={styles.notices}>
          {'error' in ended ? (
            <ProblemMessage
              error={ended.error}
              action="Could not send it again"
              onDismiss={() => setEnded(undefined)}
            />
          ) : (
            <StatusMessage
              key={ended.sent}
              kind="success"
              title={recordAgainTitle(ended.sent, allHeldUp)}
              dismissible
              onDismiss={() => setEnded(undefined)}
            >
              <p>{recordAgainText(allHeldUp)}</p>
            </StatusMessage>
          )}
        </div>
      )}
      {r.differences.map((d) => (
        <Group
          key={d.difference}
          kind={d.difference}
          records={d.records}
          listed={r.records.filter((x) => x.difference === d.difference)}
          other={connection.name}
          when={when}
          mayReplay={mayReplay}
          note={
            // Turning a rule on makes nothing due, so what was there before it is most of what never went in its first weeks.
            d.difference === 'NeverSent' && r.ruleLiveSinceUtc && r.ruleLiveSinceUtc.slice(0, 10) >= r.from
              ? `One from before the rule went live, ${when(r.ruleLiveSinceUtc)}, goes by itself only once it changes.`
              : undefined
          }
          sendCell={maySend && isSendable(d.difference) ? sendCell : undefined}
        />
      ))}
      {mayReplay && refusal && r.differences.some((d) => isSendable(d.difference)) && (
        <p className={styles.note}>Nothing can be sent again now. {refusal}</p>
      )}
      {r.notListed > 0 && (
        <p className={styles.note}>
          {count(r.notListed)} more {r.notListed === 1 ? 'is' : 'are'} counted and not listed: you may not open{' '}
          {r.notListed === 1 ? 'it' : 'them'}, or the list is full.
        </p>
      )}
      {r.changedMeanwhile > 0 && (
        <p className={styles.note}>
          {count(r.changedMeanwhile)} {r.changedMeanwhile === 1 ? 'was' : 'were'} being changed as this was made, and{' '}
          {r.changedMeanwhile === 1 ? 'is' : 'are'} in no other number. Check again in a moment.
        </p>
      )}
      {r.closedLeftOut && (
        <p className={styles.note}>
          Arrests whose court mark closes them to you are left out of all of this, whether or not there are any.
        </p>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking ? `Send ${asking.recordNumber} to ${connection.name} again?` : ''}
        confirmLabel="Send again"
        cancelLabel="Not now"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void send(asking)}
      >
        <p>
          {asking?.recordVoided
            ? 'It was voided, and that is what they are told.'
            : 'It goes as it is now, and what may not leave is held back.'}
        </p>
        {asking?.mayHaveIt && (
          <p>One message about it was never confirmed, so {connection.name} may have it already.</p>
        )}
      </ConfirmDialog>
    </>
  );
}

/** The records of one difference: what is wrong is the heading's, so a line says only which arrest, what about it, and what is under way. */
function Group({
  kind,
  records,
  listed,
  other,
  when,
  mayReplay,
  note,
  sendCell,
}: {
  kind: DifferenceKind;
  records: number;
  listed: readonly SentDifference[];
  other: string;
  when: (utc: string) => string;
  mayReplay: boolean;
  note: string | undefined;
  sendCell: ((d: SentDifference) => ReactNode) | undefined;
}) {
  const text = differenceText[kind];
  const columns: DataColumn<SentDifference>[] = [
    {
      id: 'arrest',
      header: 'Arrest',
      cell: (d) => <RecordLink id={d.recordId} number={d.recordNumber} isVoided={d.recordVoided} />,
      isRowHeader: true,
      phone: 'title',
      wraps: true,
      width: 9,
    },
    ...(kind === 'OutOfDate' || kind === 'NameRecordDiffers'
      ? [
          {
            id: 'fields',
            header: 'What differs',
            cell: (d: SentDifference) => fieldsText(d),
            wraps: true,
            width: 14,
          },
        ]
      : []),
    ...(kind === 'HeldBackNow'
      ? [
          {
            id: 'why',
            header: 'Why it may not leave',
            cell: (d: SentDifference) => d.reasons.map((x) => x.label).join('; ') || '—',
            wraps: true,
            width: 14,
          },
        ]
      : []),
    // Neither column stands there to say "Never" or "Nothing" of every line.
    ...(listed.some((d) => d.sentUtc !== null || d.mayHaveIt)
      ? [
          {
            id: 'sent',
            header: 'Arrived',
            cell: (d: SentDifference) =>
              [
                d.sentUtc ? when(d.sentUtc) : 'Never',
                d.mayHaveIt && (d.sentUtc ? 'a later message was not confirmed' : 'a message was not confirmed'),
              ]
                .filter(Boolean)
                .join('; '),
            wraps: true,
            width: 11.5,
          },
        ]
      : []),
    ...(listed.some((d) => d.standing !== 'NothingDue')
      ? [{ id: 'now', header: 'Under way', cell: standingText, wraps: true, width: 11 }]
      : []),
    ...(sendCell ? [{ id: 'again', header: 'Send again', cell: sendCell, wraps: true, width: 9 }] : []),
  ];
  const id = `differs-${kind}`;
  return (
    <section aria-labelledby={id} className={shared.section}>
      <h2 id={id}>
        {text.title(other)}: {count(records)}
      </h2>
      <p className={styles.note}>
        {text.next(other, mayReplay)} {note}
      </p>
      {listed.length > 0 && (
        <DataTable
          label={`${text.title(other)}, the latest first`}
          columns={columns}
          rows={[...listed]}
          rowKey={(d) => d.recordId}
        />
      )}
    </section>
  );
}

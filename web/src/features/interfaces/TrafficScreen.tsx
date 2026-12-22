// A connection's messages by day and type, or one day by the hour (roadmap 1G.0 PR 9; GET …/traffic), to compare with what
// the other system says it sent; and, for a connection that brings calls, the gaps in its call numbers (PR 5a). Days without
// a message are listed too: a day with none is what a person looks for. The gaps are checked only when asked for, because
// each check is recorded.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { formatDate, isCalendarDate, todayIn } from '../admin/dates';
import { connectionQuery, type Connection } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { UnderConnection } from './InterfaceParts';
import { callForService, daysBetween } from './labels';
import type { TrafficSearch } from './listSearch';
import { count, numberingBreaksQuery, trafficQuery } from './messages';
import { ReadProblem } from './ReadProblem';
import { addDays, everyDay, mostDays, type TrafficLine } from './traffic';
import shared from './interfaces.module.css';
import styles from './messages.module.css';

export function TrafficScreen({ connectionId, search }: { connectionId: string; search: TrafficSearch }) {
  const connection = useQuery(connectionQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();
  if (connection.data && settings) return <Traffic connection={connection.data} settings={settings} search={search} />;
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading the connection…</p>;
}

function Traffic({
  connection,
  settings,
  search,
}: {
  connection: Connection;
  settings: { timeZoneId: string; timeDisplayFormat: string };
  search: TrafficSearch;
}) {
  const user = useCurrentUser();
  const navigate = useNavigate({ from: '/admin/interfaces/connections/$connectionId/traffic' });
  const today = todayIn(settings.timeZoneId);
  // The last seven days, today among them, unless the address says which.
  const to = search.to ?? (search.from ? addDays(search.from, 6) : today);
  const from = search.from ?? addDays(to, -6);
  const byHour = search.hours === true && from === to;
  const query = useQuery(trafficQuery(connection.id, from, to, byHour));
  const results = useRef<HTMLElement>(null);

  useEffect(() => {
    document.title = `Messages by day, ${connection.name} — Authority Records`;
  }, [connection.name]);

  const go = (next: TrafficSearch) => void navigate({ search: next, resetScroll: false });
  const hourOf = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  const lines = query.data ? (byHour ? query.data.rows : everyDay(query.data.rows, from, to, today)) : [];
  /** Test messages are deleted after some days: such a day has no count, or one of what is left of it. */
  const isGone = (l: TrafficLine) => query.data !== undefined && query.data.testMode && l.day < query.data.listedFrom;
  const number = (id: string, header: string, value: (l: TrafficLine) => number): DataColumn<TrafficLine> => ({
    id,
    header,
    cell: (l) => (isGone(l) ? '–' : count(value(l))),
    align: 'end',
    width: 6,
  });
  const columns: DataColumn<TrafficLine>[] = [
    {
      id: 'when',
      header: byHour ? 'Hour from' : 'Day',
      cell: (l) =>
        l.hourStartUtc ? (
          hourOf(l.hourStartUtc)
        ) : l.received === 0 || (query.data && l.day < query.data.listedFrom) ? (
          formatDate(l.day)
        ) : (
          <Link
            className={styles.open}
            to="/admin/interfaces/messages"
            search={{ connection: connection.id, view: 'All', day: l.day }}
            aria-label={`See the messages of ${formatDate(l.day)}`}
          >
            {formatDate(l.day)}
          </Link>
        ),
      isRowHeader: true,
      phone: 'title',
      width: 11.5,
    },
    {
      id: 'type',
      header: 'Kind',
      cell: (l) =>
        isGone(l) || !l.messageType ? (
          <span className={styles.none}>{isGone(l) ? 'No longer kept' : 'None received'}</span>
        ) : (
          l.messageType
        ),
      width: 10,
    },
    number('received', 'Received', (l) => l.received),
    number('used', 'Used', (l) => l.used),
    number('nothing', 'Nothing new', (l) => l.nothingNew),
    number('held', 'Held', (l) => l.held),
    number('failed', 'Failed', (l) => l.failed),
    number('waiting', 'Waiting', (l) => l.waiting),
  ];
  const total = lines.reduce((sum, l) => sum + (isGone(l) ? 0 : l.received), 0);
  const bringsCalls = connection.connector?.messageTypes.some((t) => t.key === callForService) === true;

  return (
    <>
      <UnderConnection connection={connection} />
      <PageHeader
        eyebrow="Interfaces"
        title="Messages by day"
        meta={`What ${connection.name} sent, to compare with its own count`}
        actions={
          <Link className={shared.secondaryLink} to="/admin/interfaces/messages" search={{ connection: connection.id }}>
            See the messages
          </Link>
        }
      />
      <Days key={`days ${from} ${to}`} from={from} to={to} onShow={(a, b) => go({ from: a, to: b })} />

      <section ref={results} tabIndex={-1} aria-labelledby="traffic-days" className={styles.listSection}>
        <h2 id="traffic-days">{from === to ? formatDate(from) : `${formatDate(from)} to ${formatDate(to)}`}</h2>
        <ReadProblem
          key={`${from} ${to} ${byHour}`}
          query={query}
          action="Could not count the messages"
          focusAfter={() => results.current}
        />
        {!query.error && (
          <>
            <p role="status" className={styles.note}>
              {query.data
                ? `${count(total)} ${query.data.testMode ? 'test ' : ''}${total === 1 ? 'message' : 'messages'} received`
                : 'Counting the messages…'}
            </p>
            <DataTable
              label={byHour ? 'Messages by hour' : 'Messages by day'}
              columns={columns}
              rows={lines}
              rowKey={(l) => `${l.day} ${l.hourStartUtc ?? ''} ${l.messageType ?? ''}`}
              isLoading={!query.data}
              empty={byHour ? 'No message was received on this day.' : 'None of these days has come yet.'}
            />
          </>
        )}
        {from === to && (
          <div className={styles.actions}>
            <Button onPress={() => go({ from, to, ...(byHour ? {} : { hours: true }) })}>
              {byHour ? 'Show the whole day' : 'Show it by the hour'}
            </Button>
          </div>
        )}
        <p className={styles.note}>
          {query.data?.testMode
            ? 'Used: read and matched, ready to be used once the connection is on.'
            : 'Used: a call was added or brought up to date.'}{' '}
          Nothing new: a repeat, one older than what we hold, or one the code matching leaves out. Days begin at
          midnight on your agency’s clock.
        </p>
      </section>

      {bringsCalls && hasPermission(user, Permissions.interfaceReview) && (
        <CallNumbers key={`numbers ${from} ${to}`} connectionId={connection.id} from={from} to={to} />
      )}
    </>
  );
}

function Days({ from, to, onShow }: { from: string; to: string; onShow: (from: string, to: string) => void }) {
  const [first, setFirst] = useState(from);
  const [last, setLast] = useState(to);
  const [problem, setProblem] = useState<string>();
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const days = isCalendarDate(first) && isCalendarDate(last) ? daysBetween(first, last) + 1 : 0;
    if (days < 1) setProblem('Enter two days, the last on or after the first.');
    else if (days > mostDays) setProblem(`Choose at most ${mostDays} days.`);
    else {
      setProblem(undefined);
      onShow(first, last);
    }
  };
  return (
    <form aria-label="Days to show" className={styles.filters} onSubmit={submit} noValidate>
      <TextField label="From" type="date" value={first} onChange={setFirst} />
      <TextField label="To" type="date" value={last} onChange={setLast} error={problem} />
      <div className={styles.actions}>
        <Button type="submit">Show these days</Button>
      </div>
    </form>
  );
}

/** Gaps in the calls' numbers: a number missing between two received can be a call that never arrived. */
function CallNumbers({ connectionId, from, to }: { connectionId: string; from: string; to: string }) {
  const [asked, setAsked] = useState(false);
  return (
    <section aria-labelledby="gaps-title" className={shared.section}>
      <h2 id="gaps-title">Missing call numbers</h2>
      <p className={shared.note}>
        Looks for gaps in the numbers of the calls received on these days. A gap can be a call that never arrived, or a
        number dispatch did not use. Each check is recorded.
      </p>
      {asked ? (
        <Gaps connectionId={connectionId} from={from} to={to} />
      ) : (
        <div className={styles.actions}>
          <Button onPress={() => setAsked(true)}>Check the call numbers</Button>
        </div>
      )}
    </section>
  );
}

function Gaps({ connectionId, from, to }: { connectionId: string; from: string; to: string }) {
  const { data, error } = useQuery(numberingBreaksQuery(connectionId, from, to));
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (data || error) shown.current?.focus();
  }, [data, error]);
  if (!data && !error) return <p role="status">Checking the numbers…</p>;
  return (
    <div ref={shown} tabIndex={-1} className={styles.notices}>
      {error && <ProblemMessage error={error} action="Could not check the call numbers" />}
      {data?.breaks.length === 0 && <p>No number is missing.</p>}
      {data && data.breaks.length > 0 && (
        <ul className={styles.gaps}>
          {data.breaks.map((b) => (
            <li key={b.firstMissing}>
              {b.missing === 1
                ? `${b.firstMissing} is missing`
                : `${b.firstMissing} to ${b.lastMissing}: ${count(b.missing)} are missing`}
            </li>
          ))}
        </ul>
      )}
      {data?.more && <p className={styles.note}>There are more. Choose fewer days to see them.</p>}
    </div>
  );
}

// Admin, Interfaces (roadmap 1G.0 PR 6; GET /api/v1/interfaces/connections): the agency's connections to other systems,
// each with its status, which way data goes and with whom, its last message, today's count and what on it needs a person.
// The way in to the catalog, to the messages (PR 9) and to each connection's page. For holders of interface.read; adding one takes
// interface.configure. Retired connections are listed only when asked, a choice kept in the URL.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { activityQuery, connectionsQuery, connectorsQuery, type ConnectionSummary } from './api';
import { ConnectionStatusMark } from './InterfaceParts';
import { directionLabels, needsAPerson } from './labels';
import { callsLeftOut } from './messages';
import { SecondPersonNote } from './SecondPersonNote';
import styles from './interfaces.module.css';

export function InterfacesScreen({ includeRetired }: { includeRetired: boolean }) {
  const user = useCurrentUser();
  const canConfigure = hasPermission(user, Permissions.interfaceConfigure);
  const connections = useQuery(connectionsQuery(includeRetired));
  const connectors = useQuery(connectorsQuery);
  const activity = useQuery(activityQuery);
  const { data: settings, error: settingsError } = useAgencySettings();

  useEffect(() => {
    document.title = 'Interfaces — Authority Records';
  }, []);

  const trafficOf = (c: ConnectionSummary) => activity.data?.find((a) => a.connectionId === c.id);
  const connectorOf = (c: ConnectionSummary) => connectors.data?.find((k) => k.key === c.connectorKey);

  // Until the counts are read (or when they cannot be), a cell says so with a dash, never a zero.
  const columns: DataColumn<ConnectionSummary>[] = [
    { id: 'name', header: 'Connection', cell: (c) => c.name, isRowHeader: true, phone: 'title', width: 14 },
    {
      id: 'status',
      header: 'Status',
      cell: (c) => <ConnectionStatusMark status={c.status} />,
      phone: 'badge',
      width: 8,
    },
    {
      id: 'with',
      header: 'With',
      cell: (c) => {
        const direction = connectorOf(c)?.direction;
        return direction ? `${c.connectorName} (${directionLabels[direction].toLowerCase()})` : c.connectorName;
      },
      wraps: true,
      width: 12,
    },
    {
      id: 'last',
      header: 'Last message',
      cell: (c) => {
        const traffic = trafficOf(c);
        if (!traffic || !settings) return '—';
        return traffic.lastMessageUtc
          ? formatInstant(utcInstant(traffic.lastMessageUtc), settings.timeZoneId, settings.timeDisplayFormat)
          : `None in ${traffic.days} days`;
      },
      width: 11.5,
    },
    {
      id: 'today',
      header: 'Today',
      cell: (c) => {
        const traffic = trafficOf(c);
        if (!traffic) return '—';
        return traffic.testMode && traffic.today > 0
          ? `${traffic.today.toLocaleString('en-US')} test`
          : traffic.today.toLocaleString('en-US');
      },
      align: 'end',
      width: 5,
    },
    {
      id: 'needs',
      header: 'Needs a person',
      cell: (c) => {
        const needs = needsAPerson(trafficOf(c), c.agreementReviewIsDue, c.status);
        if (needs.length === 0) return activity.data ? 'Nothing' : '—';
        return (
          <ul className={styles.needs}>
            {needs.map((n) => (
              <li key={n}>{n}</li>
            ))}
          </ul>
        );
      },
      wraps: true,
      width: 9,
    },
  ];

  const rows = connections.data;
  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Interfaces"
        meta="Your agency’s connections to other systems, and how each one is doing"
        actions={
          <>
            <Link className={styles.secondaryLink} to="/admin/interfaces/messages" search={{}}>
              Messages
            </Link>
            {hasPermission(user, Permissions.interfaceAudit) && (
              <Link className={styles.secondaryLink} to="/admin/interfaces/ledger" search={{}}>
                What was sent
              </Link>
            )}
            <Link className={canConfigure ? styles.primaryLink : styles.secondaryLink} to="/admin/interfaces/catalog">
              {canConfigure && <Plus aria-hidden="true" />}
              {canConfigure ? 'Add a connection' : 'See the connectors'}
            </Link>
          </>
        }
      />
      {settingsError && <ProblemMessage error={settingsError} action="Could not load your agency's settings" />}
      {activity.error && <ProblemMessage error={activity.error} action="Could not count the messages" />}
      {connections.error && <ProblemMessage error={connections.error} action="Could not load the connections" />}
      {!connections.error && (
        <DataTable
          label="Connections"
          columns={columns}
          rows={rows ?? []}
          rowKey={(c) => c.id}
          rowHref={(c) => `/app/admin/interfaces/connections/${c.id}`}
          isLoading={!rows}
          empty={
            includeRetired
              ? 'Your agency has made no connection yet.'
              : canConfigure
                ? 'No connection is set up. Add one to bring in calls from dispatch, or to try out setting one up.'
                : 'No connection is set up.'
          }
        />
      )}
      <p className={`${styles.note} ${styles.below}`}>
        The counts are read when the page opens. A problem on a connection that is on also shows in the menu and, to who
        can process messages again, above every page. Nobody is paged: someone has to be signed in to see it.
        {activity.data?.some((a) => a.recordCallsLeftOut) && ` ${callsLeftOut}`}
      </p>
      <SecondPersonNote
        when={(utc) =>
          settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…'
        }
      />
      <Link className="standaloneLink" to="/admin/interfaces" search={includeRetired ? {} : { retired: true }}>
        {includeRetired ? 'Hide retired connections' : 'Show retired connections'}
      </Link>
    </>
  );
}

// The connector catalog (roadmap 1G.0 PR 6; GET /api/v1/interfaces/connectors): every connector in this release, grouped by
// the job the agency needs done, each with what it exchanges, which way, and the agency's connections to it. The kinds of
// system with no connector yet are shown as planned, with no vendor's name (spec, "Screens"). "Set up" asks for a name and
// makes the connection, in set-up: nothing connects yet.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import {
  connectionChanged,
  connectionsQuery,
  connectorsQuery,
  createConnection,
  type ConnectionSummary,
  type Connector,
} from './api';
import { ConnectionNameDialog } from './ConnectionNameDialog';
import { ConnectionStatusMark, DirectionLine } from './InterfaceParts';
import { cameras, exchanges, kindOrder, systemKinds } from './labels';
import styles from './interfaces.module.css';
import { Dd } from '../../components/Value';

export function CatalogScreen() {
  const canConfigure = hasPermission(useCurrentUser(), Permissions.interfaceConfigure);
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const connectors = useQuery(connectorsQuery);
  const connections = useQuery(connectionsQuery(false));
  const [settingUp, setSettingUp] = useState<Connector>();

  useEffect(() => {
    document.title = 'Connector catalog — Authority Records';
  }, []);

  const all = connectors.data ?? [];
  const available = kindOrder.filter((k) => all.some((c) => c.systemKind === k));
  const planned = [
    ...kindOrder.filter((k) => k !== 'TestBench' && !available.includes(k)).map((k) => systemKinds[k]),
    cameras,
  ];

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <Link to="/admin/interfaces" search={{}}>
          Interfaces
        </Link>
      </nav>
      <PageHeader
        eyebrow="Administration"
        title="Connector catalog"
        meta="Ready-made connections to other systems, by the job they do"
      />
      {connections.error && (
        <ProblemMessage error={connections.error} action="Could not load your agency's connections" />
      )}
      {connectors.error ? (
        <ProblemMessage error={connectors.error} action="Could not load the catalog" />
      ) : !connectors.data ? (
        <p role="status">Loading the catalog…</p>
      ) : (
        <>
          {available.map((kind) => (
            <section key={kind} aria-labelledby={`kind-${kind}`} className={styles.group}>
              <div className={styles.groupHead}>
                <h2 id={`kind-${kind}`}>{systemKinds[kind].title}</h2>
                <p>{systemKinds[kind].about}</p>
              </div>
              <ul className={styles.cards}>
                {all
                  .filter((c) => c.systemKind === kind)
                  .map((c) => (
                    <li key={c.key} className={styles.card}>
                      <h3>{c.name}</h3>
                      <p>{c.description}</p>
                      <dl className={styles.facts}>
                        <dt>Exchanges</dt>
                        <Dd>{exchanges(c)}</Dd>
                        <dt>Direction</dt>
                        <Dd>
                          <DirectionLine direction={c.direction} otherSystem="the other system" />
                        </Dd>
                        <dt>Your connections</dt>
                        <Dd>
                          <Yours connections={connections.data} connectorKey={c.key} />
                        </Dd>
                      </dl>
                      {!c.canGoLive && (
                        <p className={styles.note}>
                          This server allows no real traffic yet, so a connection to it stays in test.
                        </p>
                      )}
                      {canConfigure && (
                        <div className={styles.actions}>
                          <Button onPress={() => setSettingUp(c)}>
                            Set up <span className="sr-only">{c.name}</span>
                          </Button>
                        </div>
                      )}
                    </li>
                  ))}
              </ul>
            </section>
          ))}
          <section aria-labelledby="kind-planned" className={styles.group}>
            <div className={styles.groupHead}>
              <h2 id="kind-planned">Planned</h2>
              <p>Not in this release. No date is promised.</p>
            </div>
            <ul className={styles.cards}>
              {planned.map((p) => (
                <li key={p.title} className={`${styles.card} ${styles.planned}`}>
                  <h3>{p.title}</h3>
                  <p>{p.about}</p>
                </li>
              ))}
            </ul>
          </section>
        </>
      )}
      {settingUp && (
        <ConnectionNameDialog
          title={`Set up ${settingUp.name}`}
          initialName={settingUp.name}
          submitLabel="Set up"
          action="Could not set up the connection"
          onCancel={() => setSettingUp(undefined)}
          onSubmit={async (name) => {
            const made = await createConnection(settingUp.key, name);
            await connectionChanged(queryClient, made);
            setSettingUp(undefined);
            await navigate({ to: '/admin/interfaces/connections/$connectionId', params: { connectionId: made.id } });
          }}
        >
          <p className={styles.note}>Nothing connects yet. A new connection starts in test mode.</p>
        </ConnectionNameDialog>
      )}
    </>
  );
}

/** The agency's own connections to one connector; a dash until they are read, never "not set up". */
function Yours({ connections, connectorKey }: { connections: ConnectionSummary[] | undefined; connectorKey: string }) {
  if (!connections) return <>—</>;
  const mine = connections.filter((c) => c.connectorKey === connectorKey);
  if (mine.length === 0) return <>Not set up</>;
  return (
    <ul className={styles.mine}>
      {mine.map((c) => (
        <li key={c.id}>
          <Link
            className="standaloneLink"
            to="/admin/interfaces/connections/$connectionId"
            params={{ connectionId: c.id }}
          >
            {c.name}
          </Link>
          <ConnectionStatusMark status={c.status} />
        </li>
      ))}
    </ul>
  );
}

// A version of the mapping tried on the messages that came (roadmap 1G.0 PR 15b, D32): the last ones still kept, each run through it and
// through the live version, with today's answers to codes. How many come out another way, in which fields, and what would be held; and
// some of the messages, field by field. Nothing is stored or changed by it. It is for who may open such messages, the counts too: whoever
// writes a draft chooses what it asks of a value (`recentRefusal` says why not). Each run is recorded: it runs when the page opens and when asked.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { RefreshCw } from 'lucide-react';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import type { Connection } from './api';
import { ConnectionPage, TypeChoice, type PageParts } from './ConnectionPage';
import { UnderConnection, VersionMark } from './InterfaceParts';
import { onRecentQuery, type Mapping, type OnRecent, type RecentMessage } from './mappingApi';
import { count } from './messages';
import { PutLiveButton, SecondPerson } from './PutLive';
import { comesOut, recentHeadline, recentTotals } from './recent';
import { useMapping, type MatchSearch } from './useMapping';
import styles from './matching.module.css';
import { Dd } from '../../components/Value';

const title = 'Try it on recent messages';

export function RecentMessagesScreen({ connectionId, search }: { connectionId: string; search: MatchSearch }) {
  return (
    <ConnectionPage connectionId={connectionId} title={title}>
      {(parts) => <RecentMessages {...parts} search={search} />}
    </ConnectionPage>
  );
}

function RecentMessages({ connection, when, search }: PageParts & { search: MatchSearch }) {
  const { types, type, version, mapping, isLoading, error } = useMapping(connection, search);
  const navigate = useNavigate();
  const [live, setLive] = useState<string>();
  const [refused, setRefused] = useState<unknown>();
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (live || refused) focusAfterDialog(() => outcomeRef.current);
  }, [live, refused]);

  return (
    <UnderConnection connection={connection}>
      <PageHeader
        eyebrow={connection.name}
        title={title}
        meta={
          type && (
            <span className={styles.strip}>
              {version && <VersionMark status={version.status} />}
              <span>
                {type.name}
                {version && `, version ${version.number}`}
              </span>
            </span>
          )
        }
        actions={version && <FieldsLink connection={connection} mappingId={version.id} text="Back to the fields" />}
      />
      {(live || refused !== undefined) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {live && <StatusMessage kind="success" title={live} />}
          {refused !== undefined && (
            <ProblemMessage error={refused} action="Could not put it live" onDismiss={() => setRefused(undefined)} />
          )}
        </div>
      )}
      <TypeChoice
        types={types}
        type={type}
        onChoose={(id) =>
          void navigate({
            to: '/admin/interfaces/connections/$connectionId/recent',
            params: { connectionId: connection.id },
            search: { type: id },
          })
        }
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load the matches" />
      ) : isLoading || (version && !mapping) ? (
        <p role="status">Loading the matches…</p>
      ) : !mapping ? (
        <StatusMessage kind="info" title="Nothing is matched yet">
          <p>Match their fields to ours first. This page shows what comes of it.</p>
          <FieldsLink connection={connection} text="Match fields" />
        </StatusMessage>
      ) : mapping.recentRefusal !== null ? (
        <StatusMessage kind="info" title="You may not try it on messages that came">
          <p>{mapping.recentRefusal}</p>
          <p>
            <Link
              to="/admin/interfaces/connections/$connectionId/sample"
              params={{ connectionId: connection.id }}
              search={{ mapping: mapping.version.id }}
            >
              Test it with a sample of your own
            </Link>
          </p>
        </StatusMessage>
      ) : (
        <Result
          key={mapping.version.id}
          connection={connection}
          mapping={mapping}
          when={when}
          onStart={() => {
            setLive(undefined);
            setRefused(undefined);
          }}
          onLive={(m) => setLive(`Version ${m.version.number} is live. The next message is read with it.`)}
          onRefused={setRefused}
        />
      )}
    </UnderConnection>
  );
}

function FieldsLink({ connection, mappingId, text }: { connection: Connection; mappingId?: string; text: string }) {
  return (
    <Link
      className={styles.secondaryLink}
      to="/admin/interfaces/connections/$connectionId/fields"
      params={{ connectionId: connection.id }}
      search={{ mapping: mappingId }}
    >
      {text}
    </Link>
  );
}

function Result({
  connection,
  mapping,
  when,
  onStart,
  onLive,
  onRefused,
}: {
  connection: Connection;
  mapping: Mapping;
  when: (utc: string) => string;
  onStart: () => void;
  onLive: (live: Mapping) => void;
  onRefused: (error: unknown) => void;
}) {
  const user = useCurrentUser();
  // Run once as the page opens. A version that changed since, as by being put live here, is run again only when asked for.
  const [askedFor, setAskedFor] = useState(mapping.version.revision);
  const isAskedFor = askedFor === mapping.version.revision;
  const run = useQuery(onRecentQuery(connection.id, mapping.version, isAskedFor));
  const again = (
    <Button
      isPending={run.isFetching}
      onPress={() => (isAskedFor ? void run.refetch() : setAskedFor(mapping.version.revision))}
    >
      <RefreshCw aria-hidden="true" />
      Run it again
    </Button>
  );
  if (run.error)
    return (
      <ProblemMessage
        error={run.error}
        action="Could not try it"
        actions={isProblem(run.error, ProblemCodes.forbidden) ? undefined : again}
      />
    );
  if (!run.data && !isAskedFor)
    return (
      <>
        <p>The version has changed since it was tried.</p>
        <div className={styles.actions}>{again}</div>
      </>
    );
  if (!run.data) return <p role="status">Running the recent messages through version {mapping.version.number}…</p>;
  const r = run.data;
  const head = recentHeadline(r);
  const canPutLive =
    mapping.version.status === 'Draft' &&
    mapping.beforeLive.length === 0 &&
    connection.status !== 'Retired' &&
    hasPermission(user, Permissions.interfaceActivate);

  return (
    <>
      <StatusMessage kind={head.kind} title={head.title}>
        <p>
          {r.oldestUtc
            ? `Messages since ${when(r.oldestUtc)}, repeats left out, with today’s answers to codes. Nothing was stored, and no record changed.`
            : r.leftOut === 0 && 'None that this connection received is still kept. The test with a sample needs none.'}
          {r.leftOut > 0 &&
            ` ${count(r.leftOut)} more ${r.leftOut === 1 ? 'was' : 'were'} left out: you may not see what ${r.leftOut === 1 ? 'it is' : 'they are'} about.`}
        </p>
      </StatusMessage>
      <div className={styles.actions}>
        {again}
        {canPutLive && (
          <PutLiveButton
            connection={connection}
            mapping={mapping}
            isDisabled={run.isFetching}
            variant={head.kind === 'warning' ? 'secondary' : 'primary'}
            warning={head.kind === 'warning' ? `${head.title}.` : undefined}
            onStart={onStart}
            onDone={onLive}
            onRefused={onRefused}
          />
        )}
      </div>
      {canPutLive && <SecondPerson mapping={mapping} />}
      {mapping.version.status === 'Draft' && mapping.beforeLive.length > 0 && (
        <p className={styles.note}>Before it can go live: {mapping.beforeLive.join('; ')}.</p>
      )}
      {r.messages > 0 && <Totals connection={connection} mapping={mapping} run={r} />}
      {r.messages > 0 && <Examples connection={connection} run={r} when={when} />}
    </>
  );
}

/** What comes out another way and what is held, by how many messages. What there is none of is not said. */
function Totals({ connection, mapping, run: r }: { connection: Connection; mapping: Mapping; run: OnRecent }) {
  const totals = recentTotals(r);
  return (
    <section aria-labelledby="totals-title" className={styles.section}>
      <h2 id="totals-title">
        {r.comparedWith === null ? 'What comes of them' : `Beside version ${r.comparedWith}, live now`}
      </h2>
      <dl className={styles.facts}>
        {totals.map(([label, n]) => (
          <div key={label}>
            <dt>{label}</dt>
            <Dd>
              <strong>{count(n)}</strong>
            </Dd>
          </div>
        ))}
      </dl>
      {r.fields.length > 0 && (
        <p className={styles.plain}>
          Fields that come out another way: {r.fields.map((f) => `${f.name} (${count(f.messages)})`).join(', ')}.
        </p>
      )}
      {r.heldFor.length > 0 && (
        <>
          <h3>Why version {r.number} would hold them</h3>
          <ul className={styles.list}>
            {r.heldFor.map((h) => (
              <li key={`${h.cause} ${h.reason}`}>
                {h.reason} ({count(h.messages)})
              </li>
            ))}
          </ul>
          {r.heldFor.some((h) => h.cause === 'UnmatchedCode') && (
            <div className={styles.actions}>
              <Link
                className={styles.secondaryLink}
                to="/admin/interfaces/connections/$connectionId/codes"
                params={{ connectionId: connection.id }}
                search={{ mapping: mapping.version.id }}
              >
                Match codes
              </Link>
            </div>
          )}
        </>
      )}
    </section>
  );
}

function Examples({
  connection,
  run: r,
  when,
}: {
  connection: Connection;
  run: OnRecent;
  when: (utc: string) => string;
}) {
  if (r.examples.length === 0) return null;
  return (
    <section aria-labelledby="examples-title" className={styles.section}>
      <h2 id="examples-title">Messages to look at, the latest first</h2>
      <ol className={styles.items}>
        {r.examples.map((m, i) => (
          <li key={m.messageId}>
            <details open={i === 0} className={styles.item}>
              <summary>
                {when(m.receivedUtc)}, {comesOut(m)}
              </summary>
              <Example connection={connection} message={m} run={r} />
            </details>
          </li>
        ))}
      </ol>
    </section>
  );
}

function Example({
  connection,
  message: m,
  run: r,
}: {
  connection: Connection;
  message: RecentMessage;
  run: OnRecent;
}) {
  const hasItems = m.changes.some((c) => c.item > 1);
  return (
    <div className={styles.itemBody}>
      {m.reason && (
        <p className={styles.plain}>
          Version {r.number} would hold it: {m.reason}
        </p>
      )}
      {m.changes.length > 0 && (
        <table className={styles.changes} aria-label="What comes out another way">
          <thead>
            <tr>
              <th scope="col">Field</th>
              <th scope="col">Version {r.comparedWith}, live now</th>
              <th scope="col">Version {r.number}</th>
            </tr>
          </thead>
          <tbody>
            {m.changes.map((c) => (
              <tr key={`${c.item} ${c.field}`}>
                <th scope="row">
                  {c.name}
                  {hasItems && `, item ${c.item}`}
                </th>
                <td>{c.live ?? 'Empty'}</td>
                <td>{c.now ?? 'Empty'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <p>
        <Link
          className="standaloneLink"
          to="/admin/interfaces/messages"
          search={{ connection: connection.id, view: 'All', item: m.messageId }}
        >
          Open the message
        </Link>
      </p>
    </div>
  );
}

// The sample test (roadmap 1G.0 PR 7; the engine's preview, PR 4): a version of the mapping run on the stored sample, showing
// what each item becomes, what would hold it and which codes nobody has answered. Nothing is stored or changed by it. It is
// content, so it takes interface.content beside interface.configure, and each run is recorded: it runs when the page opens
// and when asked, never because the window came back.
import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { RefreshCw } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { Connection } from './api';
import { ConnectionPage, TypeChoice, type PageParts } from './ConnectionPage';
import { UnderConnection, VersionMark } from './InterfaceParts';
import {
  previewQuery,
  type Mapping,
  type OurField,
  type Preview,
  type PreviewItem,
  type PreviewValue,
} from './mappingApi';
import { PutLiveButton, SecondPerson } from './PutLive';
import { useMapping, type MatchSearch } from './useMapping';
import styles from './matching.module.css';
import { Dd } from '../../components/Value';

export function SampleTestScreen({ connectionId, search }: { connectionId: string; search: MatchSearch }) {
  return (
    <ConnectionPage connectionId={connectionId} title="Test with the sample">
      {(parts) => <SampleTest {...parts} search={search} />}
    </ConnectionPage>
  );
}

function SampleTest({ connection, search }: PageParts & { search: MatchSearch }) {
  const user = useCurrentUser();
  const canOpen =
    hasPermission(user, Permissions.interfaceConfigure) && hasPermission(user, Permissions.interfaceContent);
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
        title="Test with the sample"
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
        actions={
          version && (
            <FieldsLink connection={connection} mappingId={version.id}>
              Back to the fields
            </FieldsLink>
          )
        }
      />
      {(live || refused !== undefined) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {live && (
            <StatusMessage kind="success" title={live}>
              <p>The sample was deleted with it.</p>
            </StatusMessage>
          )}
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
            to: '/admin/interfaces/connections/$connectionId/sample',
            params: { connectionId: connection.id },
            search: { type: id },
          })
        }
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load the matches" />
      ) : isLoading || (version && !mapping) ? (
        <p role="status">Loading the matches…</p>
      ) : !canOpen ? (
        <StatusMessage kind="info" title="You may not open the sample">
          <p>A test shows what the sample holds, so it takes the permission to open what a message carries.</p>
        </StatusMessage>
      ) : !mapping ? (
        <StatusMessage kind="info" title="Nothing is matched yet">
          <p>Match their fields to ours first. The test shows what comes of it.</p>
          <FieldsLink connection={connection}>Match fields</FieldsLink>
        </StatusMessage>
      ) : !mapping.sample ? (
        !live && (
          <StatusMessage kind="info" title="No sample is stored">
            <p>Upload one on the fields page: a few items the other system exported.</p>
            <FieldsLink connection={connection} mappingId={mapping.version.id}>
              Upload a sample
            </FieldsLink>
          </StatusMessage>
        )
      ) : (
        <Result
          connection={connection}
          mapping={mapping}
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

function FieldsLink({
  connection,
  mappingId,
  children,
}: {
  connection: Connection;
  mappingId?: string;
  children: string;
}) {
  return (
    <Link
      className={styles.secondaryLink}
      to="/admin/interfaces/connections/$connectionId/fields"
      params={{ connectionId: connection.id }}
      search={{ mapping: mappingId }}
    >
      {children}
    </Link>
  );
}

const items = (n: number) => `${n.toLocaleString('en-US')} ${n === 1 ? 'item' : 'items'}`;

/** What the test found, in one line: a code or a value to put right comes before anything that went well. */
export function headline(p: Preview): { kind: 'success' | 'warning'; title: string } {
  if (p.itemCount === 0) return { kind: 'warning', title: 'The sample holds no item' };
  if (p.itemsWithProblems > 0)
    return {
      kind: 'warning',
      title: `${items(p.itemsWithProblems)} of ${p.itemCount.toLocaleString('en-US')} would be held for a person`,
    };
  if (p.itemsSkipped === p.itemCount) return { kind: 'warning', title: 'Every item would be skipped' };
  const taken = p.itemCount - p.itemsSkipped;
  return {
    kind: 'success',
    title: `${taken === 1 ? 'The item is' : `All ${items(taken)} are`} read in full${p.itemsSkipped ? `, and ${items(p.itemsSkipped)} skipped` : ''}`,
  };
}

function Result({
  connection,
  mapping,
  onStart,
  onLive,
  onRefused,
}: {
  connection: Connection;
  mapping: Mapping;
  onStart: () => void;
  onLive: (live: Mapping) => void;
  onRefused: (error: unknown) => void;
}) {
  const user = useCurrentUser();
  const preview = useQuery(previewQuery(connection.id, mapping));
  const canActivate = hasPermission(user, Permissions.interfaceActivate) && connection.status !== 'Retired';
  const again = (
    <Button isPending={preview.isFetching} onPress={() => void preview.refetch()}>
      <RefreshCw aria-hidden="true" />
      Run it again
    </Button>
  );
  if (preview.error)
    return (
      <ProblemMessage
        error={preview.error}
        action="Could not run the test"
        actions={isProblem(preview.error, ProblemCodes.forbidden) ? undefined : again}
      />
    );
  if (!preview.data) return <p role="status">Running the sample through version {mapping.version.number}…</p>;
  const p = preview.data;
  const head = headline(p);
  const canPutLive = mapping.version.status === 'Draft' && canActivate && mapping.beforeLive.length === 0;

  return (
    <>
      <StatusMessage kind={head.kind} title={head.title}>
        <p>This is a test: nothing was stored, and no record changed.</p>
      </StatusMessage>
      <div className={styles.actions}>
        {again}
        {canPutLive && (
          <PutLiveButton
            connection={connection}
            mapping={mapping}
            isDisabled={preview.isFetching}
            variant={head.kind === 'success' ? 'primary' : 'secondary'}
            warning={
              head.kind === 'warning'
                ? `In the test, ${head.title.charAt(0).toLowerCase()}${head.title.slice(1)}.`
                : undefined
            }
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
      {p.unmatchedCodeCount > 0 && (
        <section aria-labelledby="codes-title" className={styles.section}>
          <h2 id="codes-title">Codes nobody has answered</h2>
          <p className={styles.note}>
            {p.unmatchedCodeCount.toLocaleString('en-US')}{' '}
            {p.unmatchedCodeCount === 1 ? 'code in the sample has' : 'codes in the sample have'} no answer. A message
            that carries one is held.
          </p>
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
        </section>
      )}
      <section aria-labelledby="items-title" className={styles.section}>
        <h2 id="items-title">Items</h2>
        <p className={styles.note}>
          {p.items.length < p.itemCount &&
            `${p.items.length} of ${p.itemCount.toLocaleString('en-US')} are shown, in the sample’s order. Ones with a problem are chosen before the rest. `}
          Dates and times are in your agency’s time zone.
        </p>
        <ol className={styles.items}>
          {p.items.map((item, i) => (
            <Item key={item.number} item={item} fields={mapping.fields} isOpen={i === firstToOpen(p.items)} />
          ))}
        </ol>
      </section>
    </>
  );
}

/** The item opened at first: the first with a problem, else the first. */
const firstToOpen = (all: readonly PreviewItem[]) =>
  Math.max(
    0,
    all.findIndex((i) => i.problems.length > 0),
  );

function Item({ item, fields, isOpen }: { item: PreviewItem; fields: readonly OurField[]; isOpen: boolean }) {
  const answered = item.values.filter((v) => v.state !== 'Empty');
  const problemAt = new Set(item.problems.map((p) => p.field));
  const empty = item.values.filter((v) => v.state === 'Empty' && !problemAt.has(v.field));
  const state = item.skipped
    ? 'would be skipped'
    : item.problems.length
      ? `would be held: ${item.problems.length} ${item.problems.length === 1 ? 'problem' : 'problems'}`
      : 'read in full';
  return (
    <li>
      <details open={isOpen} className={styles.item}>
        <summary>
          Item {item.number}, {state}
        </summary>
        <div className={styles.itemBody}>
          {item.problems.length > 0 && (
            <ul className={styles.problems}>
              {item.problems.map((p) => (
                <li key={`${p.field} ${p.kind}`}>{p.reason}</li>
              ))}
            </ul>
          )}
          {item.unmatched.length > 0 && (
            <p className={styles.plain}>
              No answer for: {[...new Set(item.unmatched.map((u) => u.theirValue))].join(', ')}
            </p>
          )}
          <dl className={styles.facts}>
            {answered.map((v) => (
              <div key={v.field}>
                <dt>{v.name}</dt>
                <Dd>
                  <Value value={v} kind={fields.find((f) => f.key === v.field)?.kind} />
                </Dd>
              </div>
            ))}
          </dl>
          {empty.length > 0 && <p className={styles.note}>Empty: {empty.map((v) => v.name).join(', ')}</p>}
        </div>
      </details>
    </li>
  );
}

function Value({ value, kind }: { value: PreviewValue; kind: OurField['kind'] | undefined }) {
  const { data: settings } = useAgencySettings();
  if (value.state === 'Unknown') return <>Unknown, on purpose</>;
  if (value.state === 'NotRecorded') return <>Not recorded, on purpose</>;
  if (kind === 'Instant' && value.value && settings)
    return <>{formatInstant(utcInstant(value.value), settings.timeZoneId, settings.timeDisplayFormat)}</>;
  return <>{value.label ?? value.value}</>;
}

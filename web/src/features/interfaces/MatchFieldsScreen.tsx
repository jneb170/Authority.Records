// The field mapper (roadmap 1G.0 PR 7; D37, "Mapping and crosswalks"): which field of theirs makes each of ours, and how. A
// mapping is written as a draft, saved whole with the revision it was opened on, tried on a sample, and put live; the
// versions before it are kept, and going back to one is a new draft that copies it (PR 15b shows what differs, and tries a version on
// the messages that came). The server judges every line; this page
// only stops what it knows would be refused. With no draft open it shows the live version to read.
import { useEffect, useEffectEvent, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { FlaskConical, WandSparkles } from 'lucide-react';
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
import { StickyActions } from '../../components/StickyActions';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { interfaceKeys, type Connection, type MappingVersion } from './api';
import { ChangeDialog } from './ChangeDialog';
import { ConnectionPage, TypeChoice, type PageParts } from './ConnectionPage';
import { FieldMatches, rowId } from './FieldMatches';
import { UnderConnection, VersionMark } from './InterfaceParts';
import {
  discardDraft,
  mappingChanged,
  mappingKeys,
  sampleQuery,
  saveLines,
  startDraft,
  type Mapping,
  type MappingLine,
  type OurField,
} from './mappingApi';
import { lineProblem, linesOf, missingRequired, sameLines, toRequest, type Lines } from './matching';
import { MatchPicture } from './MatchPicture';
import { PutLiveButton, SecondPerson } from './PutLive';
import { ReadProblem } from './ReadProblem';
import { SamplePanel } from './SamplePanel';
import { useMapping, type MappedType, type MatchSearch } from './useMapping';
import { VersionChanges } from './VersionChanges';
import styles from './matching.module.css';

export function MatchFieldsScreen({ connectionId, search }: { connectionId: string; search: MatchSearch }) {
  return (
    <ConnectionPage connectionId={connectionId} title="Match fields">
      {(parts) => <MatchFields {...parts} search={search} />}
    </ConnectionPage>
  );
}

interface Outcome {
  notice?: string;
  problem?: { error: unknown; action: string };
}

function MatchFields({ connection, when, search }: PageParts & { search: MatchSearch }) {
  const user = useCurrentUser();
  const canConfigure =
    hasPermission(user, Permissions.interfaceConfigure) &&
    connection.status !== 'Retired' &&
    connection.connectorAvailable;
  // The version with changes not saved stays on the page when the list moves on (someone else ended the draft), until the
  // address changes: which version is worked on is otherwise read from the list.
  const [held, setHeld] = useState<{ mapping: string; at: string }>();
  const at = `${search.mapping ?? ''} ${search.type ?? ''}`;
  const isHeld = held?.at === at;
  const { types, type, versions, version, mapping, isLoading, error } = useMapping(
    connection,
    isHeld ? { mapping: held.mapping } : search,
  );
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [outcome, setOutcome] = useState<Outcome>({});
  const [isStarting, setIsStarting] = useState(false);
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (outcome.notice || outcome.problem) focusAfterDialog(() => outcomeRef.current);
  }, [outcome]);

  const draft = versions.find((v) => v.status === 'Draft');
  const show = (next: MatchSearch, replace = true) =>
    navigate({
      to: '/admin/interfaces/connections/$connectionId/fields',
      params: { connectionId: connection.id },
      search: next,
      replace,
    });
  const open = (mappingId: string | undefined) => show(mappingId ? { mapping: mappingId } : { type: type?.id });

  const start = async (copyFrom?: MappingVersion) => {
    if (!type || isStarting) return;
    setIsStarting(true);
    setOutcome({});
    try {
      const made = await startDraft(connection.id, type, copyFrom?.id);
      await mappingChanged(queryClient, connection.id, made);
      await open(made.version.id);
      setOutcome({
        notice: copyFrom
          ? `Version ${made.version.number} is a draft copied from version ${copyFrom.number}. Nothing changes until you put it live.`
          : `Version ${made.version.number} is a draft. Nothing changes until you put it live.`,
      });
    } catch (e) {
      setOutcome({ problem: { error: e, action: 'Could not start a draft' } });
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.mappings(connection.id) });
    } finally {
      setIsStarting(false);
    }
  };

  return (
    <UnderConnection connection={connection}>
      <PageHeader
        eyebrow={connection.name}
        title="Match fields"
        meta={
          type && (
            <span className={styles.strip}>
              {version && <VersionMark status={version.status} />}
              <span>
                {type.name}
                {version && `, version ${version.number}`}
                {version?.copiedFromNumber && `, copied from version ${version.copiedFromNumber}`}
              </span>
            </span>
          )
        }
        actions={
          version &&
          version.status !== 'Draft' &&
          (draft ? (
            <Button onPress={() => void open(draft.id)}>Open the draft, version {draft.number}</Button>
          ) : (
            // Not over matches that are not saved: the copy is made from the saved ones, before the page could ask.
            canConfigure &&
            !isHeld && (
              <Button variant="primary" isPending={isStarting} onPress={() => void start(version)}>
                {version.status === 'Live'
                  ? 'Change the matches'
                  : version.wentLiveUtc
                    ? `Bring back version ${version.number}`
                    : 'Copy into a new draft'}
              </Button>
            )
          ))
        }
      />
      {(outcome.notice || outcome.problem) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {outcome.notice && (
            <StatusMessage kind="success" title={outcome.notice} dismissible onDismiss={() => setOutcome({})} />
          )}
          {outcome.problem && (
            <ProblemMessage
              error={outcome.problem.error}
              action={outcome.problem.action}
              onDismiss={() => setOutcome({})}
            />
          )}
        </div>
      )}
      <TypeChoice types={types} type={type} onChoose={(id) => void show({ type: id }, false)} />
      {error && <ProblemMessage error={error} action="Could not load the matches" />}
      {!error && (isLoading || (version && !mapping)) && <p role="status">Loading the matches…</p>}
      {!error && !isLoading && !version && type && (
        <section className={styles.section} aria-labelledby="start-title">
          <h2 id="start-title">Nothing is matched yet</h2>
          <p className={styles.note}>
            Say which field of the other system makes each of ours. You work on a draft: nothing is read with it until
            it is put live.
          </p>
          {canConfigure && (
            <div className={styles.actions}>
              <Button variant="primary" isPending={isStarting} onPress={() => void start()}>
                Start matching
              </Button>
            </div>
          )}
        </section>
      )}
      {mapping && type && (
        <Editor
          key={mapping.version.id}
          connection={connection}
          type={type}
          mapping={mapping}
          versions={versions}
          canConfigure={canConfigure}
          when={when}
          onOutcome={setOutcome}
          onDirty={(isDirty) => setHeld(isDirty ? { mapping: mapping.version.id, at } : undefined)}
          onDiscarded={() => open(undefined)}
        />
      )}
      {versions.length > 0 && <Versions connection={connection} versions={versions} shown={version?.id} when={when} />}
    </UnderConnection>
  );
}

function Editor({
  connection,
  type,
  mapping,
  versions,
  canConfigure,
  when,
  onOutcome,
  onDirty,
  onDiscarded,
}: {
  connection: Connection;
  type: MappedType;
  mapping: Mapping;
  /** Every version of the message type's mapping, the newest first. */
  versions: readonly MappingVersion[];
  canConfigure: boolean;
  when: (utc: string) => string;
  onOutcome: (outcome: Outcome) => void;
  onDirty: (isDirty: boolean) => void;
  onDiscarded: () => Promise<void>;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  // The version the edits began from: a save sends its revision, so a draft someone else saved meanwhile is never overwritten.
  const [base, setBase] = useState(mapping);
  const [lines, setLines] = useState<Lines>(() => linesOf(mapping.lines));
  const [how, setHow] = useState<OurField>();
  const [isChecked, setIsChecked] = useState(false);
  const [isDropped, setIsDropped] = useState(false);
  const [busy, setBusy] = useState<'save' | 'test' | 'discard'>();
  const [isDiscarding, setIsDiscarding] = useState(false);
  const leaving = useRef(false);

  const isDraft = mapping.version.status === 'Draft';
  const canEdit = canConfigure && isDraft;
  // Judged by the draft the edits began from: one put live or discarded by someone else meanwhile still holds what was typed here.
  const isDirty = canConfigure && base.version.status === 'Draft' && !sameLines(lines, linesOf(base.lines));
  const isBehind = mapping.version.revision > base.version.revision;
  const tellDirty = useEffectEvent(onDirty);
  useEffect(() => tellDirty(isDirty), [isDirty]);
  const adopt = (next: Mapping) => {
    setBase(next);
    setLines(linesOf(next.lines));
    setIsChecked(false);
  };
  // Nothing typed is at stake: show what the server has now.
  if (isBehind && !isDirty && !busy) adopt(mapping);
  // The connection was retired under matches not saved: they are not the version's, and cannot be.
  if (!canConfigure && !sameLines(lines, linesOf(base.lines))) {
    adopt(mapping);
    setIsDropped(true);
  }

  const blocker = useUnsavedGuard(isDirty, { shouldBlock: () => isDirty && !leaving.current });

  const canOpen = canConfigure && hasPermission(user, Permissions.interfaceContent);
  const { sample, fields } = mapping;
  const opened = useQuery({
    ...sampleQuery(connection.id, sample ?? { id: '', messageTypeKey: type.key, messageTypeVersion: type.version }),
    enabled: canOpen && isDraft && sample !== null,
  });
  const theirs = sample && isDraft && canOpen ? opened.data?.fields : undefined;
  const isRead = canOpen && isDraft && sample !== null && opened.isPending && opened.fetchStatus !== 'idle';
  // Tried again after a failure, the fields and what was typed in them stay, but wait: each box becomes a list of theirs.
  const isOpening = isRead && opened.errorUpdateCount === 0;
  const isReopening = isRead && !isOpening;
  const suggested = (canEdit && sample && opened.data?.suggestions ? opened.data.suggestions : []).filter(
    (s) => !lines.has(s.line.to),
  );

  const setLine = (field: OurField, line: MappingLine | undefined) =>
    setLines((before) => {
      const next = new Map(before);
      if (line) next.set(field.key, line);
      else next.delete(field.key);
      return linesOf([...next.values()]);
    });

  const incomplete = fields.filter((f) => {
    const line = lines.get(f.key);
    return line && lineProblem(f, line);
  });
  const missing = missingRequired(fields, lines);

  /** Saves the draft; false when it was not saved. */
  const save = async (as: 'save' | 'test'): Promise<boolean> => {
    onOutcome({});
    if (incomplete[0]) {
      setIsChecked(true);
      const first = incomplete[0].key;
      focusAfterDialog(() => document.getElementById(rowId(first)));
      return false;
    }
    setBusy(as);
    try {
      const saved = await saveLines(connection.id, mapping.version.id, toRequest(fields, lines), base.version.revision);
      adopt(saved);
      await mappingChanged(queryClient, connection.id, saved);
      if (as === 'save') onOutcome({ notice: `Version ${saved.version.number} is saved as a draft.` });
      return true;
    } catch (e) {
      onOutcome({ problem: { error: e, action: 'Could not save the draft' } });
      void queryClient.invalidateQueries({ queryKey: mappingKeys.mapping(connection.id, mapping.version.id) });
      return false;
    } finally {
      setBusy(undefined);
    }
  };

  const test = async () => {
    if (isDirty && !(await save('test'))) return;
    leaving.current = true;
    await navigate({
      to: '/admin/interfaces/connections/$connectionId/sample',
      params: { connectionId: connection.id },
      search: { mapping: mapping.version.id },
    });
    leaving.current = false;
  };

  const discard = async () => {
    setIsDiscarding(false);
    setBusy('discard');
    onOutcome({});
    try {
      const discarded = await discardDraft(connection.id, mapping.version.id, base.version.revision);
      adopt(discarded);
      await mappingChanged(queryClient, connection.id, discarded);
      leaving.current = true;
      await onDiscarded();
      onOutcome({ notice: `Version ${mapping.version.number} is discarded.` });
    } catch (e) {
      onOutcome({ problem: { error: e, action: 'Could not discard the draft' } });
      void queryClient.invalidateQueries({ queryKey: mappingKeys.mapping(connection.id, mapping.version.id) });
    } finally {
      leaving.current = false;
      setBusy(undefined);
    }
  };

  // Of an ended version, what is not as it is now is what the reader came for, so it stands before the fields.
  const hasEnded = mapping.version.status === 'Earlier' || mapping.version.status === 'Discarded';
  const draft = versions.find((v) => v.status === 'Draft');
  const changes = <VersionChanges connectionId={connection.id} mapping={mapping} lines={lines} versions={versions} />;

  return (
    <>
      {isDirty && isBehind && !busy && (
        <StatusMessage
          kind="warning"
          title="This draft was changed by someone else while you worked on it"
          actions={<Button onPress={() => adopt(mapping)}>Drop my changes and load it</Button>}
        >
          <p>Your changes cannot be saved over theirs.</p>
        </StatusMessage>
      )}
      {isDropped && (
        <StatusMessage kind="warning" title="The matches you changed were not saved">
          <p>Nothing on this connection can be changed any more. This is the version as it was last saved.</p>
        </StatusMessage>
      )}
      {hasEnded && canConfigure && (
        <div className={styles.strip}>
          {mapping.recentRefusal === null && <OnRecentLink connection={connection} mappingId={mapping.version.id} />}
          {draft && (
            <p className={styles.note}>
              To bring version {mapping.version.number} back, first put version {draft.number} live or discard it: there
              is one draft at a time.
            </p>
          )}
        </div>
      )}
      {hasEnded && changes}
      {(isDraft || mapping.version.status === 'Live') && (canConfigure || sample) && (
        <SamplePanel connection={connection} type={type} sample={sample} canUpload={canConfigure} when={when} />
      )}
      {canEdit && sample && !canOpen && (
        <p className={styles.note}>
          You may not open what the sample holds, so type the other system’s field names. Someone who may open message
          content can choose them from a list.
        </p>
      )}
      {isProblem(opened.error, ProblemCodes.forbidden) ? (
        <StatusMessage kind="info" title="You may not open this sample, so type the other system’s field names">
          <p>{opened.error.message}</p>
        </StatusMessage>
      ) : (
        <ReadProblem
          key={sample?.id}
          query={opened}
          action="Could not open the sample"
          focusAfter={() => document.getElementById('fields-title')}
        />
      )}
      <section aria-labelledby="fields-title" className={styles.section}>
        <div className={styles.head}>
          <h2 id="fields-title" tabIndex={-1}>
            Our fields
          </h2>
          <p className={styles.note}>
            {fields.filter((f) => lines.has(f.key)).length} of {fields.length} matched
            {missing.length > 0 && `; required and not matched: ${missing.map((f) => f.name).join(', ')}`}
          </p>
        </div>
        {suggested.length > 0 && (
          <div className={styles.actions}>
            <Button
              isDisabled={busy !== undefined}
              onPress={() => {
                setLines(linesOf([...lines.values(), ...suggested.map((s) => s.line)]));
                onOutcome({
                  notice: `${suggested.length} ${suggested.length === 1 ? 'match is' : 'matches are'} filled in from the field names. Check each one, then save.`,
                });
              }}
            >
              <WandSparkles aria-hidden="true" />
              Fill in {suggested.length} suggested {suggested.length === 1 ? 'match' : 'matches'}
            </Button>
          </div>
        )}
        {isOpening ? (
          <p role="status">Opening the sample…</p>
        ) : fields.length ? (
          <FieldMatches
            fields={fields}
            lines={lines}
            theirs={theirs}
            canEdit={canEdit}
            isBusy={busy !== undefined || isReopening}
            isChecked={isChecked}
            onChange={setLine}
            onHow={setHow}
          />
        ) : (
          <p className={styles.note}>This release no longer has this message type.</p>
        )}
        <MatchPicture fields={fields} lines={lines} theirs={theirs} />
      </section>

      {!hasEnded && changes}

      {isDraft && (
        <BeforeLive
          connection={connection}
          mapping={mapping}
          isDirty={isDirty}
          canActivate={
            hasPermission(user, Permissions.interfaceActivate) &&
            connection.status !== 'Retired' &&
            connection.connectorAvailable
          }
          onOutcome={onOutcome}
        />
      )}

      {canEdit && (
        <StickyActions>
          <div className={styles.bar}>
            <span role="status">{isDirty ? 'Changes not saved' : ''}</span>
            <Button isDisabled={busy !== undefined} onPress={() => setIsDiscarding(true)}>
              Discard the draft
            </Button>
            {sample && canOpen && !isProblem(opened.error, ProblemCodes.forbidden) && (
              <Button isPending={busy === 'test'} isDisabled={busy !== undefined} onPress={() => void test()}>
                <FlaskConical aria-hidden="true" />
                {isDirty ? 'Save and test with the sample' : 'Test with the sample'}
              </Button>
            )}
            <Button
              variant="primary"
              isPending={busy === 'save'}
              isDisabled={!isDirty || busy !== undefined}
              onPress={() => void save('save')}
            >
              Save the draft
            </Button>
          </div>
        </StickyActions>
      )}

      {how && (
        <ChangeDialog
          field={how}
          line={lines.get(how.key)}
          theirs={theirs}
          onCancel={() => setHow(undefined)}
          onUse={(line) => {
            setLine(how, line);
            setHow(undefined);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={isDiscarding}
        title={`Discard version ${mapping.version.number}?`}
        confirmLabel="Discard"
        cancelLabel="Keep the draft"
        onCancel={() => setIsDiscarding(false)}
        onConfirm={() => void discard()}
      >
        <p>It is kept in the list of versions as discarded, and you can copy it into a new draft later.</p>
        {isDirty && <p>The changes you have not saved are lost.</p>}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave without saving"
        cancelLabel="Stay"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        <p>The matches you changed are not saved.</p>
      </ConfirmDialog>
    </>
  );
}

/** What stands between the draft and going live, and the button once nothing does. */
function BeforeLive({
  connection,
  mapping,
  isDirty,
  canActivate,
  onOutcome,
}: {
  connection: Connection;
  mapping: Mapping;
  isDirty: boolean;
  canActivate: boolean;
  onOutcome: (outcome: Outcome) => void;
}) {
  // The server says who may run it on the messages that came: the ones who may open them.
  const canTry = mapping.recentRefusal === null;
  return (
    <section aria-labelledby="live-title" className={styles.section}>
      <h2 id="live-title">Put it live</h2>
      {mapping.beforeLive.length > 0 ? (
        <>
          <p className={styles.note}>As last saved, it cannot go live yet:</p>
          <ul className={styles.list}>
            {mapping.beforeLive.map((b) => (
              <li key={b}>{b}</li>
            ))}
          </ul>
        </>
      ) : isDirty ? (
        <p className={styles.note}>Save the draft first.</p>
      ) : (
        <p className={styles.note}>
          Every required field is matched.
          {!canActivate && ' Someone who may turn connections on can put it live.'}
        </p>
      )}
      <SecondPerson mapping={mapping} />
      {!isDirty && (canTry || (canActivate && mapping.beforeLive.length === 0)) && (
        <div className={styles.actions}>
          {canTry && <OnRecentLink connection={connection} mappingId={mapping.version.id} />}
          {canActivate && mapping.beforeLive.length === 0 && (
            <PutLiveButton
              connection={connection}
              mapping={mapping}
              onStart={() => onOutcome({})}
              onDone={(live) =>
                onOutcome({ notice: `Version ${live.version.number} is live. The next message is read with it.` })
              }
              onRefused={(error) => onOutcome({ problem: { error, action: 'Could not put it live' } })}
            />
          )}
        </div>
      )}
    </section>
  );
}

function OnRecentLink({ connection, mappingId }: { connection: Connection; mappingId: string }) {
  return (
    <Link
      className={styles.secondaryLink}
      to="/admin/interfaces/connections/$connectionId/recent"
      params={{ connectionId: connection.id }}
      search={{ mapping: mappingId }}
    >
      Try it on recent messages
    </Link>
  );
}

function Versions({
  connection,
  versions,
  shown,
  when,
}: {
  connection: Connection;
  versions: readonly MappingVersion[];
  shown: string | undefined;
  when: (utc: string) => string;
}) {
  const columns: DataColumn<MappingVersion>[] = [
    {
      id: 'number',
      header: 'Version',
      cell: (v) => `Version ${v.number}${v.id === shown ? ' (shown)' : ''}`,
      isRowHeader: true,
      phone: 'title',
      width: 10,
    },
    { id: 'status', header: 'Status', cell: (v) => <VersionMark status={v.status} />, phone: 'badge', width: 8 },
    {
      id: 'edited',
      header: 'Last changed',
      cell: (v) => `${when(v.lastEditedUtc)}, ${v.lastEditedBy}`,
      wraps: true,
      width: 14,
    },
    {
      id: 'live',
      header: 'Went live',
      cell: (v) => (v.wentLiveUtc ? `${when(v.wentLiveUtc)}, ${v.wentLiveBy ?? ''}` : 'Never'),
      wraps: true,
      width: 14,
    },
  ];
  return (
    <section aria-labelledby="versions-title" className={styles.section}>
      <h2 id="versions-title">Versions</h2>
      <DataTable
        label="Versions of this mapping, newest first"
        columns={columns}
        rows={[...versions]}
        rowKey={(v) => v.id}
        rowHref={(v) => `/app/admin/interfaces/connections/${connection.id}/fields?mapping=${v.id}`}
      />
    </section>
  );
}

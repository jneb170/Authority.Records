// What a connection is sent (roadmap 1G.0 PR 14; D26, D35): the rule for each message its connector sends about a record, as one
// sentence of a fixed form: when, only if, send what to whom, less which fields. Every slot is a choice of ours; nothing is
// typed. A change is a draft, saved with the revision it was opened on, tried on past arrests (DryRun.tsx) and put live, by a
// second person where the agency asks for one; an earlier version is brought back into the form and goes the same way (PR 15b). What the law and the agency's own marks hold back is said with it and has no
// control: the server's release decision answers that, whatever the rule says.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CircleCheck, Lock, PowerOff } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, SelectField } from '../../components/fields';
import { focusAfterDialog, focusIfLost } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { todayIn } from '../admin/dates';
import { connectionQuery, type Connection } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { DryRun } from './DryRun';
import { UnderConnection, VersionMark } from './InterfaceParts';
import { inTestMode, otherSystem } from './labels';
import {
  changeRule,
  firstTerms,
  leftOutNames,
  ruleLine,
  rulesChanged,
  rulesKey,
  rulesQuery,
  sameTerms,
  saveDraft,
  termsOf,
  upperFirst,
  type Rule,
  type RuleChange,
  type Rules,
  type SentType,
  type Terms,
} from './rules';
import { ruleChanges } from './versions';
import shared from './interfaces.module.css';
import styles from './rules.module.css';
import { Dd } from '../../components/Value';

export function RulesScreen({ connectionId }: { connectionId: string }) {
  const connection = useQuery(connectionQuery(connectionId));
  const rules = useQuery(rulesQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();
  const name = connection.data?.name;
  useEffect(() => {
    if (name) document.title = `What is sent, ${name} — Authority Records`;
  }, [name]);

  if (connection.data && rules.data && settings)
    return (
      <Page
        connection={connection.data}
        rules={rules.data}
        today={todayIn(settings.timeZoneId)}
        when={(utc) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}
      />
    );
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (rules.error) return <ProblemMessage error={rules.error} action="Could not load its rules" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading its rules…</p>;
}

interface Outcome {
  notice?: string;
  problem?: { error: unknown; action: string };
}

function Page({
  connection,
  rules,
  today,
  when,
}: {
  connection: Connection;
  rules: Rules;
  today: string;
  when: (utc: string) => string;
}) {
  const [outcome, setOutcome] = useState<Outcome>({});
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (outcome.notice || outcome.problem) focusAfterDialog(() => outcomeRef.current);
  }, [outcome]);
  const { messageTypes: types } = rules;

  return (
    <UnderConnection connection={connection}>
      <PageHeader
        eyebrow={connection.name}
        title="What is sent"
        meta={types.map((t) => (
          <span key={t.key}>
            {t.name}: {t.description}
          </span>
        ))}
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
      {types.length === 0 && (
        <StatusMessage kind="info" title="This connection sends no records by a rule">
          <p>
            {connection.connectorAvailable
              ? 'Its connector has no message that a rule sends.'
              : 'Its connector is not available to your agency.'}
          </p>
        </StatusMessage>
      )}
      {types.map((type) => (
        <RuleOf
          key={type.key}
          connection={connection}
          type={type}
          prefix={types.length > 1 ? `${type.name}: ` : ''}
          versions={rules.rules.filter((r) => r.messageTypeKey === type.key)}
          secondPersonRequired={rules.secondPersonRequired}
          today={today}
          when={when}
          onOutcome={setOutcome}
        />
      ))}
    </UnderConnection>
  );
}

/** What the form began from: the draft, or what a new draft starts as. `key` changes when the server's answer does. */
interface Base {
  key: string;
  draft: Rule | undefined;
  terms: Terms;
}

const baseOf = (type: SentType, versions: readonly Rule[]): Base => {
  const draft = versions.find((r) => r.status === 'Draft');
  const from = draft ?? versions.find((r) => r.status === 'Live');
  return from
    ? { key: `${from.id} ${from.status} ${from.revision}`, draft, terms: termsOf(from) }
    : { key: '', draft: undefined, terms: firstTerms(type) };
};

function RuleOf({
  connection,
  type,
  prefix,
  versions,
  secondPersonRequired,
  today,
  when,
  onOutcome,
}: {
  connection: Connection;
  type: SentType;
  /** Names the message in each heading, where the connection sends more than one. */
  prefix: string;
  versions: readonly Rule[];
  secondPersonRequired: boolean;
  today: string;
  when: (utc: string) => string;
  onOutcome: (outcome: Outcome) => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const inUse = connection.status !== 'Retired';
  const canConfigure = hasPermission(user, Permissions.interfaceConfigure) && inUse;
  const canActivate = hasPermission(user, Permissions.interfaceActivate) && inUse;
  const other = otherSystem(connection);
  const live = versions.find((r) => r.status === 'Live');
  const current = baseOf(type, versions);

  // The version the choices began from: a save sends its revision, so a draft someone else saved meanwhile is never overwritten.
  const [base, setBase] = useState(current);
  const [terms, setTerms] = useState(base.terms);
  // The earlier version whose terms were brought back into the form, until they are saved or let go.
  const [broughtBack, setBroughtBack] = useState<Rule>();
  const [isChanging, setIsChanging] = useState(false);
  const [busy, setBusy] = useState<'save' | RuleChange>();
  const [asking, setAsking] = useState<{ change: RuleChange; rule: Rule }>();

  const isDirty = canConfigure && !sameTerms(terms, base.terms);
  const isBehind = current.key !== base.key;
  const adopt = (next: Base) => {
    setBase(next);
    setTerms(next.terms);
    setBroughtBack(undefined);
  };
  // Nothing chosen is at stake: show what the server has now.
  if (isBehind && !isDirty && !busy) adopt(current);
  const { draft } = base;
  // A button that goes as it is pressed leaves the focus with the part of the page it was about.
  const nowHeading = useRef<HTMLHeadingElement>(null);
  const editHeading = useRef<HTMLHeadingElement>(null);
  const focusOnRule = () => focusIfLost(() => editHeading.current ?? nowHeading.current);
  const isOpen = canConfigure && (draft !== undefined || isChanging || isDirty || !live);
  const blocker = useUnsavedGuard(isDirty);

  const readAgain = () => void queryClient.invalidateQueries({ queryKey: rulesKey(connection.id) });
  const answered = async (rules: Rules, keepsChoices = false) => {
    const next = baseOf(
      type,
      rules.rules.filter((r) => r.messageTypeKey === type.key),
    );
    if (!keepsChoices) adopt(next);
    // Where the answer brings a draft someone else saved meanwhile, the choices stay with the version they began from, and cannot be saved.
    else if (next.draft?.id === draft?.id && next.draft?.revision === draft?.revision) setBase(next);
    setIsChanging(false);
    await rulesChanged(queryClient, connection.id, rules);
  };

  const save = async () => {
    onOutcome({});
    setBusy('save');
    try {
      const rules = await saveDraft(connection.id, type, terms, draft);
      await answered(rules);
      const saved = rules.rules.find((r) => r.messageTypeKey === type.key && r.status === 'Draft');
      onOutcome({
        notice: `Version ${saved?.number ?? ''} is saved as a draft. It sends nothing until it is put live.`,
      });
    } catch (error) {
      onOutcome({ problem: { error, action: 'Could not save the draft' } });
      readAgain();
    } finally {
      setBusy(undefined);
    }
  };

  const change = async ({ change: what, rule }: { change: RuleChange; rule: Rule }) => {
    setAsking(undefined);
    if (busy) return;
    onOutcome({});
    setBusy(what);
    try {
      // Turning the live version off takes nothing from what is being changed for the next one.
      await answered(await changeRule(connection.id, rule, what), what === 'turn-off' && isDirty);
      onOutcome({ notice: done[what](rule, connection, other) });
    } catch (error) {
      onOutcome({ problem: { error, action: refused[what] } });
      readAgain();
    } finally {
      setBusy(undefined);
    }
  };

  // Only what a version said, or nothing, is in the form: another can take its place and no choice is lost.
  const mayBringBack = busy === undefined && (!isDirty || versions.some((r) => sameTerms(terms, termsOf(r))));
  /** Into the form, not saved: it can be tried on past arrests first, and it takes the place of an open draft's terms only when saved. */
  const bringBack = (rule: Rule) => {
    setTerms(termsOf(rule));
    setBroughtBack(rule);
    setIsChanging(true);
    onOutcome({});
    focusAfterDialog(() => editHeading.current);
  };

  const putLive = (rule: Rule) =>
    canActivate && (
      <Button
        variant={isDirty ? 'secondary' : 'primary'}
        isPending={busy === 'put-live'}
        isDisabled={isDirty || busy !== undefined}
        onPress={() => setAsking({ change: 'put-live', rule })}
      >
        <CircleCheck aria-hidden="true" />
        Put version {rule.number} live
      </Button>
    );
  const whoPutsItLive = (rule: Rule) => (
    <>
      {!canActivate && inUse && <p className={shared.note}>Someone who may turn connections on can put it live.</p>}
      {secondPersonRequired && inUse && (
        <p className={shared.note}>
          Your agency requires a second person to put it live: not {rule.lastEditedBy}, who last changed it.
        </p>
      )}
    </>
  );

  return (
    <>
      <section aria-labelledby={`${type.key}-now`} className={shared.section}>
        <h2 id={`${type.key}-now`} ref={nowHeading} tabIndex={-1}>
          {prefix}What is sent now
        </h2>
        {live ? (
          <>
            <Sentence rule={live} type={type} other={other} />
            <p className={shared.note}>
              Version {live.number}
              {live.wentLiveUtc && `, live since ${when(live.wentLiveUtc)}, put live by ${live.wentLiveBy ?? ''}`}.{' '}
              {whileNotLive(connection)}
            </p>
          </>
        ) : (
          <p className={styles.plain}>
            Nothing is sent to {other}: no rule is live.
            {canConfigure && ' Say below when an arrest is sent. You work on a draft, and it sends nothing.'}
          </p>
        )}
        {live && (canActivate || (canConfigure && !isOpen)) && (
          <div className={shared.actions}>
            {canConfigure && !isOpen && (
              <Button
                isDisabled={busy !== undefined}
                onPress={() => {
                  setIsChanging(true);
                  focusOnRule();
                }}
              >
                Change the rule
              </Button>
            )}
            {canActivate && (
              <Button
                isPending={busy === 'turn-off'}
                isDisabled={busy !== undefined}
                onPress={() => setAsking({ change: 'turn-off', rule: live })}
              >
                <PowerOff aria-hidden="true" />
                Turn it off
              </Button>
            )}
          </div>
        )}
      </section>

      {isDirty && isBehind && !busy && (
        <StatusMessage
          kind="warning"
          title="This rule was changed by someone else while you worked on it"
          actions={
            <Button
              onPress={() => {
                adopt(current);
                focusOnRule();
              }}
            >
              Drop my changes and load it
            </Button>
          }
        >
          <p>Your changes cannot be saved over theirs.</p>
        </StatusMessage>
      )}

      {/* Who may not change a draft reads it, and may be the second person, who only puts it live. */}
      {!isOpen && current.draft && (
        <section aria-labelledby={`${type.key}-draft`} className={shared.section}>
          <h2 id={`${type.key}-draft`}>
            {prefix}Version {current.draft.number}, a draft
          </h2>
          <Sentence rule={current.draft} type={type} other={other} />
          {canActivate && <div className={shared.actions}>{putLive(current.draft)}</div>}
          {whoPutsItLive(current.draft)}
        </section>
      )}

      {isOpen && (
        <section aria-labelledby={`${type.key}-edit`} className={shared.section}>
          <h2 id={`${type.key}-edit`} ref={editHeading} tabIndex={-1}>
            {prefix}
            {draft ? `Version ${draft.number}, a draft` : live ? 'Change the rule' : 'The first rule'}
          </h2>
          {broughtBack && sameTerms(terms, termsOf(broughtBack)) && (
            <p role="status" className={styles.plain}>
              This is what version {broughtBack.number} said.{' '}
              {isDirty || !draft ? 'Save the draft, then put it live' : 'The draft says the same: put it live'}. Nothing
              changes before that.
            </p>
          )}
          <Frame
            type={type}
            other={other}
            terms={terms}
            kept={broughtBack ?? draft ?? live}
            isDisabled={busy !== undefined}
            onChange={setTerms}
          />
          <div className={shared.actions}>
            <Button
              variant={isDirty || !draft ? 'primary' : 'secondary'}
              isPending={busy === 'save'}
              isDisabled={busy !== undefined || isBehind || !(isDirty || !(draft ?? live))}
              onPress={() => void save()}
            >
              Save the draft
            </Button>
            {draft && putLive(draft)}
            {draft ? (
              <Button
                variant="quiet"
                isPending={busy === 'discard'}
                isDisabled={busy !== undefined}
                onPress={() => setAsking({ change: 'discard', rule: draft })}
              >
                Discard the draft
              </Button>
            ) : (
              live && (
                <Button
                  variant="quiet"
                  isDisabled={busy !== undefined}
                  onPress={() => {
                    adopt(current);
                    setIsChanging(false);
                    focusOnRule();
                  }}
                >
                  Leave it as it is
                </Button>
              )
            )}
            <span role="status" className={shared.note}>
              {isDirty ? 'Changes not saved' : ''}
            </span>
          </div>
          {draft && whoPutsItLive(draft)}
        </section>
      )}

      {canConfigure && (
        <DryRun
          connection={connection}
          type={type}
          prefix={prefix}
          terms={isOpen ? terms : current.terms}
          today={today}
        />
      )}
      {versions.length > 0 && (
        <Versions
          type={type}
          prefix={prefix}
          rules={versions}
          live={live}
          when={when}
          onBringBack={canConfigure ? bringBack : undefined}
          isDisabled={!mayBringBack}
          isDirty={isDirty}
        />
      )}

      <Question
        asking={asking}
        connection={connection}
        live={live}
        other={other}
        onCancel={() => setAsking(undefined)}
        onConfirm={change}
      />
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave without saving"
        cancelLabel="Stay"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        <p>What you changed in the rule is not saved.</p>
      </ConfirmDialog>
    </>
  );
}

/** What a live rule does on a connection that is not on. */
function whileNotLive({ status }: Connection): string {
  if (status === 'Retired') return 'The connection is retired: nothing is sent by it any more.';
  if (inTestMode(status))
    return 'Nothing is sent by it until the connection is turned on, and what is saved before then is not sent afterwards.';
  if (status === 'Paused')
    return 'The connection is paused: what changes meanwhile is sent once it is turned on again.';
  return '';
}

const done: Record<RuleChange, (rule: Rule, connection: Connection, other: string) => string> = {
  'put-live': (rule, connection, other) =>
    `Version ${rule.number} is live. ` +
    (connection.status === 'Live'
      ? `From now on it says what is sent to ${other}.`
      : 'It sends nothing until the connection is turned on.'),
  'turn-off': (rule, _, other) => `Version ${rule.number} is off. Nothing more is sent to ${other} by it.`,
  discard: (rule) => `Version ${rule.number} is discarded.`,
};

const refused: Record<RuleChange, string> = {
  'put-live': 'Could not put the rule live',
  'turn-off': 'Could not turn the rule off',
  discard: 'Could not discard the draft',
};

/** The question before a change: what will be sent from then on, and what happens to what is live now. */
function Question({
  asking,
  connection,
  live,
  other,
  onCancel,
  onConfirm,
}: {
  asking: { change: RuleChange; rule: Rule } | undefined;
  connection: Connection;
  live: Rule | undefined;
  other: string;
  onCancel: () => void;
  onConfirm: (asked: { change: RuleChange; rule: Rule }) => Promise<void>;
}) {
  const number = asking?.rule.number ?? '';
  const words = {
    'put-live': {
      title: `Put version ${number} live?`,
      confirm: 'Put it live',
      cancel: 'Not yet',
      body: (
        <>
          <p>
            From then on, each arrest that fits the rule is sent to {other}, and sent again when it changes. An arrest
            saved earlier is sent only if it changes.
          </p>
          {live && <p>Version {live.number}, which is live now, ends.</p>}
          {connection.status !== 'Live' && <p>{whileNotLive(connection)}</p>}
        </>
      ),
    },
    'turn-off': {
      title: `Turn the rule off?`,
      confirm: 'Turn it off',
      cancel: 'Leave it on',
      body: (
        <p>
          Nothing more is sent to {other} by it, what waits included. What was sent stays with them, and a change or a
          void of it no longer reaches them. To send again, put a new version live.
        </p>
      ),
    },
    discard: {
      title: `Discard version ${number}?`,
      confirm: 'Discard',
      cancel: 'Keep the draft',
      body: <p>It stays in the list of versions, discarded.{live && ' The live version goes on as it is.'}</p>,
    },
  } as const;
  const q = asking && words[asking.change];
  return (
    <ConfirmDialog
      isOpen={q !== undefined}
      title={q?.title ?? ''}
      confirmLabel={q?.confirm ?? ''}
      cancelLabel={q?.cancel ?? 'Cancel'}
      confirmVariant={asking?.change === 'put-live' ? 'primary' : 'danger'}
      onCancel={onCancel}
      onConfirm={() => asking && void onConfirm(asking)}
    >
      <div className={styles.question}>{q?.body}</div>
    </ConfirmDialog>
  );
}

/** A version to read, in the same order as the form. */
function Sentence({ rule, type, other }: { rule: Rule; type: SentType; other: string }) {
  const leftOut = leftOutNames(rule, type);
  return (
    <dl className={styles.sentence}>
      <dt>When</dt>
      <Dd>{rule.triggerName}</Dd>
      <dt>Only if</dt>
      <Dd>the person is taken to {rule.facilityName ?? 'a jail, whichever it is'}</Dd>
      <dt>Send</dt>
      <Dd>
        the arrest and its charges to <strong>{other}</strong>
      </Dd>
      <dt>Leave out</dt>
      <Dd>{leftOut.length ? leftOut.join(', ') : 'nothing: every field goes'}</Dd>
    </dl>
  );
}

const anyJail = 'any';

/** The sentence with its slots open. */
function Frame({
  type,
  other,
  terms,
  kept,
  isDisabled,
  onChange,
}: {
  type: SentType;
  other: string;
  terms: Terms;
  /** The version the choices began from: a jail of it that has left the list still has a name here. */
  kept: Rule | undefined;
  isDisabled: boolean;
  onChange: (terms: Terms) => void;
}) {
  const jails = useQuery(picklistQuery('BookingFacility'));
  const listed = (jails.data ?? []).map((j) => ({ id: j.id, label: j.label }));
  const isListed = terms.facilityId === null || listed.some((j) => j.id === terms.facilityId);
  const gone = !isListed && kept?.facilityId === terms.facilityId ? kept.facilityName : undefined;
  const optional = type.fields.filter((f) => !f.required);
  const leftOut = optional.filter((f) => terms.heldBack.includes(f.key)).length;
  const note = type.triggers.find((t) => t.key === terms.trigger)?.note;

  return (
    <div className={styles.frame}>
      <ChoiceField
        label="When"
        options={type.triggers.map((t) => ({ id: t.key, label: upperFirst(t.name) }))}
        value={terms.trigger}
        onChange={(trigger) => onChange({ ...terms, trigger })}
        isReadOnly={isDisabled}
        description={note}
      />
      <div>
        <SelectField
          label="Only if the person is taken to"
          className={styles.jail}
          options={[
            { id: anyJail, label: 'A jail, whichever it is' },
            ...listed,
            ...(isListed || jails.isPending
              ? []
              : [
                  {
                    id: terms.facilityId ?? '',
                    label: jails.data
                      ? `${gone ?? 'A jail'} (no longer on the list)`
                      : (gone ?? 'The jail it names now'),
                  },
                ]),
          ]}
          selectedKey={isListed || !jails.isPending ? (terms.facilityId ?? anyJail) : null}
          onSelectionChange={(id) => onChange({ ...terms, facilityId: id === anyJail ? null : id })}
          isDisabled={isDisabled}
          description={
            listed.length || !jails.data ? undefined : 'Your agency has no jail on its list of booking facilities yet.'
          }
          error={
            isListed || !jails.data ? undefined : 'Choose another: a rule for this jail cannot be saved or put live.'
          }
        />
        {jails.error && <ProblemMessage error={jails.error} action="Could not load your agency’s jails" />}
      </div>
      <div>
        <p className={styles.slot}>Send</p>
        <p className={styles.plain}>
          The arrest and its charges to <strong>{other}</strong>
        </p>
        <details className={styles.fields}>
          <summary>
            {leftOut
              ? `${leftOut} of ${type.fields.length} fields left out`
              : `All ${type.fields.length} fields go. Leave some out`}
          </summary>
          <p className={shared.note}>
            Clear a field to keep it from {other}. These always go, because the message is nothing without them:{' '}
            {type.fields
              .filter((f) => f.required)
              .map((f) => f.name)
              .join(', ')}
            .
          </p>
          <div role="group" aria-label="Fields that are sent" className={styles.boxes}>
            {optional.map((f) => (
              <CheckboxField
                key={f.key}
                label={f.name}
                isSelected={!terms.heldBack.includes(f.key)}
                isDisabled={isDisabled}
                onChange={(isSent) =>
                  onChange({
                    ...terms,
                    heldBack: isSent ? terms.heldBack.filter((k) => k !== f.key) : [...terms.heldBack, f.key],
                  })
                }
              />
            ))}
          </div>
        </details>
      </div>
      <div className={styles.never}>
        <p className={styles.neverTitle}>
          <Lock aria-hidden="true" />
          Never sent, whatever the rule says
        </p>
        <p className={shared.note}>
          The law and your agency’s own marks hold these arrests back. No rule can change that.
        </p>
        <ul className={styles.reasons}>
          {type.neverSent.map((r) => (
            <li key={r.reason}>{r.label}</li>
          ))}
        </ul>
      </div>
    </div>
  );
}

/** Every version, what each says that the live one does not, and the way back to one (PR 15b). */
function Versions({
  type,
  prefix,
  rules,
  live,
  when,
  onBringBack,
  isDisabled,
  isDirty,
}: {
  type: SentType;
  prefix: string;
  rules: readonly Rule[];
  live: Rule | undefined;
  when: (utc: string) => string;
  onBringBack: ((rule: Rule) => void) | undefined;
  isDisabled: boolean;
  isDirty: boolean;
}) {
  const hasOther = live !== undefined && rules.length > 1;
  const canBring = (r: Rule) =>
    r.status !== 'Live' && r.status !== 'Draft' && !(live && sameTerms(termsOf(r), termsOf(live)));
  const by = (did: string, utc: string | null, who: string | null) =>
    utc && (
      <span>
        {did} {when(utc)}, {who ?? ''}
      </span>
    );
  const columns: DataColumn<Rule>[] = [
    {
      id: 'number',
      header: 'Version',
      cell: (r) => `Version ${r.number}`,
      isRowHeader: true,
      phone: 'title',
      width: 7,
    },
    { id: 'status', header: 'Status', cell: (r) => <VersionMark status={r.status} />, phone: 'badge', width: 8 },
    // What the live one says stands at the top of the page, so another is told by what is not the same.
    hasOther
      ? {
          id: 'differs',
          header: `Unlike version ${live.number}, live now`,
          cell: (r) => (r.id === live.id ? '—' : ruleChanges(r, live, type).join('. ') || 'The same'),
          wraps: true,
          width: 14,
        }
      : { id: 'says', header: 'Rule', cell: ruleLine, wraps: true, width: 14 },
    {
      id: 'history',
      header: 'When, and by whom',
      cell: (r) => (
        <span className={styles.lines}>
          {by('Changed', r.lastEditedUtc, r.lastEditedBy)}
          {by('Live', r.wentLiveUtc, r.wentLiveBy) ?? <span>Never live</span>}
          {by('Ended', r.endedUtc, r.endedBy)}
        </span>
      ),
      wraps: true,
      width: 20,
    },
    ...(onBringBack && rules.some(canBring)
      ? [
          {
            id: 'back',
            header: 'Bring back',
            cell: (r: Rule) =>
              canBring(r) ? (
                <Button
                  isDisabled={isDisabled}
                  aria-label={`Bring back version ${r.number}`}
                  onPress={() => onBringBack(r)}
                >
                  Bring back
                </Button>
              ) : (
                '—'
              ),
            wraps: true,
            width: 8,
          },
        ]
      : []),
  ];
  const id = `${type.key}-versions`;
  return (
    <section aria-labelledby={id} className={shared.section}>
      <h2 id={id}>{prefix}Versions</h2>
      <DataTable
        label={`${prefix}Versions of the rule, newest first`}
        columns={columns}
        rows={[...rules]}
        rowKey={(r) => r.id}
      />
      {onBringBack && isDisabled && isDirty && rules.some(canBring) && (
        <p className={shared.note}>Save your changes first, or put the form back as it was, to bring a version back.</p>
      )}
    </section>
  );
}

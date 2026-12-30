// "Incoming data", on the connection's own page (roadmap 1G.0 PR 22, automatic acceptance): for each kind of data the connection
// brings, whether a person answers it in Incoming review (Off) or the clean ones go in by themselves (On). Someone who may
// turn connections on sets it. Turning a kind on asks first, since nobody then looks before a report changes; turning it off
// does not. Where the agency requires a second person, a change that accepts more waits until someone else confirms it.
// Since PR 23 a kind can also be on trial (the engine decides, keeps its decision and changes nothing), and the section shows
// what stopped the connection's acceptance, "Start again" and the limits it stops itself at (AcceptanceStop.tsx), what came
// together and waits for its count to be confirmed (AcceptanceBatches.tsx), and how large that may be unasked (FileRule.tsx).
import { useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { AcceptanceBatches } from './AcceptanceBatches';
import { LimitsPart, StoppedNotice } from './AcceptanceStop';
import {
  acceptanceQuery,
  confirmAcceptance,
  confirmAcceptanceLimits,
  confirmFileRule,
  putAwayAcceptanceNote,
  resumeAcceptance,
  setAcceptance,
  setAcceptanceLimits,
  setFileRule,
  takeBackAcceptanceLimits,
  takeBackAcceptanceProposal,
  takeBackFileRule,
  type Acceptance,
  type AcceptanceRule,
  type Connection,
} from './api';
import { FileRulePart } from './FileRule';
import styles from './interfaces.module.css';

/** A change of a rule on its way: what the server answered, and the words that tell it. */
export type AcceptanceSend = () => Promise<{ acceptance: Acceptance; notice: string }>;

type Option = AcceptanceRule['options'][number];

/** What stands in an option's box: whether it differs from what is stored, and its number where the kind takes it. */
function readTyped(option: Option, text: string): { changed: boolean; value: number | undefined } {
  const typed = /^\d+$/.test(text.trim()) ? Number(text.trim()) : undefined;
  return {
    changed: text.trim() !== String(option.value),
    value: typed !== undefined && typed >= option.minimum && typed <= option.maximum ? typed : undefined,
  };
}

const positionWords: Record<AcceptanceRule['position'], string> = {
  Off: 'Off: a person decides each one',
  Trial: 'On trial: decided, and left for a person',
  On: 'On: clean ones are accepted automatically',
};

const positionProposed: Record<AcceptanceRule['position'], string> = {
  Off: 'leave each one to a person',
  Trial: 'put it on trial',
  On: 'turn it on',
};

const optionText = (option: Option) => `${option.name.toLowerCase()} ${option.value} ${option.unit}`;

/** What a proposal would change, in the page's words. */
function proposed(rule: AcceptanceRule): string {
  const waiting = rule.proposal;
  if (!waiting) return '';
  const parts: string[] = [];
  if (waiting.position !== rule.position) parts.push(positionProposed[waiting.position]);
  for (const option of waiting.options) {
    const standing = rule.options.find((o) => o.key === option.key);
    if (standing?.value !== option.value) parts.push(`set the ${optionText(option)}`);
  }
  return parts.length > 0 ? parts.join(', and ') : 'keep it as it is';
}

export function AcceptingSection({
  connection,
  isBusy,
  when,
  onChange,
}: {
  connection: Connection;
  /** While a change of the connection is on its way. */
  isBusy: boolean;
  /** A stored instant in the agency's time. */
  when: (utc: string) => string;
  /** Sends a change of a rule; the page tells what became of it. */
  onChange: (send: AcceptanceSend, refused: string) => void;
}) {
  const user = useCurrentUser();
  const acceptance = useQuery(acceptanceQuery(connection.id));
  // The rule as the question was opened on it, with what was typed in its boxes and not saved: a change made meanwhile is
  // refused, not confirmed unseen.
  const [asking, setAsking] = useState<{ rule: AcceptanceRule; typed?: Record<string, number> }>();

  if (acceptance.error)
    return (
      <ProblemMessage error={acceptance.error} action="Could not load what this connection accepts automatically" />
    );
  const data = acceptance.data;
  // A connection that brings in nothing to accept has no such part.
  if (!data || (data.kinds.length === 0 && !data.stopped)) return null;

  const canChange = hasPermission(user, Permissions.interfaceActivate) && !data.retired;
  const canReview = hasPermission(user, Permissions.interfaceReview);
  const anyOn = data.kinds.some((k) => k.position === 'On');
  const anyAsked = data.kinds.some((k) => k.position !== 'Off');
  const carried = data.kinds.some((k) => k.carriedOverFrom !== null);
  // The agency setting only started drafts: what is stricter for corrections is news to the checkbox's connections alone.
  const carriedCorrections = data.kinds.some((k) => k.carriedOverFrom === 'Checkbox');
  const id = connection.id;

  const set = (rule: AcceptanceRule, position: AcceptanceRule['position'], options?: Record<string, number>) =>
    onChange(
      async () => {
        const answer = await setAcceptance(id, rule.kind, position, rule.revision, options);
        const now = { On: 'on', Off: 'off', Trial: 'on trial' }[position];
        const what = position === rule.position ? `${rule.name}: saved.` : `${rule.name} is ${now}.`;
        return {
          acceptance: answer.acceptance,
          notice:
            answer.outcome === 'Proposed'
              ? `${rule.name}: proposed. It takes effect when a second person confirms it.`
              : what,
        };
      },
      position === 'On' && rule.position !== 'On' ? `Could not turn on ${rule.name}` : `Could not change ${rule.name}`,
    );

  return (
    <section aria-labelledby="accepting-title" className={styles.section}>
      <h2 id="accepting-title">Incoming data</h2>
      {data.stopped && (
        <StoppedNotice
          stop={data.stop}
          stoppedUtc={data.stoppedUtc}
          canChange={canChange}
          readsIncoming={canReview}
          isBusy={isBusy}
          when={when}
          onResume={(reason) =>
            onChange(async () => {
              const { acceptance: started, batch } = await resumeAcceptance(id, reason);
              return {
                acceptance: started,
                notice: batch
                  ? 'Automatic acceptance is started again. What waited is listed under Incoming data: confirm its count, or leave it to a person.'
                  : 'Automatic acceptance is started again.',
              };
            }, 'Could not start automatic acceptance again')
          }
        />
      )}
      {carried && (
        <StatusMessage
          kind="info"
          title="Carried over by the upgrade"
          actions={
            canChange ? (
              <Button
                isDisabled={isBusy}
                onPress={() =>
                  onChange(
                    async () => ({ acceptance: await putAwayAcceptanceNote(id), notice: 'The note is put away.' }),
                    'Could not put the note away',
                  )
                }
              >
                Put this note away
              </Button>
            ) : undefined
          }
        >
          {carriedCorrections ? (
            <>
              <p>
                This connection accepted incoming data automatically before the upgrade, and still does, by the kinds
                below. Three things are stricter now:
              </p>
              <ul>
                <li>
                  A correction of a restricted report, of a report under a nondisclosure order, or of the report of a
                  call about a child waits for a person or is left. Before, a connected system’s went in.
                </li>
                <li>
                  A correction that moves a time by more than the hours set below, a fourth correction of one report in
                  a day, a corrected number that is in use, and a second draft for one officer at one address within 30
                  minutes wait for a person.
                </li>
                <li>
                  A correction of a report that is being edited is tried again for as long as your agency has set before
                  it waits. Before, it waited at the first look.
                </li>
              </ul>
            </>
          ) : (
            <p>
              Your agency had draft reports started from calls before the upgrade, by a setting for the whole agency.
              This connection still starts them, and it is set here now. One thing is stricter: a second draft for one
              officer at one address within 30 minutes waits for a person.
            </p>
          )}
        </StatusMessage>
      )}
      <AcceptanceBatches connectionId={id} stopped={data.stopped} when={when} />
      {(data.week.accepted > 0 || data.week.leftToPerson > 0 || data.week.undone > 0) && (
        <p>
          In the last 7 days: <strong>{data.week.accepted.toLocaleString('en-US')}</strong> accepted automatically,{' '}
          <strong>{data.week.leftToPerson.toLocaleString('en-US')}</strong> left to a person,{' '}
          <strong>{data.week.undone.toLocaleString('en-US')}</strong> undone.
        </p>
      )}
      {!anyOn && !data.stopped && data.kinds.length > 0 && (
        <p>Nothing is accepted automatically: a person accepts or rejects each one in Incoming review.</p>
      )}
      {data.secondPersonRequired && canChange && (
        <p className={styles.note}>
          Your agency requires a second person: a change that accepts more waits until someone else confirms it.
        </p>
      )}
      <ul className={styles.rules}>
        {data.kinds.map((rule) => (
          <Rule
            // An option stored or proposed starts its box again from what is stored. Any other change of the rule, such as
            // turning it off, leaves what somebody is typing.
            key={[rule.kind, ...rule.options.map((o) => o.value), rule.proposal?.proposedAtUtc].join(':')}
            rule={rule}
            canChange={canChange}
            isBusy={isBusy}
            when={when}
            onTurnOn={(typed) => setAsking({ rule, typed })}
            onTurnOff={() => set(rule, 'Off')}
            onTrial={() => set(rule, 'Trial')}
            onOption={(key, value) => set(rule, rule.position, { [key]: value })}
            onConfirm={() =>
              onChange(
                async () => ({
                  acceptance: await confirmAcceptance(id, rule.kind, rule.revision),
                  notice: `${rule.name}: confirmed. It is in effect now.`,
                }),
                `Could not confirm ${rule.name}`,
              )
            }
            onTakeBack={() =>
              onChange(
                async () => ({
                  acceptance: await takeBackAcceptanceProposal(id, rule.kind, rule.revision),
                  notice: `${rule.name}: what was proposed is taken back.`,
                }),
                `Could not take back what was proposed for ${rule.name}`,
              )
            }
          />
        ))}
      </ul>
      {/* The limits matter once something is accepted or tried; before that they take no room. */}
      {(anyAsked || data.stopped || data.limits.proposal) && (
        <LimitsPart
          // Limits stored or proposed start the boxes again from what is stored.
          key={[data.limits.revision, data.limits.hourlyLimit, data.limits.overruledLimit].join(':')}
          limits={data.limits}
          secondPersonRequired={data.secondPersonRequired}
          canChange={canChange}
          isBusy={isBusy}
          when={when}
          onSave={(hourly, overruled) =>
            onChange(async () => {
              const answer = await setAcceptanceLimits(id, hourly, overruled, data.limits.revision);
              return {
                acceptance: answer.acceptance,
                notice:
                  answer.outcome === 'Proposed'
                    ? 'The limits are proposed. A higher limit takes effect when a second person confirms it.'
                    : 'The limits are saved.',
              };
            }, 'Could not save the limits')
          }
          onConfirm={() =>
            onChange(
              async () => ({
                acceptance: await confirmAcceptanceLimits(id, data.limits.revision),
                notice: 'The limits are confirmed. They are in effect now.',
              }),
              'Could not confirm the limits',
            )
          }
          onTakeBack={() =>
            onChange(
              async () => ({
                acceptance: await takeBackAcceptanceLimits(id, data.limits.revision),
                notice: 'The limits that were proposed are taken back.',
              }),
              'Could not take back the limits that were proposed',
            )
          }
        />
      )}
      {(anyAsked || data.stopped || data.files.proposal) && (
        <FileRulePart
          key={[data.files.revision, data.files.anySize, data.files.largestUnasked].join(':')}
          rule={data.files}
          secondPersonRequired={data.secondPersonRequired}
          canChange={canChange}
          isBusy={isBusy}
          when={when}
          onSave={(anySize, largest) =>
            onChange(async () => {
              const answer = await setFileRule(id, anySize, largest, data.files.revision);
              return {
                acceptance: answer.acceptance,
                notice:
                  answer.outcome === 'Proposed'
                    ? 'The size is proposed. It takes effect when a second person confirms it.'
                    : 'The size is saved. It holds for what comes from now.',
              };
            }, 'Could not save the size')
          }
          onConfirm={() =>
            onChange(
              async () => ({
                acceptance: await confirmFileRule(id, data.files.revision),
                notice: 'The size is confirmed. It holds for what comes from now.',
              }),
              'Could not confirm the size',
            )
          }
          onTakeBack={() =>
            onChange(
              async () => ({
                acceptance: await takeBackFileRule(id, data.files.revision),
                notice: 'The size that was proposed is taken back.',
              }),
              'Could not take back the size that was proposed',
            )
          }
        />
      )}
      {anyOn && (
        <>
          <p className={styles.note}>
            What cannot be accepted cleanly still waits for a person, with the reason: a call with no officer matched
            here, a restricted report, or a report that is in review, approved or closed, or where a person turned down
            or changed an earlier correction.
          </p>
          {canReview && (
            <Link className="standaloneLink" to="/incoming" search={{}}>
              Open Incoming review
            </Link>
          )}
        </>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={`Accept ${asking?.rule.name.toLowerCase() ?? 'them'} from ${connection.name} automatically?`}
        confirmLabel={data.secondPersonRequired ? 'Propose it' : 'Accept automatically'}
        cancelLabel="Keep a person checking"
        confirmVariant="primary"
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          if (asking) set(asking.rule, 'On', asking.typed);
          setAsking(undefined);
        }}
      >
        <p>{asking?.rule.sentence} No one checks them first. No report is approved by this.</p>
        {asking?.rule.options.map((option) => (
          <p key={option.key}>
            {option.name}: <strong>{asking.typed?.[option.key] ?? option.value}</strong> {option.unit}. A larger change
            waits for a person.
          </p>
        ))}
        <p>
          What cannot be accepted cleanly waits in Incoming review. What is there now stays until a person answers it or
          dispatch sends something new about the call. Each automatic change is logged and can be undone.
        </p>
        {data.secondPersonRequired && (
          <p>Your agency requires a second person: it takes effect when someone else confirms it, within 7 days.</p>
        )}
        {asking?.rule.proposal && <p>It replaces what waits for a second person now: {proposed(asking.rule)}.</p>}
      </ConfirmDialog>
    </section>
  );
}

function Rule({
  rule,
  canChange,
  isBusy,
  when,
  onTurnOn,
  onTurnOff,
  onTrial,
  onOption,
  onConfirm,
  onTakeBack,
}: {
  rule: AcceptanceRule;
  canChange: boolean;
  isBusy: boolean;
  when: (utc: string) => string;
  /** With what is typed in its boxes and not saved, or nothing where they stand as stored. */
  onTurnOn: (typed?: Record<string, number>) => void;
  onTurnOff: () => void;
  /** The engine decides and keeps its decision; nothing is accepted. It takes effect at once and needs no second person. */
  onTrial: () => void;
  onOption: (key: string, value: number) => void;
  onConfirm: () => void;
  onTakeBack: () => void;
}) {
  const waiting = rule.proposal;
  const [texts, setTexts] = useState<Record<string, string>>({});
  const textOf = (option: Option) => texts[option.key] ?? String(option.value);
  const unsaved = rule.options
    .map((option) => ({ key: option.key, ...readTyped(option, textOf(option)) }))
    .filter((o) => o.changed);
  const doesNotFit = unsaved.some((o) => o.value === undefined);
  const turnOn = () =>
    onTurnOn(unsaved.length > 0 ? Object.fromEntries(unsaved.map((o) => [o.key, o.value as number])) : undefined);
  return (
    <li className={styles.rule}>
      <div className={styles.ruleHead}>
        <h3>{rule.name}</h3>
        <span className={rule.position === 'On' ? styles.ruleOn : styles.ruleOff}>{positionWords[rule.position]}</span>
      </div>
      <p className={styles.note}>{rule.sentence}</p>
      {rule.position === 'Trial' && (
        <p className={styles.note}>
          On trial, each one is decided as it would be when on, and the decision is kept. Nothing is accepted, and
          Incoming review does not show what was decided, so the people answering there are a fair check on it.
        </p>
      )}
      {rule.changedBy && rule.changedAtUtc && (
        <p className={styles.note}>
          Set by <strong>{rule.changedBy}</strong> on {when(rule.changedAtUtc)}.
        </p>
      )}
      {rule.options.map((option) => (
        <OptionBox
          key={option.key}
          option={option}
          text={textOf(option)}
          onText={(text) => setTexts((held) => ({ ...held, [option.key]: text }))}
          canChange={canChange}
          isBusy={isBusy}
          onSave={(value) => onOption(option.key, value)}
        />
      ))}
      {canChange && (
        <div className={styles.actions}>
          {/* While turning it on waits for its second person, there is only that to confirm or take back. */}
          {rule.position !== 'On' && waiting?.position !== 'On' && (
            <Button isDisabled={isBusy || doesNotFit} onPress={turnOn} aria-label={`Turn on ${rule.name}`}>
              Turn on
            </Button>
          )}
          {rule.position !== 'Trial' && (
            <Button
              isDisabled={isBusy || doesNotFit}
              onPress={onTrial}
              // The name a screen reader says holds the words on the button, so that speech control finds it by them.
              aria-label={rule.position === 'On' ? `Back to a trial of ${rule.name}` : `Try it first: ${rule.name}`}
            >
              {rule.position === 'On' ? 'Back to a trial' : 'Try it first'}
            </Button>
          )}
          {rule.position !== 'Off' && (
            <Button isDisabled={isBusy} onPress={onTurnOff} aria-label={`Turn off ${rule.name}`}>
              Turn off
            </Button>
          )}
        </div>
      )}
      {waiting && (
        <StatusMessage
          kind="info"
          title={`Waiting for a second person: ${proposed(rule)}`}
          actions={
            canChange ? (
              <>
                {!waiting.proposedByMe && !waiting.matchingChanged && (
                  <Button variant="primary" isDisabled={isBusy} onPress={onConfirm} aria-label={`Confirm ${rule.name}`}>
                    Confirm
                  </Button>
                )}
                <Button isDisabled={isBusy} onPress={onTakeBack} aria-label={`Take back ${rule.name}`}>
                  Take back
                </Button>
              </>
            ) : undefined
          }
        >
          <p>
            Proposed by <strong>{waiting.proposedBy}</strong> on {when(waiting.proposedAtUtc)}. Until someone else
            confirms it the kind stays as it is. Unconfirmed, it lapses on {when(waiting.lapsesUtc)}. Any other change
            of this kind made before then replaces it.
          </p>
          {waiting.matchingChanged ? (
            <p>
              The matching of its fields changed since it was proposed, so it can no longer be confirmed. Take it back
              and propose it again.
            </p>
          ) : (
            waiting.proposedByMe && canChange && <p>You proposed it, so someone else confirms it.</p>
          )}
        </StatusMessage>
      )}
    </li>
  );
}

/** A number a kind is accepted within, such as how far a corrected time may move the report's. */
function OptionBox({
  option,
  text,
  onText,
  canChange,
  isBusy,
  onSave,
}: {
  option: Option;
  /** What stands in the box. */
  text: string;
  onText: (text: string) => void;
  canChange: boolean;
  isBusy: boolean;
  onSave: (value: number) => void;
}) {
  const { changed, value } = readTyped(option, text);
  useReportUnsaved(canChange && changed);
  if (!canChange)
    return (
      <p>
        {option.name}: <strong>{option.value}</strong> {option.unit}
      </p>
    );
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isBusy && changed && value !== undefined) onSave(value);
  };
  return (
    <form aria-label={option.name} className={styles.ruleOption} onSubmit={submit} noValidate>
      <TextField
        label={`${option.name} (${option.unit})`}
        description={`${option.minimum} to ${option.maximum}. ${option.default} unless changed. A larger change waits for a person.`}
        value={text}
        onChange={onText}
        inputMode="numeric"
        maxLength={3}
        spellCheck={false}
        error={
          changed && value === undefined
            ? `Enter a whole number from ${option.minimum} to ${option.maximum}.`
            : undefined
        }
      />
      <Button type="submit" isDisabled={isBusy || !changed || value === undefined}>
        Save
      </Button>
    </form>
  );
}

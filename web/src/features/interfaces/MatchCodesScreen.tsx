// The code crosswalk (roadmap 1G.0 PR 7; D9): for each of our code lists a connection's messages use, the other system's codes
// and what each means here. Codes with no answer come first: they hold every message that carries one. They come from
// messages and, for whoever may open it, from the stored sample, so codes can be answered before the first message arrives.
// Answers are chosen down the page and saved together, one request each; each takes effect for the next message. There is no
// "answer them all": a person answers each code, because an answer can decide who sees a call (D11).
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Plus } from 'lucide-react';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { Form } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { StickyActions } from '../../components/StickyActions';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import {
  answerRequest,
  answerText,
  choiceOf,
  choicesOf,
  listNotes,
  rowKey,
  unansweredOf,
  valueMaxLength,
  valueProblem,
  type Staged,
  type Unanswered,
} from './codes';
import { ConnectionPage, type PageParts } from './ConnectionPage';
import { UnderConnection } from './InterfaceParts';
import {
  answerCode,
  codesChanged,
  crosswalksQuery,
  previewQuery,
  type Crosswalk,
  type CrosswalkEntry,
  type Mapping,
} from './mappingApi';
import { ReadProblem } from './ReadProblem';
import { useMapping, type MatchSearch } from './useMapping';
import styles from './matching.module.css';

/** The list whose answers still count once a connection is retired: who sees the calls it brought (CallForServiceMessage.TypeListKey). */
const callTypeList = 'call-type';

/** Rows shown at first, and how many more each time: a drop-down is a list of every choice, and there can be hundreds of codes. */
const pageOf = 25;

export function MatchCodesScreen({ connectionId, search }: { connectionId: string; search: MatchSearch }) {
  return (
    <ConnectionPage connectionId={connectionId} title="Match codes">
      {(parts) => <MatchCodes {...parts} search={search} />}
    </ConnectionPage>
  );
}

function MatchCodes({ connection, when, search }: PageParts & { search: MatchSearch }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canConfigure = hasPermission(user, Permissions.interfaceConfigure);
  const canOpen = canConfigure && hasPermission(user, Permissions.interfaceContent);
  const crosswalks = useQuery(crosswalksQuery(connection.id));
  const { version, mapping, isLoading, error: mappingError } = useMapping(connection, search);
  const hasSample = canOpen && connection.status !== 'Retired' && mapping !== undefined && mapping.sample !== null;
  const preview = useQuery({ ...previewQuery(connection.id, mapping ?? noMapping), enabled: hasSample });
  // While a stored sample is not read (still, by failure, or because the reader may not), a list with nothing from messages
  // may still have codes to answer: it never says it has none.
  const isSampleKnown =
    connection.status === 'Retired' ||
    (!isLoading && (!version || (mapping !== undefined && (!mapping.sample || preview.data !== undefined))));
  const inSample = (hasSample && preview.data?.unmatchedCodes) || [];

  const [staged, setStaged] = useState<ReadonlyMap<string, Staged>>(new Map());
  const [refusals, setRefusals] = useState<ReadonlyMap<string, string>>(new Map());
  const [isSaving, setIsSaving] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const outcomeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (notice || problem) focusAfterDialog(() => outcomeRef.current);
  }, [notice, problem]);
  const blocker = useUnsavedGuard(staged.size > 0);

  const stage = (row: Staged, saved: string) => {
    setNotice(undefined);
    setStaged((before) => {
      const next = new Map(before);
      if (row.choice === saved) next.delete(row.key);
      else next.set(row.key, row);
      return next;
    });
    setRefusals((before) => {
      if (!before.has(row.key)) return before;
      const next = new Map(before);
      next.delete(row.key);
      return next;
    });
  };

  const save = async () => {
    if (isSaving) return;
    setIsSaving(true);
    setNotice(undefined);
    setProblem(undefined);
    const left = new Map(staged);
    const refused = new Map<string, string>();
    let stopped: unknown;
    let firstRefusal: unknown;
    // One after the other: each answer moves the connection's row, so two at once would refuse each other.
    for (const row of staged.values()) {
      try {
        await answerCode(connection.id, row.listKey, answerRequest(row));
        left.delete(row.key);
      } catch (e) {
        // Nor one of a page whose session moved to another agency: nothing ran, and what was chosen is kept for the way back.
        if (!isProblem(e) || e.status === 401 || e.status >= 500 || e.code === ProblemCodes.agencyChanged) {
          stopped = e;
          break;
        }
        refused.set(row.key, e.message);
        firstRefusal ??= e;
        // Someone else changed it meanwhile: this answer was made on what no longer stands, so it is not kept to be sent again.
        if (e.status === 409) left.delete(row.key);
      }
    }
    const done = staged.size - new Set([...left.keys(), ...refused.keys()]).size;
    await codesChanged(queryClient, connection.id);
    setStaged(left);
    setRefusals(refused);
    setIsSaving(false);
    if (done > 0)
      setNotice(
        `${done === 1 ? '1 answer is' : `${done} answers are`} saved.${refused.size ? ` ${refused.size === 1 ? '1 was' : `${refused.size} were`} not: see the list.` : ''}`,
      );
    if (stopped) setProblem(stopped);
    // Each row says its own; the first refusal is told here, so a save that did nothing never passes unseen.
    else if (done === 0) setProblem(firstRefusal);
  };

  return (
    <UnderConnection connection={connection}>
      <PageHeader
        eyebrow={connection.name}
        title="Match codes"
        meta="What each of the other system’s codes means here"
      />
      {(notice || problem !== undefined) && (
        <div ref={outcomeRef} tabIndex={-1}>
          {notice && (
            <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)}>
              <p>They count from the next message on. A message already held stays held until it is processed again.</p>
            </StatusMessage>
          )}
          {problem !== undefined && (
            <ProblemMessage
              error={problem}
              action="Could not save the answers"
              onDismiss={() => setProblem(undefined)}
            />
          )}
        </div>
      )}
      <p className={styles.note}>
        A message with a code nobody has answered is held for a person. Nothing is ever put under “other”.
      </p>
      {canConfigure && !canOpen && (
        <p className={styles.note}>
          Answering a code takes the permission to open what a message carries, because the codes came from messages.
        </p>
      )}
      {canOpen && connection.status !== 'Retired' && !mapping && mappingError && (
        <ProblemMessage error={mappingError} action="Could not look for codes in the sample" />
      )}
      {hasSample && (
        <ReadProblem
          key={`${mapping.version.id} ${mapping.version.revision} ${mapping.sample?.id}`}
          query={preview}
          action="Could not read the codes in the sample"
          focusAfter={() => document.getElementById(titleIdOf(crosswalks.data?.[0]?.listKey))}
        />
      )}
      {hasSample && preview.data && preview.data.unmatchedCodeCount > preview.data.unmatchedCodes.length && (
        <p className={styles.note}>
          The sample has {preview.data.unmatchedCodeCount.toLocaleString('en-US')} codes with no answer; the{' '}
          {preview.data.unmatchedCodes.length} it holds most of are listed.
        </p>
      )}
      {crosswalks.error ? (
        <ProblemMessage error={crosswalks.error} action="Could not load the codes" />
      ) : !crosswalks.data ? (
        <p role="status">Loading the codes…</p>
      ) : (
        crosswalks.data.map((list) => (
          <CodeList
            key={list.listKey}
            list={list}
            unanswered={unansweredOf(list, inSample)}
            isSampleKnown={isSampleKnown}
            canAnswer={
              canOpen &&
              connection.connectorAvailable &&
              (connection.status !== 'Retired' || list.listKey === callTypeList)
            }
            staged={staged}
            refusals={refusals}
            isSaving={isSaving}
            when={when}
            onStage={stage}
          />
        ))
      )}
      {canOpen && (
        <StickyActions>
          <div className={styles.bar}>
            <span role="status">
              {staged.size > 0 && `${staged.size} ${staged.size === 1 ? 'answer' : 'answers'} not saved`}
            </span>
            {staged.size > 0 && (
              <Button
                isDisabled={isSaving}
                onPress={() => {
                  setStaged(new Map());
                  setRefusals(new Map());
                }}
              >
                Clear what I chose
              </Button>
            )}
            <Button variant="primary" isPending={isSaving} isDisabled={staged.size === 0} onPress={() => void save()}>
              Save answers
            </Button>
          </div>
        </StickyActions>
      )}
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave without saving"
        cancelLabel="Stay"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        <p>The answers you chose are not saved.</p>
      </ConfirmDialog>
    </UnderConnection>
  );
}

/** Stands in where no version is there to run; its query is never enabled. */
const noMapping = { version: { id: '', revision: 0 }, sample: null } as unknown as Mapping;

const titleIdOf = (listKey: string | undefined) => `codes-${listKey}`;

interface ListProps {
  list: Crosswalk;
  unanswered: Unanswered[];
  /** False while the sample's codes are still read, or could not be. */
  isSampleKnown: boolean;
  canAnswer: boolean;
  staged: ReadonlyMap<string, Staged>;
  refusals: ReadonlyMap<string, string>;
  isSaving: boolean;
  when: (utc: string) => string;
  /** `saved` is the choice the value has now: choosing it again leaves nothing to save. */
  onStage: (row: Staged, saved: string) => void;
}

function CodeList({
  list,
  unanswered,
  isSampleKnown,
  canAnswer,
  staged,
  refusals,
  isSaving,
  when,
  onStage,
}: ListProps) {
  const [shown, setShown] = useState(pageOf);
  const [answeredShown, setAnsweredShown] = useState(pageOf);
  const [changing, setChanging] = useState<ReadonlySet<string>>(new Set());
  const [isAdding, setIsAdding] = useState(false);
  const titleId = titleIdOf(list.listKey);
  const hidden = list.entries.filter((e) => e.valueHidden).length;
  const answered = list.entries.filter((e) => e.disposition !== 'NoneYet' && e.theirValue !== null);
  // One added by hand and not saved yet has no row of its own in what the server gave.
  const known = new Set([
    ...unanswered.map((u) => u.key),
    ...answered.map((e) => rowKey(list.listKey, e.theirValue ?? '')),
  ]);
  const added = [...staged.values()].filter((s) => s.listKey === list.listKey && !known.has(s.key));
  const note = listNotes[list.listKey];

  return (
    <section aria-labelledby={titleId} className={styles.section}>
      <div className={styles.head}>
        <h2 id={titleId} tabIndex={-1}>
          {list.name}
        </h2>
        <p className={styles.note}>
          {unanswered.length + hidden === 0
            ? isSampleKnown
              ? 'No code is waiting for an answer'
              : 'No code from a message is waiting for an answer'
            : `${(unanswered.length + hidden).toLocaleString('en-US')} ${unanswered.length + hidden === 1 ? 'code' : 'codes'} with no answer`}
          {`, ${answered.length.toLocaleString('en-US')} answered`}
        </p>
      </div>
      {note && <p className={styles.note}>{note}</p>}
      {hidden > 0 && (
        <p className={styles.note}>
          {hidden === 1 ? '1 code is' : `${hidden} codes are`} not shown: seeing them takes the permission to open what
          a message carries.
        </p>
      )}
      {unanswered.length + added.length > 0 && (
        <>
          <h3>No answer yet</h3>
          <ul className={styles.rows} aria-label={`${list.name}: codes with no answer`}>
            {added.map((s) => (
              <CodeRow
                key={s.key}
                list={list}
                theirValue={s.theirValue}
                about="Added by you, not saved yet"
                choice={s.choice}
                refusal={refusals.get(s.key)}
                canAnswer={canAnswer}
                isSaving={isSaving}
                onChoose={(choice) => onStage({ ...s, choice }, 'NoneYet')}
              />
            ))}
            {unanswered.slice(0, shown).map((u) => (
              <CodeRow
                key={u.key}
                list={list}
                theirValue={u.theirValue}
                about={whereMet(u, when)}
                choice={staged.get(u.key)?.choice ?? 'NoneYet'}
                refusal={refusals.get(u.key)}
                canAnswer={canAnswer}
                isSaving={isSaving}
                onChoose={(choice) =>
                  onStage(
                    {
                      key: u.key,
                      listKey: list.listKey,
                      theirValue: u.theirValue,
                      choice,
                      expectedRevision: u.entry?.revision ?? null,
                    },
                    'NoneYet',
                  )
                }
              />
            ))}
          </ul>
          <More shown={shown} total={unanswered.length} onMore={() => setShown(shown + pageOf)} />
        </>
      )}
      {canAnswer && (
        <div className={styles.actions}>
          <Button isDisabled={isSaving} aria-label={`Add a code to ${list.name}`} onPress={() => setIsAdding(true)}>
            <Plus aria-hidden="true" />
            Add a code
          </Button>
        </div>
      )}
      {answered.length > 0 && (
        <>
          <h3>Answered</h3>
          <ul className={styles.rows} aria-label={`${list.name}: codes answered`}>
            {answered.slice(0, answeredShown).map((e) => (
              <AnsweredRow
                key={e.id}
                list={list}
                entry={e}
                isChanging={changing.has(e.id)}
                staged={staged.get(rowKey(list.listKey, e.theirValue ?? ''))}
                refusal={refusals.get(rowKey(list.listKey, e.theirValue ?? ''))}
                canAnswer={canAnswer}
                isSaving={isSaving}
                when={when}
                onChange={() => setChanging(new Set([...changing, e.id]))}
                onStage={onStage}
              />
            ))}
          </ul>
          <More shown={answeredShown} total={answered.length} onMore={() => setAnsweredShown(answeredShown + pageOf)} />
        </>
      )}
      {isAdding && (
        <AddCode
          list={list}
          onCancel={() => setIsAdding(false)}
          onAdd={(theirValue, choice) => {
            const row = unanswered.find((u) => u.key === rowKey(list.listKey, theirValue));
            onStage(
              {
                key: rowKey(list.listKey, theirValue),
                listKey: list.listKey,
                theirValue: row?.theirValue ?? theirValue.trim(),
                choice,
                expectedRevision: row?.entry?.revision ?? null,
              },
              'NoneYet',
            );
            setIsAdding(false);
          }}
        />
      )}
    </section>
  );
}

function whereMet(u: Unanswered, when: (utc: string) => string): string {
  const parts = [
    u.entry?.timesHeld
      ? `Held ${u.entry.timesHeld.toLocaleString('en-US')} ${u.entry.timesHeld === 1 ? 'message' : 'messages'}${u.entry.lastHeldUtc ? `, last on ${when(u.entry.lastHeldUtc)}` : ''}`
      : u.entry && 'Put back to no answer',
    u.inSample > 0 && `In ${u.inSample.toLocaleString('en-US')} ${u.inSample === 1 ? 'item' : 'items'} of the sample`,
  ].filter(Boolean);
  return parts.join('. ');
}

function More({ shown, total, onMore }: { shown: number; total: number; onMore: () => void }) {
  if (total <= shown) return null;
  return (
    <div className={styles.actions}>
      <Button onPress={onMore}>Show {Math.min(pageOf, total - shown)} more</Button>
      <span className={styles.note}>
        {shown} of {total.toLocaleString('en-US')} shown
      </span>
    </div>
  );
}

function CodeRow({
  list,
  theirValue,
  about,
  choice,
  refusal,
  canAnswer,
  isSaving,
  entry,
  onChoose,
}: {
  list: Crosswalk;
  theirValue: string;
  about: string;
  choice: string;
  refusal: string | undefined;
  canAnswer: boolean;
  isSaving: boolean;
  /** The answer it has, which stays a choice even where it is no longer offered. */
  entry?: CrosswalkEntry;
  onChoose: (choice: string) => void;
}) {
  return (
    <li className={styles.codeRow}>
      <div className={styles.ours}>
        <p className={styles.code}>{theirValue}</p>
        <p>{about}</p>
      </div>
      <div className={styles.theirs}>
        {canAnswer ? (
          <SelectField
            id={entry && answerId(entry)}
            label={`Answer for “${theirValue}”`}
            options={choicesOf(list, entry)}
            selectedKey={choice}
            onSelectionChange={onChoose}
            isDisabled={isSaving}
            error={refusal}
          />
        ) : (
          <p>No answer yet</p>
        )}
      </div>
    </li>
  );
}

const answerId = (entry: CrosswalkEntry) => `answer-${entry.id}`;

function AnsweredRow({
  list,
  entry,
  isChanging,
  staged,
  refusal,
  canAnswer,
  isSaving,
  when,
  onChange,
  onStage,
}: {
  list: Crosswalk;
  entry: CrosswalkEntry;
  isChanging: boolean;
  staged: Staged | undefined;
  refusal: string | undefined;
  canAnswer: boolean;
  isSaving: boolean;
  when: (utc: string) => string;
  onChange: () => void;
  onStage: ListProps['onStage'];
}) {
  const theirValue = entry.theirValue ?? '';
  const about = entry.answeredUtc ? `${entry.answeredBy ?? ''}, ${when(entry.answeredUtc)}` : '';
  if ((isChanging || staged || refusal) && canAnswer)
    return (
      <CodeRow
        list={list}
        theirValue={theirValue}
        about={`Now: ${answerText(entry)}. ${about}`}
        choice={staged?.choice ?? choiceOf(entry)}
        refusal={refusal}
        canAnswer
        isSaving={isSaving}
        entry={entry}
        onChoose={(choice) =>
          onStage(
            {
              key: rowKey(list.listKey, theirValue),
              listKey: list.listKey,
              theirValue,
              choice,
              expectedRevision: entry.revision,
            },
            choiceOf(entry),
          )
        }
      />
    );
  return (
    <li className={styles.codeRow}>
      <div className={styles.ours}>
        <p className={styles.code}>{theirValue}</p>
        <p>{about}</p>
      </div>
      <div className={styles.answer}>
        <p>{answerText(entry)}</p>
        {canAnswer && (
          <Button
            variant="quiet"
            aria-label={`Change the answer for “${theirValue}”`}
            onPress={() => {
              onChange();
              // The button goes with its row: the drop-down that takes its place gets the focus.
              focusWhenPresent(() => document.getElementById(answerId(entry)));
            }}
          >
            Change
          </Button>
        )}
      </div>
    </li>
  );
}

function AddCode({
  list,
  onAdd,
  onCancel,
}: {
  list: Crosswalk;
  onAdd: (theirValue: string, choice: string) => void;
  onCancel: () => void;
}) {
  const [value, setValue] = useState('');
  const [choice, setChoice] = useState('');
  const [isChecked, setIsChecked] = useState(false);
  const wrong = valueProblem(value, list);
  return (
    <FormDialog isOpen title={`Add a code: ${list.name}`} onCancel={onCancel}>
      <Form
        id="add-code"
        label="Add a code"
        className={styles.dialogForm}
        onSubmit={(e) => {
          e.preventDefault();
          setIsChecked(true);
          if (!wrong && choice) onAdd(value, choice);
        }}
      >
        <p className={styles.note}>Answer a code you know the other system uses, before a message brings it.</p>
        <TextField
          label="Their code"
          help="Upper and lower case count as the same."
          value={value}
          onChange={setValue}
          maxLength={valueMaxLength}
          autoCapitalize="characters"
          spellCheck={false}
          isRequired
          error={isChecked ? wrong : undefined}
        />
        <SelectField
          label="Answer"
          placeholder="Choose one"
          isRequired
          options={choicesOf(list).filter((c) => c.id !== 'NoneYet')}
          {...(choice ? { selectedKey: choice } : {})}
          onSelectionChange={setChoice}
          error={isChecked && !choice ? 'Choose an answer.' : undefined}
        />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button variant="primary" type="submit">
            Add to the answers
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}

// How officers find a charge, as the agency sets it (post-MVP item 11; Documents/specs/charge-search.md): the charges it
// moved up the pickers, and the shorthand officers type in place of a name ("BMV"). A state with a supplied list
// (Texas) shows it, each line marked supplied, changed by the agency or the agency's own; a supplied line is changed
// or switched off, never deleted, and taking the agency's change off puts the supplied one back. Elsewhere the list
// starts empty and no state's codes or words are named. Reading needs charge.read; every change admin.charges, and
// the server refuses each itself. No count of use is shown: the pickers' order by use is the server's alone.
import { useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDown, ArrowUp, Pencil, Plus, Power, PowerOff, Trash2, Undo2 } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ChargePicker } from '../../components/ChargePicker';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { TextField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  addShorthand,
  chargeKeys,
  chargeSearchListQuery,
  moveChargeUp,
  orderMovedUp,
  removeSearchLine,
  saveShorthand,
  type ChargeSearchList,
  type ChargeShorthand,
  type MovedUpCharge,
} from './api';
import styles from './charges.module.css';

/** The most a shorthand's words hold and the most it finds (ChargeShorthand.MaxWordsLength, MaxFinds). */
export const shorthandWordsMax = 60;
export const shorthandFindsMax = 10;

/** What was typed in the "Finds" box, one on a line (commas and semicolons also part them). */
export function findsOf(text: string) {
  return text
    .split(/[\n,;]/)
    .map((line) => line.trim())
    .filter(Boolean);
}

const sourceWords: Record<string, string> = {
  supplied: 'Supplied',
  changed: 'Changed by the agency',
  own: 'Agency’s own',
};

type Editing = { kind: 'new' } | { kind: 'change'; line: ChargeShorthand };

export function ChargeSearchPanel({ canManage }: { canManage: boolean }) {
  const queryClient = useQueryClient();
  const list = useQuery(chargeSearchListQuery);
  const [editing, setEditing] = useState<Editing>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // The line whose change is being sent, so only one goes at a time.
  const [pending, setPending] = useState<string>();

  // The list, and the pickers' answers, which every change here alters.
  const refresh = () =>
    Promise.all(
      [chargeKeys.searchList, ['charges', 'search'] as const].map((queryKey) =>
        queryClient.invalidateQueries({ queryKey }),
      ),
    );

  // A pressed button may go with its line, or have nothing left to do: `focus` is where the keyboard goes on from then,
  // unless the person has gone elsewhere meanwhile.
  const run: Run = async (key, action, change, done, focus) => {
    if (pending !== undefined) return;
    const pressed = document.activeElement;
    let next = focus;
    setPending(key);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await change();
      setNotice(done);
    } catch (error) {
      setProblem({ error, action });
      next = pressed?.id || focus;
    } finally {
      await refresh();
      setPending(undefined);
      const now = document.activeElement;
      if (now === null || now === document.body || now === pressed)
        focusWhenPresent(() => {
          const target = document.getElementById(next);
          // Still disabled by the change: asked again on the next frame.
          if (target?.matches(':disabled')) return null;
          return target ?? document.getElementById(headingIds.panel);
        });
    }
  };

  return (
    <section className={styles.panel} aria-labelledby={headingIds.panel}>
      <h2 id={headingIds.panel} tabIndex={-1} className={styles.panelHeading}>
        How officers find a charge
      </h2>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
      {list.error ? (
        <ProblemMessage error={list.error} action="Could not load the shorthand and the charges moved up" />
      ) : !list.data ? (
        <p role="status">Loading…</p>
      ) : (
        <>
          <MovedUp list={list.data} canManage={canManage} pending={pending} run={run} />
          <Shorthands
            list={list.data}
            canManage={canManage}
            pending={pending}
            run={run}
            onAdd={() => setEditing({ kind: 'new' })}
            onChange={(line) => setEditing({ kind: 'change', line })}
          />
        </>
      )}
      {editing && list.data && (
        <ShorthandDialog
          list={list.data}
          line={editing.kind === 'change' ? editing.line : undefined}
          onCancel={() => setEditing(undefined)}
          onSaved={async (done) => {
            setEditing(undefined);
            setProblem(undefined);
            await refresh();
            setNotice(done);
          }}
        />
      )}
    </section>
  );
}

type Run = (key: string, action: string, change: () => Promise<unknown>, done: string, focus: string) => Promise<void>;

const headingIds = { panel: 'charge-search-heading', shorthand: 'charge-shorthand-heading' };
const movePickerId = 'move-charge-up';
const movedButtonId = (entryId: string, button: 'up' | 'down' | 'off') => `moved-${entryId}-${button}`;

/** A shorthand's words as the server tells them apart (ChargeShorthand.Normalize): a line keeps its place when the agency's takes a supplied one's. */
const shorthandKey = (s: ChargeShorthand) => s.words.toLowerCase().replace(/\./g, '').trim().replace(/\s+/g, ' ');
// Encoded, not simplified: an id takes no space, and "hit and run" and an agency's own "hit-and-run" are two lines.
const shorthandButtonId = (s: ChargeShorthand, button: 'change' | 'switch') =>
  `shorthand-${encodeURIComponent(shorthandKey(s))}-${button}`;

function MovedUp({
  list,
  canManage,
  pending,
  run,
}: {
  list: ChargeSearchList;
  canManage: boolean;
  pending: string | undefined;
  run: Run;
}) {
  const moved = list.movedUp;
  const swap = (from: number, to: number) => {
    const charge = moved[from];
    if (!charge) return;
    const ids = moved.map((m) => m.entryId).filter((id) => id !== charge.entryId);
    ids.splice(to, 0, charge.entryId);
    return run(
      `${charge.entryId}:${to < from ? 'up' : 'down'}`,
      'Could not change the order',
      () => orderMovedUp(ids),
      `“${charge.offenseName}” is now number ${to + 1}.`,
      // At the end of the list the button pressed can do no more: the other one is next.
      movedButtonId(charge.entryId, to < from ? (to === 0 ? 'down' : 'up') : to === moved.length - 1 ? 'up' : 'down'),
    );
  };
  // Where the keyboard goes when a charge is taken off: the one that takes its place, else the last, else the search.
  const nextAfter = (at: number) => {
    const next = moved[at + 1] ?? moved[at - 1];
    return next ? movedButtonId(next.entryId, 'off') : movePickerId;
  };
  const line = (m: MovedUpCharge) => [m.statute, m.stateCode ? `Code ${m.stateCode}` : undefined].filter(Boolean);

  return (
    <>
      <h3 className={styles.subHeading}>Charges moved up</h3>
      <p className={styles.note}>
        The pickers list the charges your agency uses most first, then these in this order
        {list.hasSuppliedList ? ', then a starting order of common charges.' : ', then the rest by name.'}
      </p>
      {moved.length === 0 ? (
        <p className={styles.note}>No charge is moved up.</p>
      ) : (
        <ol className={styles.movedUp} aria-label="Charges moved up">
          {moved.map((m, at) => (
            <li key={m.entryId} className={styles.movedUpRow}>
              <span className={styles.movedUpText}>
                <span className={styles.movedUpName}>{m.offenseName}</span>
                {line(m).length > 0 && <span className={styles.movedUpSub}>{line(m).join(' · ')}</span>}
                {m.chargeId === null && (
                  <span className={styles.badgeWarn}>Switched off, or no longer in the catalog</span>
                )}
              </span>
              {canManage && (
                <span className={styles.rowActions}>
                  <Button
                    id={movedButtonId(m.entryId, 'up')}
                    onPress={() => void swap(at, at - 1)}
                    isPending={pending === `${m.entryId}:up`}
                    isDisabled={at === 0 || (pending !== undefined && pending !== `${m.entryId}:up`)}
                  >
                    <ArrowUp aria-hidden="true" />
                    Up <span className="sr-only">{m.offenseName}</span>
                  </Button>
                  <Button
                    id={movedButtonId(m.entryId, 'down')}
                    onPress={() => void swap(at, at + 1)}
                    isPending={pending === `${m.entryId}:down`}
                    isDisabled={at === moved.length - 1 || (pending !== undefined && pending !== `${m.entryId}:down`)}
                  >
                    <ArrowDown aria-hidden="true" />
                    Down <span className="sr-only">{m.offenseName}</span>
                  </Button>
                  <Button
                    id={movedButtonId(m.entryId, 'off')}
                    onPress={() =>
                      void run(
                        m.entryId,
                        `Could not take off ${m.offenseName}`,
                        () => removeSearchLine(m.entryId),
                        `“${m.offenseName}” is no longer moved up.`,
                        nextAfter(at),
                      )
                    }
                    isPending={pending === m.entryId}
                    isDisabled={pending !== undefined && pending !== m.entryId}
                  >
                    <Trash2 aria-hidden="true" />
                    Take off <span className="sr-only">{m.offenseName}</span>
                  </Button>
                </span>
              )}
            </li>
          ))}
        </ol>
      )}
      {canManage && (
        <div className={styles.movedUpAdd}>
          <ChargePicker
            id={movePickerId}
            label="Move a charge up"
            effectiveOn={undefined}
            description="Choose a charge to put it after those already moved up."
            isChosen={(id) => moved.some((m) => m.chargeId === id)}
            onChoose={(charge) => {
              if (moved.some((m) => m.chargeId === charge.id)) return;
              void run(
                'move-up',
                `Could not move up ${charge.offenseName}`,
                () => moveChargeUp(charge.id),
                `“${charge.offenseName}” is moved up.`,
                movePickerId,
              );
            }}
          />
        </div>
      )}
    </>
  );
}

function Shorthands({
  list,
  canManage,
  pending,
  run,
  onAdd,
  onChange,
}: {
  list: ChargeSearchList;
  canManage: boolean;
  pending: string | undefined;
  run: Run;
  onAdd: () => void;
  onChange: (line: ChargeShorthand) => void;
}) {
  // Off: a supplied line gets a line of the agency's that only switches it off; the agency's own keeps what it finds.
  const switchOff = (s: ChargeShorthand) =>
    run(
      shorthandKey(s),
      `Could not switch off “${s.words}”`,
      () => (s.entryId ? saveShorthand(s.entryId, s.finds, false) : addShorthand(s.words, [], false)),
      `“${s.words}” is switched off: the pickers find nothing by it.`,
      shorthandButtonId(s, 'switch'),
    );
  // On: a line that only switched the supplied one off is taken away, which puts the supplied one back. Only a line of
  // the agency's can be off or removed, so it has an id.
  const switchOn = (s: ChargeShorthand) =>
    run(
      shorthandKey(s),
      `Could not switch on “${s.words}”`,
      () => (s.finds.length > 0 ? saveShorthand(s.entryId ?? '', s.finds, true) : removeSearchLine(s.entryId ?? '')),
      `“${s.words}” is switched on.`,
      shorthandButtonId(s, 'switch'),
    );
  const remove = (s: ChargeShorthand) =>
    run(
      shorthandKey(s),
      s.source === 'own' ? `Could not remove “${s.words}”` : `Could not put back “${s.words}”`,
      () => removeSearchLine(s.entryId ?? ''),
      s.source === 'own' ? `“${s.words}” is removed.` : `“${s.words}” finds what the supplied list says again.`,
      s.source === 'own' ? headingIds.shorthand : shorthandButtonId(s, 'change'),
    );

  const columns: DataColumn<ChargeShorthand>[] = [
    {
      id: 'words',
      header: 'Officers type',
      width: 9,
      isRowHeader: true,
      phone: 'title',
      cell: (s) => (
        <>
          <span className={s.isEnabled ? styles.name : styles.inactiveName}>{s.words}</span>
          {!s.isEnabled && <span className={styles.badgeOff}>Off</span>}
        </>
      ),
    },
    {
      id: 'finds',
      header: 'It finds',
      width: 12,
      wraps: true,
      cell: (s) => {
        // A supplied line switched off keeps showing what it would find.
        const finds = s.finds.length > 0 ? s.finds : (s.suppliedFinds ?? []);
        return finds.length > 0 ? <code className={styles.finds}>{finds.join(', ')}</code> : '—';
      },
    },
    {
      id: 'found',
      header: 'Charges found',
      width: 12,
      wraps: true,
      cell: (s) =>
        !s.isEnabled ? (
          '—'
        ) : s.chargesFound === 0 ? (
          <span className={styles.badgeWarn}>Finds no charge</span>
        ) : (
          <span className={styles.name}>
            {s.firstFound}
            {s.chargesFound > 1 ? ` and ${s.chargesFound - 1} more` : ''}
          </span>
        ),
    },
    { id: 'source', header: 'Source', width: 9, cell: (s) => sourceWords[s.source] ?? s.source },
  ];
  if (canManage) {
    columns.push({
      id: 'actions',
      header: 'Actions',
      width: 16,
      wraps: true,
      cell: (s) => (
        <span className={styles.rowActions}>
          <Button id={shorthandButtonId(s, 'change')} onPress={() => onChange(s)} isDisabled={pending !== undefined}>
            <Pencil aria-hidden="true" />
            Change <span className="sr-only">{s.words}</span>
          </Button>
          <Button
            id={shorthandButtonId(s, 'switch')}
            onPress={() => void (s.isEnabled ? switchOff(s) : switchOn(s))}
            isPending={pending === shorthandKey(s)}
            isDisabled={pending !== undefined && pending !== shorthandKey(s)}
          >
            {s.isEnabled ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
            {s.isEnabled ? 'Switch off' : 'Switch on'} <span className="sr-only">{s.words}</span>
          </Button>
          {s.source === 'own' && (
            <Button onPress={() => void remove(s)} isDisabled={pending !== undefined}>
              <Trash2 aria-hidden="true" />
              Remove <span className="sr-only">{s.words}</span>
            </Button>
          )}
          {s.source === 'changed' && s.isEnabled && (
            <Button onPress={() => void remove(s)} isDisabled={pending !== undefined}>
              <Undo2 aria-hidden="true" />
              Use the supplied one <span className="sr-only">for {s.words}</span>
            </Button>
          )}
        </span>
      ),
    });
  }

  return (
    <>
      <h3 id={headingIds.shorthand} tabIndex={-1} className={styles.subHeading}>
        Shorthand
      </h3>
      <p className={styles.note}>
        {list.hasSuppliedList
          ? 'Words officers type in place of a charge’s name. Change or switch off a supplied one, and add your agency’s own.'
          : 'Words officers type in place of a charge’s name. Add your agency’s own.'}
      </p>
      {canManage && (
        <div className={styles.panelActions}>
          <Button onPress={onAdd} isDisabled={pending !== undefined}>
            <Plus aria-hidden="true" />
            Add shorthand
          </Button>
        </div>
      )}
      {list.shorthands.length === 0 ? (
        <p className={styles.note}>No shorthand yet.</p>
      ) : (
        <DataTable label="Shorthand" columns={columns} rows={list.shorthands} rowKey={shorthandKey} />
      )}
    </>
  );
}

/** Adds a shorthand, or changes what one finds: a supplied one changed gets a line of the agency's with the same words. */
function ShorthandDialog({
  list,
  line,
  onCancel,
  onSaved,
}: {
  list: ChargeSearchList;
  line: ChargeShorthand | undefined;
  onCancel: () => void;
  onSaved: (done: string) => Promise<void>;
}) {
  const [words, setWords] = useState(line?.words ?? '');
  const [finds, setFinds] = useState(() =>
    (line ? (line.finds.length > 0 ? line.finds : (line.suppliedFinds ?? [])) : []).join('\n'),
  );
  const [errors, setErrors] = useState<{ words?: string; finds?: string }>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const id = useId();

  // A 400 `validation` puts each message on its field (the validator's property names); anything else is a message.
  const server =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
      ? problem.problem.errors
      : undefined;
  const wordsError = errors.words ?? server?.Words?.[0];
  const findsError = errors.finds ?? server?.Finds?.[0];
  const other =
    problem !== undefined && (!server || Object.keys(server).some((k) => k !== 'Words' && k !== 'Finds'))
      ? problem
      : undefined;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const typed = words.trim();
    const found = findsOf(finds);
    const wrong: typeof errors = {};
    if (!line && typed.replace(/\./g, '').trim().length === 0) wrong.words = 'Enter the words officers type.';
    else if (typed.length > shorthandWordsMax) wrong.words = `Use at most ${shorthandWordsMax} characters.`;
    if (found.length === 0) wrong.finds = 'Enter what the words find.';
    else if (found.length > shorthandFindsMax) wrong.finds = `A shorthand finds at most ${shorthandFindsMax}.`;
    setErrors(wrong);
    if (wrong.words || wrong.finds) {
      document.getElementById(wrong.words ? `${id}-words` : `${id}-finds`)?.focus();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      // A line that is off stays off: what it finds and whether it is used are two choices.
      if (line?.entryId) await saveShorthand(line.entryId, found, line.isEnabled);
      else await addShorthand(line?.words ?? typed, found, true);
      await onSaved(
        !line
          ? `“${typed}” is added.`
          : line.isEnabled
            ? `“${line.words}” is saved.`
            : `“${line.words}” is saved. It is still switched off.`,
      );
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={line ? `Change what “${line.words}” finds` : 'Add a shorthand'} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {!line && (
          <TextField
            id={`${id}-words`}
            label="Officers type"
            isRequired
            // The dialog opens to ask for it (the dialog pattern).
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            help="Capital letters, dots and the spaces at the ends do not matter. With the words of a supplied shorthand, this one takes its place."
            value={words}
            onChange={setWords}
            error={wordsError}
            maxLength={shorthandWordsMax}
            spellCheck={false}
          />
        )}
        <TextField
          id={`${id}-finds`}
          label="It finds"
          isRequired
          // The first field when the words are fixed (the dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus={Boolean(line)}
          multiline
          rows={4}
          mono
          help={
            list.takesStateCodes
              ? `One on each line, in the order to list them after the ones your agency uses most, at most ${shorthandFindsMax}: a statute code and section (every charge that cites the section or a part of it), or the state’s code for one charge.`
              : `One on each line, in the order to list them after the ones your agency uses most, at most ${shorthandFindsMax}: a statute code and section, as the charges cite it. Every charge that cites the section or a part of it is found.`
          }
          placeholder={list.takesStateCodes ? 'PC 30.04' : undefined}
          value={finds}
          onChange={setFinds}
          error={findsError}
          spellCheck={false}
        />
        {line?.source === 'supplied' && (
          <p className={styles.note}>The supplied shorthand stays in the list, marked as changed by the agency.</p>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not save the shorthand" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {line ? 'Save' : 'Add'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

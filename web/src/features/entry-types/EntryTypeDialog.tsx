// The form of one type of the "What happened?" list (roadmap 4.13, entry by type, E1 and E3): its name and hint, its group, and
// what its pattern lets it choose, read from the server's `patterns`: the kind chosen ahead, the optional parts that start open,
// whether the narrative starts from sentences, and its charges. The pattern is chosen when a type is added and never changes. A
// change sends the edition it was made from, so nobody writes over what they never saw: refused, what was entered stays here.
import { useId, useRef, useState, type FormEvent } from 'react';
import { ArrowDown, ArrowUp, X } from 'lucide-react';
import type { Charge } from '../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChargePicker } from '../../components/ChargePicker';
import { ChoiceField } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { createEntryType, entryTypeCodes, updateEntryType, type EntryPattern, type EntryType } from './api';
import {
  chargeDetail,
  chargeName,
  chargeNotes,
  chargeRule,
  checkDraft,
  draftOf,
  entryTypeLimits,
  filesWords,
  groups,
  isChanged,
  kindLabel,
  partLabel,
  patternLabel,
  startingCharges,
  stepped,
  toRequest,
  type DraftCharge,
  type DraftErrors,
  type TypeDraft,
} from './entryTypes';
import styles from './entryTypes.module.css';

/** The option of the kind's select that leaves the question to the officer; no kind's code is spelt so. */
const askTheOfficer = '-';

type Field = 'name' | 'hint' | 'group' | 'pattern' | 'kind' | 'parts' | 'charges';

/** Where a 400 `validation` puts its message, by the validator's property names (`ChargeIds[0]` among them). */
const placedByProperty: Record<string, Field> = {
  Name: 'name',
  Hint: 'hint',
  Group: 'group',
  Pattern: 'pattern',
  Kind: 'kind',
  OpenParts: 'parts',
  ChargeIds: 'charges',
};

/** Where a 422 puts its message, by its code. */
const placedByCode: Record<string, Field> = {
  [entryTypeCodes.name]: 'name',
  [entryTypeCodes.hint]: 'hint',
  [entryTypeCodes.group]: 'group',
  [entryTypeCodes.pattern]: 'pattern',
  [entryTypeCodes.patternFixed]: 'pattern',
  [entryTypeCodes.kind]: 'kind',
  [entryTypeCodes.parts]: 'parts',
  [entryTypeCodes.charges]: 'charges',
};

/** What the server refused, on the fields it is about; `other` is what fits none. Undefined for any other failure. */
function refusals(problem: unknown): { fields: Partial<Record<Field, string>>; other: string[] } | undefined {
  if (!(problem instanceof ApiProblem)) return undefined;
  if (problem.code === ProblemCodes.validation) {
    const fields: Partial<Record<Field, string>> = {};
    const other: string[] = [];
    for (const [key, messages] of Object.entries(problem.problem.errors ?? {})) {
      const field = placedByProperty[key.replace(/\[.*$/, '')];
      // Several charges can be refused at once, each with its own sentence.
      if (field) fields[field] = [fields[field], ...messages].filter(Boolean).join(' ');
      else other.push(...messages);
    }
    return { fields, other };
  }
  const field = problem.code ? placedByCode[problem.code] : undefined;
  return field ? { fields: { [field]: problem.message }, other: [] } : undefined;
}

export interface EntryTypeDialogProps {
  /** The type to change, as it was when the dialog opened; none for a new one. */
  type: EntryType | undefined;
  /** What a type on each pattern may choose, as the server lists it. */
  patterns: EntryPattern[];
  /** The agency's date (`yyyy-mm-dd`): the charges in effect then are the ones a type may newly name. None while it is not known. */
  today: string | undefined;
  onCancel: () => void;
  /** Somebody else changed it first: the list is read again. */
  onChangedMeanwhile: () => Promise<unknown>;
  onSaved: (type: EntryType) => Promise<void>;
}

export function EntryTypeDialog({
  type,
  patterns,
  today,
  onCancel,
  onChangedMeanwhile,
  onSaved,
}: EntryTypeDialogProps) {
  const user = useCurrentUser();
  const canSearchCharges = hasPermission(user, Permissions.chargeRead);
  const noteId = useId();
  const pickerId = useId();
  const chargeRuleId = useId();
  const chargesErrorId = useId();
  const partsErrorId = useId();
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  const [original] = useState(() => draftOf(type));
  const [draft, setDraft] = useState(original);
  // The type's own charges as they stood when the form went back to the usual ones, for a change of mind.
  const [ownCharges, setOwnCharges] = useState<DraftCharge[]>();
  const [groupChosen, setGroupChosen] = useState(false);
  const [errors, setErrors] = useState<DraftErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [asking, setAsking] = useState(false);
  const [said, setSaid] = useState('');

  const set = (change: Partial<TypeDraft>) => setDraft((d) => ({ ...d, ...change }));
  const pattern = patterns.find((p) => p.name === draft.pattern);
  const typed = isChanged(draft, original);
  const code = problem instanceof ApiProblem ? problem.code : undefined;
  const server = refusals(problem);
  const errorOf = (field: Field) => (errors as Partial<Record<Field, string>>)[field] ?? server?.fields[field];
  // A change has no field for the pattern, which is fixed: what the server says of it is said under the form.
  const unplaced = [...(type && server?.fields.pattern ? [server.fields.pattern] : []), ...(server?.other ?? [])];

  const choosePattern = (name: string) => {
    const chosen = patterns.find((p) => p.name === name);
    // What the old pattern let the type choose is not the new one's to keep. The group follows until the administrator chose one.
    set({ pattern: name, group: groupChosen ? draft.group : (chosen?.group ?? draft.group), kind: '', openParts: [] });
  };

  // Where the keyboard goes when the button pressed is gone: the search, or for a role that cannot search the catalog the
  // button that follows the state's charges again, else Save.
  const focusPicker = () =>
    focusWhenPresent(() =>
      canSearchCharges
        ? document.getElementById(pickerId)
        : (form.current?.querySelector<HTMLElement>('[data-charges="usual"]') ??
          form.current?.querySelector<HTMLElement>('button[type="submit"]')),
    );
  const addCharge = (c: Charge) => {
    if (draft.charges.some((x) => x.id === c.id)) return;
    const added: DraftCharge = {
      id: c.id,
      name: c.offenseName,
      detail: chargeDetail({ statute: c.statuteCitation, level: c.chargeLevel }),
      status: 'Offered',
      outsidePattern: false,
      isNew: true,
    };
    set({ charges: [...draft.charges, added] });
    setSaid(`${added.name} added, ${draft.charges.length + 1} in all.`);
  };
  const removeCharge = (c: DraftCharge) => {
    set({ charges: draft.charges.filter((x) => x.id !== c.id) });
    setSaid(`${c.name} taken out.`);
    // The button pressed went with the charge.
    focusPicker();
  };
  const moveCharge = (c: DraftCharge, by: -1 | 1) => {
    const ids = stepped(
      draft.charges.map((x) => x.id),
      c.id,
      by,
    );
    const at = ids.indexOf(c.id);
    set({ charges: ids.flatMap((id) => draft.charges.filter((x) => x.id === id)) });
    setSaid(`${c.name} is now ${at + 1} of ${ids.length}.`);
    // At either end the button just pressed is turned off: the keyboard stays with the charge, on its other button.
    if (at === 0 || at === ids.length - 1)
      focusWhenPresent(() =>
        form.current?.querySelector<HTMLElement>(`[data-move="${c.id} ${by === 1 ? 'up' : 'down'}"]:not(:disabled)`),
      );
  };

  const cancel = () => {
    if (busy) return;
    if (typed) setAsking(true);
    else onCancel();
  };

  const send = async () => {
    setBusy(true);
    setProblem(undefined);
    try {
      const body = toRequest(draft, pattern, type?.edition);
      await onSaved(await (type ? updateEntryType(type.id, body) : createEntryType(body)));
    } catch (err) {
      setProblem(err);
      if (refusals(err)) focusFirstInvalid();
      if (err instanceof ApiProblem && (err.code === ProblemCodes.concurrency || err.code === ProblemCodes.notFound))
        await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkDraft(draft);
    setErrors(found);
    if (Object.keys(found).length) focusFirstInvalid();
    else void send();
  };

  // A type that follows its state shows the usual charges as the list gave them; its own are the form's. One that will follow
  // its state again once saved has not been told its usual charges yet: the list gave its own.
  const returning = draft.followsState && type !== undefined && !type.followsStateCharges;
  // How many charges the type names, and how many of them an officer is offered today.
  const counted = returning
    ? undefined
    : draft.followsState
      ? {
          named: (type?.charges ?? []).length,
          offered: (type?.charges ?? []).filter((c) => c.status === 'Offered' && c.id != null).length,
        }
      : { named: draft.charges.length, offered: draft.charges.filter((c) => c.status === 'Offered').length };

  return (
    <>
      <FormDialog isOpen title={type ? `Change “${type.name}”` : 'Add a type'} onCancel={cancel} describedBy={noteId}>
        <form ref={form} onSubmit={submit} noValidate className={styles.dialogForm}>
          <div id={noteId} className={styles.dialogNotes}>
            <p className={styles.note}>
              {type
                ? 'Reports already begun from this type are not changed.'
                : 'A type is a name on one of the ways the product asks for a report. It is added last on the list, switched on.'}
            </p>
          </div>
          <TextField
            label="Name"
            isRequired
            // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            value={draft.name}
            onChange={(name) => set({ name })}
            maxLength={entryTypeLimits.name}
            error={errorOf('name')}
          />
          <TextField
            label="Hint"
            help="A few words under the name on the list, such as what the type covers."
            placeholder="Shoplifting, taken from a yard or porch"
            value={draft.hint}
            onChange={(hint) => set({ hint })}
            maxLength={entryTypeLimits.hint}
            error={errorOf('hint')}
          />
          {type ? (
            <p className={styles.fixed}>
              <span>Asks like </span>
              {patternLabel(type.pattern)}
              <span>
                . {pattern ? filesWords(pattern) : ''} This can’t be changed: add a type and switch this one off.
              </span>
            </p>
          ) : (
            <SelectField
              label="Asks like"
              isRequired
              help="The questions come from the one you choose. A type adds no question of its own."
              description={
                pattern
                  ? pattern.offenseCodes.length > 0
                    ? `${filesWords(pattern)} Only for what that covers: a robbery or a sex offense goes on “${patternLabel('Information')}” or the blank report. This can’t be changed later.`
                    : `${filesWords(pattern)} This can’t be changed later.`
                  : 'This can’t be changed later.'
              }
              placeholder="Choose one"
              options={patterns.map((p) => ({ id: p.name, label: patternLabel(p.name) }))}
              selectedKey={draft.pattern || null}
              onSelectionChange={choosePattern}
              error={errorOf('pattern')}
            />
          )}
          <ChoiceField
            label="Listed under"
            options={groups}
            value={draft.group}
            onChange={(group) => {
              setGroupChosen(true);
              set({ group });
            }}
            error={errorOf('group')}
          />
          {pattern && pattern.kinds.length > 0 && (
            <SelectField
              label="Kind"
              help="Choose one and the officer is not asked. A type named “Shoplifting” already says the kind of theft."
              options={[
                { id: askTheOfficer, label: 'Ask the officer' },
                ...pattern.kinds.map((k) => ({ id: k.code, label: kindLabel(pattern, k.code) })),
              ]}
              selectedKey={draft.kind || askTheOfficer}
              onSelectionChange={(kind) => set({ kind: kind === askTheOfficer ? '' : kind })}
              error={errorOf('kind')}
            />
          )}
          {pattern && pattern.parts.length > 0 && (
            <fieldset
              className={styles.group}
              aria-describedby={errorOf('parts') ? partsErrorId : undefined}
              data-invalid={errorOf('parts') ? true : undefined}
            >
              <legend>Parts that start open</legend>
              <div className={styles.parts}>
                {pattern.parts.map((part) => (
                  <CheckboxField
                    key={part}
                    label={partLabel(part)}
                    isSelected={draft.openParts.includes(part)}
                    onChange={(on) =>
                      set({ openParts: on ? [...draft.openParts, part] : draft.openParts.filter((p) => p !== part) })
                    }
                  />
                ))}
              </div>
              <p className={styles.note}>
                The others stay one press away. A type decides what is open, never what is possible.
              </p>
              {errorOf('parts') && (
                <p id={partsErrorId} role="alert" className={styles.error}>
                  {errorOf('parts')}
                </p>
              )}
            </fieldset>
          )}
          <CheckboxField
            label="Start the narrative from sentences"
            help="The entry page starts the narrative with plain sentences that state what was entered. They are not saved until the officer adds to them."
            isSelected={draft.sentences}
            onChange={(sentences) => set({ sentences })}
          />
          <fieldset
            className={styles.group}
            aria-describedby={errorOf('charges') ? `${chargeRuleId} ${chargesErrorId}` : chargeRuleId}
            data-invalid={errorOf('charges') ? true : undefined}
          >
            <legend>Charges</legend>
            <p id={chargeRuleId} className={styles.note}>
              One charge is put on the report. Two or more are a list the officer chooses from.
              {counted !== undefined && ` Now: ${chargeRule(counted.named, counted.offered)}`}
            </p>
            {returning ? (
              <>
                <p className={styles.note}>
                  Once saved, the type’s own charges are taken off and it follows the usual charges for this state. If
                  this state has none for it, it names no charge.
                </p>
                <div className={styles.actions}>
                  <Button
                    data-charges="own"
                    onPress={() => {
                      set({ followsState: false, charges: ownCharges ?? original.charges });
                      setSaid('The type keeps its own charges.');
                      focusPicker();
                    }}
                    isDisabled={busy}
                  >
                    Keep its own charges
                  </Button>
                </div>
              </>
            ) : draft.followsState && type ? (
              <>
                {type.charges.length === 0 ? (
                  <p className={styles.note}>This type has no usual charge. It names none until you choose.</p>
                ) : (
                  <>
                    <p className={styles.fixed}>The usual charges for this state</p>
                    <ul className={styles.chosen} aria-label="The usual charges for this state">
                      {type.charges.map((c, at) => (
                        <li key={c.id ?? `${c.dpsOffenseCode} ${at}`} className={styles.rank}>
                          <ChargeWords name={chargeName(c)} detail={chargeDetail(c)} notes={chargeNotes(c)} />
                        </li>
                      ))}
                    </ul>
                  </>
                )}
                <div className={styles.actions}>
                  <Button
                    data-charges="own"
                    onPress={() => {
                      set({ followsState: false, charges: ownCharges ?? startingCharges(type) });
                      setSaid(
                        ownCharges
                          ? 'The type has the charges you chose again.'
                          : startingCharges(type).length > 0
                            ? 'The type has its own charges now, starting from the usual ones offered today.'
                            : 'The type has its own charges now, and names none yet.',
                      );
                      focusPicker();
                    }}
                    isDisabled={busy}
                  >
                    Choose its own charges
                  </Button>
                </div>
              </>
            ) : (
              <>
                {draft.charges.length === 0 ? (
                  <p className={styles.note}>This type names no charge.</p>
                ) : (
                  <ol className={styles.chosen} aria-label="This type’s charges">
                    {draft.charges.map((c, at) => (
                      <li key={c.id} className={styles.rank}>
                        <span className={styles.place}>{at + 1}</span>
                        <ChargeWords name={c.name} detail={c.detail} notes={chargeNotes(c)} />
                        <Button
                          aria-label={`Move ${c.name} up`}
                          data-move={`${c.id} up`}
                          onPress={() => moveCharge(c, -1)}
                          isDisabled={at === 0 || busy}
                        >
                          <ArrowUp aria-hidden="true" />
                        </Button>
                        <Button
                          aria-label={`Move ${c.name} down`}
                          data-move={`${c.id} down`}
                          onPress={() => moveCharge(c, 1)}
                          isDisabled={at === draft.charges.length - 1 || busy}
                        >
                          <ArrowDown aria-hidden="true" />
                        </Button>
                        <Button aria-label={`Take out ${c.name}`} onPress={() => removeCharge(c)} isDisabled={busy}>
                          <X aria-hidden="true" />
                        </Button>
                      </li>
                    ))}
                  </ol>
                )}
                {canSearchCharges ? (
                  <ChargePicker
                    id={pickerId}
                    label="Add a charge"
                    effectiveOn={today}
                    description={`From your agency’s catalog${today ? ', in effect today' : ''}.`}
                    isChosen={(id) => draft.charges.some((c) => c.id === id)}
                    onChoose={addCharge}
                  />
                ) : (
                  <p className={styles.note}>
                    Your role cannot search the charge catalog, so no charge can be added here.
                  </p>
                )}
                {type?.canFollowStateCharges && (
                  <div className={styles.actions}>
                    <Button
                      data-charges="usual"
                      onPress={() => {
                        setOwnCharges(draft.charges);
                        set({ followsState: true, charges: [] });
                        setSaid('The type follows the usual charges for this state again, once saved.');
                        // The button pressed is gone: the keyboard goes to the one that undoes it.
                        focusWhenPresent(() => form.current?.querySelector<HTMLElement>('[data-charges="own"]'));
                      }}
                      isDisabled={busy}
                    >
                      Use the usual charges again
                    </Button>
                  </div>
                )}
              </>
            )}
            {errorOf('charges') && (
              <p id={chargesErrorId} role="alert" className={styles.error}>
                {errorOf('charges')}
              </p>
            )}
          </fieldset>
          <p role="status" className="sr-only">
            {said}
          </p>
          {code === ProblemCodes.concurrency ? (
            <StatusMessage kind="error" title="Not saved: somebody changed this type since you opened it">
              What you entered is still here. Note what you want to keep, close this, and open the type again to see it
              as it is now.
            </StatusMessage>
          ) : code === ProblemCodes.notFound && type ? (
            <StatusMessage kind="error" title="Not saved: this type is no longer there">
              What you entered is still here. Note what you want to keep before you close this.
            </StatusMessage>
          ) : code === entryTypeCodes.tooManyActive ? (
            <StatusMessage kind="error" title="Not added: no more types can be switched on">
              {problem instanceof ApiProblem ? problem.message : ''} What you entered is still here.
            </StatusMessage>
          ) : server ? (
            unplaced.length > 0 && (
              <StatusMessage kind="error" title="Could not save the type">
                {unplaced.map((m) => (
                  <p key={m}>{m}</p>
                ))}
              </StatusMessage>
            )
          ) : (
            problem !== undefined && <ProblemMessage error={problem} action="Could not save the type" />
          )}
          <div className={styles.dialogActions}>
            <Button onPress={cancel} isDisabled={busy}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" isPending={busy}>
              Save
            </Button>
          </div>
        </form>
      </FormDialog>
      <ConfirmDialog
        isOpen={asking}
        title="Close without saving?"
        confirmLabel="Discard"
        cancelLabel="Keep editing"
        onCancel={() => setAsking(false)}
        onConfirm={onCancel}
      >
        What you entered is not saved.
      </ConfirmDialog>
    </>
  );
}

/** A charge's name, what the catalog says of it, and why it is not offered or fills in no offense. */
function ChargeWords({ name, detail, notes }: { name: string; detail: string; notes: string[] }) {
  return (
    <span className={styles.rankName}>
      {name}
      {detail && <span>{detail}</span>}
      {notes.length > 0 && <span className={styles.caution}>{spell(notes)}</span>}
    </span>
  );
}

/** "Switched off, fills in no offense": the notes as one phrase. */
function spell(notes: string[]) {
  const joined = notes.join(', ');
  return joined.charAt(0).toUpperCase() + joined.slice(1);
}

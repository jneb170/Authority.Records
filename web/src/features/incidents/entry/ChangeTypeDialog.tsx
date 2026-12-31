// "Change type" (roadmap 4.13, entry by type, E10). On the entry page nothing is saved yet, so the dialog is the list of types
// and a press changes the page. On a draft it is a request of its own: the dialog says first what comes off the report, what
// goes on and what stays, and the report says afterwards what the server did, the officer's answers left behind among it.
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import dialogStyles from '../../../components/dialog.module.css';
import { CheckboxField, SelectField } from '../../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../../components/focusAfterDialog';
import { FormDialog } from '../../../components/FormDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { Dd } from '../../../components/Value';
import { incidentKeys, incidentQuery, type Incident } from '../api';
import { incidentNibrsQuery, nibrsCodeListsQuery, type IncidentNibrs } from '../nibrs/api';
import { entryChoicesQuery, type EntryChoice } from './api';
import { listTypes } from './chooser';
import { answerLost } from './startRequest';
import { WhatTheyDid } from './AssaultParts';
import { ForceQuestion, FraudKind, TheftPart, openQuestionId, robberyBesideText, robberyText } from './CrimeParts';
import { asksForce, asksTaken, crimeOffenses, noCrimeAnswers, type OpenQuestion } from './fills';
import { foundLabels, foundTitleId, kindsFound } from './found';
import { entryPattern } from './patterns';
import { PermissionQuestion, permissionText } from './VehiclePart';
import {
  changedLines,
  kindsOnReport,
  offenderKnown,
  typeChange,
  type TypeAnswers,
  type TypeChange,
  type TypeChangeResult,
} from './typeChange';
import own from './entry.module.css';

export interface ChangeTypeOnPageProps {
  isOpen: boolean;
  /** The types that have a page, in the agency's order. */
  types: readonly EntryChoice[];
  current: EntryChoice;
  onCancel: () => void;
  onChoose: (type: EntryChoice) => void;
  /** The way to the whole list, the types with no page and the blank report on it: that leaves this page. */
  list: ReactNode;
}

export function ChangeTypeOnPage({ isOpen, types, current, onCancel, onChoose, list }: ChangeTypeOnPageProps) {
  return (
    <FormDialog
      isOpen={isOpen}
      title="Change type"
      onCancel={onCancel}
      describedBy="entry-change-type-says"
      holdsInput={false}
    >
      <div className={own.changeType}>
        <p id="entry-change-type-says" className={own.quiet}>
          Everything you entered or answered stays. What this page filled in for the state report, and a charge the type
          put on, follow the new type.
        </p>
        {listTypes(types).map((group) => (
          <section key={group.id} aria-labelledby={`change-type-${group.id}`}>
            <h3 id={`change-type-${group.id}`} className={own.groupTitle}>
              {group.label}
            </h3>
            <ul className={own.types}>
              {group.types.map(({ type }) => (
                <li key={type.id}>
                  <button
                    type="button"
                    className={own.typeButton}
                    aria-current={type.id === current.id ? 'true' : undefined}
                    onClick={() => onChoose(type)}
                  >
                    <span className={own.typeName}>
                      {type.name}
                      {type.id === current.id && <span className={own.quiet}> · this report</span>}
                    </span>
                    {type.hint && <span className={own.typeHint}>{type.hint}</span>}
                  </button>
                </li>
              ))}
            </ul>
          </section>
        ))}
        <p className={own.quiet}>Another kind of report, or a blank one, starts a new page: {list}</p>
      </div>
      <div className={dialogStyles.actions}>
        <Button onPress={onCancel}>Cancel</Button>
      </div>
    </FormDialog>
  );
}

const changeEntryType = (incidentId: string, type: EntryChoice, version: string | undefined, change: TypeChange) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/entry-type', {
      params: { path: { id: incidentId } },
      body: {
        entryTypeId: type.id,
        expectedVersion: version ?? null,
        removeOffenseIds: change.removeOffenses.map((o) => o.id),
        removeChargeIds: change.removeCharges.map((c) => c.id),
        addOffenseCodes: change.addCodes,
        addChargeIds: change.addCharge ? [change.addCharge.id] : [],
      },
    }),
  );

/** The report as the dialog works from it, read together when it opens. */
interface DraftRead {
  incident: Incident;
  nibrs: IncidentNibrs;
}

export interface ChangeTypeOptions {
  /** This user may change the report now, and nobody else holds it. */
  canChange: boolean;
  /** What has to be saved or cancelled first, in a sentence. */
  held?: string | undefined;
  /** Resolves once the answers that follow a save have followed: they move the report's version too. */
  settled: () => Promise<unknown>;
  /** The change moved the report's version: from the one it was sent with, to the one it has now. */
  onMoved: (before: string, now: string) => void;
  /**
   * Sets going, after a change, what follows any save of the draft: the cargo answer nobody chose goes with the last offense
   * that asked it (E13). `read`: the reads the change set going.
   */
  follow: (read: Promise<unknown>) => void;
}

const changedId = 'incident-type-changed';

/** "Change type" on a draft that has a type: its button with the dialog, and what the last change did. */
export function useChangeType(incident: Incident, user: CurrentUser, options: ChangeTypeOptions) {
  const [open, setOpen] = useState(false);
  // While the change is being sent the dialog stays, however it is closed: it is where the outcome is said.
  const [busy, setBusy] = useState(false);
  const [changed, setChanged] = useState<{ name: string; lines: string[] }>();
  const type = incident.entryType;
  const offered =
    type != null &&
    incident.status === 'Draft' &&
    !incident.isDeleted &&
    options.canChange &&
    hasPermission(user, Permissions.incidentWrite);
  return {
    button:
      offered || open ? (
        <span>
          {type?.name}{' '}
          <Button
            variant="quiet"
            onPress={() => {
              setChanged(undefined);
              setOpen(true);
            }}
          >
            Change type
          </Button>
          <FormDialog isOpen={open} title="Change type" onCancel={() => !busy && setOpen(false)} holdsInput={false}>
            {open && (
              <ChangeTypeForm
                incident={incident}
                options={options}
                busy={busy}
                onBusy={setBusy}
                onCancel={() => setOpen(false)}
                onChanged={(name, lines) => {
                  setOpen(false);
                  setChanged({ name, lines });
                  focusAfterDialog(() => document.getElementById(changedId));
                }}
              />
            )}
          </FormDialog>
        </span>
      ) : null,
    notice: changed ? (
      <div id={changedId} tabIndex={-1}>
        <StatusMessage
          kind="success"
          title={`This report is now: ${changed.name}`}
          dismissible
          onDismiss={() => setChanged(undefined)}
        >
          {changed.lines.length > 0 && (
            <ul>
              {changed.lines.map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
          )}
        </StatusMessage>
      </div>
    ) : null,
  };
}

const typeFieldId = 'change-type-to';

/** The patterns whose offense is of a kind the officer says, where the type has not. */
const asksKind = (pattern: string) => pattern === 'Theft' || pattern === 'Assault' || pattern === 'Fraud';

function ChangeTypeForm({
  incident,
  options,
  busy,
  onBusy,
  onCancel,
  onChanged,
}: {
  incident: Incident;
  options: ChangeTypeOptions;
  busy: boolean;
  onBusy: (busy: boolean) => void;
  onCancel: () => void;
  onChanged: (name: string, lines: string[]) => void;
}) {
  const queryClient = useQueryClient();
  const { id } = incident;
  const choices = useQuery(entryChoicesQuery);
  const lists = useQuery(nibrsCodeListsQuery());
  const [draft, setDraft] = useState<DraftRead>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [toId, setToId] = useState<string>();
  const [asked, setAsked] = useState<TypeAnswers>({
    kindOfTheft: '',
    whatTheyDid: '',
    kindOfFraud: '',
    force: '',
    hadPermission: '',
  });
  const [held, setHeld] = useState<readonly OpenQuestion[]>([]);
  const [typeError, setTypeError] = useState<string>();
  const sending = useRef(false);

  /** The version first: a change that comes between the two reads is then refused, and never made from an older list. */
  const read = async () => {
    await options.settled();
    const fresh = await queryClient.fetchQuery({ ...incidentQuery(id), staleTime: 0 });
    const nibrs = await queryClient.fetchQuery({ ...incidentNibrsQuery(id), staleTime: 0 });
    const now = { incident: fresh, nibrs };
    setDraft(now);
    return now;
  };
  const readAgain = () => {
    setProblem(undefined);
    read().catch((error: unknown) => setProblem({ error, action: 'Could not read the report' }));
  };
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    readAgain();
  });
  const ready = draft !== undefined && choices.data !== undefined;
  useEffect(() => {
    if (ready) focusWhenPresent(() => document.getElementById(typeFieldId));
  }, [ready]);

  const types = (choices.data?.types ?? []).filter(
    // The type it has is on the list where it leaves the kind of theft, assault or fraud to the officer: that is changed here too.
    (t) => entryPattern(t.pattern) && (t.id !== incident.entryType?.id || (asksKind(t.pattern) && !t.kind)),
  );
  const to = types.find((t) => t.id === toId);
  const crime = to && entryPattern(to.pattern)?.crime;
  const typeNow = draft?.incident.entryType ?? undefined;
  const from = choices.data?.types.find((t) => t.id === typeNow?.id) ?? typeNow;
  const change = to && draft ? typeChange(draft.nibrs, to, asked, from) : undefined;
  const openQuestions = (): OpenQuestion[] => {
    // A vehicle was taken by somebody the report names: whether they had permission, and whether it was a robbery. Either "Yes" settles
    // that there is no offense to fill in.
    if (crime === 'StolenVehicle' && draft && offenderKnown(draft.nibrs)) {
      if (asked.hadPermission === 'yes' || asked.force === 'yes') return [];
      return (['permission', 'force'] as const)
        .filter((ask) => asked[ask === 'permission' ? 'hadPermission' : 'force'] === '')
        .map((ask) => ({ ask }));
    }
    if (crime === 'DrugsOrWeapon') return change?.why === 'kind' ? [{ ask: 'kind' }] : [];
    if (!crime || !asksKind(crime) || !to) return [];
    const codes = crimeOffenses(crime, { ...noCrimeAnswers, ...asked }, { typeKind: to.kind });
    if (codes.length === 0) return [{ ask: 'kind' }];
    return asked.force === '' && asksForce(crime, codes, asked.force) ? [{ ask: 'force' }] : [];
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    // Rendered in a portal: a submit must not reach the report's own form.
    event.stopPropagation();
    if (sending.current || !draft) return;
    if (!to || !change) {
      setTypeError('Choose the type this report should have.');
      focusWhenPresent(() => document.getElementById(typeFieldId));
      return;
    }
    const open = openQuestions();
    setHeld(open);
    const [first] = open;
    if (first && crime) {
      focusWhenPresent(() => document.getElementById(openQuestionId(first, crime, { ...noCrimeAnswers, ...asked })));
      return;
    }
    sending.current = true;
    onBusy(true);
    setProblem(undefined);
    let result: TypeChangeResult;
    try {
      await options.settled();
      result = await changeEntryType(id, to, draft.incident.version, change);
    } catch (error) {
      const lost = answerLost(error);
      setProblem({ error, action: lost ? 'It is not known whether the type was changed' : 'The type was not changed' });
      // Somebody changed the report meanwhile, or the change went through with its answer lost: the lists say how it is now.
      await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(id) });
      const now = await read().catch(() => undefined);
      // It did go through: what came off and went on was in the answer, so the report is what says it.
      if (lost && now?.incident.entryType?.id === to.id && draft.incident.entryType?.id !== to.id) {
        options.follow(Promise.resolve());
        onChanged(to.name, ['No answer came back, so look at the charges and the NIBRS part for what changed.']);
      }
      return;
    } finally {
      sending.current = false;
      onBusy(false);
    }
    if (draft.incident.version) options.onMoved(draft.incident.version, result.version);
    onChanged(to.name, changedLines(result, draft.nibrs, to));
    const reads = queryClient.invalidateQueries({ queryKey: incidentKeys.detail(id) });
    options.follow(reads);
    await reads;
  };

  const actions = (confirm: boolean) => (
    <div className={dialogStyles.actions}>
      <Button isDisabled={busy} onPress={onCancel}>
        Cancel
      </Button>
      {confirm && (
        <Button type="submit" variant="primary" isDisabled={busy}>
          {busy ? 'Changing…' : 'Change type'}
        </Button>
      )}
    </div>
  );
  if (options.held)
    return (
      <>
        <p>{options.held}</p>
        {actions(false)}
      </>
    );
  const loadError = choices.data ? undefined : choices.error;
  return (
    <form onSubmit={(e) => void submit(e)} noValidate>
      <div className={own.changeType}>
        {problem && (
          <ProblemMessage
            error={problem.error}
            action={problem.action}
            actions={draft ? undefined : <Button onPress={readAgain}>Try again</Button>}
          />
        )}
        {loadError && <ProblemMessage error={loadError} action="Could not read the types of report" />}
        {!ready && !problem && !loadError && <p aria-busy="true">Reading the report…</p>}
        {ready && (
          <>
            <SelectField
              id={typeFieldId}
              label="Type of report"
              options={types.map((t) => ({ id: t.id, label: t.name }))}
              selectedKey={toId ?? null}
              placeholder="Choose"
              error={typeError}
              onSelectionChange={(chosen) => {
                setToId(chosen);
                setTypeError(undefined);
                setHeld([]);
              }}
            />
            {to && crime === 'Theft' && (
              <TheftPart
                answers={{ ...noCrimeAnswers, ...asked }}
                onChange={({ kindOfTheft, force }) => setAsked((a) => ({ ...a, kindOfTheft, force }))}
                ctx={{
                  typeKind: to.kind,
                  placePremiseType: undefined,
                  reportsCargoTheft: false,
                  victimRefs: [],
                  suspectRefs: [],
                }}
                held={held}
                heldText="Answer this before the type is changed."
              />
            )}
            {to && crime === 'Assault' && !to.kind && (
              <WhatTheyDid
                value={asked.whatTheyDid}
                onChange={(whatTheyDid) => setAsked((a) => ({ ...a, whatTheyDid }))}
                error={held.some((q) => q.ask === 'kind') ? 'Answer this before the type is changed.' : undefined}
              />
            )}
            {to && crime === 'Fraud' && !to.kind && (
              <FraudKind
                value={asked.kindOfFraud}
                onChange={(kindOfFraud) => setAsked((a) => ({ ...a, kindOfFraud }))}
                error={held.some((q) => q.ask === 'kind') ? 'Answer this before the type is changed.' : undefined}
              />
            )}
            {draft && crime === 'DrugsOrWeapon' && (
              <fieldset
                id={foundTitleId}
                tabIndex={-1}
                className={own.activities}
                aria-describedby={
                  held.some((q) => q.ask === 'kind') && change?.why === 'kind' ? `${foundTitleId}-error` : undefined
                }
              >
                <legend>What was found?</legend>
                {held.some((q) => q.ask === 'kind') && change?.why === 'kind' && (
                  <p id={`${foundTitleId}-error`} className={own.entryError}>
                    Answer this before the type is changed.
                  </p>
                )}
                {kindsFound.map(({ id: kind }) => {
                  const now = asked.kindsFound ?? kindsOnReport(draft.nibrs);
                  return (
                    <CheckboxField
                      key={kind}
                      label={foundLabels[kind]}
                      isSelected={now.includes(kind)}
                      onChange={(on) =>
                        setAsked((a) => ({
                          ...a,
                          kindsFound: on ? [...now, kind] : now.filter((k) => k !== kind),
                        }))
                      }
                    />
                  );
                })}
              </fieldset>
            )}
            {crime !== 'Theft' && asksTaken(crime) && asksForce(crime, [], asked.force) && (
              <ForceQuestion
                crime={crime}
                answers={{ ...noCrimeAnswers, ...asked }}
                onChange={({ kindOfTheft, force }) => setAsked((a) => ({ ...a, kindOfTheft, force }))}
              />
            )}
            {draft && crime === 'StolenVehicle' && offenderKnown(draft.nibrs) && (
              <>
                <PermissionQuestion
                  answers={{ ...noCrimeAnswers, ...asked }}
                  onChange={({ hadPermission }) => setAsked((a) => ({ ...a, hadPermission: hadPermission ?? '' }))}
                  error={
                    held.some((q) => q.ask === 'permission') ? 'Answer this before the type is changed.' : undefined
                  }
                />
                <ForceQuestion
                  crime={crime}
                  answers={{ ...noCrimeAnswers, ...asked }}
                  onChange={({ force }) => setAsked((a) => ({ ...a, force }))}
                  error={held.some((q) => q.ask === 'force') ? 'Answer this before the type is changed.' : undefined}
                />
              </>
            )}
            {/* Here before its first content, so that is read out as well. */}
            <div aria-live="polite">
              {change && change.why !== 'kind' && (
                <WhatChanges
                  change={change}
                  offenseName={(code) => lists.data?.offenses.find((o) => o.code === code)?.name}
                />
              )}
            </div>
          </>
        )}
      </div>
      {actions(ready)}
    </form>
  );
}

/** What comes off, what goes on, and what stays. */
function WhatChanges({
  change,
  offenseName,
}: {
  change: TypeChange;
  offenseName: (code: string) => string | undefined;
}) {
  const offense = (code: string, name = offenseName(code)) => ({
    key: code,
    says: [code, name].filter(Boolean).join(' '),
  });
  const charge = (c: { id: string; name: string }) => ({ key: c.id, says: `${c.name} (charge)` });
  const comesOff = [...change.removeOffenses.map((o) => offense(o.code, o.name)), ...change.removeCharges.map(charge)];
  const goesOn = [
    ...change.addCodes.map((code) => offense(code)),
    ...(change.addCharge ? [charge(change.addCharge)] : []),
  ];
  const stays = [...change.keptOffenses.map((o) => offense(o.code, o.name)), ...change.keptCharges.map(charge)];
  return (
    <dl className={own.changes}>
      <dt>Comes off</dt>
      <Dd standIn>
        <Listed items={comesOff} none="Nothing" />
        {comesOff.length > 0 && (
          <span className={own.quiet}>
            {comesOff.length === 1
              ? 'The type put it on, and nobody has changed it since.'
              : 'The type put them on, and nobody has changed them since.'}
          </span>
        )}
      </Dd>
      <dt>Goes on</dt>
      <Dd standIn>
        <Listed items={goesOn} none="Nothing" />
        {change.why === 'force' && <span className={own.quiet}>{robberyText}</span>}
        {change.why === 'permission' && <span className={own.quiet}>{permissionText}</span>}
        {change.robberyBeside && change.why === undefined && <span className={own.quiet}>{robberyBesideText}</span>}
        {change.why === 'charge' && (
          <span className={own.quiet}>
            The charge on this report is of another offense for the state report, so none is filled in. Choose it in the
            NIBRS part.
          </span>
        )}
      </Dd>
      <dt>Stays</dt>
      <Dd standIn>
        <Listed items={stays} />
        <span className={own.quiet}>People, property, the narrative and all else on the report.</span>
        {change.itemsWithNoOffense && (
          <span className={own.quiet}>
            The items taken stay too, with no offense that takes them. If something was taken, add that offense in the
            NIBRS part, or take the items off.
          </span>
        )}
        {change.itemsOfAnotherKind && (
          <span className={own.quiet}>
            An item taken is of a kind that the new offense does not take, such as a vehicle on a theft. Add the offense
            it belongs to in the NIBRS part, or take the item off.
          </span>
        )}
        {change.seizedWithNoOffense && (
          <span className={own.quiet}>
            The seized drugs or drug equipment stay too, with no offense that takes them. Add their offense in the NIBRS
            part, or take the items off.
          </span>
        )}
        {change.damageWithNoOffense && (
          <span className={own.quiet}>
            The damaged items stay too, with no offense that takes them. If something was damaged on purpose, add
            vandalism (290) in the NIBRS part, or take the items off.
          </span>
        )}
      </Dd>
      {change.removeOffenses.length > 0 && (
        <>
          <dt>Your answers</dt>
          <Dd standIn>
            <span className={own.quiet}>
              {change.addCodes.length > 0
                ? `What you answered on ${change.removeOffenses.map((o) => o.code).join(' and ')} moves to the new offense where it asks the same. An answer it does not ask is left behind, and the report names it afterwards. What was filled in is asked again.`
                : 'What you answered on an offense that comes off goes with it, and the report names it afterwards.'}
            </span>
          </Dd>
        </>
      )}
    </dl>
  );
}

function Listed({ items, none }: { items: readonly { key: string; says: string }[]; none?: string }) {
  if (items.length === 0) return none ? <span>{none}</span> : null;
  return (
    <ul>
      {items.map((i) => (
        <li key={i.key}>
          <strong>{i.says}</strong>
        </li>
      ))}
    </ul>
  );
}

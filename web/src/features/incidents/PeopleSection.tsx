// The People section of the incident screen (spec web-incidents, PR 5b), as the classic ReportPersonsSection lists
// them: everyone on the report in a role ("Victim 1", "Witness 2"), each described as the report recorded them when
// they were added, and below, the people the linked arrests and citations name. A writer adds a person from the name
// index (found, or created there and then) or, for someone not identified, describes them (unidentified.ts), in one of
// the agency's roles; saves a person's row (role, statement, estimated age, description at the time), refreshes the
// report's copy from the name record, and takes a person off.
// Each change is saved at once and takes no lock on the report (the involvement commands take none, as for property);
// what is offered is decided by peopleRules (people.ts), which follows the server, and a refusal is shown as it comes.
import { PseudonymNote, textWithheldHint } from '../../components/PseudonymNote';
import { useCallback, useEffect, useEffectEvent, useId, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ChevronDown, ChevronUp, Pencil, Plus, RefreshCw, Trash2, UserPlus } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { unlessDeleted } from '../../api/deletedRecords';
import { picklistQuery } from '../../api/lookups';
import { createName } from '../../api/names';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { restrictionKeys } from '../../api/restrictions';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { HeightField } from '../../components/HeightField';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useContainHotkeys } from '../../layout/containHotkeys';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { NameSearch } from '../arrests/ArresteePicker';
import { NewNameDialog } from '../arrests/NewNameDialog';
import { picklistOptions } from '../arrests/PicklistField';
import { NamePicklists } from '../names/api';
import type { RecentRecord } from '../recent/api';
import { recentLabel } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import { incidentKeys, type Incident } from './api';
import {
  ageText,
  dateAndAge,
  describeBody,
  formatCalendarDate,
  incidentPersonsQuery,
  joinParts,
  linkPerson,
  personLimits,
  personName,
  personRolePicklist,
  personRowFieldFor,
  personRowIssues,
  personRowValues,
  personsKey,
  phoneText,
  refreshPerson,
  removePerson,
  roleText,
  takesEstimatedAge,
  personRowSnapshot,
  toUpdateRequest,
  updatePerson,
  type LinkedArrestee,
  type PeopleRules,
  type PersonRowField,
  type PersonRowValues,
  type ReportPerson,
  type ReportPersons,
} from './people';
import styles from './people.module.css';
import {
  emptyUnidentified,
  rowDetailsText,
  unidentifiedFieldFor,
  unidentifiedIssues,
  unidentifiedLastName,
  unidentifiedNameRequest,
  unidentifiedRowRequest,
  type UnidentifiedField,
  type UnidentifiedValues,
} from './unidentified';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { Dd, StandIn } from '../../components/Value';
import { OpeningRow, RowFact, openingRowList, useOpenedRow } from '../../components/OpeningRow';

export interface PeopleSectionProps {
  incident: Incident;
  user: CurrentUser;
  settings: AgencySettings;
  /** The section's heading (on the incident screen's card): focus returns there when a person is taken off. */
  headingId: string;
  rules: PeopleRules;
  /** Input in the section's forms counts as activity on the report, renewing its lock while it is edited. */
  onActivity?: (() => void) | undefined;
  /** Whether the Add form holds input: Submit for review waits for it, so the report never freezes without it. */
  onDraft?: ((hasInput: boolean) => void) | undefined;
  /**
   * Whether a person's row being edited holds changes: the report's Save is held while it does on an approved report,
   * whose Save ends the amendment and with it the row (roadmap 1.23, the owner's ruling on question 4).
   */
  onEditDraft?: ((hasInput: boolean) => void) | undefined;
  /** Opens with its Add form showing: the part was folded, and its button on the card pressed (components/EmptyParts). */
  startAdding?: boolean | undefined;
  /**
   * The reading layout (roadmap 4.13, D4): each person is a short row that opens to what the card holds. Left out, the
   * cards of the report being edited. The entries are the same elements either way, so a row being edited keeps what
   * was typed when the layout changes.
   */
  rows?: boolean | undefined;
  /** Opens with this person in the Add form: dropped on the folded part from the Recent panel, or put there with "Use". */
  startWith?: RecentRecord | undefined;
}

/** Whom the Add form has: a person chosen, or somebody not identified who is described there. */
interface AddChoice {
  chosen?: { id: string; label: string } | undefined;
  unknown: boolean;
}
const nobody: AddChoice = { unknown: false };

type Done = { kind: 'success' | 'info' | 'warning'; text: string };
type Hotkeys = AgencySettings['hotkeys'];
/**
 * Why the server refused, in its own words: a validation refusal's messages (its detail is generic), a server error's
 * reference for support, or the detail; undefined when the server could not be reached.
 */
function refusalText(err: unknown): string | undefined {
  if (!(err instanceof ApiProblem)) return undefined;
  const { problem } = err;
  if (err.code === ProblemCodes.validation) {
    const messages = Object.values(problem.errors ?? {}).flat();
    if (messages.length > 0) return messages.join(' ');
  }
  if (err.code === ProblemCodes.serverError && problem.traceId)
    return [problem.detail, `Reference: ${problem.traceId}.`].filter(Boolean).join(' ');
  return problem.detail;
}

const addFormId = 'add-person';

/** The row's save refused after an unidentified person was added: why, if the server said, and what was typed. */
type DetailsNotSaved = { reason: string | undefined; typed: string };

export function PeopleSection({
  incident,
  user,
  settings,
  headingId,
  rules,
  onActivity,
  onDraft,
  onEditDraft,
  startAdding = false,
  rows = false,
  startWith,
}: PeopleSectionProps) {
  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const { data, error } = useQuery({ ...incidentPersonsQuery(incident.id), enabled: () => notDeleted() });
  // With a person from the Recent panel the form opens as they are put in it, so that Undo shuts it again.
  const [adding, setAdding] = useState(startAdding && !startWith);
  const [done, setDone] = useState<Done>();
  // The entry whose heading takes focus once the list shows it (after a save: a change of role makes a new entry).
  const [focusEntry, setFocusEntry] = useState<string>();
  const addButton = useRef<HTMLButtonElement>(null);
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  // What was typed or chosen in the open form: kept on screen when the rules stop offering Add (Save on an amendment
  // releases the lock, and an approved report then takes no change), so Save never drops a half-filled form silently.
  const [addHasInput, setAddHasInput] = useState(false);
  // Whether the Add form holds more than a person, as it stands when Undo is pressed.
  const addHasMore = useRef(false);
  const onAddInput = useCallback((hasInput: boolean, hasMore: boolean) => {
    setAddHasInput(hasInput);
    addHasMore.current = hasMore;
  }, []);
  useEffect(() => {
    onDraft?.(addHasInput);
    return () => onDraft?.(false);
  }, [addHasInput, onDraft]);
  // Counts as unsaved (classic B0, D17) with no prompt of its own: the report's Submit already waits for it.
  useReportUnsaved(addHasInput);
  // The rows being edited that hold changes, by entry.
  const [changedRows, setChangedRows] = useState<ReadonlySet<string>>(() => new Set());
  const onRowInput = useCallback((entryId: string, hasInput: boolean) => {
    setChangedRows((rows) => {
      if (rows.has(entryId) === hasInput) return rows;
      const next = new Set(rows);
      if (hasInput) next.add(entryId);
      else next.delete(entryId);
      return next;
    });
  }, []);
  const rowsChanged = changedRows.size > 0;
  useEffect(() => {
    onEditDraft?.(rowsChanged);
    return () => onEditDraft?.(false);
  }, [rowsChanged, onEditDraft]);
  if (adding && !rules.canAdd && !addHasInput) setAdding(false);
  // Whom the Add form has is kept here, so that a person from the Recent panel (roadmap 5.1) can be put in it, open or not.
  const [choice, setChoice] = useState(nobody);
  // Whether nobody else can take that person's place now: they are being added, or their name record was just created.
  const [choiceFixed, setChoiceFixed] = useState(false);
  const noteUsed = useNoteUsed();
  const choose = (person: { id: string; label: string }) => {
    noteUsed('Name', person.id);
    setChoice({ chosen: person, unknown: false });
  };
  const recent = useRecordField({
    kind: 'person',
    label: 'People',
    hint: 'Drop here to add this person to the report.',
    // Never by who is on the report: the server says so when the person is added, as after a search.
    enabled: rules.canAdd && (adding || !rows) && !choiceFixed,
    // Somebody described instead is another choice, whoever was chosen before.
    value: choice.unknown ? undefined : choice.chosen?.id,
    take: (record) => {
      const label = recentLabel(record);
      onActivity?.();
      setDone(undefined);
      setAdding(true);
      setChoice({ chosen: { id: record.recordId, label }, unknown: false });
      return {
        text: `${label} chosen. Choose the role, then Add to the report.`,
        undo: () => {
          setChoice(choice);
          // The form it opened, unless the user went on in it.
          if (!adding && !addHasMore.current) setAdding(false);
        },
        next: () => document.getElementById(fieldId(addFormId, 'roleId')),
      };
    },
  });
  const startWithPerson = useEffectEvent(() => startWith && recent.put(startWith));
  useEffect(() => startWithPerson(), []);

  /** Reads the people again, and what a change to them can move: the readiness, and the review of an approved report. */
  const reread = async (): Promise<ReportPersons | undefined> => {
    // A juvenile among them marks the report (Juvenile), which the line at its top says.
    void queryClient.invalidateQueries({ queryKey: restrictionKeys.marks('incidents', incident.id) });
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: personsKey(incident.id), exact: true }),
      queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(incident.id) }),
      queryClient.invalidateQueries({ queryKey: incidentKeys.review(incident.id) }),
      // An amendment's first change, and a move back to approval, are on the report itself.
      ...(incident.reviewStatus === 'Approved'
        ? [queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id), exact: true })]
        : []),
    ]);
    return queryClient.getQueryData<ReportPersons>(personsKey(incident.id));
  };

  const people = data?.people ?? [];
  const arrestees = data?.arrestees ?? [];
  const arresteesId = useId();
  return (
    <div {...recent.fieldProps} className={`${styles.stack} ${recent.fieldProps.className}`}>
      {error ? <ProblemMessage error={error} action="Could not load the people on this report" /> : null}
      {rules.reason && <p className={styles.muted}>{rules.reason}</p>}
      {done && (
        <StatusMessage kind={done.kind} dismissible onDismiss={() => setDone(undefined)}>
          {done.text}
        </StatusMessage>
      )}
      {!error && !data && (
        <p aria-busy="true" className={styles.muted}>
          Loading the people…
        </p>
      )}
      {data && people.length === 0 && arrestees.length === 0 && (
        <p className={styles.muted}>No people are recorded on this report.</p>
      )}
      {people.length > 0 && (
        <ul className={rows ? openingRowList : styles.entries} aria-labelledby={headingId}>
          {people.map((p) => (
            <PersonCard
              key={p.involvementId}
              person={p}
              rows={rows}
              incidentId={incident.id}
              rules={rules}
              hotkeys={settings.hotkeys}
              zone={zone}
              clock={clock}
              focus={focusEntry === p.involvementId}
              onFocused={() => setFocusEntry(undefined)}
              onActivity={onActivity}
              onRowInput={onRowInput}
              onChanged={async (message, entryId) => {
                await reread();
                setDone({ kind: 'success', text: message });
                if (entryId) setFocusEntry(entryId);
                else focusWhenPresent(() => document.getElementById(headingId));
              }}
            />
          ))}
        </ul>
      )}
      {arrestees.length > 0 && (
        <>
          <h3 id={arresteesId} className={styles.subTitle}>
            From the linked arrests and citations
          </h3>
          <p className={styles.muted}>They are changed on those records.</p>
          <ul className={rows ? openingRowList : styles.entries} aria-labelledby={arresteesId}>
            {arrestees.map((a) => (
              <ArresteeCard key={`${a.recordType}-${a.recordId}`} arrestee={a} rows={rows} />
            ))}
          </ul>
        </>
      )}
      {(rules.canAdd || (adding && addHasInput)) &&
        (adding ? (
          <AddPersonForm
            canAdd={rules.canAdd}
            choice={choice}
            onChoose={choose}
            onUnknown={(unknown) => setChoice((c) => ({ ...c, unknown }))}
            onFixed={setChoiceFixed}
            chosenNote={recent.taken}
            given={recent.given}
            onHasInput={onAddInput}
            incidentId={incident.id}
            user={user}
            hotkeys={settings.hotkeys}
            onActivity={onActivity}
            onCancel={() => {
              setAdding(false);
              setChoice(nobody);
              // Back to Add once it is rendered; to the section heading only where the rules no longer offer Add.
              focusWhenPresent(() => addButton.current ?? (rules.canAdd ? null : document.getElementById(headingId)));
            }}
            onAdded={async (label, involvementId, linkedToExisting, detailsNotSaved) => {
              const fresh = await reread();
              const entry = fresh?.people.find((p) => p.involvementId === involvementId);
              const as = entry ? ` as ${roleText(entry)}` : '';
              setAdding(false);
              setChoice(nobody);
              setDone(
                linkedToExisting
                  ? {
                      kind: 'info',
                      text: `${label} is already on this report${entry ? as : ' in that role'}. Nothing was changed.`,
                    }
                  : detailsNotSaved !== undefined
                    ? {
                        kind: 'warning',
                        text: `${label} added to the report${as}, but the estimated age and description were not saved.${detailsNotSaved.reason ? ` ${detailsNotSaved.reason}` : ''} Edit the person to give them again (${detailsNotSaved.typed}).`,
                      }
                    : { kind: 'success', text: `${label} added to the report${as}.` },
              );
              if (entry) setFocusEntry(entry.involvementId);
              else focusWhenPresent(() => addButton.current);
            }}
          />
        ) : (
          <div className={styles.formActions}>
            <Button
              ref={addButton}
              onPress={() => {
                setDone(undefined);
                setAdding(true);
              }}
            >
              <Plus aria-hidden="true" />
              Add person
            </Button>
          </div>
        ))}
      {recent.note}
    </div>
  );
}

/** One person on the report: their role and number, the report's copy of them, and what may be done. */
function PersonCard({
  person: p,
  rows,
  incidentId,
  rules,
  hotkeys,
  zone,
  clock,
  focus,
  onFocused,
  onActivity,
  onRowInput,
  onChanged,
}: {
  person: ReportPerson;
  /** A short row that opens (the reading layout), not a card. */
  rows: boolean;
  incidentId: string;
  rules: PeopleRules;
  hotkeys: Hotkeys;
  zone: string;
  clock: string;
  focus: boolean;
  onFocused: () => void;
  onActivity: (() => void) | undefined;
  /** Whether this person's row, while edited, holds changes. */
  onRowInput: (entryId: string, hasInput: boolean) => void;
  /** After a change: the message, and the entry to focus (none when the person was taken off). */
  onChanged: (message: string, entryId: string | undefined) => Promise<void>;
}) {
  const [editing, setEditing] = useState(false);
  const entryId = p.involvementId;
  const onHasInput = useCallback((hasInput: boolean) => onRowInput(entryId, hasInput), [onRowInput, entryId]);
  const [showDetails, setShowDetails] = useState(false);
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [problem, setProblem] = useState<unknown>();
  const [confirmRemove, setConfirmRemove] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  const headingId = `person-${p.involvementId}`;
  // A row being edited, a question about it and a refusal are never behind a closed row.
  const held = (editing && rules.canEdit) || confirmRemove || busy || problem !== undefined;
  const [opened, setOpened] = useOpenedRow(headingId, rows && held);
  const detailsId = `${headingId}-details`;
  const who = `${roleText(p)}: ${personName(p)}`;
  if (editing && !rules.canEdit) setEditing(false);
  if (confirmRemove && !rules.canRemove) setConfirmRemove(false);
  // The row the focus is sent to (just added, or just saved) is open: what was entered is read back where it was typed.
  if (focus && !opened) setOpened(true);

  useEffect(() => {
    if (!focus) return;
    heading.current?.focus();
    onFocused();
  }, [focus, onFocused]);

  const act = async (send: () => Promise<unknown>, message: string, entryId: string | undefined) => {
    if (busyRef.current) return;
    busyRef.current = true;
    setBusy(true);
    setProblem(undefined);
    try {
      await send();
      await onChanged(message, entryId);
    } catch (e) {
      setProblem(e);
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  const s = p.snapshot;
  const canRefresh = rules.canRefresh && p.nameRecordDiffers && !p.nameRecordDeleted;
  return (
    <OpeningRow
      headingId={headingId}
      headingRef={heading}
      heading={who}
      about={who}
      opens={rows}
      open={opened}
      onOpenChange={setOpened}
      held={held}
      cardClassName={styles.entry}
      headClassName={styles.entryHead}
      titleClassName={styles.entryTitle}
      marks={
        <>
          {s?.isUnidentified && <span className={styles.tag}>Unidentified</span>}
          {p.pseudonym && <span className={`${styles.tag} ${styles.tagWarning}`}>Pseudonym</span>}
          {p.nameRecordDeleted && <span className={`${styles.tag} ${styles.tagDanger}`}>Name record deleted</span>}
          {p.nameRecordDiffers && !p.nameRecordDeleted && (
            <span className={`${styles.tag} ${styles.tagWarning}`}>Name record changed</span>
          )}
        </>
      }
      // The page's own words for age, sex and race; one that is not recorded is left out of the short row.
      facts={
        <>
          {ageText(p) !== '—' && <RowFact>{ageText(p)}</RowFact>}
          {joinParts(s?.sex, s?.race) !== '—' && <RowFact>{joinParts(s?.sex, s?.race)}</RowFact>}
        </>
      }
      // A warning never folds (D3): the pseudonym's note and what became of the name record stay on a closed row.
      always={
        <>
          <PseudonymNote pseudonym={p.pseudonym} withheld={p.nameWithheld} className={styles.muted} />
          {p.nameRecordDeleted && (
            <p className={styles.muted}>The name record was deleted. The report keeps its own copy of the person.</p>
          )}
          {p.nameRecordDiffers && !p.nameRecordDeleted && (
            <p className={styles.muted}>
              The name record has changed since this report copied it.
              {canRefresh ? ' Refresh the copy to take the record as it is now.' : ''}
            </p>
          )}
        </>
      }
    >
      <dl className={styles.facts}>
        <Fact label="Date of birth (age)">{ageText(p)}</Fact>
        <Fact label="Sex / race">{joinParts(s?.sex, s?.race)}</Fact>
        <Fact label="Statement taken">
          {p.statementTaken == null ? 'Not recorded' : p.statementTaken ? 'Yes' : 'No'}
        </Fact>
        {p.descriptionAtTime && (
          <Fact label="Description at the time" wide>
            <span className={styles.prewrap}>{p.descriptionAtTime}</span>
          </Fact>
        )}
      </dl>
      {showDetails && (
        <dl id={detailsId} className={styles.facts}>
          {s ? (
            <>
              <Fact label="Description">{describeBody(s)}</Fact>
              <Fact label="Address">{s.address ?? '—'}</Fact>
              <Fact label="Phone">{phoneText(s)}</Fact>
              <Fact label="Copied" wide>
                {s.sourceNameRecordNumber != null
                  ? `From name No. ${s.sourceNameRecordNumber} on ${formatInstant(utcInstant(s.capturedAtUtc), zone, clock)}`
                  : `Recorded on ${formatInstant(utcInstant(s.capturedAtUtc), zone, clock)}`}
              </Fact>
            </>
          ) : (
            <Fact label="Copied" wide>
              <StandIn>No copy: the person was put on the report before reports kept one.</StandIn>
            </Fact>
          )}
        </dl>
      )}
      {/* The name record, for a reader of names (the API gives its number only to one). */}
      {p.nameRecordNumber != null && !p.nameRecordDeleted && (
        <p>
          <Link to="/names/$nameId" params={{ nameId: p.nameId }} className="standaloneLink">
            Open name No. {p.nameRecordNumber}
          </Link>
        </p>
      )}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action={`Could not change ${roleText(p)}`}
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {/* The row and the question go as soon as the rules no longer allow them (an amendment ended, say). */}
      {editing && rules.canEdit ? (
        <PersonRowForm
          person={p}
          incidentId={incidentId}
          canChooseRole={rules.canChooseRole}
          hotkeys={hotkeys}
          onActivity={onActivity}
          onHasInput={onHasInput}
          onCancel={() => {
            setEditing(false);
            focusWhenPresent(() => heading.current);
          }}
          onSaved={async (entryId) => {
            await onChanged(`${personName(p)} saved.`, entryId);
            setEditing(false);
          }}
        />
      ) : (
        <div className={styles.formActions}>
          <Button
            variant="quiet"
            aria-expanded={showDetails}
            aria-controls={showDetails ? detailsId : undefined}
            aria-label={`${showDetails ? 'Fewer details' : 'More details'} about ${who}`}
            onPress={() => setShowDetails((v) => !v)}
          >
            {showDetails ? <ChevronUp aria-hidden="true" /> : <ChevronDown aria-hidden="true" />}
            {showDetails ? 'Fewer details' : 'More details'}
          </Button>
          {rules.canEdit && (
            <Button
              onPress={() => {
                setProblem(undefined);
                setEditing(true);
              }}
              isDisabled={busy}
              aria-label={`Edit ${who}`}
            >
              <Pencil aria-hidden="true" />
              Edit
            </Button>
          )}
          {canRefresh && (
            <Button
              onPress={() =>
                void act(
                  () => refreshPerson(incidentId, p.involvementId),
                  `The report's copy of ${personName(p)} now matches the name record.`,
                  p.involvementId,
                )
              }
              isDisabled={busy}
              aria-label={`Refresh from the name record: ${who}`}
            >
              <RefreshCw aria-hidden="true" />
              Refresh from the name record
            </Button>
          )}
          {rules.canRemove && (
            <Button
              variant="quiet"
              onPress={() => setConfirmRemove(true)}
              isDisabled={busy}
              aria-label={`Remove ${who}`}
            >
              <Trash2 aria-hidden="true" />
              Remove
            </Button>
          )}
        </div>
      )}
      <ConfirmDialog
        isOpen={confirmRemove && rules.canRemove}
        title={`Remove ${personName(p)} (${roleText(p)}) from the report?`}
        confirmLabel="Remove"
        onCancel={() => setConfirmRemove(false)}
        onConfirm={() => {
          setConfirmRemove(false);
          void act(
            () => removePerson(incidentId, p.involvementId),
            `${roleText(p)} removed from the report.`,
            undefined,
          );
        }}
      >
        The entry is kept in the report’s history, and the number {p.sequenceNumber} is not reused.
      </ConfirmDialog>
    </OpeningRow>
  );
}

const rowLabels: Record<PersonRowField, string> = {
  roleId: 'Role',
  statement: 'Statement taken',
  ageLow: 'Estimated age, from',
  ageHigh: 'Estimated age, to',
  description: 'Description and clothing at the time',
};

const statementOptions = [
  { id: '', label: 'Not recorded' },
  { id: 'yes', label: 'Yes' },
  { id: 'no', label: 'No' },
];

/** The person's row, every field saved at once, as the classic row is. */
function PersonRowForm({
  person: p,
  incidentId,
  canChooseRole,
  hotkeys,
  onActivity,
  onHasInput,
  onCancel,
  onSaved,
}: {
  person: ReportPerson;
  incidentId: string;
  canChooseRole: boolean;
  hotkeys: Hotkeys;
  onActivity: (() => void) | undefined;
  onHasInput: (hasInput: boolean) => void;
  onCancel: () => void;
  /** With the entry the row ended on (a change of role moves it to a new one). */
  onSaved: (entryId: string) => Promise<void>;
}) {
  const formId = `person-row-${p.involvementId}`;
  const queryClient = useQueryClient();
  const roles = useQuery({ ...picklistQuery(personRolePicklist), enabled: canChooseRole });
  const [values, setValues] = useState<PersonRowValues>(() => personRowValues(p));
  const [openedValues] = useState(values);
  const hasInput = (Object.keys(values) as (keyof PersonRowValues)[]).some((k) => values[k] !== openedValues[k]);
  useEffect(() => {
    onHasInput(hasInput);
    return () => onHasInput(false);
  }, [hasInput, onHasInput]);
  // The row the editor opened on and the incident's version it was read with (roadmap 1.27 follow-up). The save reads
  // the row again and sends that read's version while the row is still the one opened on, else this one: a row opened
  // while a victim's pseudonym was in force is refused (409 `concurrency`) once it is withdrawn rather than saving the
  // screened description over the recorded one, and the report's save meanwhile, by this user or another, which leaves
  // the row as it was, does not refuse it.
  const [opened] = useState(() => ({ row: personRowSnapshot(p), version: p.incidentVersion ?? null }));
  const [issues, setIssues] = useState<Partial<Record<PersonRowField, string>>>({});
  // The server's validation messages that name no field of the row, listed in the summary.
  const [unplaced, setUnplaced] = useState<string[]>([]);
  // Each failed save moves focus to the error summary (frontend-conventions, "Forms").
  const [failedSaves, setFailedSaves] = useState(0);
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const section = useRef<HTMLElement>(null);
  const title = useRef<HTMLHeadingElement>(null);
  useEffect(() => title.current?.focus(), []);
  const takesAge = takesEstimatedAge(p);
  const set = (field: PersonRowField) => (value: string) => {
    onActivity?.();
    setValues((v) => ({ ...v, [field]: value }));
    setIssues((i) => ({ ...i, [field]: undefined }));
  };
  const fail = (found: Partial<Record<PersonRowField, string>>, other: string[] = []) => {
    setIssues(found);
    setUnplaced(other);
    setFailedSaves((n) => n + 1);
  };

  const runSave = async () => {
    if (sendingRef.current) return;
    const found = personRowIssues(values, takesAge);
    if (Object.values(found).some(Boolean)) {
      fail(found);
      return;
    }
    sendingRef.current = true;
    setIssues({});
    setUnplaced([]);
    setProblem(undefined);
    setSending(true);
    try {
      const now = (await queryClient.fetchQuery({ ...incidentPersonsQuery(incidentId), staleTime: 0 })).people.find(
        (r) => r.involvementId === p.involvementId,
      );
      const saved = await updatePerson(incidentId, p.involvementId, {
        ...toUpdateRequest(values, takesAge),
        expectedVersion: now && personRowSnapshot(now) === opened.row ? (now.incidentVersion ?? null) : opened.version,
      });
      await onSaved(saved.involvementId);
    } catch (err) {
      // The server's field errors on their fields; anything else (a refusal by rule) above the form.
      if (err instanceof ApiProblem && err.code === ProblemCodes.validation) {
        const placed: Partial<Record<PersonRowField, string>> = {};
        const unplaced: string[] = [];
        for (const [name, messages] of Object.entries(err.problem.errors ?? {})) {
          const field = personRowFieldFor(name);
          if (field) placed[field] = messages.join(' ');
          else unplaced.push(messages.join(' '));
        }
        if (Object.keys(placed).length === 0 && unplaced.length === 0) setProblem(err);
        else fail(placed, unplaced);
      } else {
        // Refused as stale (roadmap 1.27 follow-up): the list is read again, so Cancel and Edit open the row with the
        // incident's newer version rather than refusing again; this editor keeps what was typed, and its version.
        if (err instanceof ApiProblem && err.code === ProblemCodes.concurrency)
          void queryClient.invalidateQueries({ queryKey: personsKey(incidentId), exact: true });
        setProblem(err);
      }
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    void runSave();
  };

  useContainHotkeys(section, hotkeys, () => void runSave());

  const options = roles.data
    ? picklistOptions(roles.data, p.roleId, p.roleLabel ?? undefined).filter((o) => o.id !== '')
    : [{ id: p.roleId, label: p.roleLabel ?? '…' }];
  return (
    <section ref={section} className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h4 id={`${formId}-title`} ref={title} tabIndex={-1}>
        Edit {roleText(p)}: {personName(p)}
      </h4>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not save the person" onDismiss={() => setProblem(undefined)} />
      )}
      <ErrorSummary
        formId={formId}
        errors={Object.fromEntries(
          Object.entries(issues)
            .filter(([, message]) => message)
            .map(([field, message]) => [field, { type: 'check', message }]),
        )}
        labels={rowLabels}
        other={unplaced}
        submitCount={failedSaves}
      />
      <Form id={formId} label={`Edit ${roleText(p)}`} onSubmit={submit} className={styles.stack}>
        <div className={styles.fieldGrid}>
          {canChooseRole ? (
            <SelectField
              id={fieldId(formId, 'roleId')}
              label="Role"
              isRequired
              options={options}
              selectedKey={values.roleId}
              onSelectionChange={set('roleId')}
              error={issues.roleId}
              help="A new role gives the person the next number in it."
            />
          ) : (
            <TextField
              id={fieldId(formId, 'roleId')}
              label="Role"
              value={p.roleLabel ?? ''}
              isReadOnly
              description="Your role cannot read the agency's picklists, so the role stays as it is."
            />
          )}
          <SelectField
            id={fieldId(formId, 'statement')}
            label="Statement taken"
            options={statementOptions}
            selectedKey={values.statement}
            onSelectionChange={set('statement')}
            error={issues.statement}
          />
          {takesAge && (
            <>
              <TextField
                id={fieldId(formId, 'ageLow')}
                label="Estimated age, from"
                value={values.ageLow}
                onChange={set('ageLow')}
                error={issues.ageLow}
                maxLength={3}
                help="For someone whose date of birth is not known. One number for an exact estimate."
              />
              <TextField
                id={fieldId(formId, 'ageHigh')}
                label="Estimated age, to"
                value={values.ageHigh}
                onChange={set('ageHigh')}
                error={issues.ageHigh}
                maxLength={3}
              />
            </>
          )}
        </div>
        {canChooseRole && roles.error ? <ProblemMessage error={roles.error} action="Could not load the roles" /> : null}
        <TextField
          id={fieldId(formId, 'description')}
          label="Description and clothing at the time"
          multiline
          rows={3}
          value={values.description}
          onChange={set('description')}
          error={issues.description}
          maxLength={personLimits.description}
          isReadOnly={p.descriptionWithheld}
          description={p.descriptionWithheld ? textWithheldHint : undefined}
          placeholder="For example: red hooded sweatshirt, dark jeans, white sneakers; fled north on foot."
        />
        <div className={styles.formActions}>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {sending ? 'Saving…' : 'Save'}
          </Button>
          <Button variant="quiet" onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}

/**
 * Choosing a person from the name index (or creating one there) and a role, then putting them on the report; or, for
 * someone not identified, describing them (unidentified.ts): their name record is created marked unidentified, put on the
 * report in the role, and their row given the estimated age and description.
 */
function AddPersonForm({
  canAdd,
  choice: { chosen, unknown },
  onChoose,
  onUnknown,
  onFixed,
  chosenNote,
  given,
  onHasInput,
  incidentId,
  user,
  hotkeys,
  onActivity,
  onCancel,
  onAdded,
}: {
  /** False when the rules no longer offer Add: the form stays only to keep what was typed, and says so. */
  canAdd: boolean;
  /** Whom the form has. The section's, so that a person can be put in it from the Recent panel. */
  choice: AddChoice;
  onChoose: (person: { id: string; label: string }) => void;
  onUnknown: (unknown: boolean) => void;
  /** Whether nobody else can take the person's place: they are being added, or their own name record was just created. */
  onFixed: (isFixed: boolean) => void;
  /** What the section says of a person who came from the Recent panel. */
  chosenNote: React.ReactNode;
  /** How many people came from there: what was typed to search for somebody goes with each. */
  given: number;
  /** Whether anything is entered, and whether anything besides the person chosen is. */
  onHasInput: (hasInput: boolean, hasMore: boolean) => void;
  incidentId: string;
  user: CurrentUser;
  hotkeys: Hotkeys;
  onActivity: (() => void) | undefined;
  onCancel: () => void;
  /** `detailsNotSaved` when the person was added but the row's age and description were refused. */
  onAdded: (
    label: string,
    involvementId: string,
    linkedToExisting: boolean,
    detailsNotSaved?: DetailsNotSaved,
  ) => Promise<void>;
}) {
  const formId = addFormId;
  const queryClient = useQueryClient();
  const roles = useQuery(picklistQuery(personRolePicklist));
  // Someone not identified is a new name record, so only a user who may create one is offered it.
  const mayDescribe = hasPermission(user, Permissions.nameWrite);
  const [described, setDescribed] = useState<UnidentifiedValues>(emptyUnidentified);
  // The unidentified person's name record once created: a later press (after the report refused the add) puts this one
  // on the report rather than creating another, and how they looked is no longer changed here.
  const created = useRef<{ id: string; recordNumber: number }>(undefined);
  const [createdNumber, setCreatedNumber] = useState<number>();
  const [roleId, setRoleId] = useState('');
  const [typed, setTyped] = useState('');
  const [givenBefore, setGivenBefore] = useState(given);
  if (given !== givenBefore) {
    setGivenBefore(given);
    setTyped('');
  }
  // Ticked, the box counts as input; unticked, what was described is hidden and sends nothing, so it does not count.
  const hasMore = Boolean(roleId || typed || unknown);
  const hasInput = Boolean(chosen) || hasMore;
  useEffect(() => {
    onHasInput(hasInput, hasMore);
    return () => onHasInput(false, false);
  }, [hasInput, hasMore, onHasInput]);
  const [creating, setCreating] = useState(false);
  const [issues, setIssues] = useState<{ nameId?: string | undefined; roleId?: string | undefined }>({});
  const [describedIssues, setDescribedIssues] = useState<Partial<Record<UnidentifiedField, string>>>({});
  // Each refused press in the unidentified form moves focus to its error summary (frontend-conventions, "Forms").
  const [failedAdds, setFailedAdds] = useState(0);
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const isFixed = sending || createdNumber !== undefined;
  useEffect(() => {
    onFixed(isFixed);
    return () => onFixed(false);
  }, [isFixed, onFixed]);
  const section = useRef<HTMLElement>(null);
  const searchId = fieldId(formId, 'nameId');
  useEffect(() => document.getElementById(searchId)?.focus(), [searchId]);

  // Whoever is chosen, here or from the Recent panel, answers "choose the person".
  const nameIssue = chosen ? undefined : issues.nameId;
  const describe = (field: UnidentifiedField) => (value: string) => {
    onActivity?.();
    setDescribed((v) => ({ ...v, [field]: value }));
    setDescribedIssues((i) => ({ ...i, [field]: undefined }));
  };

  const addIdentified = async () => {
    const found = {
      nameId: chosen ? undefined : 'Choose the person from the name index.',
      roleId: roleId ? undefined : 'Role is required.',
    };
    setIssues(found);
    if (!chosen || !roleId) {
      document.getElementById(fieldId(formId, found.nameId ? 'nameId' : 'roleId'))?.focus();
      return;
    }
    const linked = await linkPerson(incidentId, chosen.id, roleId);
    await onAdded(chosen.label, linked.involvementId, linked.linkedToExisting);
  };

  const addUnidentified = async () => {
    const found = unidentifiedIssues(described);
    const roleIssue = roleId ? undefined : 'Role is required.';
    setIssues({ roleId: roleIssue });
    setDescribedIssues(found);
    if (roleIssue || Object.values(found).some(Boolean)) {
      setFailedAdds((n) => n + 1);
      return;
    }
    try {
      if (!created.current) {
        const answer = await createName(unidentifiedNameRequest(described));
        void queryClient.invalidateQueries({ queryKey: ['names'] });
        const id = (answer as { name?: { id?: string } } | undefined)?.name?.id;
        if (!id) throw new Error('The name record was created, but its answer could not be read.');
        created.current = { id, recordNumber: answer.recordNumber };
        setCreatedNumber(answer.recordNumber);
      }
    } catch (err) {
      // The name's own validation errors on their fields; anything else above the form.
      if (err instanceof ApiProblem && err.code === ProblemCodes.validation) {
        const placed: Partial<Record<UnidentifiedField, string>> = {};
        for (const [name, messages] of Object.entries(err.problem.errors ?? {})) {
          const field = unidentifiedFieldFor(name);
          if (field) placed[field] = messages.join(' ');
        }
        if (Object.keys(placed).length > 0) {
          setDescribedIssues(placed);
          setFailedAdds((n) => n + 1);
          return;
        }
      }
      throw err;
    }
    const linked = await linkPerson(incidentId, created.current.id, roleId);
    // The person is on the report now: a refusal of the row's age and description is said once they are listed.
    const row = linked.linkedToExisting ? undefined : unidentifiedRowRequest(described, roleId);
    let entryId = linked.involvementId;
    let detailsNotSaved: DetailsNotSaved | undefined;
    if (row) {
      try {
        entryId = (await updatePerson(incidentId, linked.involvementId, row)).involvementId;
      } catch (err) {
        detailsNotSaved = {
          reason: refusalText(err),
          typed: rowDetailsText(described),
        };
      }
    }
    await onAdded('Unidentified person', entryId, linked.linkedToExisting, detailsNotSaved);
  };

  const runAdd = async () => {
    // The Save hotkey comes here too: the server would refuse it, so it is not sent.
    if (sendingRef.current || !canAdd) return;
    sendingRef.current = true;
    setProblem(undefined);
    setSending(true);
    try {
      await (unknown ? addUnidentified() : addIdentified());
    } catch (err) {
      setProblem(err);
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    void runAdd();
  };

  useContainHotkeys(section, hotkeys, () => void runAdd());

  const roleField = (
    <SelectField
      id={fieldId(formId, 'roleId')}
      label="Role"
      isRequired
      placeholder="Choose a role"
      options={(roles.data ?? []).map((r) => ({ id: r.id, label: r.label }))}
      selectedKey={roleId}
      onSelectionChange={(k) => {
        onActivity?.();
        setRoleId(k);
        setIssues((i) => ({ ...i, roleId: undefined }));
      }}
      error={issues.roleId}
    />
  );
  return (
    <section ref={section} className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h3 id={`${formId}-title`}>Add a person</h3>
      {!canAdd && (
        <StatusMessage kind="warning">
          People cannot be added from here now. What you entered is kept: add the person once the report can change
          again, or Cancel to discard it.
        </StatusMessage>
      )}
      <p className={styles.muted}>
        The report keeps a copy of how the name record describes the person now.
        {mayDescribe
          ? ' For someone not identified, tick "Not identified" and describe them.'
          : ' Someone not identified is added on the Names screen as an unidentified person, by a user who may create names.'}
      </p>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not add the person" onDismiss={() => setProblem(undefined)} />
      )}
      {unknown && (
        <ErrorSummary
          formId={formId}
          errors={Object.fromEntries(
            Object.entries({ ...describedIssues, roleId: issues.roleId })
              .filter(([, message]) => message)
              .map(([field, message]) => [field, { type: 'check', message }]),
          )}
          labels={unidentifiedLabels}
          submitCount={failedAdds}
        />
      )}
      <Form id={formId} label="Add a person" onSubmit={submit} className={styles.stack}>
        {mayDescribe && (
          <CheckboxField
            id={fieldId(formId, 'unknown')}
            label="Not identified (an unknown person)"
            isSelected={unknown}
            // Fixed once their name record exists: it is the one put on the report.
            isReadOnly={createdNumber !== undefined || sending}
            onChange={(selected) => {
              onActivity?.();
              onUnknown(selected);
              setIssues({});
              setDescribedIssues({});
            }}
            description={
              unknown
                ? `A name record marked unidentified is created ("${unidentifiedLastName}"), and the report keeps the age and description.`
                : undefined
            }
          />
        )}
        {unknown ? (
          <UnidentifiedFields
            formId={formId}
            values={described}
            issues={describedIssues}
            onChange={describe}
            createdNumber={createdNumber}
            isReadOnly={sending}
            roleField={roleField}
          />
        ) : (
          <>
            {chosen && (
              <p className={styles.chosen}>
                Person: <strong>{chosen.label}</strong>
              </p>
            )}
            {chosenNote}
            <NameSearch
              id={searchId}
              label={chosen ? 'Choose another person' : 'Person (required)'}
              fieldError={nameIssue}
              given={given}
              onActivity={onActivity}
              onTyped={setTyped}
              onChoose={({ id, label }) => onChoose({ id, label })}
            />
            {/* A person not in the index: added there and then, search first (NewNameDialog), and chosen. */}
            {mayDescribe && (
              <div className={styles.formActions}>
                <Button variant="quiet" onPress={() => setCreating(true)} isDisabled={sending}>
                  <UserPlus aria-hidden="true" />
                  New name…
                </Button>
              </div>
            )}
            <div className={styles.fieldGrid}>{roleField}</div>
          </>
        )}
        {roles.error ? <ProblemMessage error={roles.error} action="Could not load the roles" /> : null}
        <div className={styles.formActions}>
          <Button variant="primary" type="submit" isDisabled={sending || !canAdd}>
            {sending ? 'Adding…' : 'Add to the report'}
          </Button>
          <Button variant="quiet" onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
        </div>
      </Form>
      {creating && (
        <NewNameDialog
          typed={typed}
          onCancel={() => {
            setCreating(false);
            focusAfterDialog(() => document.getElementById(searchId));
          }}
          onChosen={(n) => {
            setCreating(false);
            onChoose({ id: n.id, label: n.label });
            focusAfterDialog(() => document.getElementById(fieldId(formId, 'roleId')));
          }}
        />
      )}
    </section>
  );
}

const unidentifiedLabels: Record<UnidentifiedField | 'roleId', string> = {
  roleId: 'Role',
  sexId: 'Sex',
  raceId: 'Race',
  ethnicityId: 'Ethnicity',
  height: 'Height',
  weightLbs: 'Weight (lb)',
  hairColorId: 'Hair',
  eyeColorId: 'Eyes',
  ageLow: 'Estimated age, from',
  ageHigh: 'Estimated age, to',
  description: 'Description and clothing at the time',
};

/**
 * How someone not identified looked (their name record) and what the report says of them (estimated age, description),
 * with the role between them. Once their name record exists its fields are fixed: it is the one put on the report.
 */
function UnidentifiedFields({
  formId,
  values,
  issues,
  onChange,
  createdNumber,
  isReadOnly,
  roleField,
}: {
  formId: string;
  values: UnidentifiedValues;
  issues: Partial<Record<UnidentifiedField, string>>;
  onChange: (field: UnidentifiedField) => (value: string) => void;
  createdNumber: number | undefined;
  isReadOnly: boolean;
  roleField: React.ReactNode;
}) {
  const sexes = useQuery(picklistQuery(NamePicklists.sex));
  const races = useQuery(picklistQuery(NamePicklists.race));
  const ethnicities = useQuery(picklistQuery(NamePicklists.ethnicity));
  const hair = useQuery(picklistQuery(NamePicklists.hairColor));
  const eyes = useQuery(picklistQuery(NamePicklists.eyeColor));
  const fixed = createdNumber !== undefined || isReadOnly;
  const select = (field: UnidentifiedField, label: string, items: { id: string; label: string }[] | undefined) => (
    <SelectField
      id={fieldId(formId, field)}
      label={label}
      options={picklistOptions(items, values[field], undefined)}
      selectedKey={values[field]}
      onSelectionChange={(k) => {
        if (!fixed) onChange(field)(String(k ?? ''));
      }}
      isDisabled={createdNumber !== undefined}
      error={issues[field]}
    />
  );
  const failed = [sexes, races, ethnicities, hair, eyes].find((q) => q.error)?.error;
  return (
    <>
      {createdNumber !== undefined && (
        <p className={styles.muted}>
          Their name record (No. {createdNumber}) was created; press Add to the report to put it on the report. Cancel
          leaves it in the name index, on no report.
        </p>
      )}
      <div className={styles.fieldGrid}>
        {roleField}
        <TextField
          id={fieldId(formId, 'ageLow')}
          label="Estimated age, from"
          value={values.ageLow}
          onChange={onChange('ageLow')}
          error={issues.ageLow}
          inputMode="numeric"
          maxLength={3}
          isReadOnly={isReadOnly}
          help="One number for an exact estimate."
        />
        <TextField
          id={fieldId(formId, 'ageHigh')}
          label="Estimated age, to"
          value={values.ageHigh}
          onChange={onChange('ageHigh')}
          error={issues.ageHigh}
          inputMode="numeric"
          maxLength={3}
          isReadOnly={isReadOnly}
        />
        {select('sexId', 'Sex', sexes.data)}
        {select('raceId', 'Race', races.data)}
        {select('ethnicityId', 'Ethnicity', ethnicities.data)}
        <HeightField
          id={fieldId(formId, 'height')}
          value={values.height}
          onChange={onChange('height')}
          error={issues.height}
          isReadOnly={fixed}
        />
        <TextField
          id={fieldId(formId, 'weightLbs')}
          label="Weight (lb)"
          value={values.weightLbs}
          onChange={onChange('weightLbs')}
          error={issues.weightLbs}
          inputMode="numeric"
          maxLength={4}
          isReadOnly={fixed}
        />
        {select('hairColorId', 'Hair', hair.data)}
        {select('eyeColorId', 'Eyes', eyes.data)}
      </div>
      {failed ? <ProblemMessage error={failed} action="Could not load the descriptions to choose from" /> : null}
      <TextField
        id={fieldId(formId, 'description')}
        label="Description and clothing at the time"
        multiline
        rows={3}
        value={values.description}
        onChange={onChange('description')}
        error={issues.description}
        maxLength={personLimits.description}
        isReadOnly={isReadOnly}
        placeholder="For example: red hooded sweatshirt, dark jeans, white sneakers; fled north on foot."
      />
    </>
  );
}

/** A person a linked arrest or citation names: read from that record, changed there. */
function ArresteeCard({ arrestee: a, rows }: { arrestee: LinkedArrestee; rows: boolean }) {
  const cited = a.recordType === 'Citation';
  const number = a.recordNum ?? `No. ${a.recordNumber}`;
  return (
    <li className={rows ? styles.plainRow : styles.entry}>
      <p>
        <strong>{cited ? 'Cited' : 'Arrestee'}: </strong>
        {a.nameId && a.nameRecordNumber != null ? (
          <Link to="/names/$nameId" params={{ nameId: a.nameId }}>
            {a.displayName}
          </Link>
        ) : (
          a.displayName
        )}
      </p>
      <PseudonymNote pseudonym={a.pseudonym} withheld={a.nameWithheld} className={styles.muted} />
      {cited && <p className={styles.muted}>Reported to NIBRS as an arrestee.</p>}
      <dl className={styles.facts}>
        <Fact label="Date of birth (age)">{dateAndAge(a.dateOfBirth, a.ageAtTime)}</Fact>
        <Fact label="Sex / race">{joinParts(a.sex, a.race)}</Fact>
        {/* A whole row, so the date stays on the link's line (a link alone on its line is under the touch target size). */}
        <Fact label={cited ? 'Citation' : 'Arrest'} wide>
          {cited ? (
            <Link to="/citations/$citationId" params={{ citationId: a.recordId }}>
              Citation {number}
            </Link>
          ) : (
            <Link to="/arrests/$arrestId" params={{ arrestId: a.recordId }}>
              Arrest {number}
            </Link>
          )}
          {formatCalendarDate(a.date) ? ` · ${formatCalendarDate(a.date)}` : ''}
        </Fact>
      </dl>
    </li>
  );
}

function Fact({ label, children, wide }: { label: string; children: React.ReactNode; wide?: boolean }) {
  return (
    <div className={[styles.fact, wide ? styles.factWide : ''].join(' ')}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

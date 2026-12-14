// The People section of the incident screen (spec web-incidents, PR 5b), as the classic ReportPersonsSection lists
// them: everyone on the report in a role ("Victim 1", "Witness 2"), each described as the report recorded them when
// they were added, and below, the people the linked arrests and citations name. A writer adds a person from the name
// index (found, or created there and then) in one of the agency's roles, saves a person's row (role, statement,
// estimated age, description at the time), refreshes the report's copy from the name record, and takes a person off.
// Each change is saved at once and takes no lock on the report (the involvement commands take none, as for property);
// what is offered is decided by peopleRules (people.ts), which follows the server, and a refusal is shown as it comes.
import { PseudonymNote, textWithheldHint } from '../../components/PseudonymNote';
import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ChevronDown, ChevronUp, Pencil, Plus, RefreshCw, Trash2, UserPlus } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { unlessDeleted } from '../../api/deletedRecords';
import { picklistQuery } from '../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useContainHotkeys } from '../../layout/containHotkeys';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { NameSearch } from '../arrests/ArresteePicker';
import { NewNameDialog } from '../arrests/NewNameDialog';
import { picklistOptions } from '../arrests/PicklistField';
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
import { useReportUnsaved } from '../../components/useUnsavedGuard';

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
}

type Done = { kind: 'success' | 'info'; text: string };
type Hotkeys = AgencySettings['hotkeys'];

export function PeopleSection({
  incident,
  user,
  settings,
  headingId,
  rules,
  onActivity,
  onDraft,
  onEditDraft,
}: PeopleSectionProps) {
  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const { data, error } = useQuery({ ...incidentPersonsQuery(incident.id), enabled: () => notDeleted() });
  const [adding, setAdding] = useState(false);
  const [done, setDone] = useState<Done>();
  // The entry whose heading takes focus once the list shows it (after a save: a change of role makes a new entry).
  const [focusEntry, setFocusEntry] = useState<string>();
  const addButton = useRef<HTMLButtonElement>(null);
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  // What was typed or chosen in the open form: kept on screen when the rules stop offering Add (Save on an amendment
  // releases the lock, and an approved report then takes no change), so Save never drops a half-filled form silently.
  const [addHasInput, setAddHasInput] = useState(false);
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

  /** Reads the people again, and what a change to them can move: the readiness, and the review of an approved report. */
  const reread = async (): Promise<ReportPersons | undefined> => {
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
    <div className={styles.stack}>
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
        <ul className={styles.entries} aria-labelledby={headingId}>
          {people.map((p) => (
            <PersonCard
              key={p.involvementId}
              person={p}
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
          <ul className={styles.entries} aria-labelledby={arresteesId}>
            {arrestees.map((a) => (
              <ArresteeCard key={`${a.recordType}-${a.recordId}`} arrestee={a} />
            ))}
          </ul>
        </>
      )}
      {(rules.canAdd || (adding && addHasInput)) &&
        (adding ? (
          <AddPersonForm
            canAdd={rules.canAdd}
            onHasInput={setAddHasInput}
            incidentId={incident.id}
            user={user}
            hotkeys={settings.hotkeys}
            onActivity={onActivity}
            onCancel={() => {
              setAdding(false);
              // Back to Add once it is rendered; to the section heading only where the rules no longer offer Add.
              focusWhenPresent(() => addButton.current ?? (rules.canAdd ? null : document.getElementById(headingId)));
            }}
            onAdded={async (label, involvementId, linkedToExisting) => {
              const fresh = await reread();
              const entry = fresh?.people.find((p) => p.involvementId === involvementId);
              setAdding(false);
              setDone(
                linkedToExisting
                  ? {
                      kind: 'info',
                      text: `${label} is already on this report${entry ? ` as ${roleText(entry)}` : ' in that role'}. Nothing was changed.`,
                    }
                  : { kind: 'success', text: `${label} added to the report${entry ? ` as ${roleText(entry)}` : ''}.` },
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
    </div>
  );
}

/** One person on the report: their role and number, the report's copy of them, and what may be done. */
function PersonCard({
  person: p,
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
  const detailsId = `${headingId}-details`;
  const who = `${roleText(p)}: ${personName(p)}`;
  if (editing && !rules.canEdit) setEditing(false);
  if (confirmRemove && !rules.canRemove) setConfirmRemove(false);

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
    <li className={styles.entry} aria-labelledby={headingId}>
      <div className={styles.entryHead}>
        <h3 id={headingId} ref={heading} tabIndex={-1} className={styles.entryTitle}>
          {who}
        </h3>
        {s?.isUnidentified && <span className={styles.tag}>Unidentified</span>}
        {p.pseudonym && <span className={`${styles.tag} ${styles.tagWarning}`}>Pseudonym</span>}
        {p.nameRecordDeleted && <span className={`${styles.tag} ${styles.tagDanger}`}>Name record deleted</span>}
        {p.nameRecordDiffers && !p.nameRecordDeleted && (
          <span className={`${styles.tag} ${styles.tagWarning}`}>Name record changed</span>
        )}
      </div>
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
              No copy: the person was put on the report before reports kept one.
            </Fact>
          )}
        </dl>
      )}
      {/* The name record, for a reader of names (the API gives its number only to one). */}
      {p.nameRecordNumber != null && !p.nameRecordDeleted && (
        <p>
          <Link to="/names/$nameId" params={{ nameId: p.nameId }}>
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
    </li>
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
              description="A new role gives the person the next number in it."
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
                description="For someone whose date of birth is not known. One number for an exact estimate."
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

/** Choosing a person from the name index (or creating one there) and a role, then putting them on the report. */
function AddPersonForm({
  canAdd,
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
  onHasInput: (hasInput: boolean) => void;
  incidentId: string;
  user: CurrentUser;
  hotkeys: Hotkeys;
  onActivity: (() => void) | undefined;
  onCancel: () => void;
  onAdded: (label: string, involvementId: string, linkedToExisting: boolean) => Promise<void>;
}) {
  const formId = 'add-person';
  const roles = useQuery(picklistQuery(personRolePicklist));
  const [chosen, setChosen] = useState<{ id: string; label: string }>();
  const [roleId, setRoleId] = useState('');
  const [typed, setTyped] = useState('');
  const hasInput = Boolean(chosen || roleId || typed);
  useEffect(() => {
    onHasInput(hasInput);
    return () => onHasInput(false);
  }, [hasInput, onHasInput]);
  const [creating, setCreating] = useState(false);
  const [issues, setIssues] = useState<{ nameId?: string | undefined; roleId?: string | undefined }>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const section = useRef<HTMLElement>(null);
  const searchId = fieldId(formId, 'nameId');
  useEffect(() => document.getElementById(searchId)?.focus(), [searchId]);

  const choose = (name: { id: string; label: string }) => {
    setChosen(name);
    setIssues((i) => ({ ...i, nameId: undefined }));
  };

  const runAdd = async () => {
    // The Save hotkey comes here too: the server would refuse it, so it is not sent.
    if (sendingRef.current || !canAdd) return;
    const found = {
      nameId: chosen ? undefined : 'Choose the person from the name index.',
      roleId: roleId ? undefined : 'Role is required.',
    };
    setIssues(found);
    if (!chosen || !roleId) {
      document.getElementById(fieldId(formId, found.nameId ? 'nameId' : 'roleId'))?.focus();
      return;
    }
    sendingRef.current = true;
    setProblem(undefined);
    setSending(true);
    try {
      const linked = await linkPerson(incidentId, chosen.id, roleId);
      await onAdded(chosen.label, linked.involvementId, linked.linkedToExisting);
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
        The report keeps a copy of how the name record describes the person now. For someone not identified, add them on
        the Names screen as an unidentified person, then give an estimated age here once they are on the report.
      </p>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not add the person" onDismiss={() => setProblem(undefined)} />
      )}
      <Form id={formId} label="Add a person" onSubmit={submit} className={styles.stack}>
        {chosen && (
          <p className={styles.chosen}>
            Person: <strong>{chosen.label}</strong>
          </p>
        )}
        <NameSearch
          id={searchId}
          label={chosen ? 'Choose another person' : 'Person (required)'}
          fieldError={issues.nameId}
          onActivity={onActivity}
          onTyped={setTyped}
          onChoose={choose}
        />
        {/* A person not in the index: added there and then, search first (NewNameDialog), and chosen. */}
        {hasPermission(user, Permissions.nameWrite) && (
          <div className={styles.formActions}>
            <Button variant="quiet" onPress={() => setCreating(true)} isDisabled={sending}>
              <UserPlus aria-hidden="true" />
              New name…
            </Button>
          </div>
        )}
        <div className={styles.fieldGrid}>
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
        </div>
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
            choose(n);
            focusAfterDialog(() => document.getElementById(fieldId(formId, 'roleId')));
          }}
        />
      )}
    </section>
  );
}

/** A person a linked arrest or citation names: read from that record, changed there. */
function ArresteeCard({ arrestee: a }: { arrestee: LinkedArrestee }) {
  const cited = a.recordType === 'Citation';
  const number = a.recordNum ?? `No. ${a.recordNumber}`;
  return (
    <li className={styles.entry}>
      <p>
        <strong>{cited ? 'Arrestee (cited)' : 'Arrestee'}: </strong>
        {a.nameId && a.nameRecordNumber != null ? (
          <Link to="/names/$nameId" params={{ nameId: a.nameId }}>
            {a.displayName}
          </Link>
        ) : (
          a.displayName
        )}
      </p>
      <PseudonymNote pseudonym={a.pseudonym} withheld={a.nameWithheld} className={styles.muted} />
      <dl className={styles.facts}>
        <Fact label="Date of birth (age)">{dateAndAge(a.dateOfBirth, a.ageAtTime)}</Fact>
        <Fact label="Sex / race">{joinParts(a.sex, a.race)}</Fact>
        <Fact label={cited ? 'Citation' : 'Arrest'}>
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
      <dd>{children}</dd>
    </div>
  );
}

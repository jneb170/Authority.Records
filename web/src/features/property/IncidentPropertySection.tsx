// The property on an incident (roadmap 1.10, GET/POST /api/v1/incidents/{id}/property): each item the report lists,
// with its item number, its role (stolen, recovered, seized ...), the date, and what this report says about it (the
// report's facts: quantity, value or unknown, whose estimate, where, the owner, remarks, drug lines), beside the
// report's copy of the item as it was when linked (D12, D16). Putting an item on the report, saving its facts, changing
// its role or date, refreshing the copy and taking it off need no lock on the incident (the involvement commands take
// none); the report's status rules are the server's, mirrored in incidentRules.ts. The incident screen renders this
// section only for a user who holds property.read: without it, the section is withheld, never shown empty.
import { LinkedRecordsNote } from '../../components/LinkedRecordsNote';
import { PersonInRowNote, textWithheldHint, vehicleWithheldHint } from '../../components/PseudonymNote';
import { useEffect, useRef, useState } from 'react';
import { useController, useFieldArray, useForm, useWatch, type Control, type FieldErrors } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Archive, CalendarDays, Pencil, Plus, RefreshCw, Trash2, X } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { locationQuery } from '../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, FormTextField, applyServerErrors, fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { LocationPicker, locationLine, locationSub } from '../../components/LocationPicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { StatusMessage } from '../../components/StatusMessage';
import { useDebounced } from '../../components/useDebounced';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  PropertyCodes,
  PropertyPicklists,
  changeReportRole,
  incidentPropertyQuery,
  linkProperty,
  picklistQuery,
  propertyKeys,
  refreshReportCopy,
  saveReportFacts,
  unlinkProperty,
  type PicklistItem,
  type ReportProperty,
  SerialStates,
} from './api';
import { itemTitle, serialText } from './display';
import { ItemPicker, type ChosenItem } from './ItemPicker';
import { incidentPropertyRules, type IncidentPropertyRules } from './incidentRules';
import type { ApprovalState } from '../vehicles/reportRules';
import { looksLikeNumber } from './propertyForm';
import { tooManyNameWords, tooManyNameWordsText } from '../names/nameDisplay';
import {
  calendarDate,
  dateIssues,
  emptyFacts,
  factLimits,
  factsFormSchema,
  factsLabels,
  factsOf,
  factsServerField,
  factsSnapshot,
  formatValue,
  isRecoveredValue,
  summaryOfFactsErrors,
  linkFormSchema,
  toFacts,
  toLinkRequest,
  todayIn,
  type FactsFormValues,
  type LinkFormValues,
} from './reportFacts';
import styles from './property.module.css';
import type { EvidenceListItem } from '../evidence/api';
import { EvidenceTagLine, TakeIntoEvidenceForm, useReportEvidence } from '../evidence/TakeIntoEvidence';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { Dd, StandIn, isStandIn } from '../../components/Value';
import { claimFocus } from '../../layout/focusHeading';
import { OpeningRow, RowFact, openingRowList, useOpenedRow } from '../../components/OpeningRow';

type Incident = components['schemas']['IncidentDto'];

/** Said where a choice needs the agency's picklists and the user's role cannot read them (picklist.read). */
const noPicklists = "Your role cannot read the agency's picklists, so this cannot be chosen here.";
type NameDto = components['schemas']['NameDto'];
type NameResult = components['schemas']['NameDto'];

export interface IncidentPropertySectionProps {
  incident: Incident;
  settings: AgencySettings;
  /** The section's heading id, for the incident page's card (aria-labelledby). */
  headingId: string;
  /** Whether the Add form holds input: Submit for review waits for it, so the report never freezes without it. */
  onDraft?: ((hasInput: boolean) => void) | undefined;
  /**
   * After a change here was saved: what the report says elsewhere may follow it (4.13, entry by type, E13). Told at once, with
   * the reads it waits for, so whatever is pressed while they are out waits for what follows them.
   */
  onChanged?: ((read: Promise<unknown>) => Promise<unknown>) | undefined;
  /** On an approved report: whether the user's amendment is open, and whether they may open one. */
  approval?: ApprovalState | undefined;
  /** Opens with its Add form showing: the part was folded, and its button on the card pressed (components/EmptyParts). */
  startAdding?: boolean | undefined;
}

export function IncidentPropertySection({
  incident,
  settings,
  headingId,
  onDraft,
  onChanged,
  approval,
  startAdding = false,
}: IncidentPropertySectionProps) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: entries, error } = useQuery(incidentPropertyQuery(incident.id));
  const rules = incidentPropertyRules(incident, user, approval);
  // The items this report has taken into evidence, by item number: an entry shows its tag instead of "Take into evidence".
  const evidence = useReportEvidence('Incident', incident.id);
  const [adding, setAdding] = useState(startAdding);
  const [addHasInput, setAddHasInput] = useState(false);
  useEffect(() => {
    onDraft?.(addHasInput);
    return () => onDraft?.(false);
  }, [addHasInput, onDraft]);
  const [done, setDone] = useState<{ kind: 'success' | 'info'; text: string }>();
  const addButton = useRef<HTMLButtonElement>(null);
  const zone = incident.occurredOnTimeZoneId ?? settings.timeZoneId;
  const incidentDate = incident.occurredOn
    ? toLocalInput(utcInstant(incident.occurredOn), zone).slice(0, 10)
    : undefined;
  const today = todayIn(settings.timeZoneId);

  // A link to this part (the entry page's "Take the evidence in") lands before it has loaded: once its items are here, go to it.
  const isRead = entries !== undefined;
  const landed = useRef(false);
  useEffect(() => {
    if (landed.current || !isRead || window.location.hash !== `#${headingId}`) return;
    landed.current = true;
    claimFocus(document.getElementById(headingId));
  }, [isRead, headingId]);

  const readAgain = async () => {
    await queryClient.invalidateQueries({ queryKey: propertyKeys.onIncident(incident.id) });
    // The items' report lists name this incident too.
    await queryClient.invalidateQueries({ queryKey: ['property', 'detail'] });
  };
  const refresh = async () => {
    const read = readAgain();
    const followed = onChanged?.(read);
    await read;
    await followed;
  };

  // Entries by item number, then role, as the API lists them; one item can be on the report in several roles.
  const list = entries ?? [];
  return (
    <div className={styles.stack}>
      {error ? <ProblemMessage error={error} action="Could not load the property on this report" /> : null}
      {rules.reason && <p className={styles.muted}>{rules.reason}</p>}
      {done && (
        <StatusMessage kind={done.kind} dismissible onDismiss={() => setDone(undefined)}>
          {done.text}
        </StatusMessage>
      )}
      {!error && !entries && (
        <p aria-busy="true" className={styles.muted}>
          Loading the property…
        </p>
      )}
      {entries && list.length === 0 && <p className={styles.muted}>No property is listed on this report.</p>}
      {list.length > 0 && (
        <ul className={openingRowList} aria-labelledby={headingId}>
          {list.map((entry) => (
            <EntryCard
              key={entry.involvementId}
              entry={entry}
              incidentId={incident.id}
              rules={rules}
              today={today}
              incidentDate={incidentDate}
              zone={zone}
              clock={settings.timeDisplayFormat}
              settings={settings}
              held={evidence.byNumber.get(entry.itemNumber)}
              evidenceLoading={evidence.isLoading}
              onChanged={async (text) => {
                await refresh();
                setDone({ kind: 'success', text });
              }}
            />
          ))}
        </ul>
      )}
      {rules.canLink && !adding && <LinkedRecordsNote className={styles.muted} needsNoModify />}
      {rules.canLink &&
        (adding ? (
          <LinkForm
            onHasInput={setAddHasInput}
            incidentId={incident.id}
            settings={settings}
            recoveredOnly={rules.recoveredOnly}
            today={today}
            incidentDate={incidentDate}
            onCancel={() => {
              setAdding(false);
              focusWhenPresent(() => addButton.current);
            }}
            onLinked={async (linkedToExisting, title) => {
              await refresh();
              setAdding(false);
              setDone(
                linkedToExisting
                  ? {
                      kind: 'info',
                      text: `${title} is already on this report in that role. Nothing was changed: the facts you entered were not applied. Edit the entry to change them.`,
                    }
                  : { kind: 'success', text: `${title} put on the report.` },
              );
              focusWhenPresent(() => addButton.current);
            }}
          />
        ) : (
          <div className={styles.formActions}>
            <Button ref={addButton} onPress={() => setAdding(true)}>
              <Plus aria-hidden="true" />
              Add property
            </Button>
          </div>
        ))}
    </div>
  );
}

/** One entry: the report's copy of the item, its role and date, the report's facts, and what may be done with it. */
function EntryCard({
  entry,
  incidentId,
  rules,
  today,
  incidentDate,
  zone,
  clock,
  settings,
  held,
  evidenceLoading,
  onChanged,
}: {
  entry: ReportProperty;
  incidentId: string;
  settings: AgencySettings;
  /** The evidence item taken in from this entry's item on this report, where the user may see it. */
  held: EvidenceListItem | undefined;
  evidenceLoading: boolean;
  rules: IncidentPropertyRules;
  today: string;
  incidentDate: string | undefined;
  zone: string;
  clock: string;
  onChanged: (message: string) => Promise<void>;
}) {
  const [mode, setMode] = useState<'view' | 'facts' | 'role' | 'evidence'>('view');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [confirmUnlink, setConfirmUnlink] = useState(false);
  const title = itemTitle(entry);
  const heading = `Item ${entry.itemNumber}: ${title}`;
  const date = calendarDate(entry.involvedOn);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const back = () => {
    setMode('view');
    focusWhenPresent(() => headingRef.current);
  };

  const act = async (send: () => Promise<unknown>, message: string) => {
    setBusy(true);
    setProblem(undefined);
    try {
      await send();
      await onChanged(message);
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  const headingId = `property-entry-${entry.involvementId}`;
  // A form, a question and a refusal are never behind a closed row.
  const kept = mode !== 'view' || confirmUnlink || busy || problem !== undefined;
  const [opened, setOpened] = useOpenedRow(headingId, kept);
  const closed = !opened && !kept;
  const serial = entry.itemWithheld
    ? 'Withheld'
    : serialText({ serialNumberState: entry.serialNumberState, serialNumber: entry.serialNumberAsMarked });
  const value = formatValue(entry);
  return (
    <OpeningRow
      headingId={headingId}
      headingRef={headingRef}
      heading={heading}
      about={`${heading} (${entry.roleLabel})`}
      open={opened}
      onOpenChange={setOpened}
      held={kept}
      marks={
        <>
          <span className={styles.badge}>{entry.roleLabel}</span>
          {date && <span className={styles.muted}>{date}</span>}
        </>
      }
      // The serial number and the value, in the words the opened row uses. Without their terms only what was entered
      // says something: "None", "Unknown" and a missing value are left to the opened row.
      facts={
        <>
          {(entry.itemWithheld || (entry.serialNumberState === SerialStates.known && !isStandIn(serial))) && (
            <RowFact mono standIn={entry.itemWithheld}>
              {serial}
            </RowFact>
          )}
          {value && !entry.isValueUnknown && <RowFact>{value}</RowFact>}
        </>
      }
      // What never folds (D3): that the item's record or its owner's name is withheld, a pseudonym to use on what leaves,
      // and the evidence tag. The opened row says each below.
      always={
        closed ? (
          <>
            {!entry.propertyItemId && <p className={styles.muted}>{vehicleWithheldHint}</p>}
            <PersonInRowNote as="Owner" pseudonym={entry.ownerPseudonym} withheld={entry.ownerWithheld} />
            {held && <EvidenceTagLine item={held} />}
          </>
        ) : undefined
      }
    >
      <Facts entry={entry} zone={zone} clock={clock} />
      <p className={styles.muted}>
        {entry.propertyItemId ? (
          <Link to="/property/$propertyId" params={{ propertyId: entry.propertyItemId }}>
            Open property item No. {entry.itemRecordNumber}
          </Link>
        ) : (
          vehicleWithheldHint
        )}
      </p>
      {held && <EvidenceTagLine item={held} />}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not change this entry" onDismiss={() => setProblem(undefined)} />
      )}
      {mode === 'facts' && (
        <FactsForm
          entry={entry}
          incidentId={incidentId}
          settings={settings}
          onCancel={back}
          onSaved={async () => {
            setMode('view');
            await onChanged(`The report's facts about item ${entry.itemNumber} saved.`);
          }}
        />
      )}
      {mode === 'role' && (
        <RoleForm
          entry={entry}
          incidentId={incidentId}
          recoveredOnly={rules.recoveredOnly}
          today={today}
          incidentDate={incidentDate}
          onCancel={back}
          onSaved={async () => {
            setMode('view');
            await onChanged(`The role or date of item ${entry.itemNumber} changed.`);
          }}
        />
      )}
      {mode === 'evidence' && (
        <TakeIntoEvidenceForm
          ownerType="Incident"
          ownerId={incidentId}
          entry={{ involvementId: entry.involvementId, itemNumber: entry.itemNumber, title }}
          settings={settings}
          onCancel={back}
          onTaken={async (taken) => {
            setMode('view');
            await onChanged(`Item ${entry.itemNumber} taken into evidence: tag ${taken.tagNumber}.`);
          }}
        />
      )}
      {mode === 'view' && (
        <div className={styles.formActions}>
          {rules.canTakeIntoEvidence(entry.roleValue) && !evidenceLoading && (!held || held.status === 'Disposed') && (
            <Button onPress={() => setMode('evidence')} isDisabled={busy}>
              <Archive aria-hidden="true" />
              Take into evidence
              <span className="sr-only"> (item {entry.itemNumber})</span>
            </Button>
          )}
          {rules.canEditFacts(entry.roleValue) && (
            <Button onPress={() => setMode('facts')} isDisabled={busy}>
              <Pencil aria-hidden="true" />
              Edit the facts
              <span className="sr-only"> of item {entry.itemNumber}</span>
            </Button>
          )}
          {rules.canChangeRole(entry.roleValue) && (
            <Button onPress={() => setMode('role')} isDisabled={busy}>
              <CalendarDays aria-hidden="true" />
              Change the role or date
              <span className="sr-only"> of item {entry.itemNumber}</span>
            </Button>
          )}
          {rules.canRefresh && (
            <Button
              onPress={() =>
                void act(
                  () => refreshReportCopy(incidentId, entry.involvementId),
                  `The report's copy of item ${entry.itemNumber} now matches the property index.`,
                )
              }
              isDisabled={busy}
            >
              <RefreshCw aria-hidden="true" />
              Refresh the report’s copy
              <span className="sr-only"> of item {entry.itemNumber}</span>
            </Button>
          )}
          {rules.canUnlink && (
            <Button variant="quiet" onPress={() => setConfirmUnlink(true)} isDisabled={busy}>
              <Trash2 aria-hidden="true" />
              Take off the report
              <span className="sr-only">
                {' '}
                (item {entry.itemNumber}, {entry.roleLabel})
              </span>
            </Button>
          )}
        </div>
      )}
      <ConfirmDialog
        isOpen={confirmUnlink}
        title={`Take item ${entry.itemNumber} (${entry.roleLabel}) off the report?`}
        confirmLabel="Take it off"
        onCancel={() => setConfirmUnlink(false)}
        onConfirm={() => {
          setConfirmUnlink(false);
          void act(
            () => unlinkProperty(incidentId, entry.involvementId),
            `Item ${entry.itemNumber} (${entry.roleLabel}) taken off the report. It stays in the property index.`,
          );
        }}
      >
        The entry is kept in the report’s history. The item stays in the property index.
      </ConfirmDialog>
    </OpeningRow>
  );
}

/** The report's copy of the item and the report's facts, as text. */
function Facts({ entry, zone, clock }: { entry: ReportProperty; zone: string; clock: string }) {
  const user = useCurrentUser();
  // Without picklist.read the labels cannot be read: a drug line shows its NIBRS codes, a value source that one is set.
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const valueSources = useQuery({ ...picklistQuery(PropertyPicklists.valueSource), enabled: canReadPicklists });
  const drugTypes = useQuery({
    ...picklistQuery(PropertyPicklists.drugType),
    enabled: canReadPicklists && entry.drugLines.length > 0,
  });
  const measurements = useQuery({
    ...picklistQuery(PropertyPicklists.drugMeasurement),
    enabled: canReadPicklists && entry.drugLines.length > 0,
  });
  const value = formatValue(entry);
  const source = entry.valueSourceId
    ? !canReadPicklists
      ? 'Recorded'
      : (valueSources.data?.find((s) => s.id === entry.valueSourceId)?.label ?? 'Not in your agency’s list')
    : undefined;
  const label = (items: PicklistItem[] | undefined, code: string) =>
    items?.find((i) => i.value === code)?.label ?? code;
  return (
    <dl className={styles.facts}>
      <Fact label="Serial number" mono>
        {entry.itemWithheld
          ? 'Withheld'
          : serialText({ serialNumberState: entry.serialNumberState, serialNumber: entry.serialNumberAsMarked })}
      </Fact>
      {entry.ownerAppliedNumberAsMarked && (
        <Fact label="Owner-applied number" mono>
          {entry.ownerAppliedNumberAsMarked}
        </Fact>
      )}
      {entry.color && <Fact label="Color">{entry.color}</Fact>}
      {entry.quantity != null && <Fact label="Quantity">{entry.quantity.toLocaleString('en-US')}</Fact>}
      <Fact label="Total value">{value ?? 'Not recorded'}</Fact>
      {source && <Fact label="Whose estimate">{source}</Fact>}
      {entry.ownerNameId ? (
        <Fact label="Owner">
          <OwnerName id={entry.ownerNameId} canRead={hasPermission(user, Permissions.nameRead)} />
          {entry.ownerPseudonym && ` (pseudonym on file: use ${entry.ownerPseudonym} on anything that leaves)`}
        </Fact>
      ) : (
        // Roadmap 1.27: an owner who is a victim with a pseudonym, whose name the user may not see.
        entry.ownerWithheld && (
          <Fact label="Owner">
            <StandIn>{`${entry.ownerPseudonym ?? 'Name withheld'} (pseudonym)`}</StandIn>
          </Fact>
        )
      )}
      {entry.locationId && (
        <Fact label="Where">
          <LocationName id={entry.locationId} canRead={hasPermission(user, Permissions.locationRead)} />
        </Fact>
      )}
      {entry.drugLines.length > 0 && (
        <Fact label="Drugs">
          <ul className={styles.plainList}>
            {entry.drugLines.map((l, i) => (
              <li key={i}>
                {label(drugTypes.data, l.drugTypeCode)}: {l.quantity ?? 'quantity not reported'}{' '}
                {label(measurements.data, l.measurementCode)}
              </li>
            ))}
          </ul>
        </Fact>
      )}
      {entry.remarks && (
        <Fact label="Remarks" wide>
          <span className={styles.prewrap}>{entry.remarks}</span>
        </Fact>
      )}
      {entry.copiedAtUtc && (
        <Fact label="Report’s copy taken">{formatInstant(utcInstant(entry.copiedAtUtc), zone, clock)}</Fact>
      )}
    </dl>
  );
}

function Fact({
  label,
  children,
  mono,
  wide,
}: {
  label: string;
  children: React.ReactNode;
  mono?: boolean;
  wide?: boolean;
}) {
  return (
    <div className={[styles.fact, wide ? styles.factWide : ''].join(' ')}>
      <dt>{label}</dt>
      <Dd className={mono ? styles.mono : undefined}>{children}</Dd>
    </div>
  );
}

/** "Doe, John Q" for a person; the business name for a business. */
function nameLabel(n: Pick<NameDto, 'lastOrBusinessName' | 'firstName' | 'middleName'>): string {
  const given = [n.firstName, n.middleName].filter(Boolean).join(' ');
  return given ? `${n.lastOrBusinessName}, ${given}` : n.lastOrBusinessName;
}

const nameByIdQuery = (id: string) => ({
  queryKey: ['names', 'detail', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) =>
    unwrap(() => api.GET('/api/v1/names/{id}', { signal, params: { path: { id } } })),
  staleTime: 60_000,
});

function OwnerName({ id, canRead }: { id: string; canRead: boolean }) {
  const { data, error } = useQuery({ ...nameByIdQuery(id), enabled: canRead });
  if (!canRead) return <StandIn>An owner is recorded; your role cannot read names.</StandIn>;
  if (error) return <StandIn>An owner is recorded but could not be read.</StandIn>;
  if (!data) return <StandIn>…</StandIn>;
  return (
    <Link to="/names/$nameId" params={{ nameId: id }}>
      {nameLabel(data)}
    </Link>
  );
}

function LocationName({ id, canRead }: { id: string; canRead: boolean }) {
  const { data, error } = useQuery({ ...locationQuery(id), enabled: canRead });
  if (!canRead) return <StandIn>A place is recorded; your role cannot read locations.</StandIn>;
  if (error) return <StandIn>A place is recorded but could not be read.</StandIn>;
  if (!data) return <StandIn>…</StandIn>;
  return (
    <Link to="/locations/$locationId" params={{ locationId: id }}>
      {[locationLine(data), locationSub(data)].filter(Boolean).join(', ')}
    </Link>
  );
}

// The forms.

/** A select bound to the form, with its id for the error summary. */
function FormSelect<T extends LinkFormValues | FactsFormValues>({
  formId,
  control,
  name,
  label,
  options,
  isRequired,
  description,
}: {
  formId: string;
  control: Control<T>;
  name: 'roleId' | 'valueSourceId';
  label: string;
  options: { id: string; label: string }[];
  isRequired?: boolean;
  description?: string;
}) {
  const { field, fieldState } = useController({ name: name as never, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      isRequired={isRequired}
      placeholder="Choose…"
      description={description}
      options={options}
      selectedKey={(field.value as string | undefined) ?? ''}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

/** The report's facts as fields: shared by the link form and the facts form. */
function FactsFields({
  formId,
  control,
  isDrugs,
  settings,
  withheld,
}: {
  formId: string;
  control: Control<FactsFormValues>;
  isDrugs: boolean;
  settings: AgencySettings | undefined;
  /** Roadmap 1.27: the owner or remarks the server showed with a pseudonym victim's details withheld, which stay as they are. */
  withheld?: { ownerPseudonym: string | null | undefined; owner: boolean; remarks: boolean } | undefined;
}) {
  const user = useCurrentUser();
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const valueSources = useQuery({ ...picklistQuery(PropertyPicklists.valueSource), enabled: canReadPicklists });
  const { field: unknown } = useController({ name: 'isValueUnknown', control });
  const { field: valueField } = useController({ name: 'value', control });
  const { field: location, fieldState: locationState } = useController({ name: 'locationId', control });
  const { field: owner, fieldState: ownerState } = useController({ name: 'ownerNameId', control });
  // A stored source the agency has since retired stays an option, so a save sends it back unless the user picks another.
  const source = useWatch({ control, name: 'valueSourceId' });
  const sourceOptions = [
    { id: '', label: 'Not recorded' },
    ...(valueSources.data ?? []).map((s) => ({ id: s.id, label: s.label })),
    ...(source && valueSources.data && !valueSources.data.some((s) => s.id === source)
      ? [{ id: source, label: 'Not in your agency’s list' }]
      : []),
  ];
  return (
    <>
      <div className={styles.fieldGrid}>
        <FormTextField
          formId={formId}
          control={control}
          name="quantity"
          label={factsLabels.quantity}
          maxLength={7}
          description="How many, if more than one."
        />
        <div className={styles.stack}>
          <FormTextField
            formId={formId}
            control={control}
            name="value"
            label={factsLabels.value}
            maxLength={11}
            isReadOnly={unknown.value}
            help="The total for this entry. On a recovery, the value recovered."
          />
          <CheckboxField
            label="The value is unknown"
            isSelected={unknown.value}
            onChange={(v) => {
              unknown.onChange(v);
              unknown.onBlur();
              // A value and unknown cannot both be given: ticking the box clears the value it makes read only.
              if (v) valueField.onChange('');
            }}
          />
        </div>
        {canReadPicklists ? (
          <FormSelect
            formId={formId}
            control={control}
            name="valueSourceId"
            label={factsLabels.valueSourceId}
            options={sourceOptions}
          />
        ) : (
          <TextField
            id={fieldId(formId, 'valueSourceId')}
            label={factsLabels.valueSourceId}
            value={source ? 'Recorded' : 'Not recorded'}
            isReadOnly
            description={noPicklists}
          />
        )}
      </div>
      {withheld?.owner ? (
        <div>
          <p className={styles.fakeLabel}>{factsLabels.ownerNameId}</p>
          <p className={styles.muted}>
            {`${withheld.ownerPseudonym ?? 'Name withheld'} (pseudonym). The owner is a victim with a pseudonym; only a user who may see their name can change the owner.`}
          </p>
        </div>
      ) : (
        <OwnerPicker
          id={fieldId(formId, 'ownerNameId')}
          value={owner.value}
          onChange={(v) => {
            owner.onChange(v);
            owner.onBlur();
          }}
          canRead={hasPermission(user, Permissions.nameRead)}
          error={ownerState.error?.message}
        />
      )}
      <div>
        <LocationPicker
          id={fieldId(formId, 'locationId')}
          value={location.value}
          onChange={(v) => {
            location.onChange(v);
            location.onBlur();
          }}
          canRead={hasPermission(user, Permissions.locationRead)}
          canCreate={hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)}
          canReadPicklists={hasPermission(user, Permissions.picklistRead)}
          agencyState={settings?.state ?? ''}
          error={locationState.error?.message}
        />
        <p className={styles.muted}>Where it was recovered, found or seized, if that matters to this report.</p>
      </div>
      {isDrugs &&
        (canReadPicklists ? (
          <DrugLines formId={formId} control={control} />
        ) : (
          <p className={styles.muted}>Drugs: {noPicklists} The drug lines recorded are kept as they are.</p>
        ))}
      <FormTextField
        formId={formId}
        control={control}
        name="remarks"
        label={factsLabels.remarks}
        multiline
        rows={2}
        maxLength={factLimits.remarks}
        isReadOnly={withheld?.remarks}
        description={withheld?.remarks ? textWithheldHint : undefined}
      />
    </>
  );
}

function DrugLines({ formId, control }: { formId: string; control: Control<FactsFormValues> }) {
  const { fields, append, remove } = useFieldArray({ control, name: 'drugLines' });
  const types = useQuery(picklistQuery(PropertyPicklists.drugType));
  const measurements = useQuery(picklistQuery(PropertyPicklists.drugMeasurement));
  const { fieldState } = useController({ name: 'drugLines', control });
  const options = (items: PicklistItem[] | undefined) =>
    (items ?? []).map((i) => ({ id: i.id, label: `${i.value} · ${i.label}` }));
  return (
    <fieldset className={styles.fieldset} id={fieldId(formId, 'drugLines')} tabIndex={-1}>
      <legend>Drugs (NIBRS drug type, quantity and measurement)</legend>
      {fieldState.error?.message && <p className={styles.reviewError}>{fieldState.error.message}</p>}
      {fields.map((f, i) => (
        <DrugLine
          key={f.id}
          formId={formId}
          control={control}
          index={i}
          typeOptions={options(types.data)}
          measurementOptions={options(measurements.data)}
          onRemove={() => remove(i)}
        />
      ))}
      {fields.length < factLimits.drugLines && (
        <div>
          <Button onPress={() => append({ drugTypeId: '', quantity: '', measurementId: '' })}>
            <Plus aria-hidden="true" />
            Add a drug
          </Button>
        </div>
      )}
    </fieldset>
  );
}

function DrugLine({
  formId,
  control,
  index,
  typeOptions,
  measurementOptions,
  onRemove,
}: {
  formId: string;
  control: Control<FactsFormValues>;
  index: number;
  typeOptions: { id: string; label: string }[];
  measurementOptions: { id: string; label: string }[];
  onRemove: () => void;
}) {
  const type = useController({ name: `drugLines.${index}.drugTypeId`, control });
  const measurement = useController({ name: `drugLines.${index}.measurementId`, control });
  const n = index + 1;
  return (
    <div className={styles.drugLine}>
      <SelectField
        id={fieldId(formId, `drugLines.${index}.drugTypeId`)}
        label={`Drug ${n}: type`}
        isRequired
        placeholder="Choose…"
        options={typeOptions}
        selectedKey={type.field.value}
        onSelectionChange={(k) => {
          type.field.onChange(k);
          type.field.onBlur();
        }}
        error={type.fieldState.error?.message}
      />
      <FormTextField
        formId={formId}
        control={control}
        name={`drugLines.${index}.quantity`}
        label={`Drug ${n}: quantity`}
        maxLength={13}
      />
      <SelectField
        id={fieldId(formId, `drugLines.${index}.measurementId`)}
        label={`Drug ${n}: measurement`}
        isRequired
        placeholder="Choose…"
        options={measurementOptions}
        selectedKey={measurement.field.value}
        onSelectionChange={(k) => {
          measurement.field.onChange(k);
          measurement.field.onBlur();
        }}
        error={measurement.fieldState.error?.message}
      />
      <Button variant="quiet" onPress={onRemove} aria-label={`Remove drug ${n}`}>
        <X aria-hidden="true" />
      </Button>
    </div>
  );
}

/** The owner the report names (D11): a name in the index, chosen by search (name.read), or none. */
function OwnerPicker({
  id,
  value,
  onChange,
  canRead,
  error,
}: {
  id: string;
  value: string | null;
  onChange: (nameId: string | null) => void;
  canRead: boolean;
  error?: string | undefined;
}) {
  const [text, setText] = useState('');
  const held = looksLikeNumber(text) || /\d{3}[- ]?\d{2}[- ]?\d{4}/.test(text);
  // More words than the server reads is refused there: kept back here, and the hint says why.
  const tooMany = !held && tooManyNameWords(text);
  const term = useDebounced(held || tooMany ? '' : text.trim());
  const search = useQuery({
    // People and businesses: not the arrest search's key, which asks for people only.
    queryKey: ['names', 'search', term, 'any'],
    queryFn: ({ signal }) =>
      unwrap(() =>
        // POST /names/search, so a name never travels in a URL (#342).
        api.POST('/api/v1/names/search', {
          signal,
          body: { nameContains: term, sort: 'lastname', descending: false, pageSize: 10 },
        }),
      ),
    enabled: canRead && term.length >= 2,
    staleTime: 30_000,
  });
  if (!canRead)
    return (
      <div>
        <p className={styles.fakeLabel}>{factsLabels.ownerNameId}</p>
        <p className={styles.muted}>
          {value ? 'An owner is recorded; ' : ''}Your role cannot search names, so an owner cannot be chosen here.
        </p>
      </div>
    );
  const items: NameResult[] =
    text.trim() && !held && !tooMany && term === text.trim() ? (search.data?.items ?? []) : [];
  return (
    <div className={styles.stack}>
      {value && (
        <p className={styles.chosen}>
          <span>
            Owner: <OwnerName id={value} canRead />
          </span>
          <Button variant="quiet" onPress={() => onChange(null)}>
            <X aria-hidden="true" />
            Remove the owner
          </Button>
        </p>
      )}
      <SearchComboBox<NameResult>
        id={id}
        label={value ? 'Change the owner' : factsLabels.ownerNameId}
        description={
          held ? 'Search by name. A number is never searched here.' : tooMany ? tooManyNameWordsText : undefined
        }
        placeholder="Doe, Doe, J or a business name"
        autoCapitalize="words"
        error={error}
        inputValue={text}
        onInputChange={setText}
        items={items}
        getKey={(n) => n.id}
        textValue={(n) => nameLabel(n)}
        renderItem={(n) => (
          <span>
            <strong>{nameLabel(n)}</strong>
            <span className={styles.muted}> · No. {n.recordNumber}</span>
          </span>
        )}
        onChoose={(n) => {
          onChange(n.id);
          setText('');
        }}
        isLoading={search.isFetching || term !== text.trim()}
        emptyText="No names match."
        minLength={held || tooMany ? Number.POSITIVE_INFINITY : 2}
      />
    </div>
  );
}

function useRoles(recoveredOnly: boolean) {
  const roles = useQuery(picklistQuery(PropertyPicklists.role));
  const items = (roles.data ?? []).filter((r) => !recoveredOnly || isRecoveredValue(r.value));
  return { roles: items, error: roles.error };
}

interface LinkContext {
  isRecovered: (roleId: string) => boolean;
  isDrugs: boolean;
}

/** Put an item on the report: the item, its role and date, and the report's facts. */
function LinkForm({
  onHasInput,
  incidentId,
  settings,
  recoveredOnly,
  today,
  incidentDate,
  onCancel,
  onLinked,
}: {
  onHasInput: (hasInput: boolean) => void;
  incidentId: string;
  settings: AgencySettings;
  recoveredOnly: boolean;
  today: string;
  incidentDate: string | undefined;
  onCancel: () => void;
  onLinked: (linkedToExisting: boolean, title: string) => Promise<void>;
}) {
  const formId = `link-property-${incidentId}`;
  const { roles, error: rolesError } = useRoles(recoveredOnly);
  const isRecovered = (roleId: string) => isRecoveredValue(roles.find((r) => r.id === roleId)?.value);
  const [item, setItem] = useState<ChosenItem>();
  const [itemError, setItemError] = useState<string>();
  // The rules that depend on this render's state (the roles read, the item chosen) reach the resolver as the form's
  // context, which react-hook-form passes as it is when the form is checked.
  const form = useForm<LinkFormValues, LinkContext>({
    resolver: (values, context, options) =>
      zodResolver(
        linkFormSchema(today, incidentDate, context?.isRecovered ?? (() => false), context?.isDrugs ?? false),
      )(values, context, options),
    context: { isRecovered, isDrugs: item?.propertyDescriptionCode === PropertyCodes.drugs },
    shouldFocusError: false,
    defaultValues: { ...emptyFacts(), roleId: '', involvedOn: '' },
  });
  const { control, handleSubmit, formState } = form;
  const hasInput = Boolean(item) || formState.isDirty;
  // Counts as unsaved (classic B0, D17) with no prompt of its own: the report's Submit already waits for it.
  useReportUnsaved(hasInput);
  useEffect(() => {
    onHasInput(hasInput);
    return () => onHasInput(false);
  }, [hasInput, onHasInput]);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);

  const submit = handleSubmit(
    async (v) => {
      if (!item) {
        setItemError('Choose the item to put on the report.');
        setFailedSubmits((n) => n + 1);
        return;
      }
      setProblem(undefined);
      setUnplaced([]);
      try {
        const { linkedToExisting } = await linkProperty(
          incidentId,
          toLinkRequest(item.id, v, item.propertyDescriptionCode),
        );
        await onLinked(linkedToExisting, itemTitle(item));
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, factsServerField);
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else setProblem(e);
      }
    },
    () => {
      if (!item) setItemError('Choose the item to put on the report.');
      setFailedSubmits((n) => n + 1);
    },
  );

  const roleId = useWatch({ control, name: 'roleId' });
  // Each drug line's field is listed on its own, so a failed submit is announced and links to it.
  const summary = summaryOfFactsErrors(formState.errors);
  return (
    <section className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h3 id={`${formId}-title`} ref={heading} tabIndex={-1} className={styles.entryTitle}>
        Add property to the report
      </h3>
      <ErrorSummary
        formId={formId}
        errors={summary.errors as FieldErrors<LinkFormValues>}
        labels={summary.labels}
        other={[...(itemError ? [itemError] : []), ...unplaced]}
        submitCount={failedSubmits}
      />
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not put the item on the report"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {rolesError ? <ProblemMessage error={rolesError} action="Could not load the property roles" /> : null}
      <Form id={formId} label="Add property to the report" onSubmit={(e) => void submit(e)} className={styles.stack}>
        {item ? (
          <p className={styles.chosen}>
            <span>
              Item: <strong>{itemTitle(item)}</strong> <span className={styles.muted}>No. {item.recordNumber}</span>
            </span>
            <Button variant="quiet" onPress={() => setItem(undefined)}>
              <X aria-hidden="true" />
              Choose another item
            </Button>
          </p>
        ) : (
          <ItemPicker
            id={fieldId(formId, 'item')}
            error={itemError}
            onChoose={(p) => {
              setItem(p);
              setItemError(undefined);
              // Drug lines belong to drugs (10) only: entered for another item, they are dropped, not left hidden.
              if (p.propertyDescriptionCode !== PropertyCodes.drugs) form.setValue('drugLines', []);
            }}
          />
        )}
        <div className={styles.fieldGrid}>
          <FormSelect
            formId={formId}
            control={control}
            name="roleId"
            label={factsLabels.roleId}
            isRequired
            options={roles.map((r) => ({ id: r.id, label: r.label }))}
            description={recoveredOnly ? 'This report is archived: only a recovery can be added.' : undefined}
          />
          <FormTextField
            formId={formId}
            control={control}
            name="involvedOn"
            label={factsLabels.involvedOn}
            type="date"
            isRequired={isRecovered(roleId)}
            description={
              isRecovered(roleId)
                ? 'The date it was recovered (required).'
                : 'The date of the loss, seizure, damage or find, if known.'
            }
          />
        </div>
        <FactsFields
          formId={formId}
          control={control as unknown as Control<FactsFormValues>}
          isDrugs={item?.propertyDescriptionCode === PropertyCodes.drugs}
          settings={settings}
        />
        <div className={styles.formActions}>
          <Button variant="primary" type="submit" isDisabled={formState.isSubmitting}>
            {formState.isSubmitting ? 'Adding…' : 'Put on the report'}
          </Button>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}

/** Save what the report says about the item (every fact replaced). */
function FactsForm({
  entry,
  incidentId,
  settings,
  onCancel,
  onSaved,
}: {
  entry: ReportProperty;
  incidentId: string;
  settings: AgencySettings;
  onCancel: () => void;
  onSaved: () => Promise<void>;
}) {
  const formId = `property-facts-${entry.involvementId}`;
  const form = useForm<FactsFormValues>({
    resolver: zodResolver(factsFormSchema(entry.propertyDescriptionCode === PropertyCodes.drugs)),
    shouldFocusError: false,
    defaultValues: factsOf(entry),
  });
  // The facts the form opened on and the incident's version they were read with (roadmap 1.27 follow-up). The save reads
  // the entry again and sends that read's version while the entry is still the one opened on, else this one: a form
  // opened while a victim's pseudonym was in force is refused (409 `concurrency`) once it is withdrawn rather than saving
  // the screened remarks, or the missing owner, over the ones recorded, and the report's save meanwhile, by this user or
  // another, does not refuse it.
  // Whether the owner came withheld is the opened entry's too: the form holds none then, and a later read that shows them
  // (their name record was corrected) would have the save take them off the report.
  const [opened] = useState(() => ({
    facts: factsSnapshot(entry),
    version: entry.incidentVersion ?? null,
    ownerWithheld: entry.ownerWithheld ?? false,
  }));
  const queryClient = useQueryClient();
  const { control, handleSubmit, formState } = form;
  // Typed input counts as unsaved (classic B0, D17), with no prompt on leaving: the form never had one.
  useReportUnsaved(formState.isDirty);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const submit = handleSubmit(
    async (v) => {
      setProblem(undefined);
      setUnplaced([]);
      try {
        const now = (await queryClient.fetchQuery({ ...incidentPropertyQuery(incidentId), staleTime: 0 })).find(
          (e) => e.involvementId === entry.involvementId,
        );
        await saveReportFacts(
          incidentId,
          entry.involvementId,
          toFacts(v, entry.propertyDescriptionCode, opened.ownerWithheld),
          now && factsSnapshot(now) === opened.facts ? (now.incidentVersion ?? null) : opened.version,
        );
        await onSaved();
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => {
          const f = factsServerField(n);
          return f === 'roleId' || f === 'involvedOn' ? undefined : f;
        });
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else {
          // Refused as stale (roadmap 1.27 follow-up): the entries are read again, so Cancel and Edit open the facts with
          // the incident's newer version rather than refusing again; this form keeps what was typed, and its version.
          if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
            void queryClient.invalidateQueries({ queryKey: propertyKeys.onIncident(incidentId) });
          setProblem(e);
        }
      }
    },
    () => setFailedSubmits((n) => n + 1),
  );
  const summary = summaryOfFactsErrors(formState.errors);
  return (
    <section className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h4 id={`${formId}-title`} ref={heading} tabIndex={-1} className={styles.entryTitle}>
        The report’s facts about item {entry.itemNumber}
      </h4>
      <ErrorSummary
        formId={formId}
        errors={summary.errors as FieldErrors<FactsFormValues>}
        labels={summary.labels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not save the facts" onDismiss={() => setProblem(undefined)} />
      )}
      <Form
        id={formId}
        label={`The report’s facts about item ${entry.itemNumber}`}
        onSubmit={(e) => void submit(e)}
        className={styles.stack}
      >
        <FactsFields
          formId={formId}
          control={control}
          isDrugs={entry.propertyDescriptionCode === PropertyCodes.drugs}
          settings={settings}
          withheld={{
            ownerPseudonym: entry.ownerPseudonym,
            owner: entry.ownerWithheld ?? false,
            remarks: entry.remarksWithheld ?? false,
          }}
        />
        <div className={styles.formActions}>
          <Button variant="primary" type="submit" isDisabled={formState.isSubmitting}>
            {formState.isSubmitting ? 'Saving…' : 'Save the facts'}
          </Button>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}

/** Change the entry's role or date. A role change moves the entry to a new one, with its facts and item number. */
function RoleForm({
  entry,
  incidentId,
  recoveredOnly,
  today,
  incidentDate,
  onCancel,
  onSaved,
}: {
  entry: ReportProperty;
  incidentId: string;
  recoveredOnly: boolean;
  today: string;
  incidentDate: string | undefined;
  onCancel: () => void;
  onSaved: () => Promise<void>;
}) {
  const formId = `property-role-${entry.involvementId}`;
  const { roles } = useRoles(recoveredOnly);
  const [roleId, setRoleId] = useState(entry.roleId);
  const [date, setDate] = useState(calendarDate(entry.involvedOn));
  const [dateError, setDateError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const isRecovered = (id: string) =>
    isRecoveredValue(roles.find((r) => r.id === id)?.value ?? (id === entry.roleId ? entry.roleValue : ''));
  const options = [
    ...roles.map((r) => ({ id: r.id, label: r.label })),
    ...(roles.some((r) => r.id === entry.roleId) ? [] : [{ id: entry.roleId, label: entry.roleLabel }]),
  ];
  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    const issue = dateIssues(date, roleId, today, incidentDate, isRecovered)[0];
    setDateError(issue);
    if (issue) {
      document.getElementById(fieldId(formId, 'involvedOn'))?.focus();
      return;
    }
    setProblem(undefined);
    setSending(true);
    try {
      await changeReportRole(incidentId, entry.involvementId, roleId, date || null);
      await onSaved();
    } catch (err) {
      setProblem(err);
    } finally {
      setSending(false);
    }
  };
  return (
    <section className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h4 id={`${formId}-title`} ref={heading} tabIndex={-1} className={styles.entryTitle}>
        The role and date of item {entry.itemNumber}
      </h4>
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not change the role or date"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <Form
        id={formId}
        label={`The role and date of item ${entry.itemNumber}`}
        onSubmit={(e) => void submit(e)}
        className={styles.stack}
      >
        <div className={styles.fieldGrid}>
          <SelectField
            id={fieldId(formId, 'roleId')}
            label={factsLabels.roleId}
            isRequired
            options={options}
            selectedKey={roleId}
            onSelectionChange={setRoleId}
            description="Stolen property cannot be moved to recovered: add the recovery as its own entry."
          />
          <TextField
            id={fieldId(formId, 'involvedOn')}
            label={factsLabels.involvedOn}
            type="date"
            isRequired={isRecovered(roleId)}
            value={date}
            onChange={setDate}
            error={dateError}
          />
        </div>
        <div className={styles.formActions}>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {sending ? 'Saving…' : 'Save the role and date'}
          </Button>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}

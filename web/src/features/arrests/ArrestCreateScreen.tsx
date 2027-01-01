// A new arrest, /app/arrests/new (Documents/specs/web-arrests.md, "New arrest"): one form, in the order an officer has
// the facts, and one press that creates the arrest and saves what the create cannot take (createArrest.ts). From an
// incident (?incident=), that incident is the primary, and Cancel and the save go back to it.
import { useEffect, useRef, useState } from 'react';
import { useController, useForm, useWatch, type FieldErrors } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Star, Trash2, UserPlus } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  ErrorSummary,
  Form,
  FormDateTimeField,
  FormTextField,
  applyServerErrors,
  fieldId,
  serverFieldKey,
} from '../../components/form';
import { splitDateTime } from '../../time/typedTime';
import { LocationPicker } from '../../components/LocationPicker';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, SelectField } from '../../components/fields';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { resolveLocal } from '../../time/zonedTime';
import { typedSearchState } from '../../components/typedSearch';
import { typedArrestList } from './listSearch';
import {
  ArrestPicklists,
  arrestIncidentsQuery,
  arrestKeys,
  fromIncidentQuery,
  picklistSettingQuery,
  postArrest,
  saveArrest,
  saveArrestCustody,
} from './api';
import { NameSearch } from './ArresteePicker';
import { NewNameDialog, type ChosenName } from './NewNameDialog';
import { arrestTypeDraftWarning, arrestedAtChoices } from './arrestForm';
import { arrestTypeHelp } from './arrestTypes';
import {
  createArrest,
  custodyAsks,
  custodyDetails,
  droppedIncidents,
  isJuvenileArrest,
  newArrestDefaults,
  nextArrestDefaults,
  newArrestLabels,
  newArrestSchema,
  newArrestServerFields,
  type CreateOutcome,
  type NewArrestPicks,
  type NewArrestValues,
} from './createArrest';
import {
  custodyAnswers,
  custodyLabels,
  custodyLimits,
  juvenileCustodyAnswers,
  noJails,
  noJuvenileFacilities,
  noProcessingOffices,
  placeLabel,
} from './custodyForm';
import { handOver } from './handover';
import { IncidentSearch } from './IncidentLinks';
import { UnpickedTextDialog, useUnpickedText } from '../../components/unpickedText';
import { ArrestChargeLines } from './ArrestChargeLines';
import type { ChargeLine } from './chargeLines';
import { type IncidentRef } from './links';
import { useChargeLineErrors } from './useChargeLineErrors';
import { PicklistField } from './PicklistField';
import { useAnnouncement } from './useAnnouncement';
import { ArrestWarrants } from '../warrants/ArrestWarrants';
import { StopQuestion } from '../field-contacts/StopQuestion';
import { recentLabel } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

const formId = 'new-arrest';
/** The list each answer's place is chosen from: one form field, whose list goes with the answer. */
const placeLists = {
  facility: { label: 'facilityId', picklist: ArrestPicklists.bookingFacility, whenEmpty: noJails },
  processingOffice: {
    label: 'processingOfficeId',
    picklist: ArrestPicklists.juvenileProcessingOffice,
    whenEmpty: noProcessingOffices,
  },
  juvenileFacility: {
    label: 'juvenileFacilityId',
    picklist: ArrestPicklists.juvenileFacility,
    whenEmpty: noJuvenileFacilities,
  },
} as const;
const incidentLabel = (i: { incidentNum: string; recordNumber: number }) =>
  i.incidentNum || `Incident ${i.recordNumber}`;

export function ArrestCreateScreen({ incidentId }: { incidentId: string | undefined }) {
  const user = useCurrentUser();
  const { data: settings, error } = useAgencySettings();
  // Mirrors [RequiresPermission(arrest.write)] on the create: a role without it is not shown a form it cannot send.
  if (!hasPermission(user, Permissions.arrestWrite))
    return (
      <>
        <PageHeader eyebrow="Arrests" title="New arrest" />
        <StatusMessage kind="info">
          Your role cannot create arrests.{' '}
          <Link to="/arrests" search={{}}>
            Back to arrests
          </Link>
        </StatusMessage>
      </>
    );
  if (error) return <ProblemMessage error={error} action="Could not load the agency settings" />;
  if (!settings) return <p aria-busy="true">Loading…</p>;
  return <ArrestCreateForm settings={settings} incidentId={incidentId} />;
}

function ArrestCreateForm({ settings, incidentId }: { settings: AgencySettings; incidentId: string | undefined }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  const can = {
    names: hasPermission(user, Permissions.nameRead),
    incidents: hasPermission(user, Permissions.incidentRead),
    locations: hasPermission(user, Permissions.locationRead),
    charges: hasPermission(user, Permissions.chargeRead),
    // The type and the charges are saved by a second step that reads the created arrest back (spec, "The second
    // step"): a role that may create but not read arrests is not offered them.
    followUp: hasPermission(user, Permissions.arrestRead),
  };

  useEffect(() => {
    document.title = 'New arrest — Authority Records';
  }, []);

  const typeSetting = useQuery({
    ...picklistSettingQuery(ArrestPicklists.arrestType),
    enabled: can.followUp,
  });
  // Where the agency requires an arrest type, a new arrest is created without one and the field warns: finalizing asks
  // for it (usability item 7, "warn, don't block, on drafts").
  const arrestTypeRequired = can.followUp && (typeSetting.data?.isRequired ?? false);

  const form = useForm<NewArrestValues>({
    resolver: zodResolver(newArrestSchema({ zone, modes: settings })),
    shouldFocusError: false,
    defaultValues: newArrestDefaults(zone),
  });
  const { control, handleSubmit, formState, setValue } = form;
  const { field: location } = useController({ name: 'locationId', control });
  const { field: timeUnknown } = useController({ name: 'timeUnknown', control });
  const typedType = useWatch({ control, name: 'arrestTypeId' });
  const { field: wentTo } = useController({ name: 'custodyAnswer', control });

  // From an incident: it is the primary, read for its number (its record number is what the create takes).
  const fromIncident = useQuery({
    ...fromIncidentQuery(incidentId ?? ''),
    enabled: Boolean(incidentId) && can.incidents,
  });
  // Create waits for the incident, so an arrest started from one is never created without it unawares.
  const incidentPending = Boolean(incidentId) && can.incidents && fromIncident.isPending;
  const [arrestee, setArrestee] = useState<ChosenName>();
  const [nameTyped, setNameTyped] = useState('');
  const [creatingName, setCreatingName] = useState(false);
  const [primary, setPrimary] = useState<IncidentRef>();
  const [others, setOthers] = useState<IncidentRef[]>([]);
  const [charges, setCharges] = useState<ChargeLine[]>([]);
  // Another number for each arrest entered here, so the next one's charges start with an empty form.
  const [chargesFor, setChargesFor] = useState(0);
  const [announcement, say] = useAnnouncement();
  const setArresteeTo = (n: ChosenName | undefined) => {
    setArrestee(n);
    // The search's words are not kept for a later "New name…" once someone is chosen.
    setNameTyped('');
    setValue('nameId', n?.id ?? '', { shouldDirty: true, shouldValidate: formState.isSubmitted });
  };
  const noteUsed = useNoteUsed();
  const chooseArrestee = (n: ChosenName) => {
    noteUsed('Name', n.id);
    setArresteeTo(n);
    say(`${n.label} is the arrestee.`);
  };
  const recentArrestee = useRecordField<HTMLElement>({
    kind: 'person',
    label: 'Arrestee',
    hint: 'Drop here to make this person the arrestee.',
    enabled: can.names,
    named: true,
    value: arrestee?.id,
    take: (record) => {
      if (arrestee?.id === record.recordId) return { text: `${arrestee.label} is already the arrestee.` };
      const label = recentLabel(record);
      // With the date of birth, as from the search: the custody answers below are a juvenile's or an adult's by it.
      setArresteeTo({ id: record.recordId, label, dateOfBirth: record.dateOfBirth });
      return { text: `${label} is the arrestee.`, undo: () => setArresteeTo(arrestee) };
    },
  });
  // A voided or archived incident cannot have an arrest linked (incident.link.voided, incident.link.archived): it is
  // not made the primary, and the section says why, before anything is filled in.
  const fromIncidentStatus = fromIncident.data?.status;
  // A report waiting for review refuses a new link too (incident.review.pending): the same, with its own reason.
  const fromIncidentPendingReview = fromIncident.data?.reviewStatus === 'Pending';
  const fromIncidentClosedTo =
    fromIncidentStatus === 'Voided' || fromIncidentStatus === 'Archived' || fromIncidentPendingReview;
  // Seeded once, when the incident is first read (state adjusted while rendering, not in an effect).
  const [seededFrom, setSeededFrom] = useState<string>();
  const fromData = fromIncident.data;
  if (fromData && seededFrom === undefined) {
    setSeededFrom(fromData.id);
    if (!fromIncidentClosedTo)
      setPrimary({
        id: fromData.id,
        recordNumber: fromData.recordNumber,
        incidentNum: fromData.details.incidentNum ?? '',
      });
  }

  const picks: NewArrestPicks = { primary, others, charges: can.charges && can.followUp ? charges : [] };
  const entered =
    formState.isDirty ||
    Boolean(arrestee) ||
    Boolean(primary && primary.id !== incidentId) ||
    others.length > 0 ||
    charges.length > 0;

  const typed = useWatch({ control, name: 'arrestedAt' });
  const arrestedOn = /^\d{4}-\d{2}-\d{2}/.test(typed) ? typed.slice(0, 10) : undefined;
  const lineCheck = useChargeLineErrors(picks.charges, arrestedOn);

  // A juvenile goes to other places than an adult and never to jail: an answer the list lacks is neither shown nor sent.
  // It is not cleared: while a date is being retyped the list can be the other one for a moment.
  const juvenile = isJuvenileArrest(
    arrestee?.dateOfBirth,
    arrestedOn,
    picks.charges.map((c) => c.offenseDate),
    settings.juvenileCustodyUnderAge,
  );
  const answers: readonly { code: string; label: string }[] = juvenile ? juvenileCustodyAnswers : custodyAnswers;
  const answerGone = wentTo.value !== '' && !answers.some((a) => a.code === wentTo.value);
  const custodyAnswer = answerGone ? '' : wentTo.value;
  const asksWhere = custodyAsks(custodyAnswer);
  const placeList = asksWhere && asksWhere !== 'place' ? placeLists[asksWhere] : undefined;

  // Where Cancel and the save lead: back to the incident, or to the list.
  const back = () =>
    incidentId
      ? void navigate({ to: '/incidents/$incidentId', params: { incidentId } })
      : void navigate({ to: '/arrests', search: {} });

  // Never twice: set synchronously, so a second press before the re-render cannot POST again.
  const inFlight = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [uncertain, setUncertain] = useState(false);
  const [noId, setNoId] = useState<number>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  // After "Create and start another": the arrest just created, and the incidents it did not link.
  const [createdNote, setCreatedNote] = useState<string>();
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [leaving, setLeavingState] = useState(false);
  // Also a ref: the leave guard is asked during the navigation that follows, before a re-render would show the state.
  const leavingNow = useRef(false);
  const setLeaving = (on: boolean) => {
    leavingNow.current = on;
    setLeavingState(on);
  };
  const saveAndNew = useRef(false);

  const finish = async (outcome: CreateOutcome, submitted: NewArrestValues) => {
    if (outcome.kind === 'no-id') {
      setNoId(outcome.recordNumber);
      return;
    }
    const { arrest } = outcome;
    // The links the create made, read back: an incident it dropped (not found in the agency) is named on the record.
    let dropped: IncidentRef[] = [];
    if (can.incidents && (primary || others.length > 0)) {
      try {
        const linked = await queryClient.fetchQuery({ ...arrestIncidentsQuery(arrest.id), staleTime: 0 });
        dropped = droppedIncidents(
          [...(primary ? [primary] : []), ...others],
          linked.map((l) => l.incidentId),
        );
      } catch {
        dropped = [];
      }
    }
    await queryClient.invalidateQueries({ queryKey: arrestKeys.all });
    // The record shows the hand-over only when it is opened next; otherwise it would linger and show later.
    // From an incident too: the record says the arrest was created (the incident screen would say nothing) and links
    // back to the incident.
    const custodyFailed = outcome.custodyProblem !== undefined;
    const incomplete = outcome.kind === 'partly-saved' || custodyFailed || dropped.length > 0;
    const openRecord = incomplete || !saveAndNew.current;
    if (openRecord)
      handOver(queryClient, arrest.id, {
        recordNumber: arrest.recordNumber,
        dropped,
        from: incidentId && primary ? { id: incidentId, label: incidentLabel(primary) } : undefined,
        unsaved:
          outcome.kind === 'partly-saved'
            ? { arrestTypeId: form.getValues('arrestTypeId'), charges: picks.charges, problem: outcome.problem }
            : undefined,
        unsavedCustody: custodyFailed
          ? {
              answer: submitted.custodyAnswer,
              ...custodyDetails(submitted),
              problem: outcome.custodyProblem,
            }
          : undefined,
      });
    setLeaving(true);
    if (incomplete) {
      // The arrest exists: open it, which names the incidents it did not link; editing, with the type and charges
      // staged again and the server's answer shown, when the second step failed. Its custody section takes no lock, so it
      // opens by itself when only that could not be saved.
      saveAndNew.current = false;
      void navigate({
        to: '/arrests/$arrestId',
        params: { arrestId: arrest.id },
        search: outcome.kind === 'partly-saved' ? { modify: 1 } : {},
      });
    } else if (saveAndNew.current) {
      // Save and new: the incident stays, and so do the time, the place and the type; the rest is cleared.
      saveAndNew.current = false;
      form.reset(nextArrestDefaults(zone, submitted));
      setArrestee(undefined);
      setOthers([]);
      setCharges([]);
      setChargesFor((n) => n + 1);
      lineCheck.clear();
      setLeaving(false);
      inFlight.current = false;
      const kept = 'The time, place and arrest type are kept from it: check them for this arrest.';
      setCreatedNote(`Arrest #${arrest.recordNumber} created. ${kept}`);
      say(`Arrest #${arrest.recordNumber} created. Enter the next one. ${kept}`);
      focusWhenPresent(() => document.getElementById(fieldId(formId, 'nameId')));
    } else {
      void navigate({ to: '/arrests/$arrestId', params: { arrestId: arrest.id } });
    }
  };

  const unpicked = useUnpickedText<boolean>();
  // handleSubmit is called when the form is submitted, not during render: the callback reads refs (inFlight).
  const onValid = async (typedValues: NewArrestValues) => {
    {
      const values = answerGone
        ? { ...typedValues, custodyAnswer: '', custodyFacilityId: '', custodyPlace: '' }
        : typedValues;
      if (inFlight.current || busy || uncertain || noId !== undefined || leaving) return;
      if (unpicked.hold([{ id: `${formId}-charge-search`, label: 'Add a charge' }], saveAndNew.current)) return;
      inFlight.current = true;
      let created = false;
      setBusy(true);
      setProblem(undefined);
      setUnplaced([]);
      setCreatedNote(undefined);
      try {
        const outcome = await createArrest(values, picks, zone, settings, {
          create: postArrest,
          save: saveArrest,
          saveCustody: saveArrestCustody,
        });
        created = true;
        await finish(outcome, values);
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(
          e,
          form,
          (name) => newArrestServerFields[serverFieldKey(name)],
        );
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else {
          setProblem(e);
          // A refusal (4xx) means nothing was created; anything else might have created it, so it is not sent again.
          if (!(e instanceof ApiProblem) || e.status >= 500 || e.code === ProblemCodes.serverError) setUncertain(true);
        }
      } finally {
        if (!created) inFlight.current = false;
        setBusy(false);
      }
    }
  };
  // Which press this is is set on every press, so a failed "Create and start another" does not carry over.
  const submit = (e?: React.BaseSyntheticEvent, andNew = false) => {
    if (!inFlight.current) saveAndNew.current = andNew;
    // The charges are held beside the form, so they are checked with it: every field that needs attention is said at once.
    const linesOk = lineCheck.check();
    const failed = () => setFailedSubmits((n) => n + 1);
    return handleSubmit(async (values) => (linesOk ? onValid(values) : failed()), failed)(e);
  };

  // Escape with data entered asks first; Escape a picker or a dialog handles is left to it (layout/shortcuts.ts).
  const [confirmCancel, setConfirmCancel] = useState(false);
  // Not while the create is pending (it may land after), and once it is uncertain, leaving does not claim that nothing
  // was created.
  const cancel = () => {
    if (busy) return;
    if (entered && !leaving && !uncertain) setConfirmCancel(true);
    else back();
  };
  const bindings = useShortcuts({
    save: busy || leaving ? undefined : () => void submit(),
    release: cancel,
  });
  // Reported while the outcome of a create is unknown too: the typed values stay on screen to recover from.
  const blocker = useUnsavedGuard(entered && noId === undefined, {
    shouldBlock: () => entered && !leavingNow.current && noId === undefined && !uncertain,
    beforeUnload: () => entered && !leavingNow.current && noId === undefined && !uncertain,
  });

  // A retyped time drops the answer given for the time before it, as on the record (an old answer never applies to
  // another time).
  const answeredFor = useRef(typed);
  useEffect(() => {
    if (answeredFor.current === typed) return;
    answeredFor.current = typed;
    setValue('arrestedAtChoice', undefined);
  }, [typed, setValue]);
  const repeated = !timeUnknown.value && typed ? resolveLocal(typed, zone)?.kind === 'ambiguous' : false;
  const askChoice = repeated && (settings.ambiguousLocalTime ?? 'Ask') === 'Ask';
  const onArrest = (id: string) => primary?.id === id || others.some((o) => o.id === id);

  const chooseIncident = (i: IncidentRef) => {
    if (onArrest(i.id)) return say(`${incidentLabel(i)} is already linked.`);
    if (!primary) {
      setPrimary(i);
      say(`${incidentLabel(i)} will be the primary incident.`);
    } else {
      setOthers((o) => [...o, i]);
      say(`${incidentLabel(i)} will be linked.`);
    }
  };
  const focusIncidents = () => focusWhenPresent(() => document.getElementById(`${formId}-incident-search`));

  if (noId !== undefined)
    return (
      <>
        <PageHeader eyebrow="Arrests" title="New arrest" />
        <StatusMessage kind="success" title={`Arrest #${noId} was created`}>
          Your role cannot open it, so it is not shown here.{' '}
          <Link to="/arrests" search={{}}>
            Back to arrests
          </Link>
        </StatusMessage>
      </>
    );

  return (
    <>
      <PageHeader
        eyebrow="Arrests"
        title="New arrest"
        meta={
          primary && incidentId
            ? `For incident ${incidentLabel(primary)}`
            : 'A draft arrest; it can be changed until it is closed.'
        }
      />
      {uncertain && (
        <StatusMessage kind="warning" title="We could not tell whether the arrest was created">
          The server did not answer, so the arrest is not sent again.{' '}
          <Link
            to="/arrests"
            // Not only what their starting filter shows: a draft it hides would be entered twice.
            search={{ everything: true }}
            // The arrestee's last name in the history entry's state, never the URL (components/typedSearch.ts).
            state={typedSearchState(typedArrestList, { q: arrestee?.label.split(',')[0] })}
          >
            Look for it in the arrests list
          </Link>{' '}
          before entering it again.
        </StatusMessage>
      )}
      {createdNote && (
        <StatusMessage kind="success" dismissible onDismiss={() => setCreatedNote(undefined)}>
          {createdNote}
        </StatusMessage>
      )}
      {problem !== undefined && problem !== null && (
        <ProblemMessage error={problem} action="Could not create the arrest" onDismiss={() => setProblem(undefined)} />
      )}
      <ErrorSummary
        formId={formId}
        errors={{ ...formState.errors, ...lineCheck.summary.errors } as FieldErrors<NewArrestValues>}
        labels={{ ...newArrestLabels, ...lineCheck.summary.labels }}
        other={unplaced}
        submitCount={failedSubmits}
      />
      <p role="status" className="sr-only">
        {announcement}
      </p>

      <Form id={formId} label="New arrest" onSubmit={(e) => void submit(e)} className={styles.column}>
        <section
          {...recentArrestee.fieldProps}
          className={`${styles.card} ${recentArrestee.fieldProps.className}`}
          aria-labelledby={`${formId}-sec-arrestee`}
        >
          <h2 id={`${formId}-sec-arrestee`} className={styles.cardTitle}>
            Arrestee
          </h2>
          {arrestee && (
            <p className={styles.linkRow}>
              <strong>{arrestee.label}</strong>
              <span className={styles.tag}>Details are copied from the name record when the arrest is created</span>
            </p>
          )}
          {recentArrestee.taken}
          {can.names ? (
            <NameSearch
              id={fieldId(formId, 'nameId')}
              label={arrestee ? 'Choose another arrestee' : 'Arrestee (required)'}
              fieldError={formState.errors.nameId?.message}
              given={recentArrestee.given}
              onTyped={setNameTyped}
              onChoose={chooseArrestee}
            />
          ) : (
            <p className={styles.muted}>Your role cannot search names, so the arrestee cannot be chosen here.</p>
          )}
          {/* A person not in the index: added here, search first, and chosen (NewNameDialog). */}
          {can.names && hasPermission(user, Permissions.nameWrite) && (
            <div className={styles.linkRow}>
              <Button variant="quiet" onPress={() => setCreatingName(true)}>
                <UserPlus aria-hidden="true" />
                New name…
              </Button>
            </div>
          )}
          {creatingName && (
            <NewNameDialog
              typed={nameTyped}
              onCancel={() => setCreatingName(false)}
              onChosen={(n) => {
                setCreatingName(false);
                chooseArrestee(n);
              }}
            />
          )}
          {recentArrestee.note}
        </section>

        {/* The arrestee's active warrants in this agency's file, once chosen (roadmap 1.16, D29); nothing for a role
            that may not read warrants. */}
        <ArrestWarrants nameId={arrestee?.id} />

        <section className={styles.card} aria-labelledby={`${formId}-sec-details`}>
          <h2 id={`${formId}-sec-details`} className={styles.cardTitle}>
            Details
          </h2>
          <div className={styles.grid}>
            {timeUnknown.value ? (
              <FormTextField
                formId={formId}
                control={control}
                name="arrestedAt"
                label="Arrested at"
                type="date"
                isRequired
                description="Time of day recorded as unknown."
              />
            ) : (
              <FormDateTimeField
                formId={formId}
                control={control}
                name="arrestedAt"
                label="Arrested at"
                timeZone={zone}
                isRequired
              />
            )}
            <CheckboxField
              label="Time unknown"
              isSelected={timeUnknown.value}
              onChange={(on) => {
                timeUnknown.onChange(on);
                // A date and time becomes its date, and back; never a midnight nobody entered.
                const v = form.getValues('arrestedAt');
                const now = newArrestDefaults(zone).arrestedAt;
                setValue(
                  'arrestedAt',
                  on ? splitDateTime(v).date : /^\d{4}-\d{2}-\d{2}$/.test(v) ? `${v}${now.slice(10)}` : now,
                  {
                    shouldDirty: true,
                  },
                );
                setValue('arrestedAtChoice', undefined);
              }}
            />
            {askChoice && <ChoiceField control={control} />}
            <FormTextField
              formId={formId}
              control={control}
              name="arrestNum"
              label="Arrest number"
              maxLength={50}
              mono
              placeholder="Next number if blank"
            />
            {can.followUp && (
              <PicklistField
                formId={formId}
                control={control}
                name="arrestTypeId"
                label="Arrest type"
                picklist={ArrestPicklists.arrestType}
                isReadOnly={false}
                loadedId=""
                description={arrestTypeRequired && !typedType ? arrestTypeDraftWarning : undefined}
                help={arrestTypeHelp}
              />
            )}
            <StopQuestion formId={formId} control={control} name="fromMotorVehicleStop" className={styles.wide} />
          </div>
          {can.locations && (
            <LocationPicker
              id={fieldId(formId, 'locationId')}
              value={location.value || null}
              onChange={(id) => location.onChange(id ?? '')}
              canRead={can.locations}
              canCreate={hasPermission(user, Permissions.locationWrite)}
              canReadPicklists={hasPermission(user, Permissions.picklistRead)}
              agencyState={settings.state}
              error={formState.errors.locationId?.message}
              takesRecent
            />
          )}
        </section>

        {/* Known when the arrest is entered, and waited for by the message that tells a jail (arrest to court, D11). The rest
            of the custody record comes later, on the arrest itself. A role that cannot read the arrest back has no id to save it to. */}
        {can.followUp && (
          <section className={styles.card} aria-labelledby={`${formId}-sec-custody`}>
            <h2 id={`${formId}-sec-custody`} className={styles.cardTitle}>
              Custody
            </h2>
            <div className={styles.custodyFields}>
              <SelectField
                id={fieldId(formId, 'custodyAnswer')}
                label={newArrestLabels.custodyAnswer}
                description={
                  juvenile
                    ? 'By the dates entered this is a juvenile’s arrest, so jail is not among the answers.'
                    : undefined
                }
                help={
                  juvenile
                    ? 'Who was told, the processing office’s times and the release are recorded on the arrest once it is created.'
                    : 'The booking, the magistrate and the release are recorded on the arrest once it is created.'
                }
                options={[{ id: '', label: 'Not known yet' }, ...answers.map((a) => ({ id: a.code, label: a.label }))]}
                selectedKey={custodyAnswer}
                onSelectionChange={(answer) => {
                  // The answers share the two fields: the name or the item of the one is not the other's.
                  if (answer !== wentTo.value) {
                    setValue('custodyPlace', '');
                    setValue('custodyFacilityId', '');
                  }
                  wentTo.onChange(answer);
                }}
              />
              {placeList && (
                <PicklistField
                  key={placeList.picklist}
                  formId={formId}
                  control={control}
                  name="custodyFacilityId"
                  label={custodyLabels(custodyAnswer)[placeList.label]}
                  picklist={placeList.picklist}
                  isReadOnly={false}
                  loadedId=""
                  whenEmpty={placeList.whenEmpty}
                />
              )}
              {asksWhere === 'place' && (
                <FormTextField
                  formId={formId}
                  control={control}
                  name="custodyPlace"
                  label={placeLabel(custodyAnswer)}
                  maxLength={custodyLimits.place}
                  autoCapitalize="words"
                />
              )}
            </div>
          </section>
        )}

        {can.incidents && (
          <section className={styles.card} aria-labelledby={`${formId}-sec-incidents`}>
            <h2 id={`${formId}-sec-incidents`} className={styles.cardTitle}>
              Incidents
            </h2>
            {fromIncidentClosedTo && fromIncident.data && (
              <StatusMessage kind="warning" title="Not linked to the incident you came from">
                {fromIncident.data.details.incidentNum || `Incident ${fromIncident.data.recordNumber}`} is{' '}
                {fromIncidentPendingReview
                  ? 'waiting for review, so an arrest cannot be linked to it until the review is decided.'
                  : `${fromIncidentStatus === 'Voided' ? 'voided' : 'archived'}, so an arrest cannot be linked to it.`}
              </StatusMessage>
            )}
            {fromIncident.error && (
              <ProblemMessage
                error={fromIncident.error}
                action="Could not read the incident, so the arrest is not linked to it. Link it below, or create the arrest without it"
              />
            )}
            {!primary && others.length === 0 ? (
              <p className={styles.muted}>Not linked to an incident yet.</p>
            ) : (
              <ul className={styles.rows} aria-label="Incidents the arrest will be linked to">
                {[...(primary ? [primary] : []), ...others].map((i) => {
                  const isPrimary = i.id === primary?.id;
                  return (
                    <li key={i.id}>
                      <span className={styles.rowTitle}>
                        {incidentLabel(i)}
                        {isPrimary && <span className={styles.tag}>Primary</span>}
                      </span>
                      <span className={styles.rowMeta}>ID {i.recordNumber}</span>
                      <span className={styles.linkRow}>
                        {!isPrimary && (
                          <Button
                            variant="quiet"
                            onPress={() => {
                              setOthers((o) => [...o.filter((x) => x.id !== i.id), ...(primary ? [primary] : [])]);
                              setPrimary(i);
                              say(`${incidentLabel(i)} will be the primary incident.`);
                              focusIncidents();
                            }}
                          >
                            <Star aria-hidden="true" />
                            Make {incidentLabel(i)} primary
                          </Button>
                        )}
                        <Button
                          variant="quiet"
                          onPress={() => {
                            const [next, ...rest] = others;
                            if (isPrimary) {
                              setPrimary(next);
                              setOthers(rest);
                            } else setOthers((o) => o.filter((x) => x.id !== i.id));
                            say(
                              isPrimary && next
                                ? `${incidentLabel(i)} will not be linked. ${incidentLabel(next)} will be the primary incident.`
                                : `${incidentLabel(i)} will not be linked.`,
                            );
                            focusIncidents();
                          }}
                        >
                          <Trash2 aria-hidden="true" />
                          Remove {incidentLabel(i)}
                        </Button>
                      </span>
                    </li>
                  );
                })}
              </ul>
            )}
            <IncidentSearch id={`${formId}-incident-search`} isOnArrest={onArrest} onChoose={chooseIncident} />
          </section>
        )}

        {can.charges && can.followUp && (
          <ArrestChargeLines
            key={chargesFor}
            formId={formId}
            lines={charges}
            editing
            onChange={setCharges}
            arrestedOn={arrestedOn}
            errors={lineCheck.errors}
          />
        )}

        <div className={styles.linkRow}>
          <Button type="submit" isDisabled={busy || leaving || uncertain || incidentPending}>
            {busy ? 'Creating…' : 'Create the arrest'}
            {bindings?.save && <span className="sr-only"> ({showBinding(bindings.save)})</span>}
          </Button>
          <Button
            variant="secondary"
            isDisabled={busy || leaving || uncertain || incidentPending}
            onPress={() => void submit(undefined, true)}
          >
            Create and start another
          </Button>
          <Button variant="quiet" onPress={cancel} isDisabled={busy}>
            Cancel
          </Button>
        </div>
      </Form>

      <UnpickedTextDialog
        unpicked={unpicked}
        confirmLabel="Create without it"
        onProceed={(andNew) => void submit(undefined, andNew)}
      />
      <ConfirmDialog
        isOpen={confirmCancel}
        title="Discard this arrest?"
        confirmLabel="Discard"
        onCancel={() => setConfirmCancel(false)}
        onConfirm={() => {
          setConfirmCancel(false);
          setLeaving(true);
          back();
        }}
      >
        Nothing has been created yet. What you entered will be lost.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without creating the arrest?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        Nothing has been created yet. What you entered will be lost.
      </ConfirmDialog>
    </>
  );
}

function ChoiceField({ control }: { control: ReturnType<typeof useForm<NewArrestValues>>['control'] }) {
  const { field, fieldState } = useController({ name: 'arrestedAtChoice', control });
  return (
    <SelectField
      id={fieldId(formId, 'arrestedAtChoice')}
      label="This time happened twice. Which one?"
      isRequired
      options={arrestedAtChoices}
      selectedKey={field.value ?? ''}
      placeholder="Choose"
      onSelectionChange={(key) => {
        field.onChange(key || undefined);
        field.onBlur();
      }}
      error={fieldState.error?.message}
      description="The clocks went back that night, so this hour came twice."
    />
  );
}

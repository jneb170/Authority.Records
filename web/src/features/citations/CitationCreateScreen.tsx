// A new citation, /app/citations/new (Documents/specs/web-citations.md, "New citation"): one form in the paper
// citation's order and one press. Since #382 the create takes the defendant, place, court and charges as well, so it is a
// single POST: nothing is saved in a second step, and nothing typed can be left half saved. From an incident
// (?incident=), that incident is preselected. The server decides: the form mirrors only what it can check first.
import { useEffect, useRef, useState } from 'react';
import { useController, useForm, useWatch, type Control } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { ScanLine, Trash2, UserPlus } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { UnpickedTextDialog, useUnpickedText } from '../../components/unpickedText';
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
import { resolveLocal, toLocalInput } from '../../time/zonedTime';
import { fromIncidentQuery, picklistSettingQuery } from '../arrests/api';
import { NameSearch } from '../arrests/ArresteePicker';
import { IncidentSearch } from '../arrests/IncidentLinks';
import { NewNameDialog } from '../arrests/NewNameDialog';
import { PicklistField } from '../arrests/PicklistField';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { recentLabel } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import type { IncidentRef, StagedCharge } from './citationLinks';
import { CitationPicklists, citationKeys, postCitation } from './api';
import {
  citationNumMaxLength,
  courtDraftWarning,
  descriptionMaxLength,
  issueDateChoices,
  newCitationDefaults,
  newCitationLabels,
  newCitationSchema,
  newCitationServerFields,
  toCreateCitationRequest,
  type NewCitationValues,
} from './citationForm';
import { DefendantScan } from './DefendantScan';
import { StopQuestion } from '../field-contacts/StopQuestion';
import styles from './citations.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

const formId = 'new-citation';
const incidentLabel = (i: { incidentNum: string; recordNumber: number }) =>
  i.incidentNum || `Incident ${i.recordNumber}`;

export function CitationCreateScreen({ incidentId }: { incidentId: string | undefined }) {
  const user = useCurrentUser();
  const { data: settings, error } = useAgencySettings();
  useEffect(() => {
    document.title = 'New citation — Authority Records';
  }, []);
  // [RequiresPermission(citation.write)] on the create; the route already answers "Page not found" without it.
  if (!hasPermission(user, Permissions.citationWrite))
    return (
      <>
        <PageHeader eyebrow="Citations" title="New citation" />
        <StatusMessage kind="info">Your role cannot create citations.</StatusMessage>
      </>
    );
  if (error) return <ProblemMessage error={error} action="Could not load your agency's settings" />;
  if (!settings) return <p aria-busy="true">Loading…</p>;
  return <CitationCreateForm settings={settings} incidentId={incidentId} />;
}

function CitationCreateForm({ settings, incidentId }: { settings: AgencySettings; incidentId: string | undefined }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  const can = {
    // A role that may create but not read citations is not opened the citation afterwards (201 with only its number).
    read: hasPermission(user, Permissions.citationRead),
    names: hasPermission(user, Permissions.nameRead),
    nameWrite: hasPermission(user, Permissions.nameWrite),
    incidents: hasPermission(user, Permissions.incidentRead),
    locations: hasPermission(user, Permissions.locationRead),
    charges: hasPermission(user, Permissions.chargeRead),
  };

  const courtSetting = useQuery(picklistSettingQuery(CitationPicklists.court));
  // Where the agency requires a court, a new citation is created without one and the field warns: issuing asks for it
  // (usability item 7, "warn, don't block, on drafts").
  const courtRequired = courtSetting.data?.isRequired ?? false;
  const form = useForm<NewCitationValues>({
    // Built at each check, so "now" for the future check is the time of the press.
    resolver: (values, context, options) =>
      zodResolver(
        newCitationSchema({
          zone,
          modes: settings,
          now: Date.now(),
          defendantRequired: can.names && can.nameWrite,
        }),
      )(values, context, options),
    shouldFocusError: false,
    defaultValues: newCitationDefaults(zone),
  });
  const { control, handleSubmit, formState, setValue } = form;
  const { field: location } = useController({ name: 'locationId', control });
  const { field: timeUnknown } = useController({ name: 'timeUnknown', control });
  const typedCourt = useWatch({ control, name: 'courtId' });

  // Asked for only where the role can find or make one (the server accepts none): see newCitationSchema.
  const mustChooseDefendant = can.names && can.nameWrite;
  const [defendant, setDefendant] = useState<{ id: string; label: string }>();
  const [nameTyped, setNameTyped] = useState('');
  const [creatingName, setCreatingName] = useState(false);
  const [scanning, setScanning] = useState(false);
  // A scan being read: the citation is not created meanwhile, so it cannot go without the person being scanned.
  const [scanPending, setScanPending] = useState(false);
  const [addressNotAdded, setAddressNotAdded] = useState(false);
  const scanButton = `${formId}-scan-licence`;
  const [incidents, setIncidents] = useState<IncidentRef[]>([]);
  const [charges, setCharges] = useState<StagedCharge[]>([]);
  // The next citation's charge box starts empty, and asks anew about what is typed in it.
  const [chargesFor, setChargesFor] = useState(0);
  const [announcement, say] = useAnnouncement();
  const setDefendantTo = (n: { id: string; label: string } | undefined) => {
    setDefendant(n);
    // A warning about the person before never stands under another.
    setAddressNotAdded(false);
    setNameTyped('');
    setValue('defendantNameId', n?.id ?? '', { shouldDirty: true, shouldValidate: formState.isSubmitted });
  };
  const noteUsed = useNoteUsed();
  const chooseDefendant = (n: { id: string; label: string }) => {
    noteUsed('Name', n.id);
    setDefendantTo(n);
    say(`${n.label} is the defendant.`);
  };
  const recentDefendant = useRecordField<HTMLElement>({
    kind: 'person',
    label: 'Defendant',
    hint: 'Drop here to make this person the defendant.',
    enabled: can.names,
    named: true,
    value: defendant?.id,
    take: (record) => {
      if (defendant?.id === record.recordId) return { text: `${defendant.label} is already the defendant.` };
      const label = recentLabel(record);
      setDefendantTo({ id: record.recordId, label });
      return { text: `${label} is the defendant.`, undo: () => setDefendantTo(defendant) };
    },
  });

  // From an incident: read for its record number, which the create takes (incident.read).
  const fromIncident = useQuery({
    ...fromIncidentQuery(incidentId ?? ''),
    enabled: Boolean(incidentId) && can.incidents,
  });
  const incidentPending = Boolean(incidentId) && can.incidents && fromIncident.isPending;
  const fromStatus = fromIncident.data?.status;
  const fromPendingReview = fromIncident.data?.reviewStatus === 'Pending';
  // The create refuses a link to a voided or archived incident, and a report waiting for review (IncidentLinkRules):
  // it is not preselected, and the section says why before anything is entered.
  const fromClosedTo = fromStatus === 'Voided' || fromStatus === 'Archived' || fromPendingReview;
  const [seededFrom, setSeededFrom] = useState<string>();
  // The incidents the form started with (the one preselected, or none after "Create and start another"): only a change
  // from them counts as something entered.
  const [startIncidents, setStartIncidents] = useState<string[]>([]);
  const fromData = fromIncident.data;
  if (fromData && seededFrom === undefined) {
    setSeededFrom(fromData.id);
    if (!fromClosedTo) {
      setIncidents([
        { id: fromData.id, recordNumber: fromData.recordNumber, incidentNum: fromData.details.incidentNum ?? '' },
      ]);
      setStartIncidents([fromData.id]);
    }
  }

  const entered =
    formState.isDirty ||
    Boolean(defendant) ||
    charges.length > 0 ||
    incidents.length !== startIncidents.length ||
    incidents.some((i) => !startIncidents.includes(i.id));

  const back = () =>
    incidentId
      ? void navigate({ to: '/incidents/$incidentId', params: { incidentId } })
      : void navigate({ to: '/citations', search: {} });

  // Never twice: set synchronously, so a second press before the re-render cannot POST again.
  const inFlight = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  // No answer, or a server failure: the citation may exist, so it is not sent again.
  const [uncertain, setUncertain] = useState(false);
  const [noId, setNoId] = useState<number>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [createdNote, setCreatedNote] = useState<string>();
  const [failedSubmits, setFailedSubmits] = useState(0);
  const leavingNow = useRef(false);
  const [leaving, setLeavingState] = useState(false);
  const setLeaving = (on: boolean) => {
    leavingNow.current = on;
    setLeavingState(on);
  };
  const andNew = useRef(false);
  const unpicked = useUnpickedText<boolean>();

  const onValid = async (values: NewCitationValues) => {
    // Not before the incident it came from is read: Enter in a field or the Save key would create it unlinked.
    if (inFlight.current || uncertain || noId !== undefined || leaving || incidentPending || scanPending) return;
    if (unpicked.hold([{ id: `${formId}-charge-search`, label: 'Add a charge' }], andNew.current)) return;
    inFlight.current = true;
    let created = false;
    setBusy(true);
    setProblem(undefined);
    setUnplaced([]);
    setCreatedNote(undefined);
    try {
      const answer = await postCitation(
        toCreateCitationRequest(
          values,
          { incidents: can.incidents ? incidents : [], chargeIds: can.charges ? charges.map((c) => c.id) : [] },
          zone,
          settings,
        ),
      );
      created = true;
      await queryClient.invalidateQueries({ queryKey: citationKeys.all });
      if (!('id' in answer)) {
        setLeaving(true);
        setNoId(answer.recordNumber);
        return;
      }
      if (andNew.current) {
        // The next citation keeps the issue date, court and place (spec, "New citation").
        andNew.current = false;
        form.reset({
          ...newCitationDefaults(zone, Date.now(), { courtId: values.courtId, locationId: values.locationId }),
          timeUnknown: values.timeUnknown,
          issueDate: values.issueDate,
        });
        setDefendant(undefined);
        setScanning(false);
        setAddressNotAdded(false);
        setCharges([]);
        setChargesFor((n) => n + 1);
        // The incident the screen was opened from stays, as on the arrest create: several citations from one stop are
        // the usual case. Any other incident chosen for this one goes.
        const kept = incidents.filter((i) => i.id === incidentId);
        setIncidents(kept);
        setStartIncidents(kept.map((i) => i.id));
        inFlight.current = false;
        setCreatedNote(`Citation #${answer.recordNumber} created.`);
        say(`Citation #${answer.recordNumber} created. Enter the next one.`);
        focusWhenPresent(() => document.getElementById(fieldId(formId, 'issueDate')));
        return;
      }
      setLeaving(true);
      void navigate({
        to: '/citations/$citationId',
        params: { citationId: answer.id },
        search: incidentId && incidents.some((i) => i.id === incidentId) ? { incident: incidentId } : {},
        state: (prev) => ({ ...prev, citationCreated: answer.recordNumber }),
      });
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(
        e,
        form,
        (name) => newCitationServerFields[serverFieldKey(name)],
      );
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else {
        setProblem(e);
        // A refusal (4xx) created nothing; anything else might have, so it is not sent again.
        if (!(e instanceof ApiProblem) || e.status >= 500 || e.code === ProblemCodes.serverError) setUncertain(true);
      }
    } finally {
      if (!created) inFlight.current = false;
      setBusy(false);
    }
  };
  const submit = (e?: React.BaseSyntheticEvent, next = false) => {
    if (!inFlight.current) andNew.current = next;
    return handleSubmit(onValid, () => setFailedSubmits((n) => n + 1))(e);
  };

  const [confirmCancel, setConfirmCancel] = useState(false);
  const cancel = () => {
    if (busy) return;
    if (entered && !leaving && !uncertain) setConfirmCancel(true);
    else back();
  };
  const bindings = useShortcuts({
    save: busy || leaving || incidentPending || scanPending ? undefined : () => void submit(),
    release: cancel,
  });
  // Reported while the outcome of a create is unknown too: the typed values stay on screen to recover from.
  const blocker = useUnsavedGuard(entered && noId === undefined, {
    shouldBlock: () => entered && !leavingNow.current && noId === undefined && !uncertain,
    beforeUnload: () => entered && !leavingNow.current && noId === undefined && !uncertain,
  });

  const typed = useWatch({ control, name: 'issueDate' });
  // A retyped time drops the answer given for the time before it.
  const answeredFor = useRef(typed);
  useEffect(() => {
    if (answeredFor.current === typed) return;
    answeredFor.current = typed;
    setValue('issueDateChoice', undefined);
  }, [typed, setValue]);
  const askChoice =
    !timeUnknown.value && typed && resolveLocal(typed, zone)?.kind === 'ambiguous'
      ? (settings.ambiguousLocalTime ?? 'Ask') === 'Ask'
      : false;
  // The charge search's date: the issue date's day.
  const issuedOn = /^\d{4}-\d{2}-\d{2}/.test(typed) ? typed.slice(0, 10) : undefined;
  const onCitation = (id: string) => incidents.some((i) => i.id === id);

  if (noId !== undefined)
    return (
      <>
        <PageHeader eyebrow="Citations" title="New citation" />
        <StatusMessage kind="success" title={`Citation #${noId} was created`}>
          Your role cannot open it, so it is not shown here.
        </StatusMessage>
      </>
    );

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/citations" search={{}}>
              Citations
            </Link>
          </li>
          <li aria-current="page">New citation</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Citations"
        title="New citation"
        meta={
          incidents[0] && incidentId
            ? `For incident ${incidentLabel(incidents[0])}`
            : 'A pending citation; it is issued from the record once it carries everything it must.'
        }
      />
      {uncertain && (
        <StatusMessage kind="warning" title="We could not tell whether the citation was created">
          The server did not answer, so the citation is not sent again.{' '}
          {/* Not only what their starting filter shows: a pending citation it hides would be entered twice. */}
          <Link to="/citations" search={{ everything: true }}>
            Look for it in the citations list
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
        <ProblemMessage
          error={problem}
          action="Could not create the citation"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={newCitationLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      <p role="status" className="sr-only">
        {announcement}
      </p>

      <Form id={formId} label="New citation" onSubmit={(e) => void submit(e)} className={styles.column}>
        <section className={styles.card} aria-labelledby={`${formId}-sec-citation`}>
          <h2 id={`${formId}-sec-citation`} className={styles.cardTitle}>
            Citation
          </h2>
          <div className={styles.grid}>
            {timeUnknown.value ? (
              <FormTextField
                formId={formId}
                control={control}
                name="issueDate"
                label="Issue date and time"
                type="date"
                isRequired
                description="Time of day recorded as unknown."
              />
            ) : (
              <FormDateTimeField
                formId={formId}
                control={control}
                name="issueDate"
                label="Issue date and time"
                timeZone={zone}
                isRequired
              />
            )}
            {askChoice && <ChoiceField control={control} />}
            <FormTextField
              formId={formId}
              control={control}
              name="citationNum"
              label="Citation number"
              maxLength={citationNumMaxLength}
              mono
              placeholder="Next number if blank"
            />
            <PicklistField
              formId={formId}
              control={control}
              name="courtId"
              label="Court"
              picklist={CitationPicklists.court}
              isReadOnly={false}
              loadedId=""
              description={courtRequired && !typedCourt ? courtDraftWarning : undefined}
            />
            <div className={styles.wide}>
              <CheckboxField
                label="Time unknown"
                isSelected={timeUnknown.value}
                onChange={(on) => {
                  timeUnknown.onChange(on);
                  // A date and time becomes its date. Back again, today's date takes the time now; any other date leaves the
                  // time to be typed, so no time of day is recorded that nobody entered.
                  const v = form.getValues('issueDate');
                  const now = toLocalInput(Date.now(), zone);
                  setValue('issueDate', on ? splitDateTime(v).date : v === now.slice(0, 10) || !v ? now : '', {
                    shouldDirty: true,
                  });
                  setValue('issueDateChoice', undefined);
                }}
              />
              <p className={styles.muted}>
                The date and time of the offense is something a citation must carry. Use this only when the time is
                truly unknown.
              </p>
            </div>
            <div className={styles.wide}>
              <FormTextField
                formId={formId}
                control={control}
                name="description"
                label="Description"
                multiline
                rows={3}
                maxLength={descriptionMaxLength}
              />
            </div>
            <StopQuestion formId={formId} control={control} name="fromMotorVehicleStop" className={styles.wide} />
          </div>
        </section>

        <section
          {...recentDefendant.fieldProps}
          className={`${styles.card} ${recentDefendant.fieldProps.className}`}
          aria-labelledby={`${formId}-sec-defendant`}
        >
          <h2 id={`${formId}-sec-defendant`} className={styles.cardTitle}>
            Defendant
          </h2>
          {defendant && (
            <p className={styles.linkRow}>
              <strong>{defendant.label}</strong>
              <Button
                variant="quiet"
                onPress={() => {
                  setDefendant(undefined);
                  setAddressNotAdded(false);
                  setValue('defendantNameId', '', { shouldDirty: true, shouldValidate: formState.isSubmitted });
                  say(`${defendant.label} is no longer the defendant.`);
                  focusWhenPresent(() => document.getElementById(fieldId(formId, 'defendantNameId')));
                }}
              >
                <Trash2 aria-hidden="true" />
                Remove {defendant.label}
              </Button>
              <span className={styles.muted}>
                Their details are copied from the name record when the citation is created.
              </span>
            </p>
          )}
          {recentDefendant.taken}
          {addressNotAdded && (
            <StatusMessage kind="warning">
              The name was created, but the address from the card could not be added. Add it on the name&rsquo;s page,
              or on the citation after it is created.
            </StatusMessage>
          )}
          {/* The read needs name.write and the check name.read (the server's own rules). */}
          {mustChooseDefendant &&
            (scanning ? (
              <DefendantScan
                locked={busy || leaving}
                onPending={setScanPending}
                onClose={() => {
                  setScanning(false);
                  focusWhenPresent(() => document.getElementById(scanButton));
                }}
                onChosen={(n) => {
                  setScanning(false);
                  chooseDefendant(n);
                  setAddressNotAdded(Boolean(n.addressNotAdded));
                  focusWhenPresent(() => document.getElementById(scanButton));
                }}
              />
            ) : (
              <div className={styles.linkRow}>
                <Button id={scanButton} variant="secondary" onPress={() => setScanning(true)}>
                  <ScanLine aria-hidden="true" />
                  Scan licence…
                </Button>
              </div>
            ))}
          {can.names ? (
            <NameSearch
              id={fieldId(formId, 'defendantNameId')}
              label={
                defendant ? 'Choose another defendant' : mustChooseDefendant ? 'Defendant (required)' : 'Defendant'
              }
              fieldError={formState.errors.defendantNameId?.message}
              given={recentDefendant.given}
              onTyped={setNameTyped}
              onChoose={chooseDefendant}
            />
          ) : (
            <p className={styles.muted}>
              Your role cannot search names: record the defendant&rsquo;s details on the citation after it is created.
              Linking a name record needs a role that can search names.
            </p>
          )}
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
                chooseDefendant(n);
              }}
            />
          )}
          {recentDefendant.note}
        </section>

        {can.locations && (
          <section className={styles.card} aria-labelledby={`${formId}-sec-place`}>
            <h2 id={`${formId}-sec-place`} className={styles.cardTitle}>
              Place
            </h2>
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
          </section>
        )}

        {incidentId && !can.incidents && (
          <StatusMessage kind="info">
            Your role cannot read incidents, so this citation is not linked to the incident you came from. Link it from
            the incident, or ask someone who can.
          </StatusMessage>
        )}
        {can.incidents && (
          <section className={styles.card} aria-labelledby={`${formId}-sec-incidents`}>
            <h2 id={`${formId}-sec-incidents`} className={styles.cardTitle}>
              Incidents
            </h2>
            {fromClosedTo && fromIncident.data && (
              <StatusMessage kind="warning" title="Not linked to the incident you came from">
                {incidentLabel({
                  incidentNum: fromIncident.data.details.incidentNum ?? '',
                  recordNumber: fromIncident.data.recordNumber,
                })}{' '}
                is{' '}
                {fromPendingReview
                  ? 'waiting for review, so a citation cannot be linked to it until the review is decided.'
                  : `${fromStatus === 'Voided' ? 'voided' : 'archived'}, so a citation cannot be linked to it.`}
              </StatusMessage>
            )}
            {fromIncident.error && (
              <ProblemMessage
                error={fromIncident.error}
                action="Could not read the incident, so the citation is not linked to it. Link it below, or create the citation without it"
              />
            )}
            {incidents.length === 0 ? (
              <p className={styles.muted}>Not linked to an incident yet.</p>
            ) : (
              <ul className={styles.rows} aria-label="Incidents the citation will be linked to">
                {incidents.map((i) => (
                  <li key={i.id}>
                    <span className={styles.rowTitle}>{incidentLabel(i)}</span>
                    <span className={styles.rowMeta}>Record #{i.recordNumber}</span>
                    <span className={styles.linkRow}>
                      <Button
                        variant="quiet"
                        onPress={() => {
                          setIncidents((all) => all.filter((x) => x.id !== i.id));
                          say(`${incidentLabel(i)} will not be linked.`);
                          focusWhenPresent(() => document.getElementById(`${formId}-incident-search`));
                        }}
                      >
                        <Trash2 aria-hidden="true" />
                        Remove {incidentLabel(i)}
                      </Button>
                    </span>
                  </li>
                ))}
              </ul>
            )}
            <IncidentSearch
              id={`${formId}-incident-search`}
              isOnArrest={onCitation}
              onChoose={(i) => {
                if (onCitation(i.id)) return say(`${incidentLabel(i)} is already linked.`);
                setIncidents((all) => [...all, i]);
                say(`${incidentLabel(i)} will be linked.`);
              }}
            />
          </section>
        )}

        {can.charges && (
          <section className={styles.card} aria-labelledby={`${formId}-sec-charges`}>
            <h2 id={`${formId}-sec-charges`} className={styles.cardTitle}>
              Charges
            </h2>
            {charges.length === 0 ? (
              <p className={styles.muted}>No charges yet.</p>
            ) : (
              <ul className={styles.rows} aria-label="Charges the citation will have">
                {charges.map((c) => (
                  <li key={c.id}>
                    <span className={styles.rowTitle}>{c.offenseName}</span>
                    <span className={styles.rowMeta}>
                      {chargeSummary({ ...c, statuteCitation: c.statuteLabel || c.statuteCitation }) || '—'}
                    </span>
                    <span className={styles.linkRow}>
                      <Button
                        variant="quiet"
                        onPress={() => {
                          setCharges((cs) => cs.filter((x) => x.id !== c.id));
                          say(`${c.offenseName} will not be added.`);
                          focusWhenPresent(() => document.getElementById(`${formId}-charge-search`));
                        }}
                      >
                        <Trash2 aria-hidden="true" />
                        Remove {c.offenseName}
                      </Button>
                    </span>
                  </li>
                ))}
              </ul>
            )}
            <ChargePicker
              key={chargesFor}
              id={`${formId}-charge-search`}
              label="Add a charge"
              effectiveOn={issuedOn}
              citationEligibleOnly
              isChosen={(id) => charges.some((c) => c.id === id)}
              onChoose={(charge) => {
                if (charges.some((c) => c.id === charge.id)) return say(`${charge.offenseName} is already added.`);
                setCharges((cs) => [...cs, charge]);
                say(`${charge.offenseName} will be added.`);
              }}
            />
          </section>
        )}

        <div className={styles.linkRow}>
          <Button type="submit" isDisabled={busy || leaving || uncertain || incidentPending || scanPending}>
            {busy ? 'Creating…' : 'Create the citation'}
            {bindings?.save && <span className="sr-only"> ({showBinding(bindings.save)})</span>}
          </Button>
          <Button
            variant="secondary"
            isDisabled={busy || leaving || uncertain || incidentPending || scanPending}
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
        onProceed={(andNext) => void submit(undefined, andNext)}
      />
      <ConfirmDialog
        isOpen={confirmCancel}
        title="Discard this citation?"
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
        title="Leave without creating the citation?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        Nothing has been created yet. What you entered will be lost.
      </ConfirmDialog>
    </>
  );
}

function ChoiceField({ control }: { control: Control<NewCitationValues> }) {
  const { field, fieldState } = useController({ name: 'issueDateChoice', control });
  return (
    <SelectField
      id={fieldId(formId, 'issueDateChoice')}
      label="This time happened twice. Which one?"
      isRequired
      options={issueDateChoices}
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

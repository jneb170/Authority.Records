// Start a report (Documents/specs/web-incidents.md): the first page of the incident report entered once, in the order
// of the paper form, then handed to the editor, which takes the lock. The Blazor create page takes numbers,
// description and charges; time and place are added here too so the officer does not have to find them again.
import { useEffect, useRef, useState } from 'react';
import { useController, useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { FilePlus2 } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, FormTextField, applyServerErrors, fieldId, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { createIncident, fetchIncidentList, incidentKeys, saveIncident, type Charge } from './api';
import { callGotReport, callQuery, createIncidentFromCall, type Call } from '../calls/api';
import { CallBeside } from '../calls/CallBeside';
import { startReport, type StartReportOutcome } from './createIncident';
import { handOver } from './handover';
import {
  incidentFormSchema,
  incidentLimits,
  localValue,
  nowValues,
  occurredOnIso,
  type IncidentFormValues,
} from './incidentForm';
import { WhenFields, whenLabels, whenServerFields } from './WhenFields';
import { DuplicateWarning } from './DuplicateWarning';
import type { PossibleDuplicate } from './api';
import { LocationPicker } from '../../components/LocationPicker';
import { OffensesSection } from './OffensesSection';
import { UnpickedTextDialog, useUnpickedText } from '../../components/unpickedText';
import { noStagedCharges, occurredOnDate, stageAdd, stageRemove, type StagedCharges } from './offenses';
import styles from './incidents.module.css';

const formId = 'new-incident';

const labels: Record<keyof IncidentFormValues, string> = {
  incidentNum: 'Incident number',
  cfsNum: 'CFS number',
  localNum: 'Local number',
  description: 'Description',
  ...whenLabels,
  locationId: 'Location',
};

/**
 * The validators' property names (`Details.IncidentNum`, `ReportedOn`; the follow-up save's `When.OccurredTo`) → the
 * form's fields.
 */
const serverFields: Record<string, keyof IncidentFormValues> = {
  incidentnum: 'incidentNum',
  cfsnum: 'cfsNum',
  localnum: 'localNum',
  description: 'description',
  ...whenServerFields,
  locationid: 'locationId',
};

/**
 * A new report's values: Reported on starts as now, to the minute, on the agency's clock. One started from a call starts
 * with the call's number and the time dispatch received it, as the server fills them in when they are not sent.
 */
export const startingValues = (zone: string, call: Call | undefined): IncidentFormValues => ({
  incidentNum: '',
  cfsNum: call?.callNumber ?? '',
  localNum: '',
  description: '',
  occurredOn: '',
  occurredOnChoice: undefined,
  occurredTo: '',
  occurredToChoice: undefined,
  ...(call ? reportedOnValues(call.callReceivedUtc, zone) : nowValues(zone)),
  locationId: null,
});

const reportedOnValues = (utc: string, zone: string) => {
  const { local, choice } = localValue(utc, zone);
  return { reportedOn: local, reportedOnChoice: choice };
};

/** `callId`: the call for service it is started from (roadmap 1G.0, D12); the call then shows beside the form. */
export function IncidentCreateScreen({ callId }: { callId?: string | undefined }) {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const mayStart = hasPermission(user, Permissions.incidentWrite);
  const call = useQuery({ ...callQuery(callId ?? ''), enabled: callId !== undefined && mayStart });
  useEffect(() => {
    document.title = 'New incident — Authority Records';
  }, []);

  if (!mayStart) {
    return (
      <>
        <PageHeader title="New incident" />
        <StatusMessage kind="info">
          You can read incident reports but not start one.{' '}
          <Link to="/incidents" search={{}}>
            Back to the incidents
          </Link>
        </StatusMessage>
      </>
    );
  }
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  // A call read again may no longer be the user's to see; the form it already filled in stays.
  if (callId && call.error && !call.data)
    return (
      <>
        <PageHeader eyebrow="Incident" title="New incident" />
        <ProblemMessage error={call.error} action="Could not load the call" />
        <Link className="standaloneLink" to="/incidents/new" search={{}}>
          Start a report without the call
        </Link>
      </>
    );
  if (!settings || (callId && !call.data)) return <p aria-busy="true">Loading…</p>;
  return <StartReportForm settings={settings} call={callId ? call.data : undefined} />;
}

function StartReportForm({ settings, call }: { settings: AgencySettings; call: Call | undefined }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;

  // Once, when the form opens: a re-render must not move Reported on.
  const [initialValues] = useState(() => startingValues(zone, call));
  const form = useForm<IncidentFormValues>({
    resolver: zodResolver(incidentFormSchema(zone, settings, { mode: 'create' })),
    shouldFocusError: false,
    defaultValues: initialValues,
  });
  const { control, handleSubmit, formState, watch, setValue } = form;
  // The location is a form value without a text input: bind it, so choosing one re-renders and marks the form dirty.
  const { field: location } = useController({ name: 'locationId', control });
  const [staged, setStaged] = useState<StagedCharges>(noStagedCharges);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  // After a network error or a 5xx the create may have happened: no second press until the user has seen the drafts.
  const [uncertain, setUncertain] = useState(false);
  const [noId, setNoId] = useState<number>();
  const [busy, setBusy] = useState(false);
  const [leaving, setLeaving] = useState(false);

  const entered = formState.isDirty || staged.add.length > 0;
  const blocker = useUnsavedGuard(entered && !leaving);

  const date = occurredOnDate(watch('occurredOn'));

  const finish = (outcome: StartReportOutcome) => {
    if (call) void callGotReport(queryClient);
    else void queryClient.invalidateQueries({ queryKey: incidentKeys.all });
    if (outcome.kind === 'no-id') {
      // The report exists: no second create, and leaving no longer asks (the message says what was not saved).
      setNoId(outcome.recordNumber);
      setLeaving(true);
      return;
    }
    if (outcome.kind === 'partly-saved') {
      const v = form.getValues();
      handOver(queryClient, outcome.incident.id, {
        values: {
          occurredOn: v.occurredOn,
          occurredOnChoice: v.occurredOnChoice,
          occurredTo: v.occurredTo,
          occurredToChoice: v.occurredToChoice,
          locationId: v.locationId,
        },
        charges: staged.add,
        problem: outcome.problem,
      });
    }
    // The report exists: leave without asking, and land editing (the editor takes the lock).
    setLeaving(true);
  };

  const [destination, setDestination] = useState<string>();
  useEffect(() => {
    if (leaving && destination)
      void navigate({ to: '/incidents/$incidentId', params: { incidentId: destination }, search: { edit: true } });
  }, [leaving, destination, navigate]);

  // Set synchronously, so a second press before the re-render (busy is state, read from this render) cannot POST again.
  // Matches of the possible-duplicate check: Create asks once while any are on screen, as the classic page does.
  const [duplicates, setDuplicates] = useState<PossibleDuplicate[]>([]);
  // A ref: "Create anyway" submits at once, before a re-render would show a state change.
  const duplicatesConfirmed = useRef(false);
  const [askDuplicates, setAskDuplicates] = useState(false);
  const inFlight = useRef(false);
  // A place taken from the call beside the form empties the location box.
  const [placesFromCall, setPlacesFromCall] = useState(0);
  const createRef = useRef<HTMLButtonElement>(null);
  const unpicked = useUnpickedText();
  const submit = handleSubmit(
    async (values) => {
      if (inFlight.current || busy || uncertain || noId !== undefined || leaving || destination) return;
      if (duplicates.length > 0 && !duplicatesConfirmed.current) {
        setAskDuplicates(true);
        return;
      }
      const box = { id: fieldId(formId, 'locationId'), label: location.value ? 'Change the location' : 'Location' };
      if (unpicked.hold([box, { id: fieldId(formId, 'charge'), label: 'Add an offense' }])) return;
      inFlight.current = true;
      let created = false;
      setBusy(true);
      setProblem(undefined);
      setUnplaced([]);
      try {
        // Reported on left as it started is not sent: the server takes the minute it creates the report, by its own
        // clock, so a device clock ahead of the server's is never refused as a time in the future. From a call it takes
        // the time dispatch received it, seconds and all.
        const untouched =
          values.reportedOn === initialValues.reportedOn && values.reportedOnChoice === initialValues.reportedOnChoice;
        const sent = untouched ? { ...values, reportedOn: '', reportedOnChoice: undefined } : values;
        const outcome = await startReport({ ...sent, charges: staged.add }, zone, settings, {
          create: call ? (body) => createIncidentFromCall(call.id, body) : createIncident,
          save: saveIncident,
        });
        if (outcome.kind !== 'no-id') setDestination(outcome.incident.id);
        finish(outcome);
        // The report exists: the guard stays set until the editor opens, so no second press creates another.
        created = true;
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, (name) => serverFields[serverFieldKey(name)]);
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else {
          setProblem(e);
          // A refusal (4xx) means nothing was created; anything else might have created it.
          if (!(e instanceof ApiProblem) || e.status >= 500 || e.code === ProblemCodes.serverError) setUncertain(true);
        }
      } finally {
        if (!created) inFlight.current = false;
        setBusy(false);
      }
    },
    () => setFailedSubmits((n) => n + 1),
  );

  const bindings = useShortcuts({
    save: !busy && !uncertain && noId === undefined && !leaving && !destination ? () => void submit() : undefined,
  });

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/incidents" search={{}}>
              Incidents
            </Link>
          </li>
          <li aria-current="page">New incident</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Incident"
        title="New incident"
        meta={
          <span>
            {call && `From call ${call.callNumber}. `}Starts as a draft. Nothing is part of the record until the report
            is opened.
          </span>
        }
      />

      {noId !== undefined && (
        <StatusMessage kind="warning" title={noId > 0 ? `Created as ID ${noId}` : 'Created'}>
          The report was created, but it could not be read back (your roles may not allow reading it), so its time,
          place and offenses were not saved.{' '}
          {noId > 0 ? (
            <>
              <Link to="/incidents/by-number/$recordNumber" params={{ recordNumber: String(noId) }}>
                Open incident {noId}
              </Link>{' '}
              and add them there.
            </>
          ) : (
            'Find it among your drafts and add them there.'
          )}
        </StatusMessage>
      )}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not create the incident"
          onDismiss={uncertain ? undefined : () => setProblem(undefined)}
        />
      )}
      {uncertain && <RecentDrafts onCheckedThem={() => setUncertain(false)} settings={settings} userId={user.userId} />}

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={call ? styles.besideCall : undefined}>
        {call && (
          <CallBeside
            call={call}
            settings={settings}
            canSearchPlaces={hasPermission(user, Permissions.locationRead)}
            chosenPlace={location.value}
            onUsePlace={(id) => {
              location.onChange(id);
              setPlacesFromCall((n) => n + 1);
            }}
          />
        )}
        <Form id={formId} label="New incident" onSubmit={(e) => void submit(e)} className={styles.column}>
          <section className={styles.card} aria-labelledby="new-sec-numbers">
            <h2 id="new-sec-numbers" className={styles.cardTitle}>
              Report numbers
            </h2>
            <div className={styles.grid3}>
              <FormTextField
                formId={formId}
                control={control}
                name="incidentNum"
                label={labels.incidentNum}
                placeholder="Next number if blank"
                mono
                maxLength={incidentLimits.incidentNum}
              />
              <FormTextField
                formId={formId}
                control={control}
                name="cfsNum"
                label={labels.cfsNum}
                mono
                maxLength={incidentLimits.number}
              />
              <FormTextField
                formId={formId}
                control={control}
                name="localNum"
                label={labels.localNum}
                mono
                maxLength={incidentLimits.number}
              />
            </div>
          </section>

          <section className={styles.card} aria-labelledby="new-sec-when">
            <h2 id="new-sec-when" className={styles.cardTitle}>
              When and where
            </h2>
            <div className={styles.grid2}>
              <div className={styles.times}>
                <WhenFields
                  formId={formId}
                  control={control}
                  values={watch()}
                  errors={formState.errors}
                  setValue={setValue}
                  zone={zone}
                  ambiguousLocalTime={settings.ambiguousLocalTime}
                />
              </div>
              <LocationPicker
                id={fieldId(formId, 'locationId')}
                given={placesFromCall}
                value={location.value}
                onChange={location.onChange}
                canRead={hasPermission(user, Permissions.locationRead)}
                canCreate={
                  hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)
                }
                canReadPicklists={hasPermission(user, Permissions.picklistRead)}
                agencyState={settings.state}
                error={formState.errors.locationId?.message}
                takesRecent
              />
            </div>
          </section>

          <DuplicateWarning
            request={{
              cfsNumber: watch('cfsNum'),
              locationId: location.value,
              occurredOn: occurredOnIso(watch(), zone, settings),
            }}
            zone={zone}
            clock={settings.timeDisplayFormat}
            onMatches={(m) => {
              setDuplicates(m);
              duplicatesConfirmed.current = false;
              setAskDuplicates(false);
            }}
          />

          <section className={styles.card} aria-labelledby="new-sec-what">
            <h2 id="new-sec-what" className={styles.cardTitle}>
              What happened
            </h2>
            <FormTextField
              formId={formId}
              control={control}
              name="description"
              label={labels.description}
              multiline
              rows={3}
              maxLength={incidentLimits.createDescription}
            />
            <h3 className={styles.subTitle}>Offenses</h3>
            <OffensesSection
              linked={[]}
              staged={staged}
              onAdd={(c: Charge) => setStaged((s) => stageAdd(s, c, []))}
              onRemove={(id) => setStaged((s) => stageRemove(s, id))}
              onUndoRemove={() => undefined}
              isEditing
              canSearch={hasPermission(user, Permissions.chargeRead)}
              occurredOnDate={date}
              pickerId={fieldId(formId, 'charge')}
            />
          </section>

          {askDuplicates && (
            <StatusMessage
              kind="warning"
              title="Create this report anyway?"
              actions={
                <Button
                  onPress={() => {
                    duplicatesConfirmed.current = true;
                    // This button leaves with the warning: hand the focus to Create first, so a refusal does not drop it
                    // at the top of the page.
                    createRef.current?.focus();
                    setAskDuplicates(false);
                    void submit();
                  }}
                >
                  Create anyway: it is a different call, or I have checked
                </Button>
              }
            >
              The reports above may be of the same call. Open them to check before creating another.
            </StatusMessage>
          )}
          <div className={styles.formActions}>
            <Button
              ref={createRef}
              type="submit"
              variant="primary"
              isDisabled={busy || uncertain || noId !== undefined || leaving || Boolean(destination)}
            >
              <FilePlus2 aria-hidden="true" />
              {busy ? 'Creating…' : 'Create report'}
              {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
            </Button>
            <Link to="/incidents" search={{}} className={styles.secondaryLink}>
              Cancel
            </Link>
          </div>
        </Form>
      </div>

      <UnpickedTextDialog unpicked={unpicked} confirmLabel="Create without it" onProceed={() => void submit()} />

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without creating the report?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you typed here is not saved anywhere.
      </ConfirmDialog>
    </>
  );
}

/**
 * After a create that may or may not have happened (a network error, a 5xx), the user's newest drafts, so a report
 * that was created is opened rather than created twice.
 */
function RecentDrafts({
  settings,
  userId,
  onCheckedThem,
}: {
  settings: AgencySettings;
  userId: string;
  onCheckedThem: () => void;
}) {
  // Read afresh every time, under a key of its own, and shown only once that read has landed: a list cached earlier
  // (the list filtered to drafts, an earlier uncertain attempt) would not show a draft created since.
  const {
    data: fresh,
    error,
    isFetching,
  } = useQuery({
    queryKey: ['incidents', 'recent-drafts', userId] as const,
    queryFn: ({ signal }) =>
      fetchIncidentList({ status: 'Draft', sort: 'created', desc: true, page: 1, size: 25 }, signal),
    staleTime: 0,
    gcTime: 0,
    refetchOnMount: 'always',
  });
  const data = isFetching ? undefined : fresh;
  const mine = (data?.page.items ?? []).filter((i) => i.createdBy === userId).slice(0, 5);
  return (
    <StatusMessage
      kind="warning"
      title="The report may have been created"
      actions={<Button onPress={onCheckedThem}>None of these is it: create again</Button>}
    >
      <p>Check your newest drafts before creating it again.</p>
      {error ? (
        <ProblemMessage error={error} action="Could not read your drafts" />
      ) : !data ? (
        <p aria-busy="true">Loading your drafts…</p>
      ) : mine.length === 0 ? (
        <p>You have no drafts.</p>
      ) : (
        <ul className={styles.matchList}>
          {mine.map((i) => (
            <li key={i.id}>
              <Link to="/incidents/$incidentId" params={{ incidentId: i.id }} search={{}}>
                {i.details.incidentNum || `ID ${i.recordNumber}`}
              </Link>
              <span className={styles.muted}>
                Created {formatInstant(utcInstant(i.createdAtUtc), settings.timeZoneId, settings.timeDisplayFormat)}
              </span>
            </li>
          ))}
        </ul>
      )}
    </StatusMessage>
  );
}

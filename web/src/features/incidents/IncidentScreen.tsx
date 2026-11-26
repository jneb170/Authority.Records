// One incident, read and edited under its lock: the reference screen for forms, locks and server errors
// (Documents/specs/frontend-shell.md). Covers the report's own fields; offenses, people, narratives, NIBRS and the
// lifecycle actions stay on the classic page until incidents move here as a module.
import { useEffect, useMemo, useState } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useBlocker } from '@tanstack/react-router';
import { ExternalLink, MapPin } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, FormTextField, applyServerErrors, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField } from '../../components/fields';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { formatInstant, resolveLocal, utcInstant } from '../../time/zonedTime';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import { incidentKeys, incidentLockRoutes, incidentQuery, locationQuery, saveIncident, type Incident } from './api';
import {
  incidentFormSchema,
  occurredOnValues,
  toUpdateRequest,
  type IncidentFormValues,
  occurredOnChoices,
} from './incidentForm';
import styles from './incidents.module.css';

const formId = 'incident';
const editable = new Set(['Draft', 'Open']);

const labels: Record<keyof IncidentFormValues, string> = {
  incidentNum: 'Incident number',
  cfsNum: 'CFS number',
  localNum: 'Local number',
  description: 'Description',
  occurredOn: 'Occurred on',
  occurredOnChoice: 'Which occurrence',
};

/** The validator's property names (`Details.IncidentNum`, `OccurredOnTimeZoneId`) → the form's fields. */
const serverFields: Record<string, keyof IncidentFormValues> = {
  incidentnum: 'incidentNum',
  cfsnum: 'cfsNum',
  localnum: 'localNum',
  description: 'description',
  occurredon: 'occurredOn',
  occurredontimezoneid: 'occurredOn',
};

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function IncidentScreen({ id }: { id: string }) {
  const { data: incident, error } = useQuery({
    ...incidentQuery(id),
    refetchOnWindowFocus: true,
    enabled: uuid.test(id),
  });
  // The agency's settings decide the zone, the clock and the lock timeout: no screen guesses them (CLAUDE.md,
  // "Configurable, with defaults"), so the editor waits for them and says so when they cannot be read.
  const { data: settings, error: settingsError } = useAgencySettings();
  if (!uuid.test(id)) return <NotFoundScreen />;
  if (error) return <ProblemMessage error={error} action="Could not load the incident" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (!incident || !settings) return <p aria-busy="true">Loading the incident…</p>;
  return <IncidentEditor incident={incident} settings={settings} />;
}

function IncidentEditor({ incident, settings }: { incident: Incident; settings: AgencySettings }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const zone = incident.occurredOnTimeZoneId ?? settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const lock = useRecordLock(
    `incident:${incident.id}`,
    settings.lockTimeoutSeconds,
    incidentLockRoutes(incident.id),
    // Returned, so that after a lock take-over editing starts from the newest read.
    () => queryClient.invalidateQueries({ queryKey: incidentKeys.all }),
  );

  const editing = lock.mode === 'editing';
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  const [failedSubmits, setFailedSubmits] = useState(0);

  const defaults = useMemo(() => valuesOf(incident, zone), [incident, zone]);
  const form = useForm<IncidentFormValues>({
    resolver: zodResolver(incidentFormSchema(zone, settings)),
    // Focus goes to the error summary, which links to each field (ErrorSummary), not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch } = form;

  // A fresh read of the record (after a save, on focus) replaces the values unless the user has unsaved edits.
  useEffect(() => {
    if (!formState.isDirty) reset(defaults);
  }, [defaults, formState.isDirty, reset]);

  // Renew the lock on input, as the Blazor page does on activity.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const canEdit =
    hasPermission(user, Permissions.incidentWrite) && editable.has(incident.status) && !incident.isDeleted;
  // The record carries the holder's id only; a refused Modify (409) names them. The banner takes that name, and the
  // take-over it offers, only while the refusal names the holder the record shows (`userId`).
  const holder = incident.isLocked
    ? { isYou: incident.lockedByUserId === user.userId, userId: incident.lockedByUserId }
    : undefined;

  const submit = handleSubmit(
    async (values) => {
      setSaveError(undefined);
      setUnplaced([]);
      setSaved(false);
      try {
        const updated = await saveIncident(incident.id, toUpdateRequest(values, incident, zone, settings, defaults));
        if (updated) queryClient.setQueryData(incidentKeys.detail(incident.id), updated);
        await queryClient.invalidateQueries({ queryKey: incidentKeys.all });
        reset(updated ? valuesOf(updated, zone) : values);
        setSaved(true);
        // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
        await lock.stopEditing().catch(() => undefined);
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, (name) => serverFields[serverFieldKey(name)]);
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
          // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
          setSaveError(e);
        }
      }
    },
    () => setFailedSubmits((n) => n + 1),
  );

  const bindings = useShortcuts({
    // Also on a record someone else holds: the refusal names them and says whether this user may take over.
    modify: canEdit && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !formState.isSubmitting ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const [confirmRelease, setConfirmRelease] = useState(false);
  const release = async () => {
    if (formState.isDirty) setConfirmRelease(true);
    else await lock.stopEditing();
  };

  // Leaving with unsaved edits asks first, for links inside the app and for closing the tab, also after the lock
  // lapsed or was lost (the values are still on screen, waiting for Modify again).
  const unsaved = formState.isDirty && (editing || lock.mode === 'lapsed' || lock.mode === 'lost');
  const blocker = useBlocker({
    shouldBlockFn: () => unsaved,
    enableBeforeUnload: () => unsaved,
    withResolver: true,
  });

  const ambiguous =
    watch('occurredOnChoice') !== undefined || needsChoice(watch('occurredOn'), zone, settings.ambiguousLocalTime);
  const title = incident.details.incidentNum || `Incident ${incident.recordNumber}`;
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/incidents" search={{}}>
              Incidents
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow={`Incident · ID ${incident.recordNumber}`}
        title={<span className={styles.incidentNum}>{title}</span>}
        meta={
          <>
            <StatusBadge status={incident.status} />
            <span>Created {formatInstant(utcInstant(incident.createdAtUtc), zone, clock)}</span>
          </>
        }
        actions={
          <a className={styles.secondaryLink} href={`/incidents/${incident.recordNumber}`}>
            <ExternalLink aria-hidden="true" />
            Open in the classic view
          </a>
        }
      />

      {saved && !editing && (
        <StatusMessage kind="success" dismissible>
          Saved.
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not save the incident"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      {!canEdit && !incident.isLocked && (
        <StatusMessage kind="info">
          {hasPermission(user, Permissions.incidentWrite)
            ? `A report in ${incident.status} status cannot be edited.`
            : 'You can read this report but not edit it.'}
        </StatusMessage>
      )}

      <LockBanner
        form={formId}
        lock={lock}
        holder={holder}
        canEdit={canEdit}
        isSaving={formState.isSubmitting}
        onRelease={() => void release()}
        shortcuts={{
          modify: showBinding(bindings?.modify),
          save: showBinding(bindings?.save),
          release: showBinding(bindings?.release),
        }}
      />

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={styles.layout}>
        <Form id={formId} label="Incident details" onSubmit={(e) => void submit(e)} className={styles.column}>
          <section className={styles.card} aria-labelledby="sec-numbers">
            <h2 id="sec-numbers" className={styles.cardTitle}>
              Report numbers
            </h2>
            <div className={styles.grid3}>
              <FormTextField
                formId={formId}
                control={control}
                name="incidentNum"
                label={labels.incidentNum}
                isRequired
                mono
                isReadOnly={!editing}
                maxLength={30}
              />
              <FormTextField
                formId={formId}
                control={control}
                name="cfsNum"
                label={labels.cfsNum}
                mono
                isReadOnly={!editing}
                maxLength={30}
              />
              <FormTextField
                formId={formId}
                control={control}
                name="localNum"
                label={labels.localNum}
                mono
                isReadOnly={!editing}
                maxLength={30}
              />
            </div>
          </section>

          <section className={styles.card} aria-labelledby="sec-when">
            <h2 id="sec-when" className={styles.cardTitle}>
              When and where
            </h2>
            <div className={styles.grid2}>
              <div>
                <FormTextField
                  formId={formId}
                  control={control}
                  name="occurredOn"
                  label={labels.occurredOn}
                  type="datetime-local"
                  isReadOnly={!editing}
                  description={`In ${zone}`}
                />
                {editing && ambiguous && (
                  <SelectField
                    id={`${formId}-occurredOnChoice`}
                    label="That time happens twice (the clocks went back). Which one?"
                    options={occurredOnChoices}
                    selectedKey={watch('occurredOnChoice') ?? ''}
                    onSelectionChange={(k) =>
                      form.setValue('occurredOnChoice', (k || undefined) as IncidentFormValues['occurredOnChoice'], {
                        shouldDirty: true,
                      })
                    }
                    error={formState.errors.occurredOnChoice?.message}
                  />
                )}
              </div>
              <Location id={incident.locationId} />
            </div>
          </section>

          <section className={styles.card} aria-labelledby="sec-desc">
            <h2 id="sec-desc" className={styles.cardTitle}>
              Description
            </h2>
            <FormTextField
              formId={formId}
              control={control}
              name="description"
              label={labels.description}
              multiline
              rows={4}
              isReadOnly={!editing}
              maxLength={500}
            />
          </section>
        </Form>

        <aside className={styles.card} aria-labelledby="facts-title">
          <h2 id="facts-title" className={styles.cardTitle}>
            Record
          </h2>
          <dl className={styles.facts}>
            <dt>Status</dt>
            <dd>{incident.status}</dd>
            <dt>Arrests</dt>
            <dd>{incident.arrestCount}</dd>
            <dt>Citations</dt>
            <dd>{incident.citationCount}</dd>
            <dt>Updated</dt>
            <dd>{formatInstant(utcInstant(incident.updatedAtUtc), zone, clock)}</dd>
          </dl>
        </aside>
      </div>

      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel={editing ? 'Discard and release' : 'Discard and show the newest version'}
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
          void lock.stopEditing();
        }}
      >
        {editing
          ? 'Releasing the lock without saving loses the changes you made.'
          : 'These changes were not saved. Copy anything you need first: the form then shows the newest saved version.'}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        You have unsaved changes to this incident. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

function Location({ id }: { id: string | null | undefined }) {
  const { data } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) });
  return (
    <div>
      <p className={styles.fakeLabel}>Location</p>
      <div className={styles.locationValue}>
        <MapPin aria-hidden="true" />
        <div>
          {id ? (
            <>
              <p className={styles.locationLine}>
                {data ? data.streetLine || data.streetAddress || data.address : 'Loading…'}
              </p>
              {data && <p className={styles.locationSub}>{[data.city, data.zip].filter(Boolean).join(' ')}</p>}
            </>
          ) : (
            <p className={styles.locationSub}>No location. Choose one in the classic view.</p>
          )}
        </div>
      </div>
    </div>
  );
}

function valuesOf(incident: Incident, zone: string): IncidentFormValues {
  return {
    ...occurredOnValues(incident, zone),
    incidentNum: incident.details.incidentNum ?? '',
    cfsNum: incident.details.cfsNum ?? '',
    localNum: incident.details.localNum ?? '',
    description: incident.details.description ?? '',
  };
}

function needsChoice(local: string, zone: string, mode: string | undefined) {
  return mode === 'Ask' && occurredOnIsAmbiguous(local, zone);
}

function occurredOnIsAmbiguous(local: string, zone: string) {
  return resolveLocal(local, zone)?.kind === 'ambiguous';
}

// One vehicle: its details read and edited under its lock (as the names, locations and property screens do), its plates
// and the people linked to it (changed under the same lock), the agency's status entries (no lock, D6), the vehicles in
// the index that may be the same one (cross-references, D11), and the reports of the user's agency it is on. Delete is
// offered while editing, to users who hold vehicle.delete; the list then offers to restore it. Who entered the vehicle
// is shown to the entering agency only, and nobody is shown who last changed it (D20). A VIN change meets the VIN
// warnings (D2) and the duplicate check (D10) as a create does.
import { useEffect, useMemo, useRef, useState, type BaseSyntheticEvent } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Plus, Trash2 } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { ApiProblem, isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors, serverFieldKey } from '../../components/form';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { indexAttachmentOwner } from '../../components/indexAttachments';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { reportLabel, withheldReportsText } from '../../components/reportWords';
import { SectionNav } from '../../components/SectionNav';
import { sourceOf } from '../../components/sourceState';
import { StatusMessage } from '../../components/StatusMessage';
import { withErrors } from '../../layout/screenSections';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { FieldContactsOnVehicle } from '../field-contacts/ContactsOnIndex';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  crossReferencesQuery,
  deleteVehicle,
  saveVehicle,
  vehicleKeys,
  vehicleLockRoutes,
  vehicleQuery,
  vehicleReportsQuery,
  vehicleStatusQuery,
  type Vehicle,
  type VehicleMatchCandidate,
} from './api';
import { calendarDate, noticesText, todayIn, vehicleTitle } from './display';
import './notice';
import { VehicleFields } from './VehicleFields';
import {
  DuplicateReviewPanel,
  MatchCard,
  vehicleDuplicateProblem,
  vinWarningProblem,
  type VehicleDuplicateProblem,
} from './VehicleMatches';
import { OwnersSection, PlatesSection, StatusSection } from './VehicleSections';
import {
  matchRequest,
  toDetailsRequest,
  valuesOf,
  savedVehicleFormSchema,
  vehicleLabels,
  vehicleServerFields,
  vinReasonIssue,
  type DuplicateReview,
  type VehicleFormValues,
} from './vehicleForm';
import { formId, vehicleScreenSections } from './screenSections';
import { vehicleSummary } from './vehicleSummary';
import { normalizeVin } from './vin';
import styles from './vehicles.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd } from '../../components/Value';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function VehicleScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const { data: vehicle, error } = useQuery({ ...vehicleQuery(id), refetchOnWindowFocus: true, enabled: valid });
  // The lock timeout, zone and clock are the agency's: the screen waits for them rather than guess.
  const { data: settings, error: settingsError } = useAgencySettings();
  // Once the vehicle is on screen, a failed re-read (on focus, after a lock step) must not unmount the editor and lose
  // unsaved edits: it is shown above the form instead.
  if (vehicle && settings)
    return <VehicleEditor key={vehicle.id} vehicle={vehicle} settings={settings} refreshError={error} />;
  // Another agency's vehicle with no identifier, a deleted one, or none at all is a 404 (D1).
  if (!valid || isProblem(error, ProblemCodes.notFound)) return <VehicleNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the vehicle" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the vehicle…</p>;
}

function VehicleNotFound() {
  useEffect(() => {
    document.title = 'Vehicle not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Master Vehicle Index"
        title="Vehicle not found"
        meta="There is no vehicle at this address that you can open. It may have been deleted."
      />
      <OtherAgencyHint />
      <Link to="/vehicles" search={{}}>
        Back to the vehicle index
      </Link>
    </>
  );
}

function VehicleEditor({
  vehicle,
  settings,
  refreshError,
}: {
  vehicle: Vehicle;
  settings: AgencySettings;
  refreshError: unknown;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const today = todayIn(zone);
  // Set once the vehicle is deleted: the lock ending then must not read the deleted record again (a 404).
  const deleted = useRef(false);
  // The read again is returned, so that after a lock take-over editing starts from the newest read.
  const lock = useRecordLock(`vehicle:${vehicle.id}`, settings.lockTimeoutSeconds, vehicleLockRoutes(vehicle.id), () =>
    deleted.current ? undefined : queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) }),
  );
  const editing = lock.mode === 'editing';

  const defaults = useMemo(() => valuesOf(vehicle), [vehicle]);
  const form = useForm<VehicleFormValues>({
    resolver: zodResolver(savedVehicleFormSchema(defaults.modelYear)),
    // Focus goes to the error summary, which links to each field, not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch, setError } = form;

  // A fresh read (after a save, on focus, after Modify, after a plate is recorded) replaces every value the user has
  // not edited and keeps the edits (components/formRefresh.ts; toDetailsRequest does the same for the save itself).
  // While a save is out, reads are held so they cannot reset the form mid-save.
  const [saving, setSaving] = useState(false);
  const savingNow = useRef(false);
  useRefreshFromRead(form, defaults, { paused: saving });
  // The version the edits on screen began from (#278), sent with the save: refused with `concurrency` if someone saved
  // the vehicle meanwhile, rather than undoing their work. A plate or person link does not move it.
  const baseVersion = useEditBaseVersion(vehicle.version, formState.isDirty);

  // Renew the lock on input, as the other record screens do.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState<{ changed: number; crossReferences: VehicleMatchCandidate[] | undefined }>();
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [confirmRelease, setConfirmRelease] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleteError, setDeleteError] = useState<unknown>();
  const [duplicate, setDuplicate] = useState<VehicleDuplicateProblem>();
  // The values the duplicate review was for: once the user changes them, the review no longer applies and goes, as on
  // the new-vehicle form (the server checks again on the next save).
  const [reviewedFor, setReviewedFor] = useState<string>();
  const [serverWarnings, setServerWarnings] = useState<{ vin: string | undefined; codes: string[] }>();
  // Someone saved a newer version after this edit began (409 `concurrency`, #278), as the names screen shows it: editing
  // ends (saving again would be refused the same way), the changes stay on screen read only to copy, no Modify is
  // offered, and "Show the newest version" starts again from the newest read.
  const [stale, setStale] = useState(false);
  const staleRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (stale) staleRef.current?.focus();
  }, [stale]);
  const [confirmNewest, setConfirmNewest] = useState(false);
  const [newestError, setNewestError] = useState<unknown>();
  // "The newest version is shown": takes the focus, since the button pressed has gone with the message.
  const [newestShown, setNewestShown] = useState(false);
  const newestRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (newestShown) newestRef.current?.focus();
  }, [newestShown]);

  // From the new-vehicle form or a restore: shown once, then the history entry's state is cleared so Back or a reload
  // does not say it again. It takes focus once shown, so a screen reader reads it.
  const noticeInState = useRouterState({ select: (s) => s.location.state.vehicleNotice });
  const [notice, setNotice] = useState(noticeInState);
  const noticeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (noticeInState !== undefined)
      void navigate({ to: '/vehicles/$vehicleId', params: { vehicleId: vehicle.id }, state: {}, replace: true }).then(
        () => noticeRef.current?.focus(),
      );
  }, [noticeInState, navigate, vehicle.id]);

  // A new editing session starts clean: no "Saved." from the last one.
  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    if (editing) setSaved(undefined);
    else setDuplicate(undefined);
  }

  const canEdit = hasPermission(user, Permissions.vehicleWrite);
  const canDelete = hasPermission(user, Permissions.vehicleDelete);
  // Who holds the lock, by name, where the user may read display names (records.read).
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const heldByOther = vehicle.isLocked && vehicle.lockedByUserId !== user.userId;
  const holderIds = canReadNames && heldByOther && vehicle.lockedByUserId ? [vehicle.lockedByUserId] : [];
  const { data: holderNames } = useQuery({
    queryKey: ['users', 'display-names', holderIds],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids: holderIds } } })),
    staleTime: 5 * 60_000,
    enabled: holderIds.length > 0,
  });
  const holderName = vehicle.lockedByUserId ? holderNames?.[vehicle.lockedByUserId] : undefined;
  const holder = vehicle.isLocked
    ? { isYou: vehicle.lockedByUserId === user.userId, name: holderName, userId: vehicle.lockedByUserId }
    : undefined;

  const save = async (values: VehicleFormValues, review?: DuplicateReview) => {
    setSaveError(undefined);
    setUnplaced([]);
    setSaved(undefined);
    const latest = queryClient.getQueryData<Vehicle>(vehicleKeys.detail(vehicle.id)) ?? vehicle;
    const details = toDetailsRequest(values, latest, (f) => Boolean(formState.dirtyFields[f]));
    // The reason is asked for only while the VIN sent is a new one that raises warnings (Vehicle.NewVinWarnings).
    const reasonIssue = vinReasonIssue(
      { ...values, vinState: details.vinState as VehicleFormValues['vinState'], vin: details.vin ?? '' },
      latest.vin,
    );
    if (reasonIssue) {
      setError('vinOverrideReason', { type: 'required', message: reasonIssue }, { shouldFocus: false });
      setFailedSubmits((n) => n + 1);
      return;
    }
    try {
      const result = await saveVehicle(vehicle.id, {
        details,
        expectedVersion: baseVersion.current,
        vinOverrideReason: values.vinOverrideReason.trim() || null,
        reviewedMatchVehicleIds: review?.reviewedMatchVehicleIds ?? null,
        notDuplicateReason: review?.notDuplicateReason ?? null,
      });
      setDuplicate(undefined);
      setServerWarnings(undefined);
      await queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
      await queryClient.invalidateQueries({ queryKey: ['vehicles', 'list'] });
      const fresh = queryClient.getQueryData<Vehicle>(vehicleKeys.detail(vehicle.id));
      reset(fresh ? valuesOf(fresh) : { ...values, vinOverrideReason: '' });
      setSaved({ changed: result?.changedFields.length ?? 0, crossReferences: result?.crossReferences });
      // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
      await lock.stopEditing().catch(() => undefined);
    } catch (e) {
      const dup = vehicleDuplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        setReviewedFor(JSON.stringify(matchRequest(values, vehicle.id) ?? null));
        return;
      }
      const warnings = vinWarningProblem(e);
      if (warnings) {
        setServerWarnings({ vin: normalizeVin(details.vin), codes: warnings });
        setError('vinOverrideReason', { type: 'server', message: 'Say why the VIN is right, or correct it.' });
        setFailedSubmits((n) => n + 1);
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => vehicleServerFields[serverFieldKey(n)]);
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else if (isProblem(e, ProblemCodes.concurrency)) {
        // With nothing changed there is nothing to keep: the refusal says why, and the newer read shows.
        if (formState.isDirty) setStale(true);
        else setSaveError(e);
        await lock.stopEditing().catch(() => undefined);
        void queryClient.invalidateQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
      } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
        // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
        setSaveError(e);
      }
    }
  };

  const submit = async (e?: BaseSyntheticEvent, review?: DuplicateReview) => {
    e?.preventDefault();
    if (savingNow.current) return;
    savingNow.current = true;
    setSaving(true);
    try {
      await handleSubmit(
        (values) => save(values, review),
        () => setFailedSubmits((n) => n + 1),
      )(e);
    } finally {
      savingNow.current = false;
      setSaving(false);
    }
  };

  /**
   * Leaves the changes refused as stale for the vehicle as it is now, once the discard is confirmed. The vehicle is read
   * again (fetchQuery throws when the read fails), never taken from the cache, which may still hold the version the
   * save was refused over; if the read fails, the changes and the message stay, and the failure is said.
   */
  const showNewest = async () => {
    setConfirmNewest(false);
    setNewestError(undefined);
    try {
      const fresh = await queryClient.fetchQuery({ ...vehicleQuery(vehicle.id), staleTime: 0 });
      reset(valuesOf(fresh));
      setStale(false);
      setNewestShown(true);
    } catch (e) {
      setNewestError(e);
    }
  };

  const release = async () => {
    if (savingNow.current) return;
    if (formState.isDirty) setConfirmRelease(true);
    else await lock.stopEditing().catch(() => undefined);
  };

  const remove = async () => {
    setConfirmDelete(false);
    setDeleteError(undefined);
    try {
      await deleteVehicle(vehicle.id);
      // The delete released the lock on the server: end it here without a release call or a read of the deleted
      // record, leave, then drop the record from the cache.
      deleted.current = true;
      lock.markReleased();
      reset(defaults);
      await navigate({
        to: '/vehicles',
        search: {},
        state: { vehicleDeleted: { id: vehicle.id, recordNumber: vehicle.recordNumber } },
      });
      queryClient.removeQueries({ queryKey: vehicleKeys.detail(vehicle.id) });
      await queryClient.invalidateQueries({ queryKey: ['vehicles', 'list'] });
    } catch (e) {
      setDeleteError(e);
    }
  };

  const bindings = useShortcuts({
    new: canEdit && !editing ? () => void navigate({ to: '/vehicles/new' }) : undefined,
    // Also on a vehicle someone else holds: the refusal names them and says whether this user may take over.
    modify: canEdit && !editing && !lock.takenOver && !stale ? () => void lock.startEditing() : undefined,
    save: editing && !saving ? () => void submit() : undefined,
    release: editing && !saving ? () => void release() : undefined,
  });

  // Unsaved edits stay on screen and leaving asks first, whatever happened to the lock. Not once it is deleted.
  const unsaved = formState.isDirty;
  const blocker = useUnsavedGuard(unsaved, {
    shouldBlock: () => unsaved && !deleted.current,
    beforeUnload: () => unsaved && !deleted.current,
  });

  const title = vehicleTitle(vehicle);
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);
  const when = (utc: string) => formatInstant(utcInstant(utc), zone, clock);
  // The Status part's own read, by the same key: asked for once.
  const status = useQuery(vehicleStatusQuery(vehicle.id));
  // The reports part's own read, in the same way. Its card needs no more than the vehicle's own permission.
  const reports = useQuery(vehicleReportsQuery(vehicle.id));
  const notices = noticesText(vehicle.statusNotices ?? []);
  const vinNow = normalizeVin(watch('vin'));
  const checked = JSON.stringify(matchRequest(watch(), vehicle.id) ?? null);
  if (duplicate && reviewedFor !== undefined && reviewedFor !== checked) {
    setDuplicate(undefined);
    setReviewedFor(undefined);
  }

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/vehicles" search={{}}>
              Vehicles
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Vehicle"
        pin={{ recordType: 'Vehicle', recordId: vehicle.id }}
        title={`No. ${vehicle.recordNumber}`}
        summary={vehicleSummary(vehicle, {
          status: sourceOf(status),
          reports: sourceOf(reports),
          canReadProperty: hasPermission(user, Permissions.propertyRead),
          switchedOffModules: user.switchedOffModules?.map((m) => m.key),
          when,
        })}
        meta={
          <span className={styles.headerMeta}>
            <span className={styles.badge}>{vehicle.isIdentified ? 'Shared index' : 'Your agency only'}</span>
            {vehicle.isLocked && <LockBadge isYou={vehicle.lockedByUserId === user.userId} holder={holderName} />}
          </span>
        }
        actions={
          canEdit && !editing ? (
            <Link className={styles.secondaryLink} to="/vehicles/new">
              <Plus aria-hidden="true" />
              New vehicle
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Link>
          ) : undefined
        }
        // Above the cells, at full size: another agency's stolen notice and a lock are read before what the vehicle is.
        notices={
          <>
            {refreshError !== null && refreshError !== undefined && (
              <ProblemMessage
                error={refreshError}
                action={
                  isProblem(refreshError, ProblemCodes.notFound)
                    ? 'This vehicle is no longer in your index (deleted, or out of your reach). What is on screen is the last copy read'
                    : 'Could not refresh the vehicle. What is on screen is the last copy read'
                }
              />
            )}
            {notices && (
              <StatusMessage kind="warning" title="Status reported by another agency">
                {notices}. Contact {(vehicle.statusNotices ?? []).length === 1 ? 'that agency' : 'those agencies'}{' '}
                before you act on it; the authoritative stolen check is the NCIC and state files.
              </StatusMessage>
            )}
            <div ref={noticeRef} tabIndex={-1}>
              {notice?.kind === 'created' && !saved && (
                <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
                  Vehicle No. {vehicle.recordNumber} added.
                  {notice.crossReferences.length > 0 &&
                    ` ${notice.crossReferences.length} ${notice.crossReferences.length === 1 ? 'vehicle' : 'vehicles'} in the index may be the same vehicle: see the cross-references.`}
                </StatusMessage>
              )}
              {notice?.kind === 'restored' && (
                <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
                  Restored. While it was deleted the same vehicle may have been entered again: check the
                  cross-references.
                </StatusMessage>
              )}
            </div>
            {saved && !editing && (
              <StatusMessage kind="success" dismissible>
                Saved.
                {saved.crossReferences && saved.crossReferences.length > 0
                  ? ` ${saved.crossReferences.length} ${saved.crossReferences.length === 1 ? 'vehicle' : 'vehicles'} in the index may be the same vehicle: see the cross-references.`
                  : ''}
              </StatusMessage>
            )}
            {saveError !== undefined && (
              <ProblemMessage
                error={saveError}
                action="Could not save the vehicle"
                onDismiss={() => setSaveError(undefined)}
              />
            )}
            {deleteError !== undefined && (
              <ProblemMessage
                error={deleteError}
                action="Could not delete the vehicle"
                onDismiss={() => setDeleteError(undefined)}
              />
            )}
            {!canEdit && <StatusMessage kind="info">You can read this vehicle but not change it.</StatusMessage>}

            <div ref={staleRef} tabIndex={-1}>
              {stale && (
                <StatusMessage
                  kind="warning"
                  title="Someone saved this vehicle meanwhile"
                  actions={<Button onPress={() => setConfirmNewest(true)}>Show the newest version</Button>}
                >
                  Your changes were not saved. They stay on screen, read only, so you can copy what you need; Show the
                  newest version discards them.
                </StatusMessage>
              )}
            </div>
            {newestError !== undefined && (
              <ProblemMessage
                error={newestError}
                action="Could not read the newest version. Your changes are still on screen"
                onDismiss={() => setNewestError(undefined)}
              />
            )}
            <div ref={newestRef} tabIndex={-1}>
              {newestShown && !stale && (
                <StatusMessage kind="info" dismissible onDismiss={() => setNewestShown(false)}>
                  The newest version of this vehicle is shown.
                </StatusMessage>
              )}
            </div>
            {/* Modify again failed (someone else took the lock): the lock banner says why; the changes stay until discarded. */}
            {unsaved && !stale && !editing && lock.mode !== 'lapsed' && lock.mode !== 'lost' && (
              <StatusMessage
                kind="warning"
                title="Your changes are not saved"
                actions={<Button onPress={() => reset(defaults)}>Discard changes</Button>}
              >
                They stay on screen, read only, until you take the lock again and save them, or discard them.
              </StatusMessage>
            )}

            <LockBanner
              form={formId}
              lock={lock}
              holder={holder}
              canEdit={canEdit && !stale}
              isSaving={saving || formState.isSubmitting}
              onRelease={() => void release()}
              shortcuts={{
                modify: showBinding(bindings?.modify),
                save: showBinding(bindings?.save),
                release: showBinding(bindings?.release),
              }}
            />
          </>
        }
      />

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={vehicleLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {editing && duplicate && (
        <DuplicateReviewPanel
          problem={duplicate}
          isSending={saving}
          what="saving"
          confirmLabel="Save anyway"
          onConfirm={(review) => void submit(undefined, review)}
        />
      )}

      <div className={styles.layout}>
        <div className={styles.column}>
          <Form
            id={formId}
            label="Vehicle details"
            // Read only (the lock lapsed, was lost or not got back), Enter in a field must not send without the lock.
            onSubmit={(e) => {
              if (editing) void submit(e);
              else e.preventDefault();
            }}
            className={styles.column}
          >
            <VehicleFields
              formId={formId}
              control={control}
              isReadOnly={!editing}
              loaded={defaults}
              storedVin={vehicle.vin}
              acceptedWarnings={vehicle.vinWarnings}
              serverWarnings={serverWarnings && serverWarnings.vin === vinNow ? serverWarnings.codes : []}
              labels={{
                makeCode: vehicle.makeLabel,
                styleCode: vehicle.styleLabel,
                primaryColorCode: vehicle.primaryColorLabel,
                secondaryColorCode: vehicle.secondaryColorLabel,
                vehicleTypeCode: vehicle.vehicleTypeLabel,
              }}
            />
            {editing && canDelete && (
              <div className={styles.formActions}>
                <Button variant="danger" onPress={() => setConfirmDelete(true)}>
                  <Trash2 aria-hidden="true" />
                  Delete vehicle
                </Button>
              </div>
            )}
          </Form>
          <PlatesSection
            vehicle={vehicle}
            editing={editing}
            canWrite={canEdit}
            today={today}
            zone={zone}
            clock={clock}
          />
          {/* Withheld without name.read (personLinks null), never shown empty. */}
          {vehicle.personLinks && (
            <OwnersSection
              vehicle={vehicle}
              links={vehicle.personLinks}
              editing={editing}
              canWrite={canEdit}
              today={today}
              zone={zone}
              clock={clock}
            />
          )}
          <StatusSection vehicle={vehicle} canWrite={canEdit} today={today} zone={zone} clock={clock} />
          <CrossReferences id={vehicle.id} />
          {/* vehicle.read is all the reports query needs: it withholds each report type the user cannot read itself. */}
          <Reports id={vehicle.id} when={when} />
          <FieldContactsOnVehicle vehicleId={vehicle.id} />
          {/* This agency's files (roadmap 1.8 PR 6b): withheld, not shown empty, without records.read. */}
          {canReadNames && (
            <section className={styles.card} aria-labelledby="vehicle-attachments">
              <h2 id="vehicle-attachments" tabIndex={-1} className={styles.cardTitle}>
                Attachments
              </h2>
              <AttachmentsSection
                owner={indexAttachmentOwner('vehicles', vehicle.id, user, {
                  heldByOther,
                  onActivity: () => lock.noteActivity(),
                })}
                user={user}
                settings={settings}
                headingId="vehicle-attachments"
              />
            </section>
          )}
        </div>

        <aside className={styles.side} aria-label="About this record">
          <section className={styles.card} aria-labelledby="vehicle-record">
            <h2 id="vehicle-record" tabIndex={-1} className={styles.cardTitle}>
              Record
            </h2>
            <dl className={styles.facts}>
              <div className={styles.fact}>
                <dt>Record number</dt>
                <Dd className={styles.mono}>{vehicle.recordNumber}</Dd>
              </div>
              <div className={styles.fact}>
                <dt>Index</dt>
                <Dd>
                  {vehicle.isIdentified
                    ? 'Shared with the agencies of your jurisdiction'
                    : 'Your agency only: it has no VIN, plate or owner-applied number'}
                </Dd>
              </div>
              <div className={styles.fact}>
                <dt>Entered</dt>
                <Dd>
                  {vehicle.enteredByYourAgency
                    ? vehicle.createdAtUtc
                      ? `${when(vehicle.createdAtUtc)}${vehicle.createdBy ? (vehicle.createdBy === user.userId ? ' by you' : ' by your agency') : ''}`
                      : 'By your agency'
                    : 'By another agency in your jurisdiction'}
                </Dd>
              </div>
              {vehicle.createdFromOwnerType && (
                <div className={styles.fact}>
                  <dt>Created from</dt>
                  <Dd>
                    {/^[aeiou]/i.test(vehicle.createdFromOwnerType) ? 'An' : 'A'}{' '}
                    {vehicle.createdFromOwnerType.toLowerCase()}
                  </Dd>
                </div>
              )}
            </dl>
          </section>
        </aside>
      </div>

      <SectionNav sections={withErrors(vehicleScreenSections, formState.errors)} />

      <ConfirmDialog
        isOpen={confirmDelete}
        title={`Delete vehicle No. ${vehicle.recordNumber}?`}
        confirmLabel="Delete"
        onCancel={() => setConfirmDelete(false)}
        onConfirm={() => void remove()}
      >
        The vehicle leaves the index and every search. It is kept, so it can be restored. A vehicle on any agency&apos;s
        report, status entry or property cannot be deleted.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmNewest}
        title="Discard your changes?"
        confirmLabel="Discard and show the newest version"
        onCancel={() => setConfirmNewest(false)}
        onConfirm={() => void showNewest()}
      >
        These changes were not saved. Copy anything you need first: the form then shows the newest saved version.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel={editing ? 'Discard and release' : 'Discard and show the newest version'}
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
          void lock.stopEditing().catch(() => undefined);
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
        You have unsaved changes to this vehicle. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

/** The vehicles in the index that may be the same vehicle, worked out now (D11): best first, with the evidence. */
function CrossReferences({ id }: { id: string }) {
  const { data, error } = useQuery(crossReferencesQuery(id));
  return (
    <section className={styles.card} aria-labelledby="vehicle-cross-references">
      <h2 id="vehicle-cross-references" tabIndex={-1} className={styles.cardTitle}>
        Cross-references
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the cross-references" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>No other vehicle in the index matches this one by VIN, plate or number.</p>
      ) : (
        <>
          <p className={styles.muted}>
            {data.length} {data.length === 1 ? 'vehicle' : 'vehicles'} in the index may be the same vehicle, best first.
          </p>
          <ul className={styles.matches}>
            {data.map((c) => (
              <MatchCard key={c.vehicleId} candidate={c} />
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/** One report the vehicle is on: a link where the app has the report's screen, with the role and the date. */
function ReportRow({
  r,
}: {
  r: {
    id: string;
    ownerType: string;
    ownerId: string;
    ownerNumber?: string | null;
    ownerRecordNumber?: number | null;
    roleLabel?: string | null;
    involvedOn?: string | null;
  };
}) {
  const label = reportLabel(r);
  const date = calendarDate(r.involvedOn);
  return (
    <li className={styles.entryRow}>
      {r.ownerType === 'Incident' ? (
        <Link to="/incidents/$incidentId" params={{ incidentId: r.ownerId }}>
          {label}
        </Link>
      ) : r.ownerType === 'Arrest' ? (
        <Link to="/arrests/$arrestId" params={{ arrestId: r.ownerId }}>
          {label}
        </Link>
      ) : (
        <span>{label}</span>
      )}
      <span className={styles.badge}>{r.roleLabel ?? 'Role not in your list'}</span>
      {date && <span className={styles.muted}>{date}</span>}
    </li>
  );
}

/**
 * The reports of the user's agency the vehicle is on, with its role on each, and the property entries of items naming
 * it (a stolen or recovered vehicle is property on the report, D24). A list the user cannot read is withheld and the
 * card says so, and a report type left out is named with its cause (#515), rather than let the list pass for all there
 * is. The agency's issued citations linked to it (1.9 PR 7) follow, null without citation.read.
 */
function Reports({ id, when }: { id: string; when: (utc: string) => string }) {
  const { data, error } = useQuery(vehicleReportsQuery(id));
  const user = useCurrentUser();
  // The server withholds the property entries without property.read, and also when no report type can be read.
  const canReadProperty = hasPermission(user, Permissions.propertyRead);
  const withheld = data
    ? withheldReportsText(
        data.withheldReportTypes,
        user?.switchedOffModules?.map((m) => m.key),
      )
    : undefined;
  return (
    <section className={styles.card} aria-labelledby="vehicle-reports">
      <h2 id="vehicle-reports" tabIndex={-1} className={styles.cardTitle}>
        Your agency’s reports
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the reports" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      ) : (
        <>
          {data.involvements &&
            (data.involvements.length === 0 ? (
              !data.citationLinks?.length && <p className={styles.muted}>Not on any report you can open.</p>
            ) : (
              <ul className={styles.entryList} aria-label="Reports the vehicle is on">
                {data.involvements.map((r) => (
                  <ReportRow key={r.id} r={r} />
                ))}
              </ul>
            ))}
          {data.citationLinks && data.citationLinks.length > 0 && (
            <>
              <h3 className={styles.entryTitle}>Citations</h3>
              <ul className={styles.entryList} aria-label="Citations the vehicle is linked to">
                {data.citationLinks.map((c) => (
                  <li key={c.citationId} className={styles.entryRow}>
                    <Link to="/citations/$citationId" params={{ citationId: c.citationId }}>
                      Citation {c.citationNumber}
                    </Link>
                    <span className={styles.badge}>
                      {c.linkedBy === 'User' ? 'Linked by a user' : 'Linked from the citation'}
                    </span>
                    {c.issuedAtUtc && <span className={styles.muted}>{when(c.issuedAtUtc)}</span>}
                  </li>
                ))}
              </ul>
            </>
          )}
          {data.propertyInvolvements && data.propertyInvolvements.length > 0 && (
            <>
              <h3 className={styles.entryTitle}>As property (stolen, recovered)</h3>
              <ul className={styles.entryList} aria-label="Reports with the vehicle as property">
                {data.propertyInvolvements.map((r) => (
                  <ReportRow key={r.id} r={r} />
                ))}
              </ul>
            </>
          )}
          {data.propertyInvolvements === null && (
            <p className={styles.muted}>
              {canReadProperty
                ? 'Property entries naming this vehicle are withheld: your roles cannot read the reports they are on.'
                : 'Property entries naming this vehicle are withheld: your roles cannot read property.'}
            </p>
          )}
        </>
      )}
      {withheld && <p className={styles.muted}>{withheld}</p>}
    </section>
  );
}

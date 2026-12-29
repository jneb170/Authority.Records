// One location of the Master Location Index, read and edited under its lock (Documents/specs/web-locations.md); the
// classic LocationDetails.razor it replaced went in classic retirement A4, its address now a redirect here. Delete is
// here, with Undo on the list it returns to. Lock take-over is the shared lock banner's (LockBanner, over the API's
// take-over route). Related records opens the Relationships screen (classic retirement B3), only for users who hold the
// permission it needs.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Network, Trash2 } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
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
import { SectionNav } from '../../components/SectionNav';
import { StatusMessage } from '../../components/StatusMessage';
import { withErrors } from '../../layout/screenSections';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { FieldContactsOnLocation } from '../field-contacts/ContactsOnIndex';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  LocationPicklists,
  deleteLocation,
  displayNamesQuery,
  locationDeletion,
  locationKeys,
  locationLockRoutes,
  locationQuery,
  picklistQuery,
  refreshLocations,
  saveLocation,
  unlessDeleted,
  type FindLocationMatchesRequest,
  type Location,
  type LocationMatch,
  type LocationsPage,
} from './api';
import { cityLine, streetLine, unitText } from './address';
import { setDeletedNotice, takeCreatedNotice } from './notices';
import { HazardNotes } from './HazardNotes';
import { LocationFields } from './LocationFields';
import { LocationDuplicateReview, LocationMatches, locationDuplicates } from './LocationMatches';
import { OrganizationsHere } from './OrganizationsHere';
import { PlaceFacts, VerifiedMark, isVerified } from './PlaceFacts';
import {
  locationFormSchemaFor,
  locationLabels,
  locationServerFields,
  locationValues,
  needsNoName,
  toUpdateLocationRequest,
  type LocationFormValues,
} from './locationForm';
import { formId, locationScreenSections } from './screenSections';
import { kindLabel } from './sections/kind';
import { asksTheSame, useMatchRequest } from './useMatchRequest';
import styles from './locations.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd } from '../../components/Value';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function LocationScreen({ id, showPastNotes = false }: { id: string; showPastNotes?: boolean }) {
  const { data: location, error } = useQuery({
    ...locationQuery(id),
    refetchOnWindowFocus: true,
    // Decided when a fetch would start: while a delete runs, no re-read goes out to answer 404.
    enabled: uuid.test(id) ? unlessDeleted(id) : false,
  });
  // The lock timeout, zone and clock are the agency's: the screen waits for them rather than guess.
  const { data: settings, error: settingsError } = useAgencySettings();
  const notFound = error instanceof ApiProblem && error.code === ProblemCodes.notFound;
  /** The locations whose Verify has not ended. Kept here: the editor goes while another location loads, and takes its own state with it. */
  const [verifyingIds, setVerifyingIds] = useState<readonly string[]>([]);
  // Once the location is on screen, a failed re-read (on focus, after a lock step) must not unmount the editor and
  // lose unsaved edits on a weak connection: it is shown above the form instead (LocationEditor).
  if (location && settings)
    return (
      <LocationEditor
        location={location}
        settings={settings}
        refreshError={error}
        showPastNotes={showPastNotes}
        verifying={verifyingIds.includes(location.id)}
        onVerifying={(isVerifying) =>
          setVerifyingIds((ids) => (isVerifying ? [...ids, location.id] : ids.filter((id) => id !== location.id)))
        }
      />
    );
  // A location in another jurisdiction, deleted, or never there is a 404 (GetLocationByIdQuery answers null).
  if (!uuid.test(id) || notFound) return <LocationNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the location" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the location…</p>;
}

function LocationEditor({
  location,
  settings,
  refreshError,
  showPastNotes,
  verifying,
  onVerifying,
}: {
  location: Location;
  settings: AgencySettings;
  refreshError: unknown;
  showPastNotes: boolean;
  /** Verify takes the lock and lets it go at its end: an edit begun meanwhile would lose it. */
  verifying: boolean;
  onVerifying: (isVerifying: boolean) => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const lock = useRecordLock(
    `location:${location.id}`,
    settings.lockTimeoutSeconds,
    locationLockRoutes(location.id),
    // Returned, so that after a lock take-over editing starts from the newest read.
    () => refreshLocations(queryClient),
  );

  const editing = lock.mode === 'editing';
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  const navigate = useNavigate();
  // "Location #n created." when the new-location form has just opened this record (read once).
  const [createdNumber] = useState(() => takeCreatedNotice(location.id));
  const [failedSubmits, setFailedSubmits] = useState(0);

  const defaults = useMemo(() => locationValues(location), [location]);
  const isNameOptional = needsNoName(location);
  const schema = useMemo(() => locationFormSchemaFor({ needsNoName: isNameOptional }), [isNameOptional]);
  const form = useForm<LocationFormValues>({
    resolver: zodResolver(schema),
    // Focus goes to the error summary, which links to each field (ErrorSummary), not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch, getValues } = form;
  const kind = useWatch({ control, name: 'kind' });
  const wasSubmitted = formState.isSubmitted;
  // An address being changed is looked for in the index, and the save asks when it may be there already (roadmap 1.12, D12).
  const { request, fields, look, clear } = useMatchRequest(getValues, defaults, location.id);
  const [duplicates, setDuplicates] = useState<{
    matches: LocationMatch[];
    of: FindLocationMatchesRequest | undefined;
  }>();

  // Whether a save is under way, from the PUT until the lock is let go: Save, Release, Delete and Alt+S wait for it, and
  // a second submit (Enter in a field) is dropped. The refresh is paused meanwhile: the save puts its answer in the
  // cache before it is done, and a reset then would end the form's submitting state (components/formRefresh.ts).
  const [saving, setSaving] = useState(false);
  const savingNow = useRef(false);
  // A fresh read of the record (after a save, on focus) replaces every value the user has not edited, and keeps the
  // edits, the dirty state and the errors (toUpdateLocationRequest does the same for the save itself).
  useRefreshFromRead(form, defaults, { paused: saving });
  // The version the edits on screen began from (#278), sent with the save as expectedVersion: once the user has typed,
  // a newer read no longer moves it, so a save over a change made meanwhile is refused, not written over it.
  const baseVersion = useEditBaseVersion(location.version, formState.isDirty);
  // Someone saved the record after this edit began (409 concurrency; possibly this user in another tab, or a read taken
  // a moment before its copy caught up): what was typed stays on screen, read only, until the user asks for the newest
  // version. Until then Modify is not offered: it would start from stale values.
  const [outdated, setOutdated] = useState(false);

  // Renew the lock on input, as the classic page did on activity.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  // Mirrors [RequiresPermission(location.write)] on the lock and save commands; the server still decides.
  const canEdit = hasPermission(user, Permissions.locationWrite);
  const canDelete = hasPermission(user, Permissions.locationDelete);
  const heldByOther = location.isLocked && location.lockedByUserId !== user.userId;
  // The record carries the holder's id only. Names by id (records.read); a refused Modify (409) also names the holder.
  // Without either, "another user".
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const { data: names } = useQuery({
    ...displayNamesQuery([location.lockedByUserId, location.createdBy, location.modifiedBy]),
    enabled: canReadNames && Boolean(location.lockedByUserId || location.createdBy || location.modifiedBy),
  });
  const holderName =
    lock.problem?.problem.lockedBy?.displayName ??
    (location.lockedByUserId ? names?.[location.lockedByUserId] : undefined) ??
    undefined;
  // With `userId`, the banner takes a refusal's name, and offers the take-over it allows, only while that refusal names
  // the holder the record shows.
  const holder = location.isLocked
    ? { isYou: location.lockedByUserId === user.userId, name: holderName, userId: location.lockedByUserId }
    : undefined;

  const save = (confirmedDifferentFrom: string[] = []) =>
    handleSubmit(
      async (values) => {
        if (savingNow.current) return;
        savingNow.current = true;
        setSaving(true);
        setSaveError(undefined);
        setUnplaced([]);
        setSaved(false);
        try {
          const updated = await saveLocation(location.id, {
            ...toUpdateLocationRequest(
              values,
              location,
              (f) => Boolean(formState.dirtyFields[f]),
              baseVersion.current ?? null,
            ),
            checkMatches: true,
            confirmedDifferentFrom,
          });
          setDuplicates(undefined);
          clear();
          if (updated) queryClient.setQueryData(locationKeys.detail(location.id), updated);
          await refreshLocations(queryClient);
          reset(updated ? locationValues(updated) : values);
          setSaved(true);
          // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
          await lock.stopEditing().catch(() => undefined);
        } catch (e) {
          const matches = locationDuplicates(e);
          setDuplicates(matches && { matches, of: look() });
          if (matches) return;
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => locationServerFields[serverFieldKey(name)],
          );
          if (handled) {
            setUnplaced(rest);
            setFailedSubmits((n) => n + 1);
          } else if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
            // As a lost lock: the edit ends (the lock is let go for whoever saved), and the values stay to copy.
            setOutdated(true);
            await lock.stopEditing().catch(() => undefined);
          } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
            // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
            setSaveError(e);
          }
        } finally {
          savingNow.current = false;
          setSaving(false);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  // The matches found for edits that are discarded go with them: the next edit must not open on their review.
  const forgetMatches = () => {
    setDuplicates(undefined);
    clear();
  };
  const showNewest = async () => {
    await queryClient.invalidateQueries({ queryKey: locationKeys.detail(location.id) });
    const newest = queryClient.getQueryData<Location>(locationKeys.detail(location.id));
    reset(newest ? locationValues(newest) : defaults);
    forgetMatches();
    setOutdated(false);
  };
  // The review is of one place: another one typed ends it, and typing the first again must not bring it back over what is being typed.
  if (duplicates && !asksTheSame(duplicates.of, request)) setDuplicates(undefined);
  const reviewing = editing ? duplicates : undefined;
  const canModify = canEdit && !outdated;

  const [confirmRelease, setConfirmRelease] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleteError, setDeleteError] = useState<unknown>();
  const [deleting, setDeleting] = useState(false);
  const leaving = useRef(false);
  // SoftDeleteLocationCommand leaves a lock in place, and a deleted record cannot be released (it reads as 404), so
  // this user's own lock is let go first; otherwise an Undo brings the record back locked until the timeout. While
  // editing, the delete is sent only once the lock has left edit mode (the effect below): until then the lock holds
  // back every other write about the record, and confirming a released lock would refuse the delete (lockEvents.ts).
  const deleteOnceReleased = useRef(false);
  const remove = async () => {
    if (deleting) return;
    setDeleting(true);
    setConfirmDelete(false);
    setSaveError(undefined);
    setDeleteError(undefined);
    if (editing) {
      deleteOnceReleased.current = true;
      await lock.stopEditing().catch(() => undefined);
      return;
    }
    // Held by this user in another tab (the record says so): it is still this user's lock to let go.
    if (location.isLocked && location.lockedByUserId === user.userId)
      await locationLockRoutes(location.id)
        .release()
        .catch(() => undefined);
    await sendDelete();
  };
  const sendDelete = async () => {
    // From here no read of this location starts, and one already on its way (the lock's release re-reads the record)
    // is cancelled, so none reaches the server after the delete.
    try {
      locationDeletion.begin(location.id);
      await queryClient.cancelQueries({ queryKey: locationKeys.detail(location.id) });
      await deleteLocation(location.id);
      leaving.current = true;
      setDeletedNotice({ id: location.id, recordNumber: location.recordNumber });
      // The cached list pages must not show the deleted row while they refetch.
      queryClient.setQueriesData<LocationsPage>({ queryKey: ['locations', 'list'] }, (page) =>
        page ? { ...page, items: page.items.filter((l) => l.id !== location.id) } : page,
      );
      // Leave first: dropping the detail query while this screen still observes it would refetch the deleted record.
      await navigate({ to: '/locations', search: {} });
      queryClient.removeQueries({ queryKey: locationKeys.detail(location.id) });
      // The screen has left and its query is gone: a later visit (or Undo) reads the location afresh.
      locationDeletion.end(location.id);
      await refreshLocations(queryClient);
    } catch (e) {
      // Refused (another user took the lock in the meantime, a changed role, already deleted, no connection): say so
      // as a failed delete, put the record back as the server has it (the user chose to discard the edits, and the
      // lock is no longer theirs) and re-read it, so its lock and Delete are shown as they now are.
      locationDeletion.end(location.id);
      setDeleteError(e);
      reset(defaults);
      forgetMatches();
      await queryClient.invalidateQueries({ queryKey: locationKeys.detail(location.id) });
    } finally {
      locationDeletion.end(location.id);
      setDeleting(false);
    }
  };
  const sendDeleteRef = useRef(sendDelete);
  useEffect(() => {
    sendDeleteRef.current = sendDelete;
  });
  // The lock's hold on other writes ends in its own effect's cleanup, which runs before this effect in the same commit.
  useEffect(() => {
    if (!deleteOnceReleased.current || lock.mode === 'editing') return;
    deleteOnceReleased.current = false;
    void sendDeleteRef.current();
  }, [lock.mode]);
  const release = async () => {
    if (formState.isDirty) setConfirmRelease(true);
    else await lock.stopEditing();
  };

  const bindings = useShortcuts({
    new: canEdit && !editing ? () => void navigate({ to: '/locations/new' }) : undefined,
    // Also on a record someone else holds: the refusal names them and says whether this user may take over.
    modify: canModify && !editing && !verifying && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !saving ? () => void save() : undefined,
    release: editing ? () => void release() : undefined,
  });

  // Leaving with unsaved edits asks first, for links inside the app and for closing the tab, also after the lock
  // lapsed or was lost (the values are still on screen, waiting for Modify again).
  const unsaved = formState.isDirty && (editing || outdated || lock.mode === 'lapsed' || lock.mode === 'lost');
  const blocker = useUnsavedGuard(unsaved, { shouldBlock: () => unsaved && !leaving.current });

  const { data: states } = useQuery(picklistQuery(LocationPicklists.state));
  const title = streetLine(location) || `Location ${location.recordNumber}`;
  // The state's code ("TX"), when it is in the user's agency's list; the full label is in the field below.
  const stateCode = states?.find((s) => s.id === location.stateId)?.value;
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const who = (id: string | null | undefined) =>
    id ? (id === user.userId ? 'you' : (names?.[id] ?? 'another user')) : undefined;
  const modifiedBy = who(location.modifiedBy);

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/locations" search={{}}>
              Locations
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow={`Location · #${location.recordNumber}`}
        pin={{ recordType: 'Location', recordId: location.id }}
        title={title}
        meta={
          <>
            {location.kind !== 'Address' && <span>{kindLabel(location.kind)}</span>}
            <span>{[unitText(location), cityLine(location, stateCode)].filter(Boolean).join(' · ')}</span>
            {location.commonPlaceName && location.commonPlaceName !== title && <span>{location.commonPlaceName}</span>}
            {isVerified(location) && <VerifiedMark />}
            {location.isLocked && <LockBadge isYou={location.lockedByUserId === user.userId} holder={holderName} />}
          </>
        }
        actions={
          // GetRecordRelationshipsQuery needs records.read, which a customised role may leave out.
          canReadNames && (
            <Link
              className={styles.secondaryLink}
              to="/locations/by-number/$recordNumber/relationships"
              params={{ recordNumber: String(location.recordNumber) }}
            >
              <Network aria-hidden="true" />
              Related records
            </Link>
          )
        }
      />

      {refreshError !== null && refreshError !== undefined && (
        <ProblemMessage
          error={refreshError}
          action={
            refreshError instanceof ApiProblem && refreshError.code === ProblemCodes.notFound
              ? 'This location is no longer in your index (deleted, or out of your jurisdiction). What is on screen is the last copy read'
              : 'Could not refresh the location. What is on screen is the last copy read'
          }
        />
      )}
      {createdNumber !== undefined && !saved && (
        <StatusMessage kind="success" dismissible>
          Location #{createdNumber} created.
        </StatusMessage>
      )}
      {saved && !editing && (
        <StatusMessage kind="success" dismissible>
          Saved.
        </StatusMessage>
      )}
      {deleteError !== undefined && (
        <ProblemMessage
          error={deleteError}
          action="Could not delete the location"
          onDismiss={() => setDeleteError(undefined)}
        />
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not save the location"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      {!canEdit && <StatusMessage kind="info">You can read this location but not edit it.</StatusMessage>}
      {outdated && (
        <StatusMessage
          kind="error"
          actions={
            <Button variant="secondary" onPress={() => void showNewest()}>
              Show the newest version
            </Button>
          }
        >
          Someone saved this location after you started editing, so your changes were not saved. They stay below, read
          only, for you to copy; the newest version replaces them.
        </StatusMessage>
      )}

      {/* Keyed: this editor is not remounted for another location, and neither an open note nor what Verify said may follow to it. */}
      <HazardNotes
        key={location.id}
        locationId={location.id}
        settings={settings}
        canWrite={canEdit}
        startsWithPast={showPastNotes}
      />
      <PlaceFacts
        key={`facts-${location.id}`}
        location={location}
        settings={settings}
        userId={user.userId}
        // Not beside an edit: what is confirmed is the record as it was read, and a save that moves the place takes it back.
        canVerify={canModify && !editing && lock.mode !== 'acquiring' && !heldByOther && !unsaved}
        isVerifying={verifying}
        onVerifying={onVerifying}
      />

      <LockBanner
        form={formId}
        lock={lock}
        holder={holder}
        canEdit={canModify}
        isBusy={verifying}
        isSaving={saving}
        // Take-over is the banner's own (POST /locations/{id}/lock/take-over): it offers it after a refused Modify,
        // when the server says this user's roles may.
        onRelease={() => void release()}
        shortcuts={{
          modify: showBinding(bindings?.modify),
          save: showBinding(bindings?.save),
          release: showBinding(bindings?.release),
        }}
      />

      {reviewing && (
        <LocationDuplicateReview
          matches={reviewing.matches}
          mode="save"
          isSending={saving}
          onConfirm={(ids) => void save(ids)}
        />
      )}

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={locationLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={styles.layout}>
        <Form
          id={formId}
          label="Location details"
          onSubmit={(e) => {
            e.preventDefault();
            void save();
          }}
          className={styles.column}
        >
          <div ref={fields} className={styles.column}>
            <LocationFields
              formId={formId}
              control={control}
              isReadOnly={!editing}
              loaded={defaults}
              location={location}
              isNameOptional={isNameOptional}
              afterAddress={editing && !reviewing && <LocationMatches request={request} />}
              mapTitle={title}
              // React Hook Form checks again only the field that changed; another kind asks for other fields, so all of them are checked.
              onKindChange={() => {
                if (wasSubmitted) void form.trigger();
                look();
              }}
              onFill={(filled) => {
                for (const [key, value] of Object.entries(filled))
                  form.setValue(key as keyof LocationFormValues, value, { shouldDirty: true, shouldValidate: true });
                look();
              }}
            />
          </div>
        </Form>

        <aside className={styles.card} aria-labelledby="facts-title">
          <h2 id="facts-title" tabIndex={-1} className={styles.cardTitle}>
            Record
          </h2>
          <dl className={styles.facts}>
            <dt>Record #</dt>
            <Dd className={styles.mono}>{location.recordNumber}</Dd>
            <dt>Created</dt>
            <Dd>
              {formatInstant(utcInstant(location.createdAtUtc), zone, clock)}
              {who(location.createdBy) && <span className={styles.by}> by {who(location.createdBy)}</span>}
            </Dd>
            {modifiedBy && (
              <>
                <dt>Updated</dt>
                <Dd>
                  {formatInstant(utcInstant(location.updatedAtUtc), zone, clock)}
                  <span className={styles.by}> by {modifiedBy}</span>
                </Dd>
              </>
            )}
          </dl>
          {/* SoftDeleteLocationCommand needs location.delete and refuses while another user holds the lock. */}
          {canDelete && !heldByOther && (
            <Button
              variant="danger"
              className={styles.asideAction}
              isDisabled={deleting || saving || verifying}
              onPress={() => setConfirmDelete(true)}
            >
              <Trash2 aria-hidden="true" />
              Delete location
            </Button>
          )}
        </aside>
      </div>

      <div className={`${styles.column} ${styles.below}`}>
        {/* This agency's files (roadmap 1.8 PR 6b): withheld, not shown empty, without records.read. */}
        {canReadNames && (
          <section className={styles.card} aria-labelledby="location-attachments">
            <h2 id="location-attachments" tabIndex={-1} className={styles.cardTitle}>
              Attachments
            </h2>
            {/* Keyed: this editor is not remounted for another location, and an open upload must not follow to it. */}
            <AttachmentsSection
              key={location.id}
              owner={indexAttachmentOwner('locations', location.id, user, {
                heldByOther,
                onActivity: () => lock.noteActivity(),
                enabled: unlessDeleted(location.id),
              })}
              user={user}
              settings={settings}
              headingId="location-attachments"
            />
          </section>
        )}

        <FieldContactsOnLocation locationId={location.id} />

        {/* Roadmap 1.13 PR 5b (D16): whose place this is and who has the keys; the list needs name.read too. */}
        {hasPermission(user, Permissions.nameRead) && <OrganizationsHere locationId={location.id} />}
      </div>

      <SectionNav sections={withErrors(locationScreenSections(kind), formState.errors)} />

      <ConfirmDialog
        isOpen={confirmDelete}
        title={`Delete location #${location.recordNumber}?`}
        confirmLabel="Delete"
        onCancel={() => setConfirmDelete(false)}
        onConfirm={() => void remove()}
      >
        {title} leaves the Master Location Index{unsaved ? ', and the changes you have not saved are lost' : ''}. The
        Locations list offers to undo it straight after.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel={editing ? 'Discard and release' : 'Discard and show the newest version'}
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
          forgetMatches();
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
        You have unsaved changes to this location. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

/** As the Blazor RecordNotFound: say so, and lead back to the list. */
function LocationNotFound() {
  useEffect(() => {
    document.title = 'Location not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Master Location Index"
        title="Location not found"
        meta="There is no location at this address, or it is not in your jurisdiction's index."
      />
      <OtherAgencyHint />
      <Link to="/locations" search={{}}>
        Back to locations
      </Link>
    </>
  );
}

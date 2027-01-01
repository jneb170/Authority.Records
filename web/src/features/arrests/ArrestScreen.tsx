// One arrest, read and edited under its lock, as the classic ArrestDetails.razor did until classic retirement B11b
// (Documents/specs/web-arrests.md, "Record").
// It edits the arrest's own fields, the arrestee snapshot, the arrestee, incidents, location and charges, runs the
// lifecycle actions (ArrestActions) and holds the shared narratives card. Classic retirement B11 brought what only the
// classic page had: the arrestee's details copied again from the name record ("Copy from the name record", staged and
// sent with Save), the photos (RecordPhotos, changed at once under the lock) and the NIBRS section
// (ArresteeNibrsSection, as the citation's).
import { useCallback, useEffect, useEffectEvent, useMemo, useRef, useState } from 'react';
import { useController, useForm, useWatch, type Control, type FieldErrors } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Network } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { restrictionKeys } from '../../api/restrictions';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Button } from '../../components/Button';
import { requestHeadingFocus } from '../../layout/focusHeading';
import {
  ErrorSummary,
  Form,
  FormDateTimeField,
  FormTextField,
  applyServerErrors,
  fieldId,
  serverFieldKey,
} from '../../components/form';
import { LocationPicker } from '../../components/LocationPicker';
import { PrintReportButton } from '../../components/DownloadButtons';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { RestrictionsPanel } from '../../components/RestrictionsPanel';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { AmendmentReasonDialog } from '../../locks/AmendmentReasonDialog';
import { LockBanner } from '../../locks/LockBanner';
import { isTransient, useRecordLock } from '../../locks/useRecordLock';
import { firstEditableField, focusAfterDialog } from '../../components/focusAfterDialog';
import { formatInstant, otherZoneLabel, recordedInAnotherZone, resolveLocal, utcInstant } from '../../time/zonedTime';
import {
  ArrestPicklists,
  arrestByNumberQuery,
  arrestChargesQuery,
  arrestIncidentsQuery,
  arrestKeys,
  arrestAmendmentRequiredCode,
  arrestLockRoutes,
  arrestQuery,
  arrestReviewQuery,
  arrestTrackingQuery,
  unlessDeleted,
  clearArrestDeleted,
  displayNamesQuery,
  picklistSettingQuery,
  printArrestReport,
  saveArrest,
  startArrestAmendment,
  type Arrest,
} from './api';
import {
  arrestFormSchema,
  arrestLabels,
  arrestServerFields,
  arrestTypeDraftWarning,
  arrestValues,
  arrestedAtChoices,
  blankSnapshot,
  snapshotFields,
  toUpdateRequest,
  type ArrestFormValues,
  type SnapshotField,
} from './arrestForm';
import { PicklistField } from './PicklistField';
import { ArresteePicker, arresteeSearchId } from './ArresteePicker';
import { IncidentLinks } from './IncidentLinks';
import { dropHandover, peekHandover } from './handover';
import { hasLinkChanges, noLinks, reconcileLinks, stageCharges, type StagedLinks } from './links';
import { ArrestActions } from './ArrestActions';
import { ArrestHeader } from './ArrestHeader';
import { ArrestReadiness } from './ArrestReadiness';
import { ArrestReviewPanel } from './ArrestReview';
import { ArrestSending } from './ArrestSending';
import { ArrestWarrants } from '../warrants/ArrestWarrants';
import { OfficersSection } from '../incidents/OfficersSection';
import { isSettledReview } from '../incidents/review/isSettledReview';
import {
  answeringOf,
  arrestOfficerParts,
  fromRecord,
  toOfficersRequest,
  type StagedOfficer,
} from '../incidents/officers';
import { UnpickedTextDialog, useUnpickedText } from '../../components/unpickedText';
import { ArrestChargeLines } from './ArrestChargeLines';
import { fromRead, sameLines } from './chargeLines';
import { useChargeLineErrors } from './useChargeLineErrors';
import { ArrestLocation } from './ArrestLocation';
import { ArrestCustody } from './ArrestCustody';
import { AffidavitSection } from './AffidavitSection';
import { ArrestTracking } from './ArrestTracking';
import { arrestTypeHelp } from './arrestTypes';
import { NarrativesSection } from '../../components/NarrativesSection';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { arrestAttachmentOwner } from './arrestAttachments';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { arrestNarrativeOwner } from './arrestNarratives';
import { SnapshotSection, keepSnapshotId } from './SnapshotSection';
import { RecordPhotos } from '../photos/RecordPhotos';
import { photosQuery } from '../photos/photosApi';
import { ArresteeNibrsSection, type NibrsDraft } from '../nibrs/arrestee/ArresteeNibrsSection';
import { arrestNibrsOwner } from './arrestNibrs';
import { formatWallClock, formatWallDate, wallClockParts } from './wallClock';
import { StopOnRecord } from '../field-contacts/StopOnRecord';
import { StopQuestion } from '../field-contacts/StopQuestion';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd, StandIn } from '../../components/Value';

/**
 * A save refused for one of its incident links, shown on the Incidents section with everything staged kept: an
 * incident waiting for review (#250), or a link added or removed to a voided or archived incident (the API track's
 * arrests-to-parity rule; a link already there stays). Those two have codes of their own, with the incident in the
 * problem's `incidentId`, so `record.voided` and `record.archived` are only ever about the arrest itself. The last two are
 * the arrest taken off an incident whose pseudonym hides a name in its custody record (post-MVP item 6), or in a narrative,
 * a file or the review of the arrest's (roadmap 1.27).
 */
const linkOnlyCodes = [
  'incident.review.pending',
  'incident.link.voided',
  'incident.link.archived',
  'arrest.custody.pseudonym',
  'arrest.pseudonym',
];

const formId = 'arrest';
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * The statuses in which the arrest can be locked and saved; the server refuses both once it is closed or archived
 * (`record.closed.lock`, `record.closed.modify`). DefaultAuthorizationPolicy would allow a closed record to a context
 * with CanOverrideLocks or CanModifyClosedRecords, which nothing grants a user today; if that changes, the API should
 * say which actions it allows (Documents/specs/web-arrests.md, "API gaps").
 */
const editableStatuses = ['Draft', 'Open'];

export function ArrestScreen({ id, modify }: { id: string; modify?: boolean | undefined }) {
  const queryClient = useQueryClient();
  // Renders again once "Try again" clears the deleted mark (nothing observes the mark itself).
  const [, setRetried] = useState(0);
  const { data: arrest, error } = useQuery({
    ...arrestQuery(id),
    refetchOnWindowFocus: true,
    enabled: uuid.test(id) ? unlessDeleted(queryClient, id) : false,
  });
  // The lock timeout, zone and clock are the agency's: the screen waits for them rather than guess.
  const { data: settings, error: settingsError } = useAgencySettings();
  const notFound = error instanceof ApiProblem && error.code === ProblemCodes.notFound;
  // Deleted in this tab (ArrestActions): its reads are off, so the mark answers as the server's 404 would, even with
  // the record still cached.
  if (uuid.test(id) && !unlessDeleted(queryClient, id)())
    return (
      <ArrestNotFound
        // Restored elsewhere (another tab or user) meanwhile: the mark goes and the arrest is read again.
        onRetry={() => {
          clearArrestDeleted(queryClient, id);
          // Asked for outright: once its record has left the cache (the list opened), the query was set up with no
          // fetch allowed, and the mark's going is not a change of options that would start one.
          void queryClient.invalidateQueries({ queryKey: arrestKeys.detail(id), exact: true });
          setRetried((n) => n + 1);
          // The button goes with the screen: the next page heading (the arrest's, or not found) takes focus.
          requestAnimationFrame(requestHeadingFocus);
        }}
      />
    );
  // Once the arrest is on screen, a failed re-read (on focus, after a lock step) must not unmount the editor and lose
  // unsaved edits on a weak connection: it is shown above the form instead.
  if (arrest && settings)
    // Keyed on the arrest, so moving to another arrest (Back, a link) starts a fresh editor and lock, never the last one's.
    return (
      <ArrestEditor key={arrest.id} arrest={arrest} settings={settings} refreshError={error} autoModify={modify} />
    );
  // Another agency's arrest, a deleted one or one never there is a 404 (GetArrestByIdQuery answers null).
  if (!uuid.test(id) || notFound) return <ArrestNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the arrest" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the arrest…</p>;
}

/**
 * /arrests/by-number/{n}: the address other records, the server's links and the classic arrest address's redirect know.
 * It replaces itself with the id route, carrying ?modify=1 on (the classic page's ?autoModify=true, classic retirement B11).
 */
export function ArrestByNumberScreen({ recordNumber, modify = false }: { recordNumber: string; modify?: boolean }) {
  const n = /^\d{1,18}$/.test(recordNumber) ? Number(recordNumber) : NaN;
  const { data, error } = useQuery({ ...arrestByNumberQuery(n), enabled: Number.isSafeInteger(n) });
  const navigate = useNavigate();
  useEffect(() => {
    if (data)
      void navigate({
        to: '/arrests/$arrestId',
        params: { arrestId: data.id },
        search: modify ? { modify: 1 } : {},
        replace: true,
      });
  }, [data, modify, navigate]);
  if (!Number.isSafeInteger(n) || (error instanceof ApiProblem && error.code === ProblemCodes.notFound))
    return <ArrestNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the arrest" />;
  return <p aria-busy="true">Loading the arrest…</p>;
}

/** Goes there without a navigation, which the custody form's own unsaved typing would hold up. */
function focusCustody(event: React.MouseEvent<HTMLAnchorElement>) {
  const target = document.getElementById(event.currentTarget.hash.slice(1));
  if (!target) return;
  event.preventDefault();
  target.focus();
  target.scrollIntoView?.({ block: 'start' });
}

function ArrestEditor({
  arrest,
  settings,
  refreshError,
  autoModify,
}: {
  arrest: Arrest;
  settings: AgencySettings;
  refreshError: unknown;
  autoModify: boolean | undefined;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  // What the new-arrest screen left for this record (handover.ts): taken once, then dropped.
  const [handover] = useState(() => peekHandover(queryClient, arrest.id));
  useEffect(() => {
    if (handover) dropHandover(queryClient, arrest.id);
  }, [handover, queryClient, arrest.id]);
  const [createdNotice, setCreatedNotice] = useState(handover !== undefined);
  const [custodyUnsaved, setCustodyUnsaved] = useState(handover?.unsavedCustody !== undefined);
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const modes = settings;
  // The arrest report's review (roadmap 1.1 PR 7): whether it waits for review, and whether Modify asks why (#501). The
  // same read as the review panel's (shared cache).
  const { data: review } = useQuery({
    ...arrestReviewQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  const lock = useRecordLock(
    `arrest:${arrest.id}`,
    settings.lockTimeoutSeconds,
    {
      ...arrestLockRoutes(arrest.id),
      // An approved arrest report is taken for editing with a reason, which opens an amendment (#501, as an incident
      // report's): a take-over that finds the lock free meanwhile takes it that way, with the take-over's reason. Where
      // the review read has not said (not loaded, or failed), the plain lock is tried and its refusal
      // (arrest.amendment.required) takes it with the reason instead, so the reason typed is not lost.
      acquireWithReason:
        review?.reviewStatus === 'Approved'
          ? (reason: string) => startArrestAmendment(arrest.id, reason)
          : review
            ? undefined
            : async (reason: string) => {
                try {
                  return await arrestLockRoutes(arrest.id).acquire();
                } catch (error) {
                  if (error instanceof ApiProblem && error.code === arrestAmendmentRequiredCode)
                    return startArrestAmendment(arrest.id, reason);
                  throw error;
                }
              },
    },
    // Returned so the lock flow can wait for the newest read before it shows the values (frontend-conventions).
    () => queryClient.invalidateQueries({ queryKey: arrestKeys.all }),
  );
  const editing = lock.mode === 'editing';
  // This user has been in Modify on this visit: text they typed into a narrative then stays, even once the arrest
  // can no longer be modified (closed after Release).
  const [hasEdited, setHasEdited] = useState(false);
  if (editing && !hasEdited) setHasEdited(true);

  const typeSetting = useQuery(picklistSettingQuery(ArrestPicklists.arrestType));
  // Where the agency requires an arrest type, an arrest that is not final is saved without one and the field warns;
  // only a final arrest's save needs one, as finalizing does (usability item 7, "warn, don't block, on drafts").
  const arrestTypeRequired = typeSetting.data?.isRequired ?? false;
  const typeNeededToSave = arrestTypeRequired && arrest.isFinalized;

  const [saveError, setSaveError] = useState<unknown>();
  // The links staged in edit mode (links.ts), sent with Save.
  const [links, setLinks] = useState<StagedLinks>(noLinks);
  const [linkConflicts, setLinkConflicts] = useState<string[]>([]);
  const [linkRefusal, setLinkRefusal] = useState<unknown>();
  // The officers of record as changed on screen (post-MVP item 1); null while unchanged, so the save leaves them.
  const [stagedOfficers, setStagedOfficers] = useState<StagedOfficer[] | null>(null);
  // The linked incidents as last read, which the staged links are reconciled with (the section reads the same query).
  const linkedIncidents = useQuery({
    ...arrestIncidentsQuery(arrest.id),
    enabled: hasPermission(user, Permissions.incidentRead) ? unlessDeleted(queryClient, arrest.id) : false,
  });
  // The charges as last read, which the lines on screen start from.
  const linkedCharges = useQuery({
    ...arrestChargesQuery(arrest.id),
    enabled: hasPermission(user, Permissions.chargeRead) ? unlessDeleted(queryClient, arrest.id) : false,
  });
  const savedLines = useMemo(() => fromRead(linkedCharges.data ?? []), [linkedCharges.data]);
  const chargeLines = links.charges?.lines ?? savedLines;
  // Each charge's own number, which goes with it when it is taken off (the numbers' section reads the same query).
  const { data: tracking } = useQuery({
    ...arrestTrackingQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  const chargeNumbers = tracking?.chargeNumbers && {
    label: tracking.labels.shortChargeNumber,
    byLine: new Map(tracking.chargeNumbers.map((n) => [n.lineId, n.numbers])),
  };
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  const [blocked, setBlocked] = useState<'arrestee-changed' | 'version-conflict' | undefined>();
  // A save refused because someone else saved first (409 `concurrency`) ends the edit as a lost lock does: the values
  // stay on screen, read only, until the user shows the newest version (frontend-conventions, record locks).
  const changeable = editing && blocked !== 'version-conflict';
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [confirmBlankNumber, setConfirmBlankNumber] = useState(false);

  const defaults = useMemo(() => arrestValues(arrest, zone), [arrest, zone]);
  // The arrestee the user started from: a snapshot edited for one person never lands on another.
  const [startedNameId, setStartedNameId] = useState(arrest.nameId);
  // What the form was last reset to by this screen (after a save, or "Show the newest version"), with the version that
  // reset gave and the read it was made over. It stands until a newer read arrives: after a 204 whose read failed (a
  // role that may save but not read), the form holds what was saved, not the read before it, and the version is
  // unknown rather than the one this user's own save has replaced.
  const [resetTo, setResetTo] = useState<{ values: ArrestFormValues; version: string | null; over: Arrest }>();
  const resetStands = resetTo !== undefined && resetTo.over === arrest;
  // What the checks below compare the typed values with: the newest read, which the form's untouched fields also hold
  // (useRefreshFromRead), so a field the user never changed is never checked as if they had (a time someone else
  // saved, a snapshot copied again meanwhile).
  const baseline = resetStands ? resetTo.values : defaults;
  const schema = useMemo(
    () =>
      arrestFormSchema({
        zone,
        modes,
        arrestTypeRequired: typeNeededToSave,
        timeUnknown: arrest.arrestedAtTimeUnknown,
        loadedSnapshot: Object.fromEntries(snapshotFields.map((f) => [f, baseline[f]])) as Record<
          SnapshotField,
          string
        >,
        loaded: { arrestedAt: baseline.arrestedAt, arrestedAtChoice: baseline.arrestedAtChoice },
      }),
    [zone, modes, typeNeededToSave, arrest.arrestedAtTimeUnknown, baseline],
  );
  const form = useForm<ArrestFormValues>({
    resolver: zodResolver(schema),
    // Focus goes to the error summary, which links to each field, not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset: resetForm, formState, watch } = form;
  const { field: location } = useController({ name: 'locationId', control });
  const typedType = useWatch({ control, name: 'arrestTypeId' });
  const typed = useWatch({ control, name: 'arrestedAt' });
  // The arrest date on screen, for what is in force on it; the saved one while a new one is being typed.
  const arrestedOn = wallClockParts(typed && resolveLocal(typed, zone) ? typed : arrest.arrestedAt)?.date;
  const lineCheck = useChargeLineErrors(chargeLines, arrestedOn);
  const refuseLines = lineCheck.refuse;
  // A fresh read (after a save, on focus, after Modify) replaces every value the user has not edited and keeps the
  // edits (formRefresh.ts). Only a new read resets; a change in what is staged does not, so a 204's cleared snapshot
  // is not replaced by the read before the save.
  // Paused while this screen's own save is out: its answer lands in the cache before it has finished, and a refresh
  // then would end the form's submitting state and offer Save again (formRefresh.ts). The hook does not gate the
  // buttons: Save, Release and their keys wait for `saving` as well as `isSubmitting`.
  const [saving, setSaving] = useState(false);
  useRefreshFromRead(form, defaults, { paused: saving });
  // The version the edit began from (record versions, #278): it follows each read until the first change, typed or
  // staged (an arrestee, primary, link or charge), so a save over someone else's (made while this user's lock had
  // lapsed) is refused with a 409 `concurrency` rather than putting these values over theirs.
  // While this screen's own reset stands, the version is the one that reset gave (unknown after a 204 whose read
  // failed), not the read's, which its own save may have replaced; from the first change it stays, whatever read
  // comes after.
  const editBase = useEditBaseVersion(
    resetStands ? (resetTo.version ?? undefined) : (arrest.version ?? undefined),
    formState.isDirty || hasLinkChanges(links) || stagedOfficers !== null,
  );
  // The arrestee follows each read only while nothing is typed: a snapshot edited for one person never lands on
  // another.
  useEffect(() => {
    if (formState.isDirty) return;
    setStartedNameId(arrest.nameId);
  }, [formState.isDirty, arrest.nameId]);
  const reset = useCallback(
    (values: ArrestFormValues, version: string | null) => {
      resetForm(values);
      editBase.current = version ?? undefined;
      // Over the read in the cache now (a 200's answer is already there), not the one this render was given.
      const over = queryClient.getQueryData<Arrest>(arrestKeys.detail(arrest.id));
      if (over) setResetTo({ values, version, over });
    },
    [resetForm, editBase, queryClient, arrest.id],
  );

  // Renew the lock on input, as the Blazor page does on activity. A typed time drops the choice made for the time
  // before it, so a repeated hour is answered for the time it belongs to and an old choice never overrides the
  // agency's setting.
  useEffect(() => {
    const subscription = watch((_, { name, type }) => {
      lock.noteActivity();
      if (name === 'arrestedAt' && type === 'change')
        form.setValue('arrestedAtChoice', undefined, { shouldDirty: true });
    });
    return () => subscription.unsubscribe();
  }, [watch, lock, form]);

  // Staging a link or another arrestee is the user's input too (the incident screen's stage() renews the same way):
  // it renews the lock, so a user who only searches and stages is not timed out mid-work.
  const stageLinks = (update: StagedLinks | ((l: StagedLinks) => StagedLinks)) => {
    lock.noteActivity();
    setLinks(update);
  };

  // A create whose follow-up save failed: once editing (?modify=1), the type and charges are staged again, as unsaved
  // changes the user saves here (spec, "The second step"). Once only.
  const [unsavedShown, setUnsavedShown] = useState(Boolean(handover?.unsaved));
  const restaged = useRef(false);
  useEffect(() => {
    const unsaved = handover?.unsaved;
    if (!unsaved || restaged.current || !editing) return;
    restaged.current = true;
    if (unsaved.arrestTypeId) form.setValue('arrestTypeId', unsaved.arrestTypeId, { shouldDirty: true });
    // The arrest was created without charges: the ones entered are staged over none.
    if (unsaved.charges.length > 0) setLinks((l) => stageCharges(l, [], unsaved.charges));
    // A 400 names its fields and charge lines: they go on the form now, not only on the next Save.
    const { handled, unplaced: rest } = applyServerErrors(
      refuseLines(unsaved.problem, unsaved.charges).rest,
      form,
      (name) => arrestServerFields[serverFieldKey(name)],
    );
    if (handled) {
      setUnplaced(rest);
      setFailedSubmits((n) => n + 1);
    }
  }, [handover, editing, form, refuseLines]);

  // Mirrors [RequiresPermission(arrest.write)] on the lock and save commands, and the server's refusal to lock or save
  // a closed or archived arrest. An arrest with no linked name can be saved only once one is chosen (NameId is
  // required), which needs the name search (name.read).
  const mayWrite = hasPermission(user, Permissions.arrestWrite);
  const canChooseArrestee = hasPermission(user, Permissions.nameRead);
  // An arrest report waiting for supervisor review (roadmap 1.1 PR 7) is frozen: the server refuses its lock
  // (arrest.review.pending), so Modify is not offered.
  const awaitingReview = review?.reviewStatus === 'Pending';
  const canEdit =
    mayWrite &&
    editableStatuses.includes(arrest.status) &&
    !awaitingReview &&
    (Boolean(arrest.nameId) || canChooseArrestee);
  // After a version conflict, editing starts again only from the newest version (Show the newest version).
  const mayModify = canEdit && blocked !== 'version-conflict';
  const heldByOther = arrest.isLocked && arrest.lockedByUserId !== user.userId;

  const people = [arrest.createdBy, arrest.modifiedBy, arrest.lockedByUserId, arrest.atTimeOfName?.lastCopiedByUserId]
    .filter((x): x is string => Boolean(x))
    .filter((x, i, all) => all.indexOf(x) === i)
    .sort();
  const { data: names } = useQuery(displayNamesQuery(people));
  const who = (id: string | null | undefined) =>
    id ? (id === user.userId ? 'you' : (names?.[id] ?? 'another user')) : undefined;
  // The record carries the holder's id; a refused Modify (409) names them too.
  const holderName =
    lock.problem?.problem.lockedBy?.displayName ?? (arrest.lockedByUserId ? names?.[arrest.lockedByUserId] : undefined);
  // With the holder's id, the banner takes a refusal's name, and the take-over it offers, only while the refusal names
  // the holder the record shows (lock take-over, #265).
  const holder = arrest.isLocked
    ? { isYou: arrest.lockedByUserId === user.userId, name: holderName, userId: arrest.lockedByUserId }
    : undefined;

  // Set at once, so a second save in the same frame (a double press of a confirmation) does not start.
  const savingNow = useRef(false);
  const unpicked = useUnpickedText<ArrestFormValues>();
  const save = async (values: ArrestFormValues) => {
    if (savingNow.current) return;
    if (unpicked.hold([{ id: `${formId}-charge-search`, label: 'Add a charge' }], values)) return;
    savingNow.current = true;
    setSaving(true);
    try {
      await saveOnce(values);
    } finally {
      savingNow.current = false;
      setSaving(false);
    }
  };
  const endOnConflict = () => {
    setBlocked('version-conflict');
    // The edit is over, as when the lock is lost: the lock goes (others may edit), Save and Modify go, the values
    // stay read only, and focus moves to the message, since the control that saved may be gone with edit mode.
    // Releasing reads the record again, so "Show the newest version" shows the newest.
    void lock.stopEditing();
    void queryClient.invalidateQueries({ queryKey: arrestKeys.all });
    focusWhenPresent(() => document.getElementById('arrest-version-conflict'));
  };
  const saveOnce = async (values: ArrestFormValues) => {
    // After a version conflict nothing is sent again from these values: only the newest version can be saved over.
    if (blocked === 'version-conflict') return;
    setSaveError(undefined);
    setUnplaced([]);
    setSaved(false);
    setBlocked(undefined);
    setLinkRefusal(undefined);
    setLinkConflicts([]);
    // The arrest and its linked incidents are read again now, together, so untouched fields, the staged links and the
    // primary are all reconciled with one newest read (never a cached read, or an empty list from a first load that
    // failed). Another user's change meanwhile (a new primary, another arrestee) is then kept, not undone.
    let latest: Arrest;
    let linkedIds: string[] = [];
    let chargesMoved = false;
    try {
      const readLinks = hasPermission(user, Permissions.incidentRead) && hasLinkChanges(links);
      const [fresh, linked, charges] = await Promise.all([
        queryClient.fetchQuery({ ...arrestQuery(arrest.id), staleTime: 0 }),
        readLinks ? queryClient.fetchQuery({ ...arrestIncidentsQuery(arrest.id), staleTime: 0 }) : Promise.resolve([]),
        links.charges ? queryClient.fetchQuery({ ...arrestChargesQuery(arrest.id), staleTime: 0 }) : undefined,
      ]);
      latest = fresh;
      // The whole list is sent, so it must have been changed from the charges the arrest has now.
      chargesMoved = Boolean(links.charges && charges && !sameLines(links.charges.base, fromRead(charges)));
      linkedIds = linked.map((l) => l.incidentId);
    } catch (e) {
      setSaveError(e);
      return;
    }
    if (chargesMoved) {
      endOnConflict();
      return;
    }
    const reconciled = reconcileLinks(links, latest, linkedIds);
    const built = toUpdateRequest(
      values,
      latest,
      startedNameId,
      (f) => Boolean(formState.dirtyFields[f]),
      { zone, modes },
      reconciled,
      editBase.current ?? null,
    );
    if (built.kind === 'arrestee-changed') {
      setBlocked('arrestee-changed');
      return;
    }
    if (built.kind === 'no-name') {
      setSaveError(new Error('Choose the arrestee before saving: an arrest needs a linked name.'));
      return;
    }
    try {
      const updated = await saveArrest(arrest.id, {
        ...built.body,
        officers: stagedOfficers ? toOfficersRequest(stagedOfficers) : null,
      });
      if (updated) queryClient.setQueryData(arrestKeys.detail(arrest.id), updated);
      // Another arrestee may be a juvenile, which marks the arrest (Juvenile): the line at its top says so.
      void queryClient.invalidateQueries({ queryKey: restrictionKeys.marks('arrests', arrest.id) });
      await queryClient.invalidateQueries({ queryKey: arrestKeys.all });
      // The version this save made, for the next save under the same lock: from the answer, or a 204's read after it.
      // Unknown (the read failed), the next save sends none, rather than a version this user's own save has already
      // replaced; the server refuses a save without one (400, 1.25 cleanup B), so the user reloads before saving again.
      let savedVersion: string | null = updated?.version ?? null;
      if (!updated) {
        try {
          savedVersion = (await queryClient.fetchQuery({ ...arrestQuery(arrest.id), staleTime: 0 })).version ?? null;
        } catch {
          savedVersion = null;
        }
      }
      // A 204 (a role that may save but not read) has no masked copy to show: a typed SSN is not kept on screen.
      reset(
        updated
          ? arrestValues(updated, zone)
          : built.body.nameId !== latest.nameId || built.body.refreshAtTimeOfName
            ? // A 204 after another arrestee was chosen, or the details copied again: those on screen are no longer the
              // arrest's, so they go.
              { ...values, ...blankSnapshot }
            : { ...values, sSsn: values.sSsnMode === 'replace' ? '' : values.sSsn },
        savedVersion,
      );
      // The arrestee just saved (a 204 has no arrest to read it from, and `arrest` is the read before the save).
      setStartedNameId(updated?.nameId ?? built.body.nameId);
      setLinks(noLinks);
      lineCheck.clear();
      setStagedOfficers(null);
      // Only now: a save that failed or stopped sent nothing, so no unlink was "not sent".
      setLinkConflicts(reconciled.primaryConflicts);
      setSaved(true);
    } catch (e) {
      // Someone else saved since this edit began (their save came while this user's lock had lapsed).
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
        endOnConflict();
        return;
      }
      // An incident waiting for supervisor review refuses link changes (#250), and so may a voided or archived one:
      // shown on the incidents, all kept. Elsewhere (the arrest itself, or no Incidents section to show it on) it is
      // the save's own error.
      if (
        e instanceof ApiProblem &&
        e.code !== undefined &&
        hasPermission(user, Permissions.incidentRead) &&
        linkOnlyCodes.includes(e.code)
      ) {
        setLinkRefusal(e);
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(
        refuseLines(e, chargeLines).rest,
        form,
        (name) => arrestServerFields[serverFieldKey(name)],
      );
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
        // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
        setSaveError(e);
      }
    }
  };

  const submit = handleSubmit(
    async (values) => {
      // The charges are held beside the form: checked with it, so every field that needs attention is said at once.
      if (!lineCheck.check()) {
        setFailedSubmits((n) => n + 1);
        return;
      }
      // A saved number cleared is not generated again: the server generates one on create only.
      if (arrest.arrestNum && !values.arrestNum.trim() && formState.dirtyFields.arrestNum) {
        setConfirmBlankNumber(true);
        return;
      }
      await save(values);
    },
    () => {
      lineCheck.check();
      setFailedSubmits((n) => n + 1);
    },
  );

  const stagedPrimaryLabel = (() => {
    const id = links.primaryIncidentId;
    if (!id) return undefined;
    const added = links.addIncidents.find((i) => i.id === id);
    if (added) return added.incidentNum || `Incident ${added.recordNumber}`;
    const l = linkedIncidents.data?.find((x) => x.incidentId === id);
    return l ? l.incidentNum || `Incident ${l.incidentRecordNumber}` : undefined;
  })();

  const [confirmRelease, setConfirmRelease] = useState(false);
  // What is typed in the NIBRS section and not saved there: its fields go under this lock (Release asks first), and
  // leaving the screen asks for those or a state's answer being typed.
  const [nibrsDraft, setNibrsDraft] = useState<NibrsDraft>({ fields: false, any: false });
  const dirty =
    formState.isDirty ||
    stagedOfficers !== null ||
    hasLinkChanges(
      links,
      linkedIncidents.data?.map((l) => l.incidentId),
      arrest,
    );
  const release = async () => {
    if (dirty || nibrsDraft.fields) {
      setConfirmRelease(true);
      return;
    }
    // Nothing that would still change the arrest, but staging a newer read made a no-op may remain: it goes too, so
    // read mode and the next Modify do not show it.
    setLinks(noLinks);
    setLinkConflicts([]);
    setLinkRefusal(undefined);
    lineCheck.clear();
    setStagedOfficers(null);
    await lock.stopEditing();
  };
  const showNewest = () => {
    reset(defaults, arrest.version ?? null);
    setStartedNameId(arrest.nameId);
    setBlocked(undefined);
    setLinks(noLinks);
    setLinkConflicts([]);
    setLinkRefusal(undefined);
    lineCheck.clear();
    setStagedOfficers(null);
  };

  // Another arrestee: their snapshot is copied by the server on save, so edits to the current one are discarded
  // first, with the user's word when there are any.
  const [pendingArrestee, setPendingArrestee] = useState<{ id: string; label: string }>();
  const snapshotDirty = snapshotFields.some((f) => formState.dirtyFields[f]);
  const chooseArrestee = (name: { id: string; label: string }): 'staged' | 'same' | 'asking' => {
    if (name.id === arrest.nameId) {
      stageLinks((l) => ({ ...l, arrestee: undefined }));
      return 'same';
    }
    if (snapshotDirty) {
      setPendingArrestee(name);
      return 'asking';
    }
    stageLinks((l) => ({ ...l, arrestee: name, refreshSnapshot: undefined }));
    return 'staged';
  };
  // "Copy from the name record": the server copies the details afresh on save, so edits to them are discarded first,
  // with the user's word when there are any.
  const [pendingCopy, setPendingCopy] = useState(false);
  const copyFromName = (): 'staged' | 'asking' => {
    if (snapshotDirty) {
      setPendingCopy(true);
      return 'asking';
    }
    stageLinks((l) => ({ ...l, refreshSnapshot: true }));
    return 'staged';
  };
  const discardSnapshotEdits = () => {
    for (const f of snapshotFields) form.resetField(f, { defaultValue: baseline[f] });
  };

  // Modify on an approved arrest report asks why first (#501, as an incident report's 1.1 PR 3): the server says so
  // (`modifyNeedsAmendment`), and the reason opens an amendment that takes the lock in place of the plain acquire. The
  // banner's Modify and the shortcut both go through here.
  const [askAmendment, setAskAmendment] = useState(false);
  const askingModify = useRef(false);
  const modify = async () => {
    if (askingModify.current) return;
    askingModify.current = true;
    let needsReason: boolean;
    try {
      // Asked of the server now, not of the review on screen, which may not have loaded, may have failed, or may be out
      // of date (an amendment of this user's that is still open needs no new reason; one that lapsed does).
      const fresh = await queryClient.fetchQuery({ ...arrestReviewQuery(arrest.id), staleTime: 0, retry: false });
      needsReason = fresh.actions.modifyNeedsAmendment;
    } catch {
      // The review could not be read: the plain lock is tried, and the server's refusal opens the dialog if needed.
      needsReason = false;
    } finally {
      askingModify.current = false;
    }
    if (needsReason) {
      setAskAmendment(true);
      return;
    }
    // The server may still say a reason is needed (approved meanwhile, or the user's amendment lapsed since the review
    // was read): its refusal opens the dialog rather than leave the user to press Modify again.
    let amendmentRequired = false;
    const editingNow = await lock.startEditing(async () => {
      try {
        return await arrestLockRoutes(arrest.id).acquire();
      } catch (error) {
        amendmentRequired = error instanceof ApiProblem && error.code === arrestAmendmentRequiredCode;
        throw error;
      }
    });
    if (!editingNow && amendmentRequired) {
      void queryClient.invalidateQueries({ queryKey: arrestKeys.review(arrest.id) });
      setAskAmendment(true);
    }
  };
  // ?modify=1 (the create screen's hand-over, and the classic arrest address's ?autoModify=true since classic retirement
  // B11): Modify once, when the arrest can be edited and nobody else holds it. Through Modify, so an approved report asks
  // why first, as the button does.
  const modifyOnArrival = useEffectEvent(() => void modify());
  const [autoStarted, setAutoStarted] = useState(false);
  useEffect(() => {
    if (autoModify && !autoStarted && canEdit && !heldByOther && lock.mode === 'view') {
      setAutoStarted(true);
      modifyOnArrival();
    }
  }, [autoModify, autoStarted, canEdit, heldByOther, lock.mode]);
  const focusFormAfterAmendment = useRef(false);
  useEffect(() => {
    if (!editing || !focusFormAfterAmendment.current) return;
    focusFormAfterAmendment.current = false;
    // The dialog closed and the Modify button that opened it is gone: focus goes to the form, as after a take-over.
    focusAfterDialog(() => firstEditableField(formId));
  }, [editing]);
  const amend = async (reason: string) => {
    let refusal: unknown;
    focusFormAfterAmendment.current = true;
    const editingNow = await lock.startEditing(async () => {
      try {
        return await startArrestAmendment(arrest.id, reason);
      } catch (error) {
        refusal = error;
        throw error;
      }
    });
    if (!editingNow) focusFormAfterAmendment.current = false;
    // The review now lists the amendment, or the refusal changed what Modify needs.
    void queryClient.invalidateQueries({ queryKey: arrestKeys.review(arrest.id) });
    // A refused reason stays in the dialog, on its field, and a failure to get an answer (offline, 429, 5xx) leaves the
    // dialog open, with the reason, to send it again; any other refusal (the lock is held, the report is no longer
    // approved) is the banner's to show.
    const unanswered = refusal !== undefined && (!(refusal instanceof ApiProblem) || isTransient(refusal));
    if (!editingNow && (unanswered || (refusal instanceof ApiProblem && refusal.code === ProblemCodes.validation)))
      throw refusal;
    setAskAmendment(false);
  };

  const bindings = useShortcuts({
    new: mayWrite && !editing ? () => void navigate({ to: '/arrests/new', search: {} }) : undefined,
    // Also while someone else holds the lock: the server's refusal names them and says whether a take-over is offered.
    modify: mayModify && !editing && !lock.takenOver ? () => void modify() : undefined,
    save: editing && !formState.isSubmitting && !saving ? () => void submit() : undefined,
    release: editing && !formState.isSubmitting && !saving ? () => void release() : undefined,
  });

  // Leaving with unsaved edits asks first, also after the lock lapsed or was lost (the values wait for Modify again).
  // After a version conflict the edit is over but its values are kept to copy: leaving asks first, as after a lost lock.
  const unsaved =
    dirty && (editing || lock.mode === 'lapsed' || lock.mode === 'lost' || blocked === 'version-conflict');
  const [confirmNewest, setConfirmNewest] = useState(false);
  // The message and its button go once the newest version is shown: focus goes to the Details heading, where the
  // form starts again, never to the page body.
  const showNewestHere = () => {
    showNewest();
    focusWhenPresent(() => document.getElementById('arrest-sec-details'));
  };
  const blocker = useUnsavedGuard(unsaved || nibrsDraft.any);

  const snapshot = arrest.atTimeOfName;
  const arresteeName = snapshot
    ? [snapshot.lastOrBusinessName, [snapshot.firstName, snapshot.middleName].filter(Boolean).join(' ')]
        .filter(Boolean)
        .join(', ')
    : arrest.suspectName;
  const title = arresteeName || `Arrest #${arrest.recordNumber}`;
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const when = (utc: string) => formatInstant(utcInstant(utc), zone, clock);
  const arrestedAtText = formatWallClock(arrest.arrestedAt, arrest.arrestedAtZone, clock, arrest.arrestedAtTimeUnknown);
  // The time was recorded in another zone than the agency's now: the field says which, until it is changed.
  const otherZone = arrest.arrestedAtTimeUnknown
    ? undefined
    : otherZoneLabel(arrest.arrestedAtZone, zone, arrest.arrestedAtTimeZoneId);
  const repeated = typed ? resolveLocal(typed, zone)?.kind === 'ambiguous' : false;
  // An untouched time is kept as stored, so the choice is asked only for a typed time or one stored with its choice.
  const askChoice =
    editing &&
    repeated &&
    (settings.ambiguousLocalTime ?? 'Ask') === 'Ask' &&
    (typed !== baseline.arrestedAt || baseline.arrestedAtChoice !== undefined);
  // The record types around the arrest this user may read: /auth/me leaves out the permissions of a module the agency
  // has switched off, so a switched-off module reads as not permitted too.
  const can = {
    names: hasPermission(user, Permissions.nameRead),
    incidents: hasPermission(user, Permissions.incidentRead),
    locations: hasPermission(user, Permissions.locationRead),
    charges: hasPermission(user, Permissions.chargeRead),
    narratives: hasPermission(user, Permissions.recordsRead),
  };
  const time = { zone, clock };
  const modifiedBy = who(arrest.modifiedBy);
  const lastCopied = snapshot?.lastCopiedAtUtc
    ? `${when(snapshot.lastCopiedAtUtc)}${who(snapshot.lastCopiedByUserId) ? ` by ${who(snapshot.lastCopiedByUserId)}` : ''}`
    : undefined;

  // Supervisor review (roadmap 1.1 PR 7): shown only where the agency reviews arrest reports, or it was reviewed. An
  // approval with nothing left to do stays in its place below who, what, when and where; any other stands above them
  // (owner, 24 December 2026). Once used up there it stays for the visit, so nothing open in it closes.
  const [reviewUsedAbove, setReviewUsedAbove] = useState(false);
  const reviewBelow = isSettledReview(review) && !editing && !reviewUsedAbove;
  const reviewPanel = (
    <ArrestReviewPanel
      arrest={arrest}
      held={editing || lock.mode === 'acquiring' || dirty || blocked !== undefined || heldByOther}
      zone={zone}
      clock={clock}
      onUse={() => !reviewBelow && setReviewUsedAbove(true)}
    />
  );

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/arrests" search={{}}>
              Arrests
            </Link>
          </li>
          <li aria-current="page">Arrest #{arrest.recordNumber}</li>
        </ol>
      </nav>
      <ArrestHeader
        arrest={arrest}
        user={user}
        settings={settings}
        name={arresteeName || undefined}
        arrestedAt={arrestedAtText}
        meta={
          <>
            <span>{arrest.arrestNum ? `Arrest number ${arrest.arrestNum}` : 'No arrest number'}</span>
            <StatusBadge status={arrest.status} />
            {arrest.isFinalized && <span className={styles.final}>Final</span>}
            {arrest.isLocked && <LockBadge isYou={arrest.lockedByUserId === user.userId} holder={holderName} />}
            <RestrictionsPanel type="arrests" id={arrest.id} noun="arrest" recordKey={arrestKeys.detail(arrest.id)} />
          </>
        }
        actions={
          <>
            {/* Not for a copy of an arrest deleted elsewhere: the route answers 404. */}
            {!(refreshError instanceof ApiProblem && refreshError.code === ProblemCodes.notFound) && (
              <PrintReportButton
                user={user}
                readPermission={Permissions.arrestRead}
                print={printArrestReport(arrest.id)}
                fallbackName={`arrest-${arrest.recordNumber}.pdf`}
                hasUnsavedChanges={editing && dirty}
              />
            )}
            {/* GetRecordRelationshipsQuery needs records.read, which a customised role may leave out. */}
            {hasPermission(user, Permissions.recordsRead) && (
              <Link
                className={styles.secondaryLink}
                to="/arrests/by-number/$recordNumber/relationships"
                params={{ recordNumber: String(arrest.recordNumber) }}
              >
                <Network aria-hidden="true" />
                Related records
              </Link>
            )}
          </>
        }
        // Above the four cells, at full size, as on an incident: a lock or a review is read before what the arrest says.
        notices={
          <>
            {refreshError !== null && refreshError !== undefined && (
              <ProblemMessage
                error={refreshError}
                action={
                  refreshError instanceof ApiProblem && refreshError.code === ProblemCodes.notFound
                    ? 'This arrest is no longer there (deleted, or out of your agency). What is on screen is the last copy read'
                    : 'Could not refresh the arrest. What is on screen is the last copy read'
                }
              />
            )}
            {createdNotice && handover && (
              <StatusMessage kind="success" dismissible onDismiss={() => setCreatedNotice(false)}>
                Arrest #{handover.recordNumber} created.
                {handover.from && (
                  <>
                    {' '}
                    <Link to="/incidents/$incidentId" params={{ incidentId: handover.from.id }}>
                      Back to incident {handover.from.label}
                    </Link>
                  </>
                )}
                {handover.dropped.length > 0 &&
                  ` Not linked, because they were not found in your agency: ${handover.dropped
                    .map((i) => i.incidentNum || `Incident ${i.recordNumber}`)
                    .join(', ')}.`}
              </StatusMessage>
            )}
            {handover?.unsaved && unsavedShown && (
              <ProblemMessage
                error={handover.unsaved.problem}
                action={`Arrest #${handover.recordNumber} was created, but its arrest type and charges are not saved yet. Save to add them`}
                onDismiss={() => setUnsavedShown(false)}
              />
            )}
            {custodyUnsaved && (
              <StatusMessage kind="warning" dismissible onDismiss={() => setCustodyUnsaved(false)}>
                Where the person went is not saved yet.{' '}
                <a href="#arrest-sec-custody" onClick={focusCustody}>
                  Save it under Custody
                </a>
                .
              </StatusMessage>
            )}
            {saved && linkConflicts.length === 0 && (
              <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
                Saved.
              </StatusMessage>
            )}
            {saved && linkConflicts.length > 0 && (
              <StatusMessage kind="warning" dismissible onDismiss={() => setSaved(false)}>
                Saved, except one change: an incident you were unlinking is now the primary incident, so it stays
                linked. The Incidents section marks it.
              </StatusMessage>
            )}
            {saveError !== undefined && (
              <ProblemMessage
                error={saveError}
                action="Could not save the arrest"
                onDismiss={() => setSaveError(undefined)}
              />
            )}
            {blocked === 'arrestee-changed' && (
              <StatusMessage kind="error" title="The arrestee changed while you were editing">
                Another user linked this arrest to {arrest.suspectName ?? 'another person'}. Your changes to the
                arrestee details were made for the person you started with, so they were not saved.{' '}
                <Button variant="quiet" onPress={showNewestHere}>
                  Show the newest version
                </Button>
              </StatusMessage>
            )}
            {blocked === 'version-conflict' && (
              <div id="arrest-version-conflict" tabIndex={-1}>
                {/* Not "by another user": the same user may have saved it in another tab. */}
                <StatusMessage kind="error" title="This arrest changed since you began editing">
                  It was saved again after you began editing, so your changes were not saved. They stay below, read
                  only, so you can copy them.{' '}
                  {/* Discarding what was typed asks first, as Show the newest version does after a lost lock. */}
                  <Button variant="quiet" onPress={() => (dirty ? setConfirmNewest(true) : showNewestHere())}>
                    Show the newest version
                  </Button>
                </StatusMessage>
              </div>
            )}
            {!mayWrite && <StatusMessage kind="info">You can read this arrest but not edit it.</StatusMessage>}
            {mayWrite && !editableStatuses.includes(arrest.status) && (
              <StatusMessage kind="info">
                This arrest is {arrest.status.toLowerCase()}, so it can no longer be edited.
              </StatusMessage>
            )}
            {mayWrite && editableStatuses.includes(arrest.status) && awaitingReview && (
              <StatusMessage kind="info">
                This arrest report is waiting for review, so it can&rsquo;t be edited until it is approved, returned or
                withdrawn.
              </StatusMessage>
            )}
            {mayWrite && editableStatuses.includes(arrest.status) && !arrest.nameId && !links.arrestee && (
              <StatusMessage kind="warning">
                This arrest has no linked name, so it cannot be saved until one is chosen.{' '}
                {canChooseArrestee
                  ? 'Choose the arrestee in Modify.'
                  : 'Your role cannot search names, so someone who can must choose the arrestee.'}
              </StatusMessage>
            )}

            {!reviewBelow && reviewPanel}
            <LockBanner
              form={formId}
              lock={lock}
              holder={holder}
              canEdit={mayModify}
              isSaving={formState.isSubmitting || saving}
              onModify={() => void modify()}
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

      <AmendmentReasonDialog isOpen={askAmendment} onCancel={() => setAskAmendment(false)} onConfirm={amend} />
      {mayWrite && editableStatuses.includes(arrest.status) && (
        <ArrestReadiness
          arrestId={arrest.id}
          targets={{
            Arrestee: [arresteeSearchId, 'arrest-sec-details'],
            ArrestDate: [fieldId(formId, 'arrestedAt'), 'arrest-sec-details'],
            ArrestType: [fieldId(formId, 'arrestTypeId'), 'arrest-sec-details'],
            // The actions card is absent while editing, under review, or for a role with no action: the details card always is.
            Finalized: ['arrest-sec-actions', 'arrest-sec-details'],
          }}
        />
      )}

      <ErrorSummary
        formId={formId}
        errors={{ ...formState.errors, ...lineCheck.summary.errors } as FieldErrors<ArrestFormValues>}
        labels={{ ...arrestLabels, ...lineCheck.summary.labels }}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={styles.layout}>
        <div className={styles.column}>
          {/* The arrestee's warrants first (roadmap 1.16, D29): the one on screen, a staged one included; serving one
              with this arrest once it is finalized. Outside the arrest's form: a service is saved by itself. */}
          <ArrestWarrants
            nameId={links.arrestee?.id ?? arrest.nameId}
            arrest={{
              id: arrest.id,
              recordNumber: arrest.recordNumber,
              isFinalized: arrest.isFinalized,
              nameId: arrest.nameId,
              arrestedAtUtc: arrest.arrestedAtUtc,
              arrestedAt: arrest.arrestedAt,
              arrestedAtTimeUnknown: arrest.arrestedAtTimeUnknown,
            }}
          />
          <Form id={formId} label="Arrest" onSubmit={(e) => void submit(e)} className={styles.column}>
            <section className={styles.card} aria-labelledby="arrest-sec-details">
              <h2 id="arrest-sec-details" className={styles.cardTitle} tabIndex={-1}>
                Details
              </h2>
              <div className={styles.grid}>
                <FormTextField
                  formId={formId}
                  control={control}
                  name="arrestNum"
                  label="Arrest number"
                  isReadOnly={!changeable}
                  maxLength={50}
                  mono
                  description={editing ? 'A cleared number is not generated again.' : undefined}
                />
                {editing ? (
                  <FormDateTimeField
                    formId={formId}
                    control={control}
                    name="arrestedAt"
                    label="Arrested at"
                    timeZone={zone}
                    isRequired={!arrest.arrestedAtTimeUnknown}
                    recordedIn={otherZone ? { value: baseline.arrestedAt, zone: otherZone } : undefined}
                    description={
                      arrest.arrestedAtTimeUnknown
                        ? `Recorded as ${formatWallDate(arrest.arrestedAt)}, time of day unknown. Leave it empty to keep that; a new date needs a time.`
                        : otherZone && recordedInAnotherZone(otherZone)
                    }
                  />
                ) : (
                  <TextField
                    label="Arrested at"
                    value={arrestedAtText}
                    isReadOnly
                    description={arrest.arrestedAtTimeUnknown ? 'Date only; time of day unknown.' : undefined}
                  />
                )}
                {askChoice && <ChoiceField control={control} />}
                <PicklistField
                  formId={formId}
                  control={control}
                  name="arrestTypeId"
                  label="Arrest type"
                  picklist={ArrestPicklists.arrestType}
                  isReadOnly={!changeable}
                  loadedId={baseline.arrestTypeId}
                  isRequired={typeNeededToSave}
                  help={arrestTypeHelp}
                  description={
                    changeable && arrestTypeRequired && !arrest.isFinalized && !typedType
                      ? arrestTypeDraftWarning
                      : undefined
                  }
                />
                <StopQuestion
                  formId={formId}
                  control={control}
                  name="fromMotorVehicleStop"
                  isReadOnly={!changeable}
                  className={styles.wide}
                />
              </div>
              {/* A record type the user cannot read is not shown at all, not as "None": that would be a false
                  statement about the arrest (the rule for every screen, 2026-11-26). */}
              <dl className={styles.facts}>
                {can.names && (
                  <>
                    <dt>Arrestee</dt>
                    <Dd>
                      <ArresteePicker
                        current={{
                          id: arrest.nameId,
                          label: arrest.suspectName,
                          recordNumber: arrest.nameRecordNumber,
                        }}
                        staged={links.arrestee}
                        editing={changeable}
                        onChoose={chooseArrestee}
                        onUndo={() => stageLinks((l) => ({ ...l, arrestee: undefined }))}
                        keepStaged={() => {
                          const { arrestee, refreshSnapshot } = links;
                          return () => stageLinks((l) => ({ ...l, arrestee, refreshSnapshot }));
                        }}
                        onActivity={lock.noteActivity}
                      />
                    </Dd>
                  </>
                )}
                {can.incidents && (
                  <>
                    <dt>Primary incident</dt>
                    <Dd>
                      {links.primaryIncidentId ? (
                        // Another primary staged in the Incidents section: said here too, until the save.
                        <span>
                          {stagedPrimaryLabel ?? 'Another incident'}
                          <span className={styles.tag}>Becomes the primary on save</span>
                        </span>
                      ) : arrest.primaryIncidentId ? (
                        <Link to="/incidents/$incidentId" params={{ incidentId: arrest.primaryIncidentId }}>
                          {arrest.primaryIncidentNum || `Incident ${arrest.primaryIncidentRecordNumber ?? ''}`}
                        </Link>
                      ) : (
                        <StandIn>None</StandIn>
                      )}
                    </Dd>
                  </>
                )}
                {can.locations && !changeable && (
                  <>
                    <dt>Location</dt>
                    <Dd>
                      <ArrestLocation id={location.value || null} />
                    </Dd>
                  </>
                )}
              </dl>
              {can.locations && changeable && (
                // Typing in the location search renews the lock, as the charge search does: it is not a form field.
                <div onInputCapture={lock.noteActivity}>
                  <LocationPicker
                    id={fieldId(formId, 'locationId')}
                    value={location.value || null}
                    onChange={(id) => location.onChange(id ?? '')}
                    canRead={can.locations}
                    canCreate={hasPermission(user, Permissions.locationWrite) && can.locations}
                    canReadPicklists={hasPermission(user, Permissions.picklistRead)}
                    agencyState={settings.state}
                    error={formState.errors.locationId?.message}
                    takesRecent
                    saved={formState.defaultValues?.locationId}
                  />
                </div>
              )}
              {changeable && <p className={styles.asideNote}>Saved with the arrest.</p>}
            </section>

            <OfficersSection
              parts={arrestOfficerParts}
              officers={stagedOfficers ?? fromRecord(arrest.officers)}
              editing={changeable}
              me={{ userId: user.userId ?? '', name: user.displayName ?? 'You' }}
              onChange={(next) => {
                lock.noteActivity();
                setStagedOfficers(next);
              }}
            />

            <SnapshotSection
              formId={formId}
              control={control}
              isReadOnly={!changeable || Boolean(links.arrestee)}
              loaded={baseline}
              replacedBy={links.arrestee?.label}
              copy={{
                // The server copies under name.read; a staged arrestee is copied anyway.
                offered: changeable && can.names && !links.arrestee,
                // Its undo, like every staged control, only while the edit is open.
                editable: changeable,
                staged: Boolean(links.refreshSnapshot) && !links.arrestee,
                onCopy: copyFromName,
                onUndo: () => stageLinks((l) => ({ ...l, refreshSnapshot: undefined })),
              }}
              snapshot={snapshot}
              arrestedOn={typed && resolveLocal(typed, zone) ? typed : arrest.arrestedAt}
              name={{ id: arrest.nameId, recordNumber: arrest.nameRecordNumber }}
              lastCopied={lastCopied}
              canReadNames={can.names}
              canReadLocations={can.locations}
            />
          </Form>
          {/* No action runs over edits not saved: also after a lapsed or lost lock, or a version conflict, while the
              values wait on screen. */}
          <ArrestActions
            arrest={arrest}
            user={user}
            editing={editing || lock.mode === 'acquiring' || dirty || blocked !== undefined}
            heldByOther={heldByOther}
          />
          {reviewBelow && reviewPanel}
          {can.charges && (
            <ArrestChargeLines
              formId={formId}
              lines={chargeLines}
              base={links.charges?.base ?? savedLines}
              editing={changeable}
              onChange={(lines) => stageLinks((l) => stageCharges(l, l.charges?.base ?? savedLines, lines))}
              arrestedOn={arrestedOn}
              errors={lineCheck.errors}
              time={time}
              numbers={chargeNumbers}
              isPending={linkedCharges.isPending}
              error={linkedCharges.error}
              onActivity={lock.noteActivity}
            />
          )}
          {/* The booking and tracking numbers (post-MVP item 5): saved by themselves, without the lock, also once the
              arrest is closed or approved (D4). */}
          {unlessDeleted(queryClient, arrest.id)() && (
            <ArrestTracking
              arrestId={arrest.id}
              lines={linkedCharges.data ? savedLines : undefined}
              mayChange={mayWrite && arrest.status !== 'Archived'}
              settings={settings}
            />
          )}
          {/* What became of the person (arrest to court PR 4): as the numbers are, saved by itself (D12). */}
          {unlessDeleted(queryClient, arrest.id)() && (
            <ArrestCustody
              arrestId={arrest.id}
              mayChange={mayWrite && arrest.status !== 'Archived'}
              settings={settings}
              unsaved={handover?.unsavedCustody}
              onSaved={() => setCustodyUnsaved(false)}
            />
          )}
          {/* The probable cause affidavit (post-MVP item 12, PR 2): saved by itself, whatever the arrest's lock and review say. */}
          {can.narratives && unlessDeleted(queryClient, arrest.id)() && (
            <AffidavitSection
              arrestId={arrest.id}
              user={user}
              settings={settings}
              arrestingOfficerId={arrest.officers?.find((o) => o.role === 'Arresting')?.userId}
              hasUnsavedChanges={dirty}
            />
          )}
          {/* Where the agency's rules send it (roadmap 1G.0 PR 14): nothing where none is for it. */}
          {unlessDeleted(queryClient, arrest.id)() && <ArrestSending arrestId={arrest.id} />}
          {/* The motor vehicle stop it came from (roadmap 1.17, A5), where the agency's state asks for a stop's data. */}
          {unlessDeleted(queryClient, arrest.id)() && (
            <StopOnRecord
              record={{
                type: 'Arrest',
                id: arrest.id,
                fromMotorVehicleStop: arrest.fromMotorVehicleStop ?? null,
                stopDataMissing: arrest.stopDataMissing ?? false,
                // An arrest holds no vehicle.
                needs: { time: arrest.arrestedAtTimeUnknown, place: !arrest.locationId, vehicle: true },
                day: wallClockParts(arrest.arrestedAt)?.date,
                hasCharges: (linkedCharges.data?.length ?? 0) > 0,
                officer: answeringOf(fromRecord(arrest.officers))?.name,
                // As RecordStopContact asks (StopDataCommands.DriverAsync).
                blocked:
                  arrest.atTimeOfName?.nameType === 'Business'
                    ? 'The arrest names a business, which cannot be the driver of a stop.'
                    : !arrest.atTimeOfName && !arrest.nameId
                      ? 'Choose the arrestee first: they are the stop’s driver.'
                      : undefined,
              }}
              settings={settings}
              isEditing={editing}
            />
          )}
          {can.incidents && (
            <IncidentLinks
              arrest={arrest}
              time={time}
              editing={changeable}
              staged={links}
              onActivity={lock.noteActivity}
              onStage={(next) => {
                stageLinks(next);
                // A refusal was about what was staged then; once that changes it no longer describes the screen.
                setLinkRefusal(undefined);
              }}
              conflicts={linkConflicts}
              refusal={linkRefusal}
            />
          )}
          {/* The photos (classic retirement B11; the classic page's MugshotGallery): withheld without records.read, which
              the gallery and the images need. Each change is saved at once, under the lock, while the arrest is edited. */}
          {can.narratives && (
            <RecordPhotos
              owner={{ kind: 'arrest', id: arrest.id }}
              gallery={photosQuery({ kind: 'arrest', id: arrest.id })}
              refreshes={[
                { queryKey: [...arrestKeys.all, 'list'] },
                { queryKey: arrestKeys.detail(arrest.id), exact: true },
              ]}
              headingId="arrest-sec-photos"
              classes={{ card: styles.card, cardTitle: styles.cardTitle }}
              title={title}
              timeZoneId={zone}
              // As Modify is offered (an editable status, no review pending, no version conflict), and not after a
              // take-over: the server's MugshotOwnerRules decide the rest.
              canChange={hasPermission(user, Permissions.recordsWrite) && mayModify && !lock.takenOver}
              editing={changeable}
              onActivity={lock.noteActivity}
              enabled={unlessDeleted(queryClient, arrest.id)}
            />
          )}
          {/* NIBRS (roadmap 1.2; classic retirement B11, as the citation's B6): the arrestee fields and the incidents'
              switches change while the arrest is edited, each sent at once; the state's answers take no lock. A deleted
              arrest has none. */}
          {unlessDeleted(queryClient, arrest.id)() && (
            <section className={styles.card} aria-labelledby="sec-nibrs">
              <h2 id="sec-nibrs" className={styles.cardTitle} tabIndex={-1}>
                NIBRS
              </h2>
              <ArresteeNibrsSection
                owner={arrestNibrsOwner(
                  arrest.id,
                  user,
                  unlessDeleted(queryClient, arrest.id),
                  mayModify && !lock.takenOver,
                )}
                user={user}
                settings={settings}
                editing={changeable}
                onActivity={lock.noteActivity}
                onDraft={setNibrsDraft}
              />
            </section>
          )}
          {/* Outside the arrest's form: a narrative is saved by itself, under its own lock. */}
          {can.narratives && (
            <section className={styles.card} aria-labelledby="arrest-sec-narratives">
              <h2 id="arrest-sec-narratives" tabIndex={-1} className={styles.cardTitle}>
                Narratives
              </h2>
              <NarrativesSection
                owner={arrestNarrativeOwner(arrest.id, user, queryClient, {
                  // Not while it waits for review: Modify isn't offered then, so the card mustn't point to it.
                  mayChange: (mayModify || hasEdited) && !awaitingReview,
                  isEditing: editing && editableStatuses.includes(arrest.status),
                  onActivity: lock.noteActivity,
                })}
                user={user}
                settings={settings}
                addTitleId="arrest-narrative-add-title"
                headingId="arrest-sec-narratives"
              />
            </section>
          )}
          {/* Files (roadmap 1.8): withheld, not shown empty, without records.read. Changed only in Modify (A12). */}
          {can.narratives && (
            <section className={styles.card} aria-labelledby="arrest-sec-attachments">
              <h2 id="arrest-sec-attachments" tabIndex={-1} className={styles.cardTitle}>
                Attachments
              </h2>
              <AttachmentsSection
                owner={arrestAttachmentOwner(arrest.id, user, {
                  isEditing: editing && editableStatuses.includes(arrest.status),
                  offersModify: mayModify && !editing,
                  onActivity: lock.noteActivity,
                  enabled: unlessDeleted(queryClient, arrest.id),
                })}
                user={user}
                settings={settings}
                headingId="arrest-sec-attachments"
              />
            </section>
          )}
        </div>

        <aside className={styles.card} aria-labelledby="arrest-facts-title">
          <h2 id="arrest-facts-title" className={styles.cardTitle}>
            Record
          </h2>
          <dl className={styles.facts}>
            <dt>Record #</dt>
            <Dd className={styles.mono}>{arrest.recordNumber}</Dd>
            <dt>Status</dt>
            <Dd>
              {arrest.status}
              {arrest.isFinalized ? ', final' : ''}
            </Dd>
            <dt>Created</dt>
            <Dd>
              {when(arrest.createdAtUtc)}
              {who(arrest.createdBy) && <span className={styles.by}> by {who(arrest.createdBy)}</span>}
            </Dd>
            {modifiedBy && (
              <>
                <dt>Updated</dt>
                <Dd>
                  {when(arrest.updatedAtUtc)}
                  <span className={styles.by}> by {modifiedBy}</span>
                </Dd>
              </>
            )}
          </dl>
        </aside>
      </div>

      <UnpickedTextDialog
        unpicked={unpicked}
        confirmLabel="Save without it"
        onProceed={(values) => {
          // A lock that lapsed while the question was open: nothing is sent without it.
          if (lock.mode === 'editing') void save(values);
        }}
      />
      <ConfirmDialog
        isOpen={confirmBlankNumber}
        title="Save without an arrest number?"
        confirmLabel="Save without a number"
        onCancel={() => setConfirmBlankNumber(false)}
        onConfirm={() => {
          setConfirmBlankNumber(false);
          void save(form.getValues());
        }}
      >
        This arrest will have no arrest number. A blank number is generated only when an arrest is created.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={pendingArrestee !== undefined}
        title="Change the arrestee?"
        confirmLabel="Discard and change"
        onCancel={() => setPendingArrestee(undefined)}
        onConfirm={() => {
          discardSnapshotEdits();
          stageLinks((l) => ({ ...l, arrestee: pendingArrestee, refreshSnapshot: undefined }));
          setPendingArrestee(undefined);
        }}
      >
        Your changes to the arrestee details will be discarded. {pendingArrestee?.label}&rsquo;s details are copied from
        the name record when you save.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={pendingCopy}
        title="Discard your changes to the arrestee's details?"
        confirmLabel="Discard and copy"
        onCancel={() => setPendingCopy(false)}
        onConfirm={() => {
          discardSnapshotEdits();
          stageLinks((l) => ({ ...l, refreshSnapshot: true }));
          setPendingCopy(false);
          // The copy button goes with the staged copy: focus moves to the button that undoes it.
          focusWhenPresent(() => document.getElementById(keepSnapshotId(formId)));
        }}
      >
        Your changes to the arrestee details will be discarded. The details are copied again from the name record when
        you save.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmNewest}
        title="Discard your changes?"
        confirmLabel="Discard and show the newest"
        onCancel={() => setConfirmNewest(false)}
        onConfirm={() => {
          setConfirmNewest(false);
          showNewestHere();
        }}
      >
        Showing the newest version replaces the changes you typed. Copy anything you want to keep first.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel="Discard and release"
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          showNewest();
          void lock.stopEditing();
        }}
      >
        Releasing the lock without saving loses the changes you made.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        You have unsaved changes to this arrest. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

/** "Which 1:30?": the two times a repeated hour has, when the agency asks (AmbiguousLocalTime = Ask). */
function ChoiceField({ control }: { control: Control<ArrestFormValues> }) {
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

/** As the Blazor RecordNotFound: say so, and lead back to the list. */
function ArrestNotFound({ onRetry }: { onRetry?: () => void }) {
  useEffect(() => {
    document.title = 'Arrest not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Arrests"
        title="Arrest not found"
        meta={
          onRetry
            ? 'This arrest was deleted here. If it has been restored since, try again.'
            : 'There is no arrest at this address, or it is not in your agency.'
        }
      />
      <OtherAgencyHint />
      <div className={styles.linkRow}>
        {onRetry && <Button onPress={onRetry}>Try again</Button>}
        <Link to="/arrests" search={{}}>
          Back to arrests
        </Link>
      </div>
    </>
  );
}

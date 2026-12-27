// One incident, read and edited under its lock: the reference screen for forms, locks and server errors
// (Documents/specs/frontend-shell.md), growing to parity with the Blazor incident page in the slices of
// Documents/specs/web-incidents.md. Details, offenses, the lifecycle actions, narratives, property, people, arrests,
// citations, the supplements' reviews and the whole NIBRS section (its segments, arrestees, the Texas segments and the
// report's status) are here; the classic page is gone (classic retirement B4), and its address opens this screen.
import { Fragment, useEffect, useEffectEvent, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useController, useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { usePartFolding } from '../../components/usePartFolding';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { restrictionKeys } from '../../api/restrictions';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, FormTextField, applyServerErrors, fieldId, serverFieldKey } from '../../components/form';
import { PrintReportButton } from '../../components/DownloadButtons';
import { PseudonymCorrection, textWithheldHint } from '../../components/PseudonymNote';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { EmptyParts, MissingPart, type EmptyPart } from '../../components/EmptyParts';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { RestrictionsPanel } from '../../components/RestrictionsPanel';
import { SectionNav } from '../../components/SectionNav';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { OfficersSection } from './OfficersSection';
import { fromRecord, toOfficersRequest, type StagedOfficer } from './officers';
import { AmendmentReasonDialog } from '../../locks/AmendmentReasonDialog';
import { withErrors } from '../../layout/screenSections';
import { LockBanner } from '../../locks/LockBanner';
import { isTransient, useRecordLock } from '../../locks/useRecordLock';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { NotFoundScreen, OtherAgencyHint } from '../../layout/NotFoundScreen';
import { unlessDeleted } from '../../api/deletedRecords';
import {
  incidentChargesQuery,
  incidentKeys,
  amendmentRequiredCode,
  correctIncidentNumber,
  incidentLockRoutes,
  incidentQuery,
  incidentReadinessQuery,
  incidentReviewQuery,
  printIncidentReport,
  saveIncident,
  startAmendment,
  type Incident,
} from './api';
import { CorrectNumberDialog } from './CorrectNumberDialog';
import { DuplicateWarning } from './DuplicateWarning';
import { familyViolenceFormId, familyViolenceHeadingId } from './familyViolence';
import { FamilyViolenceSection } from './FamilyViolenceSection';
import {
  afterDialog,
  firstEditableField,
  focusAfterDialog,
  focusIfLost,
  focusWhenPresent,
  isTyping,
} from '../../components/focusAfterDialog';
import { incidentEditability } from './editability';
import { takeHandover } from './handover';
import { LifecycleBar } from './LifecycleBar';
import { lifecycleActions, readinessStep } from './lifecycle';
import { NarrativesSection } from '../../components/NarrativesSection';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { incidentAttachmentOwner } from './incidentAttachments';
import { incidentNarrativeOwner, incidentSupplementOwner } from './incidentNarratives';
import { DigitalEvidenceCard, mayChangeDigitalEvidence } from '../evidence/DigitalEvidenceCard';
import { ReportHolds } from '../evidence/HoldsPanel';
import { IncidentPropertySection } from '../property/IncidentPropertySection';
import { incidentPropertyRules } from '../property/incidentRules';
import { IncidentVehiclesSection } from '../vehicles/IncidentVehiclesSection';
import { vehicleReportRules } from '../vehicles/reportRules';
import { showsSupplementReview, SupplementReviewPanel } from '../cases/SupplementReview';
import type { RecentRecord } from '../recent/api';
import { addLinkedRecord, IncidentArrestsSection, IncidentCitationsSection } from './LinkedRecordsSections';
import { NibrsSection } from './nibrs/NibrsSection';
import { incidentNibrsQuery } from './nibrs/api';
import { PeopleSection } from './PeopleSection';
import { hasOpenAmendment, peopleRules } from './people';
import { incidentApproval, reviewGates } from './review/approval';
import { incidentSections } from './incidentSections';
import { foldingParts, incidentPartStates, placeOf, type PartKey, type PartPlace } from './incidentParts';
import { incidentSummary } from './incidentSummary';
import { useIncidentSources } from './useIncidentSources';
import { IncidentSideColumn, LocationText, NumberCorrection } from './IncidentSideColumn';
import { ReadinessPanel, type ReadinessTargets } from './ReadinessPanel';
import { isSettledReview } from './review/isSettledReview';
import { ReviewSlot } from './review/ReviewSlot';
import { ReopenRequestSlot } from './review/ReopenRequestSlot';
import { RecordsCheck } from './review/RecordsCheck';
import { StateBanners } from './StateBanners';
import { LocationPicker } from '../../components/LocationPicker';
import { OffensesSection } from './OffensesSection';
import {
  hasStagedCharges,
  noStagedCharges,
  occurredOnDate,
  stageAdd,
  stageRemove,
  toChargeChanges,
  unstageRemove,
  type StagedCharges,
} from './offenses';
import {
  incidentFormSchema,
  incidentLimits,
  occurredOnIso,
  timeValues,
  toUpdateRequest,
  withLatest,
  type IncidentFormValues,
} from './incidentForm';
import { WhenFields, whenLabels, whenServerFields } from './WhenFields';
import styles from './incidents.module.css';

const formId = 'incident';

/** Where each required item is supplied: the readiness panel's links, and the reviewer's (ReviewChecks). */
const readinessTargets: ReadinessTargets = {
  // The last of each list is on the page while the report is read too: its field is not, then.
  OccurredOn: [fieldId(formId, 'occurredOn'), 'sec-when'],
  Location: [fieldId(formId, 'locationId'), 'incident-location'],
  Description: [fieldId(formId, 'description'), 'sec-desc'],
  Charge: [fieldId(formId, 'charge'), 'sec-offenses'],
  Narrative: ['new-narrative-title', 'sec-narratives'],
  FamilyViolence: [fieldId(familyViolenceFormId, 'answer'), familyViolenceHeadingId],
};

const labels: Record<keyof IncidentFormValues, string> = {
  incidentNum: 'Incident number',
  cfsNum: 'CFS number',
  localNum: 'Local number',
  description: 'Description',
  ...whenLabels,
  locationId: 'Location',
};

/** The validator's property names (`Details.IncidentNum`, `When.OccurredTo`) → the form's fields. */
const serverFields: Record<string, keyof IncidentFormValues> = {
  incidentnum: 'incidentNum',
  cfsnum: 'cfsNum',
  localnum: 'localNum',
  description: 'description',
  ...whenServerFields,
  locationid: 'locationId',
};

/** The wide column's parts. `form` is there while the report is edited; `description` and `offenses` while it is read. */
type ColumnPart =
  | 'form'
  | 'description'
  | 'offenses'
  | 'narratives'
  | 'attachments'
  | 'property'
  | 'digitalEvidence'
  | 'vehicles'
  | 'people'
  | 'familyViolence'
  | 'arrests'
  | 'citations'
  | 'nibrs'
  | 'notOnReport';

/** While the report is edited: its form first, then the parts in the order they always had. */
const editingOrder: readonly ColumnPart[] = [
  'form',
  'narratives',
  'attachments',
  'property',
  'digitalEvidence',
  'vehicles',
  'people',
  'familyViolence',
  'arrests',
  'citations',
  'nibrs',
  'notOnReport',
];

/** While it is read (roadmap 4.13, D4): what happened first, in the report's own words, then who and what. */
const readingOrder: readonly ColumnPart[] = [
  'narratives',
  'description',
  'people',
  'property',
  'vehicles',
  'offenses',
  'arrests',
  'citations',
  'attachments',
  'digitalEvidence',
  'familyViolence',
  'nibrs',
  'notOnReport',
];

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function IncidentScreen({ id, startEditing = false }: { id: string; startEditing?: boolean }) {
  const { data: incident, error } = useQuery({
    ...incidentQuery(id),
    refetchOnWindowFocus: true,
    enabled: uuid.test(id),
  });
  // The agency's settings decide the zone, the clock and the lock timeout: no screen guesses them (CLAUDE.md,
  // "Configurable, with defaults"), so the editor waits for them and says so when they cannot be read.
  const { data: settings, error: settingsError } = useAgencySettings();
  if (!uuid.test(id)) return <NotFoundScreen />;
  if (error)
    return (
      <>
        <ProblemMessage error={error} action="Could not load the incident" />
        {error instanceof ApiProblem && error.code === ProblemCodes.notFound && <OtherAgencyHint />}
      </>
    );
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (!incident || !settings) return <p aria-busy="true">Loading the incident…</p>;
  // By report: going from one straight to another starts with nothing of the first (which parts were opened, say).
  return <IncidentEditor key={incident.id} incident={incident} settings={settings} startEditing={startEditing} />;
}

function IncidentEditor({
  incident,
  settings,
  startEditing,
}: {
  incident: Incident;
  settings: AgencySettings;
  startEditing: boolean;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = incident.occurredOnTimeZoneId ?? settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const lock = useRecordLock(
    `incident:${incident.id}`,
    settings.lockTimeoutSeconds,
    {
      ...incidentLockRoutes(incident.id),
      // An approved report is taken for editing with a reason, which opens an amendment (1.1 PR 3): a take-over that
      // finds the lock free meanwhile takes it that way, with the take-over's reason.
      acquireWithReason:
        incident.reviewStatus === 'Approved' ? (reason: string) => startAmendment(incident.id, reason) : undefined,
    },
    // Returned, so that after a lock take-over editing starts from the newest read.
    () => queryClient.invalidateQueries({ queryKey: incidentKeys.all }),
  );

  const editing = lock.mode === 'editing';
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  const [lifecycleDone, setLifecycleDone] = useState<string>();
  const [correctingNumber, setCorrectingNumber] = useState(false);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [staged, setStaged] = useState<StagedCharges>(noStagedCharges);
  // The officers of record as changed on screen (post-MVP item 1); null while unchanged, so the save leaves them.
  const [stagedOfficers, setStagedOfficers] = useState<StagedOfficer[] | null>(null);
  // An Add person or Add property form holding input: it is saved by itself, so Submit waits for it.
  const [personDraft, setPersonDraft] = useState(false);
  const [propertyDraft, setPropertyDraft] = useState(false);
  // A NIBRS offense, victim or offender editor holding input: it is saved by itself, so leaving asks and Submit waits.
  const [nibrsDraft, setNibrsDraft] = useState(false);
  // The family violence section with input: it is saved by itself too, under the report's lock.
  const [violenceDraft, setViolenceDraft] = useState(false);
  // A person's row being edited that holds changes (the Add form is personDraft).
  const [personEditDraft, setPersonEditDraft] = useState(false);
  // The kind of narrative the text in the narratives card's add form was typed as, while it holds some: entering or
  // leaving Modify files neither the report's own text as a supplement nor a supplement as the report's own.
  const [narrativeTypedAs, setNarrativeTypedAs] = useState<'report' | 'supplement'>();
  // The linked charges need charge.read (GetChargesByIncidentQuery); a role without it is told, not shown an error.
  const canReadCharges = hasPermission(user, Permissions.chargeRead);
  const charges = useQuery({ ...incidentChargesQuery(incident.id), enabled: canReadCharges });
  // The header and the folding read what the parts below read (useIncidentSources.ts), nothing of their own.
  const sources = useIncidentSources(incident, user);

  const defaults = useMemo(() => valuesOf(incident, zone), [incident, zone]);
  const form = useForm<IncidentFormValues>({
    resolver: zodResolver(incidentFormSchema(zone, settings)),
    // Focus goes to the error summary, which links to each field (ErrorSummary), not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch } = form;
  // The location is a form value without a text input: bind it, so choosing one re-renders and marks the form dirty.
  const { field: location } = useController({ name: 'locationId', control });

  // A fresh read of the record replaces every value the user has not edited, and keeps the edits and the dirty state
  // (components/formRefresh.ts; withLatest does the same for the save itself).
  // From Save to its end (the cache updated, the reads refreshed, the form reset): no refresh, and no second Save.
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  useRefreshFromRead(form, defaults, { paused: sending });

  // Renew the lock on input, as the Blazor page does on activity.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const editability = incidentEditability(incident, user);
  const canEdit = editability.canModify;
  // Only for taking the lock on arrival below: Modify itself is offered on a held record too (the refusal names the
  // holder and says whether this user may take over).
  const heldByOther = incident.isLocked && incident.lockedByUserId !== user.userId;

  // Arriving from "Create report" (?edit=1): the values it could not save, as unsaved changes, and the lock taken
  // on arrival so the officer lands editing. Both once; the parameter is then dropped so Back and reload do not
  // repeat them. The lock is taken as Modify takes it (below), so an approved report asks why first, as the classic
  // page's ?autoModify=true did (its address redirects here with ?edit=1, classic retirement B4).
  const arrived = useRef(false);
  // Values handed over are the only copy of what the officer entered: leaving asks even when the lock was not taken.
  const [handedOver, setHandedOver] = useState(false);
  useEffect(() => {
    if (arrived.current) return;
    arrived.current = true;
    const handover = takeHandover(queryClient, incident.id);
    if (handover) {
      setHandedOver(true);
      form.setValue('occurredOn', handover.values.occurredOn, { shouldDirty: true });
      form.setValue('occurredOnChoice', handover.values.occurredOnChoice, { shouldDirty: true });
      form.setValue('occurredTo', handover.values.occurredTo, { shouldDirty: true });
      form.setValue('occurredToChoice', handover.values.occurredToChoice, { shouldDirty: true });
      form.setValue('locationId', handover.values.locationId, { shouldDirty: true });
      setStaged({ add: handover.charges, remove: [] });
      setSaveError(handover.problem);
    }
    if (startEditing) {
      if (canEdit && !heldByOther) modifyOnArrival();
      void navigate({
        to: '/incidents/$incidentId',
        params: { incidentId: incident.id },
        search: {},
        replace: true,
      });
    }
  }, [queryClient, incident.id, startEditing, form, canEdit, heldByOther, navigate]);

  const stage = (change: (s: StagedCharges) => StagedCharges) => {
    lock.noteActivity();
    setStaged(change);
  };
  const pending = formState.isDirty || hasStagedCharges(staged) || stagedOfficers !== null;
  // The version the edits on screen began from (#278), sent with the save: refused with `concurrency` if someone saved
  // meanwhile (after a lapse or a take-over).
  const baseVersion = useEditBaseVersion(incident.version, pending);
  // The record carries the holder's id only; a refused Modify (409) names them. The banner takes that name, and the
  // take-over it offers, only while the refusal names the holder the record shows (`userId`).
  const holder = incident.isLocked
    ? { isYou: incident.lockedByUserId === user.userId, userId: incident.lockedByUserId }
    : undefined;

  /** Saves the form; true when the server took it. Releases the lock afterwards unless `keepLock`. */
  const showNewest = async () => {
    const fresh = await queryClient.fetchQuery({ ...incidentQuery(incident.id), staleTime: 0 });
    reset(valuesOf(fresh, zone));
    setStaged(noStagedCharges);
    setStagedOfficers(null);
    baseVersion.current = fresh.version;
    setSaveError(undefined);
  };

  const save = async (values: IncidentFormValues, keepLock = false): Promise<boolean> => {
    // Enter in a field, the hotkey and the button all come here: one save at a time.
    if (sendingRef.current) return false;
    sendingRef.current = true;
    setSending(true);
    setSaveError(undefined);
    setUnplaced([]);
    setSaved(false);
    setLifecycleDone(undefined);
    try {
      // Untouched fields go back as the newest read has them, not as this screen first loaded them.
      const sent = withLatest(values, defaults, formState.dirtyFields);
      const updated = await saveIncident(incident.id, {
        ...toUpdateRequest(sent, incident, zone, settings, defaults, toChargeChanges(staged)),
        officers: stagedOfficers ? toOfficersRequest(stagedOfficers) : null,
        expectedVersion: baseVersion.current,
      });
      if (updated) queryClient.setQueryData(incidentKeys.detail(incident.id), updated);
      // The date it happened decides whether somebody on it was a juvenile, which marks the report (Juvenile).
      void queryClient.invalidateQueries({ queryKey: restrictionKeys.marks('incidents', incident.id) });
      await queryClient.invalidateQueries({ queryKey: incidentKeys.all });
      reset(updated ? valuesOf(updated, zone) : values);
      setStaged(noStagedCharges);
      setStagedOfficers(null);
      setSaved(true);
      // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
      if (!keepLock) await lock.stopEditing().catch(() => undefined);
      return true;
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, (name) => serverFields[serverFieldKey(name)]);
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
        // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
        setSaveError(e);
      }
      return false;
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };
  const submit = handleSubmit(
    (values) => save(values).then(() => undefined),
    () => setFailedSubmits((n) => n + 1),
  );
  /** "Save and open": the form's checks, then the save, keeping the lock for the transition that follows. */
  const saveForTransition = () =>
    new Promise<boolean>((resolve) => {
      void handleSubmit(
        async (values) => resolve(await save(values, true)),
        () => {
          setFailedSubmits((n) => n + 1);
          resolve(false);
        },
      )();
    });

  // Whether the agency requires approval now: the report's review says (review/approval.ts). A deleted report has none.
  const { data: review } = useQuery({
    ...incidentReviewQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    retry: false,
  });
  const approval = incidentApproval(review);
  // The report's NIBRS offense codes pick the narrative templates offered on a new narrative (roadmap 2.4). The same read
  // as the NIBRS card's (one request, shared by its query key); until it answers, or if it fails, no template is offered.
  const { data: offenseCodes } = useQuery({
    ...incidentNibrsQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    select: (view) => view.offenses.map((o) => o.offenseCode),
  });
  // What the agency requires and the report lacks: the same read as the readiness panel's.
  const { data: readiness } = useQuery({
    ...incidentReadinessQuery(incident.id),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
    retry: false,
  });
  const gates = reviewGates(review, incident);
  const actions = lifecycleActions(incident, user, editing, heldByOther, gates);
  // Supplements (post-MVP item 3): written on the narratives card while the report's own narratives are not open for
  // editing, by those the server says may write one now (the report open or closed, and the agency's choice of writers).
  const offersSupplements =
    !(editing && editability.sections.narratives) && !incident.isDeleted && review?.actions.canWriteSupplement === true;
  const writesSupplements = narrativeTypedAs === undefined ? offersSupplements : narrativeTypedAs === 'supplement';
  const noteNarrativeText = (hasText: boolean) =>
    setNarrativeTypedAs((held) => (hasText ? (held ?? (writesSupplements ? 'supplement' : 'report')) : undefined));
  // Correct incident number (owner, 14 Dec): in read mode, for those granted it, on a report that can still change. The
  // server refuses the rest (another user's lock, a number in use) in its own words.
  const mayCorrectNumber =
    !editing &&
    !heldByOther &&
    hasPermission(user, Permissions.incidentCorrectNumber) &&
    !incident.isDeleted &&
    ['Draft', 'Open', 'Closed'].includes(incident.status) &&
    incident.reviewStatus !== 'Pending';
  const correctNumber = async (incidentNumber: string, reason: string) => {
    const updated = await correctIncidentNumber(incident.id, incidentNumber, reason);
    if (updated) queryClient.setQueryData(incidentKeys.detail(incident.id), updated);
    await queryClient.invalidateQueries({ queryKey: incidentKeys.all });
    setCorrectingNumber(false);
    setSaved(false);
    setLifecycleDone(`Incident number corrected to ${incidentNumber}.`);
  };

  // Modify on an approved report asks why first (1.1 PR 3): the server says so (`modifyNeedsAmendment`), and the reason
  // opens an amendment that takes the lock in place of the plain acquire. The banner's Modify and the shortcut both go
  // through here.
  const [askAmendment, setAskAmendment] = useState(false);
  const askingModify = useRef(false);
  /** The part whose Add takes Modify first: shown, with its Add form, once the report is being edited. */
  const addAfterModify = useRef<PartKey>(undefined);
  const focusFormAfterModify = useRef(false);
  const modify = async (thenAdd?: PartKey, onArrival = false) => {
    if (askingModify.current) return;
    addAfterModify.current = thenAdd;
    askingModify.current = true;
    let needsReason: boolean;
    try {
      // Asked of the server now, not of the review on screen, which may not have loaded, may have failed, or may be out
      // of date (an amendment of this user's that is still open needs no new reason; one that lapsed does).
      const fresh = await queryClient.fetchQuery({ ...incidentReviewQuery(incident.id), staleTime: 0, retry: false });
      needsReason = fresh.actions.modifyNeedsAmendment;
    } catch {
      // The review could not be read: an approved report asks why all the same.
      needsReason = incident.reviewStatus === 'Approved';
    } finally {
      askingModify.current = false;
    }
    if (needsReason) {
      setAskAmendment(true);
      return;
    }
    // While the report is read the form is not on the page: Modify puts it first, so the focus goes to its first field,
    // which also brings it into view from wherever the reader was. A form that stayed (typed text after a lost lock)
    // keeps the focus where it is, and an arrival leaves it on the page's heading, with the form right below.
    focusFormAfterModify.current = !onArrival && document.getElementById(formId) === null;
    // The server may still say a reason is needed (the report was approved meanwhile, or the user's amendment lapsed
    // since the review was read): its refusal opens the dialog rather than leave the user to press Modify again.
    let amendmentRequired = false;
    const editingNow = await lock.startEditing(async () => {
      try {
        return await incidentLockRoutes(incident.id).acquire();
      } catch (error) {
        amendmentRequired = error instanceof ApiProblem && error.code === amendmentRequiredCode;
        throw error;
      }
    });
    if (!editingNow && amendmentRequired) {
      void queryClient.invalidateQueries({ queryKey: incidentKeys.review(incident.id) });
      setAskAmendment(true);
    } else if (!editingNow) addAfterModify.current = undefined;
    if (!editingNow) focusFormAfterModify.current = false;
  };
  // The arrival with ?edit=1 (above) goes through Modify, from an effect.
  const modifyOnArrival = useEffectEvent(() => void modify(undefined, true));
  // Somebody typing elsewhere by then keeps the focus: the part is on the page, and its Add waits for them.
  const addOnceEditing = useEffectEvent((part: PartKey) => (isTyping() ? folding.keep(part) : startAdding(part)));
  const focusFormAfterAmendment = useRef(false);
  useEffect(() => {
    if (!editing) return;
    const part = addAfterModify.current;
    const amended = focusFormAfterAmendment.current;
    const formIsNew = focusFormAfterModify.current;
    addAfterModify.current = undefined;
    focusFormAfterAmendment.current = false;
    focusFormAfterModify.current = false;
    if (part) {
      // Once the amendment's dialog, if there was one, has closed and given the focus back.
      afterDialog(() => addOnceEditing(part));
      return;
    }
    // The dialog closed and the Modify button that opened it is gone: focus goes to the form, as after a take-over.
    if (amended) focusAfterDialog(() => firstEditableField(formId));
    // The lock takes a moment: somebody who has gone back to a supplement or a hold's reason meanwhile keeps typing there.
    else if (formIsNew && !isTyping()) focusWhenPresent(() => firstEditableField(formId));
  }, [editing]);
  const amend = async (reason: string) => {
    let refusal: unknown;
    focusFormAfterAmendment.current = true;
    const editingNow = await lock.startEditing(async () => {
      try {
        return await startAmendment(incident.id, reason);
      } catch (error) {
        refusal = error;
        throw error;
      }
    });
    if (!editingNow) focusFormAfterAmendment.current = false;
    // The review now lists the amendment, or the refusal changed what Modify needs.
    void queryClient.invalidateQueries({ queryKey: incidentKeys.review(incident.id) });
    // A refused reason stays in the dialog, on its field, and a failure to get an answer (offline, 429, 5xx) leaves the
    // dialog open, with the reason, to send it again; any other refusal (the lock is held, the report is no longer
    // approved) is the banner's to show.
    const unanswered = refusal !== undefined && (!(refusal instanceof ApiProblem) || isTransient(refusal));
    if (!editingNow && (unanswered || (refusal instanceof ApiProblem && refusal.code === ProblemCodes.validation)))
      throw refusal;
    if (!editingNow) addAfterModify.current = undefined;
    setAskAmendment(false);
  };

  // Empty optional parts fold into one card at the end of the column (roadmap 4.13, D3; incidentParts.ts says which).
  const partStates = incidentPartStates(incident, sources.parts);
  const folding = usePartFolding(foldingParts, (key) => partStates[key] === 'filled');
  const drafts = new Set<PartKey>();
  if (formState.dirtyFields.description || formState.errors.description) drafts.add('description');
  if (narrativeTypedAs !== undefined) drafts.add('narratives');
  if (propertyDraft) drafts.add('property');
  if (personDraft || personEditDraft) drafts.add('people');
  const places = Object.fromEntries(
    foldingParts.map(({ key }) => [
      key,
      placeOf(key, partStates[key], { editing, isDeleted: incident.isDeleted, readiness, kept: folding.kept, drafts }),
    ]),
  ) as Record<PartKey, PartPlace>;
  // On an approved report, people, property and vehicles change under the user's amendment, which Modify opens.
  const amendmentOpen = editing || hasOpenAmendment(review, user);
  const offersModify = canEdit && !editing && !lock.takenOver;
  const amending = { amendmentOpen: true, canModify: true };
  const approvedChange = { amendmentOpen, canModify: canEdit };
  // A person or a vehicle from the Recent panel (roadmap 5.1) that a folded part opens with.
  const [startWith, setStartWith] = useState<RecentRecord>();
  const startAdding = (key: PartKey, record?: RecentRecord) => {
    folding.open(key, { adding: true });
    setStartWith(record);
    // The other parts' Add forms take the focus as they open.
    if (key === 'description') focusWhenPresent(() => document.getElementById(fieldId(formId, 'description')));
    if (key === 'narratives') focusWhenPresent(() => document.getElementById('new-narrative-title'));
  };
  const listed = <T,>(...actions: (T | undefined)[]) => actions.filter((action) => action !== undefined);
  /** The buttons that add to a part that is not on the report, as the part itself would offer them; or none. */
  const addTo = (key: PartKey): EmptyPart['add'] => {
    /** `now` when it may be added as things stand; else through Modify, when it may be then. */
    const button = (label: string, now: boolean, inModify: boolean) =>
      now
        ? { label, onPress: () => startAdding(key) }
        : inModify && offersModify
          ? { label, onPress: () => void modify(key) }
          : undefined;
    const writes = hasPermission(user, Permissions.incidentWrite) && hasPermission(user, Permissions.recordsWrite);
    switch (key) {
      case 'description':
        return listed(button('Add a description', editing, true));
      case 'narratives': {
        const ofReport = writes && editability.sections.narratives;
        // Both, where both may be written: a supplement needs no Modify, so not the lock somebody else may hold.
        return listed(
          button('Add a narrative', ofReport && editing, ofReport),
          button('Write a supplement', offersSupplements && hasPermission(user, Permissions.recordsWrite), false),
        );
      }
      case 'attachments': {
        const ofReport = writes && editability.sections.attachments;
        return listed(button('Add a file', ofReport && editing, ofReport));
      }
      case 'property':
        return listed(
          button(
            'Add property',
            incidentPropertyRules(incident, user, approvedChange).canLink,
            incidentPropertyRules(incident, user, amending).canLink,
          ),
        );
      case 'digitalEvidence':
        return listed(button('Add a recording', mayChangeDigitalEvidence(incident, user), false));
      case 'vehicles': {
        const now = vehicleReportRules(incident, user, approvedChange);
        const then = vehicleReportRules(incident, user, amending);
        return listed(
          button('Add a vehicle', now.canLink, then.canLink) ??
            button('Add a stolen or recovered vehicle', now.canAddAsProperty, then.canAddAsProperty),
        );
      }
      case 'people':
        return listed(
          button(
            'Add person',
            peopleRules(incident, user, approvedChange).canAdd,
            peopleRules(incident, user, amending).canAdd,
          ),
        );
      case 'arrests':
      case 'citations':
        return listed(addLinkedRecord(incident, user, key));
    }
  };
  /** What a folded part takes from the Recent panel: what its open part takes, while the report is being edited. */
  const takesFromRecent = (key: PartKey): EmptyPart['takes'] => {
    const kind = key === 'people' ? 'person' : key === 'vehicles' ? 'vehicle' : undefined;
    if (!kind || reading) return undefined;
    const canAdd =
      key === 'people'
        ? peopleRules(incident, user, approvedChange).canAdd
        : vehicleReportRules(incident, user, approvedChange).canLink;
    return canAdd ? { kind, take: (record) => startAdding(key, record) } : undefined;
  };
  const missingNote = canEdit
    ? `Needed before you ${readinessStep(incident, gates, editing)}.`
    : 'Your agency requires this. It is not on the report yet.';
  const readinessRef = useRef<HTMLDivElement>(null);
  const doneRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (lifecycleDone) focusAfterDialog(() => doneRef.current);
  }, [lifecycleDone]);

  // The report's Save, its hotkey and Enter in a field wait while a subform holds input that the Save would strand
  // (roadmap 1.23, the owner's ruling on question 4): a NIBRS editor saves under the report's lock, which Save lets
  // go, and on an approved report Save ends the amendment, which closes a person's row being edited and stops the
  // Add form. The subform is saved or cancelled first.
  const heldBy = nibrsDraft ? 'the NIBRS entry' : violenceDraft ? 'the family violence section' : undefined;
  const saveBlocked = heldBy
    ? `Save or cancel ${heldBy} first: saving the report ends your edit.`
    : incident.reviewStatus === 'Approved' && (personDraft || personEditDraft)
      ? 'Save or cancel the person first: saving the report ends the amendment.'
      : undefined;

  const bindings = useShortcuts({
    // New starts a report on the React screen; leaving with unsaved changes asks first (the blocker below).
    new: hasPermission(user, Permissions.incidentWrite) ? () => void navigate({ to: '/incidents/new' }) : undefined,
    // Also on a record someone else holds: the refusal names them and says whether this user may take over.
    modify: canEdit && !editing && !lock.takenOver ? () => void modify() : undefined,
    save: editing && !formState.isSubmitting && !sending && !saveBlocked ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const [confirmRelease, setConfirmRelease] = useState(false);
  const release = async () => {
    if (pending) setConfirmRelease(true);
    else await lock.stopEditing();
  };

  // Leaving with unsaved edits asks first, for links inside the app and for closing the tab, also after the lock
  // lapsed or was lost (the values are still on screen, waiting for Modify again).
  const unsaved = pending && (editing || handedOver || lock.mode === 'lapsed' || lock.mode === 'lost');
  const blocker = useUnsavedGuard(unsaved || nibrsDraft || violenceDraft);
  /** What is typed in the parts saved by themselves, for the question before leaving. */
  const typing = [
    nibrsDraft && "a NIBRS entry, clearance or state's answer you were writing",
    violenceDraft && 'the family violence section you were filling in',
  ]
    .filter(Boolean)
    .join(', and ');

  // An approval with nothing left to do stands below the four cells (owner, 24 Dec 2026), so that a phone's first screen
  // has more of them. Once it was used above them, it stays there for the visit: neither somebody else's approval nor the
  // end of an amendment closes the question or the list open in it, and it says how a step went.
  const [reviewUsedAbove, setReviewUsedAbove] = useState(false);
  const reviewBelow = isSettledReview(review) && !editing && !reviewUsedAbove;
  const reviewSlot = (
    <ReviewSlot
      incident={incident}
      readinessTargets={readinessTargets}
      // Submitting freezes the report as saved: not while it is being edited or the lock taken, not with values
      // still unsaved on screen (after a lapsed or lost lock, or handed over from Create report), and not while
      // someone else holds it.
      hold={
        lock.mode === 'lapsed' || lock.mode === 'lost'
          ? 'lapsed'
          : lock.mode !== 'view' || unsaved
            ? 'editing'
            : personDraft || propertyDraft || nibrsDraft || violenceDraft
              ? 'adding'
              : heldByOther
                ? 'heldByOther'
                : undefined
      }
      zone={zone}
      clock={clock}
      onUse={() => !reviewBelow && setReviewUsedAbove(true)}
    />
  );

  const title = incident.details.incidentNum || `Incident ${incident.recordNumber}`;
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  // The reading layout (roadmap 4.13, D4): a report that is not being edited reads like a report. The form's fields are
  // drawn only while there is something to edit or to keep: after a lapsed or lost lock, a refused save and a handover
  // from "Create report" the values typed are still unsaved (`unsaved`), and while Modify takes the lock again after one
  // of those the lock's mode is `acquiring`, where neither `editing` nor `unsaved` holds and the values are still there.
  const showsForm = editing || unsaved || (lock.mode === 'acquiring' && pending);
  const reading = !showsForm;
  // The form leaves the page when editing ends (Save or Release by its shortcut, Enter in a field, a lapsed lock). Who was
  // in one of its fields is taken to where the report now says that part, or to the page's heading.
  const partLeft = useRef<string>(undefined);
  useEffect(() => {
    const headingId = partLeft.current;
    partLeft.current = undefined;
    if (!reading || headingId === undefined) return;
    focusIfLost(() => document.getElementById(headingId) ?? document.querySelector<HTMLElement>('[data-page-heading]'));
  }, [reading]);

  const offensesCard = (
    <section className={styles.card} aria-labelledby="sec-offenses">
      <h2 id="sec-offenses" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
        Offenses
      </h2>
      {!canReadCharges && (
        <p className={styles.muted}>Your role cannot read charges, so the offenses are not shown here.</p>
      )}
      {charges.error && <ProblemMessage error={charges.error} action="Could not load the offenses" />}
      {/* Staged charges (from a handover too) stay visible when the linked ones could not be read: the save sends them. */}
      {((canReadCharges && !charges.error) || hasStagedCharges(staged)) && (
        <OffensesSection
          linked={charges.error || !canReadCharges ? [] : charges.data}
          staged={staged}
          onAdd={(c) => stage((s) => stageAdd(s, c, charges.data ?? []))}
          onRemove={(chargeId) => stage((s) => stageRemove(s, chargeId, charges.data ?? []))}
          onUndoRemove={(chargeId) => stage((s) => unstageRemove(s, chargeId))}
          isEditing={editing}
          canSearch={hasPermission(user, Permissions.chargeRead)}
          occurredOnDate={occurredOnDate(watch('occurredOn'))}
          pickerId={fieldId(formId, 'charge')}
        />
      )}
    </section>
  );
  const descriptionMissing = places.description === 'missing' && (
    <MissingPart headingId="sec-desc" label="Description" note={missingNote} add={addTo('description')} />
  );

  // The wide column's parts by name. Each has one parent (the column) and one key in both layouts, and only the order
  // differs: React moves a keyed part and keeps what is typed in it, where a part given another parent would start anew.
  const parts: Record<ColumnPart, ReactNode> = {
    form: showsForm && (
      <Form
        id={formId}
        label="Incident details"
        // Enter in a field submits too: held as the bar's Save is, with the reason beside it there.
        onSubmit={(e) => {
          if (saveBlocked) e.preventDefault();
          else void submit(e);
        }}
        className={styles.column}
      >
        <OnLeavingForm onLeave={(headingId) => (partLeft.current = headingId)} />
        <section className={styles.card} aria-labelledby="sec-numbers">
          <h2 id="sec-numbers" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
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
              // Set when the report was created, and not changed after (owner, 14 Dec): see the rulings file.
              isReadOnly
              maxLength={incidentLimits.incidentNum}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="cfsNum"
              label={labels.cfsNum}
              mono
              isReadOnly={!editing}
              maxLength={incidentLimits.number}
            />
            <FormTextField
              formId={formId}
              control={control}
              name="localNum"
              label={labels.localNum}
              mono
              isReadOnly={!editing}
              maxLength={incidentLimits.number}
            />
          </div>
          <NumberCorrection
            incident={incident}
            zone={zone}
            clock={clock}
            onCorrect={mayCorrectNumber ? () => setCorrectingNumber(true) : undefined}
          />
        </section>

        <section className={styles.card} aria-labelledby="sec-when">
          <h2 id="sec-when" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
            When and where
          </h2>
          <div className={styles.grid2}>
            <div className={styles.times}>
              <WhenFields
                formId={formId}
                control={control}
                values={watch()}
                errors={formState.errors}
                setValue={form.setValue}
                zone={zone}
                ambiguousLocalTime={settings.ambiguousLocalTime}
                isReadOnly={!editing}
              />
            </div>
            {editing ? (
              <LocationPicker
                id={fieldId(formId, 'locationId')}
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
                saved={formState.defaultValues?.locationId}
              />
            ) : (
              <LocationText id={location.value} />
            )}
          </div>
        </section>

        <OfficersSection
          officers={stagedOfficers ?? fromRecord(incident.officers)}
          editing={editing}
          me={{ userId: user.userId ?? '', name: user.displayName ?? 'You' }}
          onChange={(next) => {
            lock.noteActivity();
            setStagedOfficers(next);
          }}
        />

        {editing && incident.status === 'Draft' && (
          <DuplicateWarning
            request={{
              cfsNumber: watch('cfsNum'),
              locationId: location.value,
              occurredOn: occurredOnIso(watch(), zone, settings),
              excludeIncidentId: incident.id,
            }}
            zone={zone}
            clock={clock}
          />
        )}
        {offensesCard}

        {descriptionMissing}
        {places.description === 'open' && (
          <section className={styles.card} aria-labelledby="sec-desc">
            <h2 id="sec-desc" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Description
            </h2>
            <FormTextField
              formId={formId}
              control={control}
              name="description"
              label={labels.description}
              multiline
              rows={4}
              // Roadmap 1.27: shown with a victim's details replaced, it is kept as recorded; only a user who may see
              // the victim's name can change it, so it is not offered here.
              isReadOnly={!editing || incident.descriptionWithheld}
              description={incident.descriptionWithheld ? textWithheldHint : undefined}
              maxLength={incidentLimits.description}
            />
            <PseudonymCorrection
              corrected={incident.descriptionWithPseudonym}
              editing={editing}
              changed={watch('description') !== (incident.details.description ?? '')}
              onApply={() =>
                form.setValue('description', incident.descriptionWithPseudonym ?? '', {
                  shouldDirty: true,
                  shouldValidate: true,
                })
              }
            />
          </section>
        )}
      </Form>
    ),
    // The report's own words as text, from the saved record: its field is in the form.
    description: reading && (
      <>
        {descriptionMissing}
        {places.description === 'open' && (
          <section className={styles.card} aria-labelledby="sec-desc">
            <h2 id="sec-desc" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Description
            </h2>
            {incident.details.description?.trim() ? (
              <p className={styles.reportText}>{incident.details.description}</p>
            ) : (
              <p className={styles.muted}>No description on this report yet.</p>
            )}
            {/* Roadmap 1.27: shown with a victim's details replaced, as the form's field says of it. */}
            {incident.descriptionWithheld && <p className={styles.muted}>{textWithheldHint}</p>}
            <PseudonymCorrection
              corrected={incident.descriptionWithPseudonym}
              editing={false}
              changed={false}
              onApply={() => {}}
            />
          </section>
        )}
      </>
    ),
    offenses: reading && offensesCard,
    narratives: (
      <>
        {/* Outside the report's form: a narrative is saved by itself, under its own lock. */}
        {places.narratives === 'missing' && (
          <MissingPart headingId="sec-narratives" label="Narratives" note={missingNote} add={addTo('narratives')} />
        )}
        {places.narratives === 'open' && (
          <section className={styles.card} aria-labelledby="sec-narratives">
            <h2 id="sec-narratives" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Narratives
            </h2>
            {editing && editability.canModify && !editability.sections.narratives && (
              <p className={styles.muted}>
                This report is approved, so its narratives are fixed.
                {writesSupplements ? ' Write a supplement below to say more.' : ' Supplements add to it.'}
              </p>
            )}
            {writesSupplements && !editing && canEdit && editability.sections.narratives && !lock.takenOver && (
              <p className={styles.muted}>
                Write a supplement below, or press Modify to add to the report&rsquo;s own narratives.
              </p>
            )}
            {writesSupplements && editing && editability.sections.narratives && (
              <p className={styles.muted}>
                Your supplement is still below. Write it, or clear its text, to change the report&rsquo;s own
                narratives.
              </p>
            )}
            <NarrativesSection
              owner={{
                ...(writesSupplements
                  ? incidentSupplementOwner(incident.id, user, {
                      onActivity: () => lock.noteActivity(),
                      enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
                    })
                  : incidentNarrativeOwner(incident.id, user, {
                      isEditing: editing && editability.sections.narratives,
                      onActivity: () => lock.noteActivity(),
                      enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
                      offersModify: canEdit && !editing && !lock.takenOver && editability.sections.narratives,
                      offenseCodes,
                    })),
                onAddHasText: noteNarrativeText,
                // Each supplement the agency reviews carries its review, as on the case page (and on the classic incident
                // page, classic retirement B4): its state, the steps this user may take and its history. The Home's
                // supplement review queue opens the report, so reviewers decide it here.
                renderReview: (n, narrativeEditing) =>
                  showsSupplementReview(n) ? (
                    <SupplementReviewPanel
                      incidentId={incident.id}
                      narrative={n}
                      zone={settings.timeZoneId}
                      clock={settings.timeDisplayFormat}
                      editing={narrativeEditing}
                    />
                  ) : null,
              }}
              user={user}
              settings={settings}
              addTitleId="new-narrative-title"
              headingId="sec-narratives"
              // A supplement is written without the report's lock, so its form would always stand open: it waits behind its
              // button until somebody asks for it, or while it holds text.
              foldAddLabel={writesSupplements ? 'Write a supplement' : undefined}
              startAdding={folding.adding === 'narratives'}
            />
          </section>
        )}
      </>
    ),
    attachments: (
      <>
        {/* Files (roadmap 1.8): withheld, not shown empty, without records.read. Changed only in Modify (A12). */}
        {hasPermission(user, Permissions.recordsRead) && places.attachments === 'open' && (
          <section className={styles.card} aria-labelledby="sec-attachments">
            <h2 id="sec-attachments" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Attachments
            </h2>
            <AttachmentsSection
              owner={incidentAttachmentOwner(incident.id, user, {
                isEditing: editing && editability.sections.attachments,
                offersModify: canEdit && !editing && !lock.takenOver && editability.sections.attachments,
                onActivity: () => lock.noteActivity(),
                enabled: unlessDeleted(queryClient, incidentKeys.detail(incident.id)),
              })}
              user={user}
              settings={settings}
              headingId="sec-attachments"
              startAdding={folding.adding === 'attachments'}
            />
          </section>
        )}
      </>
    ),
    property: (
      <>
        {/* Property (roadmap 1.10): withheld, not shown empty, without property.read. It needs no lock on the report. */}
        {hasPermission(user, Permissions.propertyRead) && places.property === 'open' && (
          <section className={styles.card} aria-labelledby="sec-property">
            <h2 id="sec-property" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Property
            </h2>
            <IncidentPropertySection
              incident={incident}
              settings={settings}
              headingId="sec-property"
              onDraft={setPropertyDraft}
              approval={approvedChange}
              startAdding={folding.adding === 'property'}
              rows={reading}
            />
          </section>
        )}
      </>
    ),
    digitalEvidence: (
      <>
        {/* Digital evidence (roadmap 1.11, D22): the recordings other systems hold, part of the report whatever the evidence
            module's switch; withheld, not shown empty, without records.read. It needs no lock on the report. */}
        {hasPermission(user, Permissions.recordsRead) && !incident.isDeleted && places.digitalEvidence === 'open' && (
          <DigitalEvidenceCard
            incident={incident}
            settings={settings}
            user={user}
            startAdding={folding.adding === 'digitalEvidence'}
          />
        )}
      </>
    ),
    vehicles: (
      <>
        {/* Vehicles (roadmap 1.9): withheld, not shown empty, without vehicle.read. It needs no lock on the report. */}
        {hasPermission(user, Permissions.vehicleRead) && places.vehicles === 'open' && (
          <section className={styles.card} aria-labelledby="sec-vehicles">
            <h2 id="sec-vehicles" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              Vehicles
            </h2>
            <IncidentVehiclesSection
              incident={incident}
              settings={settings}
              headingId="sec-vehicles"
              approval={approvedChange}
              startAdding={folding.adding === 'vehicles'}
              startWith={folding.adding === 'vehicles' ? startWith : undefined}
              rows={reading}
            />
          </section>
        )}
      </>
    ),
    people: (
      <>
        {/* The people on the report (spec web-incidents, PR 5b): read with records.read; a deleted report has none. A
            person is added, changed and taken off at once, under no lock on the report, where the server takes it. */}
        {hasPermission(user, Permissions.recordsRead) && !incident.isDeleted && places.people === 'open' && (
          <section className={styles.card} aria-labelledby="sec-people">
            <h2 id="sec-people" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              People
            </h2>
            <PeopleSection
              incident={incident}
              user={user}
              settings={settings}
              headingId="sec-people"
              rules={peopleRules(incident, user, {
                // Editing an approved report is its amendment (a plain lock is refused): steadier than the review,
                // which may still be loading; the review covers a lock that has lapsed.
                ...approvedChange,
              })}
              onActivity={() => lock.noteActivity()}
              onDraft={setPersonDraft}
              onEditDraft={setPersonEditDraft}
              startAdding={folding.adding === 'people'}
              startWith={folding.adding === 'people' ? startWith : undefined}
              rows={reading}
            />
          </section>
        )}
      </>
    ),
    familyViolence: (
      <>
        {/* Family violence (post-MVP item 7): part of what the report says, changed while it is edited and saved by itself
            under the report's lock. After the people, whom it lists as victims. A deleted report has none. */}
        {!incident.isDeleted && (
          <section className={styles.card} aria-labelledby={familyViolenceHeadingId}>
            <FamilyViolenceSection
              incident={incident}
              user={user}
              settings={settings}
              editing={editing}
              canChange={canEdit && !lock.takenOver}
              onActivity={() => lock.noteActivity()}
              onDraft={setViolenceDraft}
            />
          </section>
        )}
      </>
    ),
    arrests: (
      <>
        {(hasPermission(user, Permissions.arrestRead) || hasPermission(user, Permissions.arrestWrite)) &&
          !incident.isDeleted &&
          places.arrests === 'open' && (
            <IncidentArrestsSection incident={incident} user={user} settings={settings} headingId="sec-arrests" />
          )}
      </>
    ),
    citations: (
      <>
        {(hasPermission(user, Permissions.citationRead) || hasPermission(user, Permissions.citationWrite)) &&
          !incident.isDeleted &&
          places.citations === 'open' && (
            <IncidentCitationsSection incident={incident} user={user} settings={settings} headingId="sec-citations" />
          )}
      </>
    ),
    nibrs: (
      <>
        {/* NIBRS (web-incidents PR 6): the segments change while the report is edited, each saved by itself under the
            report's lock; the exceptional clearance takes none. A deleted report has no NIBRS view. */}
        {!incident.isDeleted && (
          <section className={styles.card} aria-labelledby="sec-nibrs">
            <h2 id="sec-nibrs" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
              NIBRS
            </h2>
            <NibrsSection
              incident={incident}
              user={user}
              settings={settings}
              editing={editing}
              canChange={editability.sections.nibrs && !lock.takenOver}
              headingId="sec-nibrs"
              onActivity={() => lock.noteActivity()}
              onDraft={setNibrsDraft}
            />
          </section>
        )}
      </>
    ),
    notOnReport: (
      <EmptyParts
        id="sec-not-on-report"
        title="Not on this report"
        parts={foldingParts
          .filter(({ key }) => places[key] === 'folded')
          .map(({ key, headingId, label }) => ({
            headingId,
            label,
            add: addTo(key),
            onOpen: () => folding.open(key),
            takes: takesFromRecent(key),
          }))}
      />
    ),
  };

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
        eyebrow="Incident"
        pin={{ recordType: 'Incident', recordId: incident.id }}
        title={title}
        summary={incidentSummary(
          incident,
          sources.header,
          {
            readsNames: hasPermission(user, Permissions.nameRead),
            readsArrests: hasPermission(user, Permissions.arrestRead),
          },
          { zone, clock, needsApproval: approval === 'unknown' ? undefined : approval === 'required' },
        )}
        meta={
          <>
            <StatusBadge status={incident.status} />
            <span>ID {incident.recordNumber}</span>
            <span>Created {formatInstant(utcInstant(incident.createdAtUtc), zone, clock)}</span>
            {/* A deleted report has no restrictions to read (the route answers 404 for it). */}
            {!incident.isDeleted && (
              <RestrictionsPanel
                type="incidents"
                id={incident.id}
                noun="incident"
                recordKey={incidentKeys.detail(incident.id)}
              />
            )}
          </>
        }
        actions={
          <>
            {/* A deleted report has no print (the route answers 404 for it). */}
            {!incident.isDeleted && (
              <PrintReportButton
                user={user}
                readPermission={Permissions.incidentRead}
                print={printIncidentReport(incident.id)}
                fallbackName={`incident-${incident.recordNumber}.pdf`}
                hasUnsavedChanges={editing && pending}
              />
            )}
          </>
        }
        // Above the four cells, at full size: a lock, a void, a review is read before what the report says.
        notices={
          <>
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
                actions={
                  // Someone saved a newer version: the edits stay on screen until the user chooses to start from theirs.
                  saveError instanceof ApiProblem && saveError.code === ProblemCodes.concurrency ? (
                    <Button onPress={() => void showNewest()}>Discard my changes and show the newest version</Button>
                  ) : undefined
                }
              />
            )}
            {lifecycleDone && (
              <div ref={doneRef} tabIndex={-1}>
                <StatusMessage kind="success" dismissible onDismiss={() => setLifecycleDone(undefined)}>
                  {lifecycleDone}
                </StatusMessage>
              </div>
            )}
            <StateBanners incident={incident} zone={zone} clock={clock} approval={approval} />
            {/* Deleted, voided, closed and archived reports already say so in StateBanners. */}
            {!canEdit &&
              !incident.isLocked &&
              !incident.isDeleted &&
              !incident.isVoided &&
              incident.status !== 'Closed' &&
              incident.status !== 'Archived' &&
              editability.reason && <StatusMessage kind="info">{editability.reason}</StatusMessage>}

            {!reviewBelow && reviewSlot}
            {/* Reopen on request (1.1 PR 8): on a closed report, for its writers and for those who may reopen reports. */}
            <ReopenRequestSlot incident={incident} zone={zone} clock={clock} />
            {/* Records' check after approval (post-MVP item 14), where the agency has it on: the plain mark and its steps. */}
            <RecordsCheck incident={incident} zone={zone} clock={clock} editing={lock.mode !== 'view' || unsaved} />

            <LockBanner
              form={formId}
              lock={lock}
              holder={holder}
              canEdit={canEdit}
              isSaving={formState.isSubmitting || sending}
              onRelease={() => void release()}
              onModify={() => void modify()}
              saveBlocked={saveBlocked}
              shortcuts={{
                modify: showBinding(bindings?.modify),
                save: showBinding(bindings?.save),
                release: showBinding(bindings?.release),
              }}
            />
          </>
        }
      />

      {reviewBelow && reviewSlot}

      <SectionNav sections={withErrors(incidentSections, formState.errors)} />
      {/* Outside the editor's form: a submit inside the dialog's portal would reach it. */}
      <AmendmentReasonDialog
        isOpen={askAmendment}
        onCancel={() => {
          addAfterModify.current = undefined;
          setAskAmendment(false);
        }}
        onConfirm={amend}
      />
      <CorrectNumberDialog
        isOpen={correctingNumber}
        current={incident.details.incidentNum}
        onCancel={() => setCorrectingNumber(false)}
        onConfirm={correctNumber}
      />

      <LifecycleBar
        incident={incident}
        actions={actions}
        pending={pending}
        heldBy={heldBy}
        isSaving={sending}
        save={saveForTransition}
        onEditingEnded={async (a) => {
          // Close leaves edit mode and lets the lock go; void and delete release it on the server.
          // Void is offered in read mode only: there is no edit mode to leave, so nothing to announce.
          if (a.id === 'close') await lock.stopEditing().catch(() => undefined);
          else if (editing) lock.markReleased();
          // The record as the action left it, not this render's: after "Save and close" `defaults` still holds the
          // values from before the save, and resetting to them would show the pre-edit report.
          const latest = queryClient.getQueryData<Incident>(incidentKeys.detail(incident.id)) ?? incident;
          reset(valuesOf(latest, zone));
          setStaged(noStagedCharges);
          setStagedOfficers(null);
        }}
        onDone={(a) => {
          setSaved(false);
          setLifecycleDone(a.done);
        }}
        showReadiness={() => focusAfterDialog(() => readinessRef.current)}
      />
      {canEdit && (incident.status === 'Draft' || incident.status === 'Open') && (
        <ReadinessPanel
          ref={readinessRef}
          incidentId={incident.id}
          next={readinessStep(incident, gates, editing)}
          targets={readinessTargets}
        />
      )}

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={reading ? `${styles.layout} ${styles.reading}` : styles.layout}>
        <div
          className={styles.column}
          // A part somebody is working in stays, though its list turns out empty.
          onFocusCapture={(e) => {
            for (const { key, headingId } of foldingParts)
              if (places[key] === 'open' && e.target.closest(`[aria-labelledby~="${headingId}"]`)) folding.keep(key);
          }}
        >
          {(reading ? readingOrder : editingOrder).map((key) => (
            <Fragment key={key}>{parts[key]}</Fragment>
          ))}
        </div>

        <IncidentSideColumn
          incident={incident}
          settings={settings}
          user={user}
          zone={zone}
          clock={clock}
          reading={reading}
          numberLabels={labels}
          onCorrectNumber={mayCorrectNumber ? () => setCorrectingNumber(true) : undefined}
          holds={
            <>
              {/* What holds the report's evidence (roadmap 1.11, D11): for who reads evidence, while the module is on. It needs no lock on
                  the report. */}
              {hasPermission(user, Permissions.evidenceRead) && !incident.isDeleted && settings && (
                <ReportHolds ownerType="Incident" ownerId={incident.id} settings={settings} />
              )}
            </>
          }
        />
      </div>

      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel={editing ? 'Discard and release' : 'Discard and show the newest version'}
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
          setStaged(noStagedCharges);
          setStagedOfficers(null);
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
        {unsaved
          ? `You have unsaved changes to this incident${typing ? `, and ${typing}` : ''}. Leaving discards them and releases the lock.`
          : `${typing.charAt(0).toUpperCase()}${typing.slice(1)} is not saved. Leaving discards what you typed${editing ? ' and releases the lock' : ''}.`}
      </ConfirmDialog>
    </>
  );
}

function valuesOf(incident: Incident, zone: string): IncidentFormValues {
  return {
    ...timeValues(incident, zone),
    incidentNum: incident.details.incidentNum ?? '',
    cfsNum: incident.details.cfsNum ?? '',
    localNum: incident.details.localNum ?? '',
    description: incident.details.description ?? '',
    locationId: incident.locationId ?? null,
  };
}

/**
 * Inside the form: says, as the form is taken off the page, which part had the focus, by the part's heading id. Read in
 * the layout effect's cleanup, which runs while the focused field is still in the document.
 */
function OnLeavingForm({ onLeave }: { onLeave: (headingId: string) => void }) {
  const marker = useRef<HTMLSpanElement>(null);
  const leave = useEffectEvent(onLeave);
  useLayoutEffect(() => {
    const form = marker.current?.closest('form');
    return () => {
      const focused = document.activeElement;
      if (focused && form?.contains(focused))
        leave(focused.closest('section[aria-labelledby]')?.getAttribute('aria-labelledby') ?? '');
    };
  }, []);
  return <span ref={marker} hidden />;
}

// One name: read, and edited under its lock (Documents/specs/web-names.md, PR 2 and PR 3). The cards show what the
// Blazor name page shows that /api/v1 returns; Modify turns them into fields in place, as the incident editor does,
// the primary and secondary address chosen from the location index (classic retirement B8b). The name index detail
// (aliases, other dates of birth, identifiers, scars, marks and tattoos, address history, e-mail addresses, employers
// and the description history) is read and changed here (NameIndexDetail, classic retirement B8a), and so are the
// proposed updates (ProposedUpdates, B8b: copied into the form and marked applied by its save, or dismissed), the
// photos (RecordPhotos: added, made primary and removed under the lock), the merge history with its undo
// (NameMergeHistory) and the linked records with their move to another name (NameLinks; all three B8c). Print report
// gives the name record as a PDF (classic retirement B10, which removed the classic print page); "Merge with another
// name" opens the merge screen with this name first (B9); Related records opens the Relationships screen (classic
// retirement B3). The SSN is shown exactly as the API
// returns it (masked), a proposed one too; nothing here can show more.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { GitMerge, Network, Trash2 } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { ApiProblem, isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { PrintReportButton } from '../../components/DownloadButtons';
import { ErrorSummary, Form, applyServerErrors, serverFieldKey } from '../../components/form';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { indexAttachmentOwner } from '../../components/indexAttachments';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SectionNav } from '../../components/SectionNav';
import { sourceOf } from '../../components/sourceState';
import { StatusMessage } from '../../components/StatusMessage';
import { claimFocus } from '../../layout/focusHeading';
import { withErrors } from '../../layout/screenSections';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  deleteName,
  displayNamesQuery,
  locationQuery,
  nameKeys,
  nameLastReportQuery,
  nameLockRoutes,
  nameMugshotsQuery,
  nameQuery,
  printNameReport,
  NamePicklists,
  organizationTypesQuery,
  markNameDeleted,
  readName,
  saveName,
  unlessDeleted,
  type Name,
} from './api';
import './notice';
import { DuplicateReviewPanel, duplicateProblem, type DuplicateProblem } from '../../components/DuplicateReview';
import { calendarDate, displayName, formatDate, formatHeight, todayIn } from './nameDisplay';
import { Addresses, Card, Fact, Facts, NameFields, phone, type LabelOf } from './nameCards';
import { OrganizationPanel } from './organizations/OrganizationPanel';
import { OrganizationPeople } from './organizations/OrganizationPeople';
import { PriorNameDialog } from './organizations/PriorNameDialog';
import { renamesOrganization, type PriorNameAnswer } from './organizations/priorName';
import { labelOfType } from './organizations/organizationTypes';
import { formId } from './nameFields';
import {
  nameFormLabels,
  nameFormResolver,
  serverFields,
  toUpdateRequest,
  valuesOf,
  type DuplicateReview,
  type NameFormValues,
} from './nameForm';
import { nameScreenSections } from './screenSections';
import { nameSummary } from './nameSummary';
import { lastNameSearch, typedNameList } from './listSearch';
import { typedSearchState } from '../../components/typedSearch';
import { RecordPhotos } from '../photos/RecordPhotos';
import { usePicklistLabels } from './picklists';
import { nameProfileSections } from './profileSections';
import { NameIndexDetail } from './profile/NameIndexDetail';
import { NameLinks } from './merges/NameLinks';
import { NameMergeHistory } from './merges/NameMergeHistory';
import { ProposedUpdates } from './proposals/ProposedUpdates';
import { proposalFormValues } from './proposals/proposalValues';
import { resolveProposal, type NameProposedUpdate } from './proposals/proposalsApi';
import styles from './names.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A save refused for the prior name it was asked to keep (roadmap 1.13, D6): `name.prior-name.*`, or its date. */
const refusesPriorName = (e: unknown) =>
  e instanceof ApiProblem &&
  ((e.code?.startsWith('name.prior-name') ?? false) ||
    Object.keys(e.problem.errors ?? {}).some((key) => key.toLowerCase().endsWith('keeppriornameuntil')));

export function NameScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const queryClient = useQueryClient();
  // Never read again once deleted here: the deleted name answers 404.
  const readable = unlessDeleted(queryClient, id);
  const {
    data: name,
    error,
    // Read so that every read that lands renders the screen again, also one that brings the same name back.
    dataUpdatedAt,
  } = useQuery({
    ...nameQuery(id),
    refetchOnWindowFocus: true,
    enabled: valid ? readable : false,
  });
  // How many reads of the name have landed (each fetch, or a save's answer put in the cache): a read after a refused
  // save is one that lands once the count has moved on.
  const reads = dataUpdatedAt ? (queryClient.getQueryState(nameQuery(id).queryKey)?.dataUpdateCount ?? 0) : 0;
  // The agency's settings decide "today" (for ages), the zone and clock of the record's times and the lock timeout:
  // never guessed.
  const { data: settings, error: settingsError } = useAgencySettings();
  // Deleted here (a visit after leaving it): gone, with nothing read.
  if (!valid || isProblem(error, ProblemCodes.notFound) || (!name && !readable())) return <NameNotFound />;
  // A failed read again (offline, a server error, on focus) keeps the name on screen, with any unsaved edits; a first
  // load shows the error, and so does a refusal (401, 403): the server decides who may see the record.
  const refused = error instanceof ApiProblem && (error.status === 401 || error.status === 403);
  if (error && (!name || refused)) return <ProblemMessage error={error} action="Could not load the name" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (!name || !settings) return <p aria-busy="true">Loading the name…</p>;
  // Keyed on the record, so nothing of one name's screen (its notice, its form) carries over to another.
  return <NameProfile key={name.id} name={name} reads={reads} settings={settings} />;
}

function NameNotFound() {
  const user = useCurrentUser();
  useEffect(() => {
    document.title = 'Name not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Master name index"
        title="Name not found"
        meta="There is no name at this address that you can open. It may have been deleted."
      />
      <OtherAgencyHint />
      <Link
        to="/names"
        search={lastNameSearch(user.userId).search}
        state={typedSearchState(typedNameList, lastNameSearch(user.userId).typed)}
      >
        Search the names
      </Link>
    </>
  );
}

function NameProfile({
  name,
  reads,
  settings,
}: {
  name: Name;
  /** How many reads of the name have landed: one after a refused save is a newer read. */
  reads: number;
  settings: AgencySettings;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const today = todayIn(settings.timeZoneId);
  // Set once the name is deleted: the lock ending then must not read the deleted record again (a 404).
  const deleted = useRef(false);
  // The read again is returned, so that after a lock take-over editing starts from the newest read.
  const lock = useRecordLock(`name:${name.id}`, settings.lockTimeoutSeconds, nameLockRoutes(name.id), () =>
    deleted.current ? undefined : queryClient.invalidateQueries({ queryKey: nameKeys.all }),
  );
  const editing = lock.mode === 'editing';

  const defaults = useMemo(() => valuesOf(name), [name]);
  const form = useForm<NameFormValues>({
    resolver: nameFormResolver(today),
    // Focus goes to the error summary, which links to each field, not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch } = form;

  // A fresh read of the record (after a save, on focus) replaces every value the user has not changed; what they
  // changed, and the errors they are fixing, stay (formRefresh.ts). Not while a save is out (`sending`): a reset ends
  // React Hook Form's `isSubmitting`, which would offer Save again before the save's own answer resets the form.
  const [sending, setSending] = useState(false);
  useRefreshFromRead(form, defaults, { paused: sending });

  // Renew the lock on input, as the Blazor page does on activity.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  // The proposed update copied into the form ("Copy into the record"): its save marks it applied, under the lock the
  // save was made with, as the Blazor page does. Releasing or discarding without saving leaves it waiting.
  const [applying, setApplying] = useState<string>();
  // How the save closed it: applied (said with "Saved."), or the refusal to mark it applied after the record was saved.
  const [proposalApplied, setProposalApplied] = useState(false);
  const [proposalError, setProposalError] = useState<unknown>();
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [duplicate, setDuplicate] = useState<DuplicateProblem>();
  const [confirmBusiness, setConfirmBusiness] = useState(false);
  // Roadmap 1.13 PR 5b, D6: the answer to "Keep the old name as a prior name?" for the new name it was asked about (null:
  // not kept), and the save waiting on it.
  const [priorName, setPriorName] = useState<PriorNameAnswer>();
  const [askingPrior, setAskingPrior] = useState<{ values: NameFormValues; review?: DuplicateReview | undefined }>();
  const [confirmRelease, setConfirmRelease] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  // From the new-name form: created, or an existing record used by automatic linking (notice.ts). Shown once: the
  // history entry's state is cleared, so Back or a reload does not say it again.
  const noticeInState = useRouterState({ select: (s) => s.location.state.nameNotice });
  const [notice, setNotice] = useState(noticeInState);
  // It takes focus once shown (after the heading has), so a screen reader reads it rather than passing it by.
  const noticeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (noticeInState !== undefined)
      void navigate({ to: '/names/$nameId', params: { nameId: name.id }, state: {}, replace: true }).then(() =>
        claimFocus(noticeRef.current),
      );
  }, [noticeInState, navigate, name.id]);
  const [deleteError, setDeleteError] = useState<unknown>();
  // Someone saved a newer version after this edit began (409 `concurrency`, #278): shown as a lost lock. The changes
  // stay on screen read only, no Save or Modify is offered, and "Show the newest version" starts again from theirs.
  const [stale, setStale] = useState(false);
  // How many reads had landed when the save was refused: the record has been read again once another lands. Not
  // "once it shows another version": a copy of the name that had not caught up with its last save gets a new version
  // on every read, so two versions are never by themselves two saves. A ref, so the count is the one at the refusal,
  // not at the render that started the save.
  const [staleAfter, setStaleAfter] = useState<number>();
  const readsNow = useRef(reads);
  useEffect(() => {
    readsNow.current = reads;
  }, [reads]);
  const staleRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (stale) staleRef.current?.focus();
  }, [stale]);
  const [newestError, setNewestError] = useState<unknown>();
  // Said once the newest version replaced the refused edits, and focused: the button that asked for it has gone.
  const [showingNewest, setShowingNewest] = useState(false);
  const showingNewestRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (showingNewest) showingNewestRef.current?.focus();
  }, [showingNewest]);
  const canDelete = hasPermission(user, Permissions.nameDelete);

  // A new editing session starts clean: no "Saved." from the last one, no review of a save it did not send.
  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    // The prior-name question belongs to one Modify: a lapse, a take-over or a save ends it unanswered.
    setAskingPrior(undefined);
    if (editing) {
      setSaved(false);
      setProposalApplied(false);
      setProposalError(undefined);
      setDuplicate(undefined);
      setShowingNewest(false);
      setPriorName(undefined);
    }
  }

  // Delete, as on the Blazor page: offered while editing, confirmed first. The server refuses it under another user's
  // live lock (409), which the lock banner shows.
  const remove = async () => {
    setConfirmDelete(false);
    setDeleteError(undefined);
    try {
      await deleteName(name.id);
      // The delete released the lock on the server: end it here without a release call, and leave. The deleted
      // record is never read again (it answers 404): it is marked deleted first, which `unlessDeleted` reads whenever
      // a fetch is decided, so its query can be dropped even while something still watches it, and a later visit
      // says "Name not found". The lists are read again.
      markNameDeleted(queryClient, name.id);
      deleted.current = true;
      lock.markReleased();
      reset(defaults);
      await queryClient.cancelQueries({ queryKey: nameKeys.detail(name.id) });
      const back = lastNameSearch(user.userId);
      await navigate({
        to: '/names',
        search: back.search,
        state: { nameDeleted: name.recordNumber, typedSearch: { [typedNameList]: back.typed } },
      });
      queryClient.removeQueries({ queryKey: nameKeys.detail(name.id), exact: true });
      await queryClient.invalidateQueries({ queryKey: nameKeys.all });
    } catch (e) {
      // A lock refusal is the banner's to show, as on save.
      if (!(e instanceof ApiProblem && e.isLockConflict)) setDeleteError(e);
    }
  };

  const merged = Boolean(name.mergedIntoNameId) || name.isRetired;
  const canEdit = hasPermission(user, Permissions.nameWrite) && !merged;
  const heldByOther = name.isLocked && name.lockedByUserId !== user.userId;
  // Who holds the lock, created and last changed the name, by name, where the user may read display names
  // (records.read). Without it, the screen says "Locked" and shows the times only.
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const peopleIds = canReadNames
    ? [
        ...new Set(
          [heldByOther ? name.lockedByUserId : undefined, name.createdBy, name.modifiedBy].filter((id): id is string =>
            Boolean(id),
          ),
        ),
      ].sort()
    : [];
  const { data: holderNames } = useQuery(displayNamesQuery(peopleIds));
  const holderName = name.lockedByUserId ? holderNames?.[name.lockedByUserId] : undefined;
  // The banner names the holder from a refused Modify, and offers take-over, only while that refusal names the holder
  // the record shows (`userId`).
  const holder = name.isLocked
    ? { isYou: name.lockedByUserId === user.userId, name: holderName, userId: name.lockedByUserId }
    : undefined;

  const send = async (values: NameFormValues, review?: DuplicateReview, answered?: PriorNameAnswer) => {
    // An organization saved with a new name asks first whether to keep the old one (D6); the answer stands for that new
    // name, so a duplicate review's second send, or a retry, does not ask again.
    const renamed = renamesOrganization(name, values, Boolean(formState.dirtyFields.lastOrBusinessName));
    const answer = answered ?? priorName;
    if (renamed && answer?.newName !== renamed) {
      setAskingPrior({ values, review });
      return;
    }
    setSaveError(undefined);
    setUnplaced([]);
    setSaved(false);
    setProposalApplied(false);
    setProposalError(undefined);
    setSending(true);
    // The version the save says the edits began from: a refusal as stale means the server holds a newer one.
    const sentVersion = baseVersion.current;
    try {
      const updated = await saveName(name.id, {
        ...toUpdateRequest(values, name, review, (f) => Boolean(formState.dirtyFields[f])),
        expectedVersion: sentVersion ?? null,
        keepPriorNameUntil: renamed ? (answer?.until ?? null) : null,
      });
      setPriorName(undefined);
      setDuplicate(undefined);
      if (updated) queryClient.setQueryData(nameKeys.detail(name.id), updated);
      // The record is saved and its lock still held, so a proposal copied into the form can be marked applied. A
      // refusal does not undo the save: it is said beside it, and the proposal stays waiting.
      if (applying) {
        try {
          await resolveProposal(applying, true);
          setProposalApplied(true);
        } catch (e) {
          setProposalError(e);
        }
        setApplying(undefined);
      }
      await queryClient.invalidateQueries({ queryKey: nameKeys.all });
      // The form takes the record as now read, never what was typed: a replaced SSN does not stay in it.
      const fresh = updated ?? queryClient.getQueryData<Name>(nameKeys.detail(name.id));
      reset(
        fresh ? valuesOf(fresh) : { ...values, ssn: '', ssnReplace: false, ssnProposalId: '', ssnProposalMasked: '' },
      );
      setSaved(true);
      // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
      await lock.stopEditing().catch(() => undefined);
    } catch (e) {
      // A refusal of the prior name itself (no prior-name type switched on, a date the server will not take) drops the
      // answer, so the next save asks again and "Save without keeping it" can be chosen.
      if (refusesPriorName(e)) setPriorName(undefined);
      const dup = duplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => serverFields[serverFieldKey(n)]);
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else if (isProblem(e, ProblemCodes.concurrency)) {
        // As a lost lock: editing ends (the lock is let go; saving again would be refused the same way), the record is
        // read again for "Show the newest version", and the message takes focus, since Save has gone.
        // With nothing changed there is nothing to keep: the refusal says why, and the newer read shows.
        if (formState.isDirty) {
          setStale(true);
          setStaleAfter(readsNow.current);
        } else setSaveError(e);
        await lock.stopEditing().catch(() => undefined);
        void queryClient.invalidateQueries({ queryKey: nameKeys.all });
      } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
        // A lock refusal is the banner's to show: it says who took the lock, when and why, and keeps the edits.
        setSaveError(e);
      }
    } finally {
      setSending(false);
    }
  };
  const answerPriorName = (until: string | null) => {
    const asked = askingPrior;
    setAskingPrior(undefined);
    // Answered after the lock went (stale, taken over): nothing is sent, as the form's own submit.
    if (!asked || !editing || stale || lock.takenOver) return;
    const answer = { newName: asked.values.lastOrBusinessName.trim(), until };
    setPriorName(answer);
    void send(asked.values, asked.review, answer);
  };
  const submit = handleSubmit(
    (values) => send(values),
    () => setFailedSubmits((n) => n + 1),
  );

  // Leaves the changes refused as stale for the record as it is now, read again rather than taken from the cache, and
  // outside the cached query: a failed read leaves the edits and the message on screen, with why. Once the form is
  // clean, the next edit's version follows this read (`baseVersion`).
  const showNewest = async () => {
    const fresh = await readName(name.id);
    queryClient.setQueryData(nameKeys.detail(name.id), fresh);
    reset(valuesOf(fresh));
    setDuplicate(undefined);
    setStale(false);
    setNewestError(undefined);
    setShowingNewest(true);
  };

  // A description recorded in the name index detail is the record's current one when it is the newest: the name has
  // changed, so it is read again, and the form takes the new values where the user has not changed them
  // (useRefreshFromRead). The change is this edit's own, so the save that follows is checked against the version it
  // made, not the one the edit began with; only when nothing else had moved the version first, so a change from
  // elsewhere is still refused (as the Blazor page's OnProfileDescriptorsChangedAsync).
  const descriptionRecorded = async () => {
    const before = name.version;
    try {
      const fresh = await readName(name.id);
      queryClient.setQueryData(nameKeys.detail(name.id), fresh);
      if (baseVersion.current === before) baseVersion.current = fresh.version;
    } catch {
      // Read on the next focus or save instead: a save over the old version is refused as stale, which the screen shows.
      void queryClient.invalidateQueries({ queryKey: nameKeys.detail(name.id) });
    }
  };

  // The organization's type and closed date were saved under this edit's lock (OrganizationPanel): the name changed, so
  // the screen takes the saved record, and the details save that follows is checked against the version this change
  // made, as after a description (descriptionRecorded), only when nothing else had moved the version first.
  const organizationSaved = async (saved: Name | undefined) => {
    const before = name.version;
    if (saved) {
      queryClient.setQueryData(nameKeys.detail(name.id), saved);
      if (baseVersion.current === before) baseVersion.current = saved.version;
    }
    await queryClient.invalidateQueries({ queryKey: nameKeys.all });
  };

  // "Copy into the record": the lock first (Modify, unless already editing), then the proposal's details over the
  // form's, each marked changed so a read that lands meanwhile does not put the record's back. Nothing is saved.
  // With nothing unsaved, the record is read again once the lock is got, and the edit begins from that version: the
  // holder may have saved since this screen last read it, and the copy changes the form before Modify's own read lands
  // (as the Blazor page's StartModifyModeAsync reloads before filling the form). Edits kept from a lapse keep theirs.
  const copyProposal = async (proposal: NameProposedUpdate) => {
    if (lock.mode !== 'editing') {
      const keptEdits = formState.isDirty;
      if (!(await lock.startEditing())) return false;
      if (!keptEdits) {
        try {
          const fresh = await readName(name.id);
          queryClient.setQueryData(nameKeys.detail(name.id), fresh);
          reset(valuesOf(fresh));
          baseVersion.current = fresh.version;
        } catch {
          // Modify's own read still lands; a save over a version someone saved meanwhile is refused as stale, which the
          // screen shows.
        }
      }
    }
    const values = proposalFormValues(proposal);
    for (const field of Object.keys(values) as (keyof NameFormValues)[])
      form.setValue(field, values[field] as never, { shouldDirty: true });
    setApplying(proposal.id);
    lock.noteActivity();
    return true;
  };

  // A failed release call only leaves the lock to lapse on the server; the screen has stopped editing either way.
  const release = async () => {
    if (formState.isDirty) setConfirmRelease(true);
    else await lock.stopEditing().catch(() => undefined);
  };

  const bindings = useShortcuts({
    // Also on a record someone else holds: the refusal names them and says whether this user may take over.
    modify: canEdit && !editing && !lock.takenOver && !stale ? () => void lock.startEditing() : undefined,
    save: editing && !formState.isSubmitting && !sending ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  // Unsaved edits stay on screen and leaving asks first, whatever happened to the lock: lapsed, lost, or not got back
  // (Modify again failed). Not once the name is deleted.
  const unsaved = formState.isDirty;
  // The newer version, once read, holds exactly the refused edits (the refresh then resets the form fully): nothing is
  // left to copy, so the stale message, and the "Discard your changes?" it may have opened, give way to the newest
  // version, said and focused as "Show the newest version" would. Not before that read lands: edits typed back to the
  // record as shown are not the newest version.
  if (stale && !unsaved && staleAfter !== undefined && reads > staleAfter) {
    setStale(false);
    setConfirmRelease(false);
    setNewestError(undefined);
    setShowingNewest(true);
  }
  // The version the edits on screen began from (#278): while nothing is changed it follows each read, which the form
  // then shows; from the first change it stays, so a save over a version someone saved meanwhile (after a lapse, or
  // a save made while nobody held the lock) is refused with `concurrency` rather than undoing their change.
  const baseVersion = useEditBaseVersion(name.version, unsaved);
  // A copied proposal waits for the save only while its details are on screen: once editing has ended with nothing
  // left unsaved (released, discarded, the newest version shown), it waits on the record again.
  if (applying !== undefined && !editing && !unsaved) setApplying(undefined);
  const blocker = useUnsavedGuard(unsaved, {
    shouldBlock: () => unsaved && !deleted.current,
    beforeUnload: () => unsaved && !deleted.current,
  });

  // The form shows while editing, and read only while there are changes still to save.
  const showForm = editing || unsaved;
  const formType = watch('nameType');
  const isPerson = (showForm ? formType : name.nameType) !== 'Business';
  const label = usePicklistLabels([
    { type: NamePicklists.suffix, id: name.suffixId },
    { type: NamePicklists.sex, id: name.sexId },
    { type: NamePicklists.race, id: name.raceId },
    { type: NamePicklists.ethnicity, id: name.ethnicityId },
    { type: NamePicklists.hairColor, id: name.hairColorId },
    { type: NamePicklists.eyeColor, id: name.eyeColorId },
    { type: NamePicklists.skinTone, id: name.skinToneId },
    { type: NamePicklists.state, id: name.driversLicenseStateId },
  ]);
  const suffix = label(NamePicklists.suffix, name.suffixId);
  const title = displayName(name, suffix && suffix !== '…' ? suffix : undefined);
  const dob = calendarDate(name.dateOfBirth);
  const deceased = calendarDate(name.deceasedDate);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  // What the header says, by the reads the cards below make, each asked for once: an organization's type, the photos
  // (withheld without records.read, as their card is) and the primary address. And the newest report they are on.
  const { data: organizationTypes } = useQuery({ ...organizationTypesQuery, enabled: name.nameType === 'Business' });
  const { data: photos } = useQuery({ ...nameMugshotsQuery(name.id), enabled: canReadNames });
  const photo = photos?.find((p) => p.isPrimary) ?? photos?.[0];
  const canReadLocations = hasPermission(user, Permissions.locationRead);
  const readable = unlessDeleted(queryClient, name.id);
  const address = useQuery({
    ...locationQuery(name.primaryLocationId ?? ''),
    enabled: name.primaryLocationId && canReadLocations ? readable : false,
  });
  const lastReport = useQuery({ ...nameLastReportQuery(name.id), enabled: canReadNames ? readable : false });

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link
              to="/names"
              search={lastNameSearch(user.userId).search}
              state={typedSearchState(typedNameList, lastNameSearch(user.userId).typed)}
            >
              Names
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow={name.nameType === 'Business' ? 'Organization' : 'Person'}
        // A name merged away cannot be pinned (OwnRecordLabels leaves it out, and its pin state answers 404).
        pin={merged ? undefined : { recordType: 'Name', recordId: name.id }}
        title={`No. ${name.recordNumber}`}
        summary={nameSummary(name, {
          title,
          label,
          organizationType: labelOfType(organizationTypes ?? [], name.organizationType),
          today,
          when,
          photo: photo && { src: photo.publicUrl, isPrimary: photo.isPrimary },
          reports: sourceOf(lastReport, canReadNames),
          canReadProperty: hasPermission(user, Permissions.propertyRead),
          canReadVehicles: hasPermission(user, Permissions.vehicleRead),
          switchedOffModules: user.switchedOffModules?.map((m) => m.key),
          address: name.primaryLocationId ? sourceOf(address, canReadLocations) : undefined,
        })}
        meta={
          (name.isUnidentified || (merged && name.isLocked)) && (
            <>
              {name.isUnidentified && <span className={styles.typeBadge}>Unidentified person</span>}
              {/* A merged name has no lock banner; its lock still shows here. */}
              {merged && name.isLocked && <LockBadge isYou={name.lockedByUserId === user.userId} holder={holderName} />}
            </>
          )
        }
        actions={
          <>
            <PrintReportButton
              user={user}
              readPermission={Permissions.nameRead}
              print={printNameReport(name.id)}
              fallbackName={`name-${name.recordNumber}.pdf`}
              hasUnsavedChanges={editing && unsaved}
            />
            {/* GetRecordRelationshipsQuery needs records.read, which a customised role may leave out. */}
            {hasPermission(user, Permissions.recordsRead) && (
              <Link
                className={styles.secondaryLink}
                to="/names/by-number/$recordNumber/relationships"
                params={{ recordNumber: String(name.recordNumber) }}
              >
                <Network aria-hidden="true" />
                Related records
              </Link>
            )}
          </>
        }
        // Above the four cells, at full size: that the record was merged away and its lock are read before what it says.
        notices={
          <>
            {merged && (
              <StatusMessage kind="warning" title="This record was merged away">
                It was merged into{' '}
                {name.mergedIntoNameId ? (
                  <Link to="/names/$nameId" params={{ nameId: name.mergedIntoNameId }}>
                    {name.mergedIntoRecordNumber ? `name No. ${name.mergedIntoRecordNumber}` : 'another name'}
                  </Link>
                ) : (
                  'another name'
                )}
                {name.mergedAtUtc && ` on ${when(name.mergedAtUtc)}`}. It is kept so old paperwork still finds it, and
                it cannot be changed.
              </StatusMessage>
            )}
            <div ref={noticeRef} tabIndex={-1}>
              {notice?.kind === 'created' && !saved && (
                <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
                  Created.
                </StatusMessage>
              )}
              {notice?.kind === 'linked' && (
                <StatusMessage
                  kind="info"
                  title="This one was already in the index"
                  dismissible
                  onDismiss={() => setNotice(undefined)}
                >
                  Your agency links a new entry to an existing record when they clearly match, so this record was used
                  instead of a new one.
                  {notice.detailsProposed.length > 0 &&
                    ` The details you entered that differ were proposed as updates to it: ${notice.detailsProposed.join(', ')}. Review them under Proposed updates.`}
                </StatusMessage>
              )}
            </div>
            {saved && !editing && (
              <StatusMessage kind="success" dismissible>
                Saved.{proposalApplied && ' The proposed update was applied to the record.'}
              </StatusMessage>
            )}
            {proposalError !== undefined && (
              <ProblemMessage
                error={proposalError}
                action="The name was saved, but the proposed update could not be marked applied"
                onDismiss={() => setProposalError(undefined)}
              />
            )}
            {saveError !== undefined && (
              <ProblemMessage
                error={saveError}
                action="Could not save the name"
                onDismiss={() => setSaveError(undefined)}
              />
            )}
            {deleteError !== undefined && (
              <ProblemMessage
                error={deleteError}
                action="Could not delete the name"
                onDismiss={() => setDeleteError(undefined)}
              />
            )}
            {!canEdit && !merged && !name.isLocked && (
              <StatusMessage kind="info">You can read this name but not change it.</StatusMessage>
            )}

            {stale && (
              <div ref={staleRef} tabIndex={-1}>
                <StatusMessage
                  kind="error"
                  title="Someone saved a newer version of this name"
                  actions={<Button onPress={() => setConfirmRelease(true)}>Show the newest version</Button>}
                >
                  Your changes are not saved: the name changed after you began, and saving them would undo that change.
                  They stay on screen, read only, so you can copy them.
                </StatusMessage>
              </div>
            )}
            {newestError !== undefined && (
              <ProblemMessage
                error={newestError}
                action="Could not read the newest version"
                onDismiss={() => setNewestError(undefined)}
              />
            )}
            {showingNewest && (
              <div ref={showingNewestRef} tabIndex={-1}>
                <StatusMessage kind="info" dismissible onDismiss={() => setShowingNewest(false)}>
                  The newest version of this name is shown.
                </StatusMessage>
              </div>
            )}
            {/* Modify again failed (someone else took the lock): the lock banner says why; the changes stay until discarded. */}
            {unsaved && lock.mode === 'view' && !stale && (
              <StatusMessage
                kind="warning"
                title="Your changes are not saved"
                actions={<Button onPress={() => reset(defaults)}>Discard changes</Button>}
              >
                They stay on screen, read only, until you take the lock again and save them, or discard them.
              </StatusMessage>
            )}

            {!merged && (
              <LockBanner
                form={formId}
                lock={lock}
                holder={holder}
                canEdit={canEdit && !stale}
                isSaving={formState.isSubmitting || sending}
                onRelease={() => void release()}
                shortcuts={{
                  modify: showBinding(bindings?.modify),
                  save: showBinding(bindings?.save),
                  release: showBinding(bindings?.release),
                }}
              />
            )}
          </>
        }
      />

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={nameFormLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      {/* Only while editing: after a release, lapse or lost lock, "Save anyway" would send without the lock. */}
      {duplicate && editing && (
        <DuplicateReviewPanel
          problem={duplicate}
          mode="save"
          isSending={formState.isSubmitting || sending}
          onOpen={(nameId) => void navigate({ to: '/names/$nameId', params: { nameId } })}
          onConfirm={(review) => void handleSubmit((values) => send(values, review))()}
        />
      )}

      {/* Other areas' sections about this person (profileSections.tsx), each shown only to who may read it. */}
      {nameProfileSections.map((Section, i) => (
        <Section key={i} nameId={name.id} merged={merged} mergedIntoNameId={name.mergedIntoNameId} />
      ))}

      {/* A merged-away name holds none: they show on the name it was merged into. */}
      {!merged && (
        <ProposedUpdates
          name={name}
          canWrite={canEdit && !stale && !lock.takenOver}
          saving={sending}
          applyingId={applying}
          onCopy={copyProposal}
          when={when}
        />
      )}

      <div className={styles.layout}>
        {showForm ? (
          <Form
            id={formId}
            label="Name details"
            // Read only (the lock lapsed, was lost or not got back), Enter in a field must not send without the lock.
            onSubmit={(e) => {
              if (editing && !sending) void submit(e);
              else e.preventDefault();
            }}
            className={styles.column}
          >
            <NameFields
              control={control}
              isReadOnly={!editing}
              isPerson={isPerson}
              name={name}
              labelOf={label}
              nameType={formType}
              onNameType={(t: string) => {
                if (t === 'Business' && formType === 'Person') setConfirmBusiness(true);
                else form.setValue('nameType', t === 'Business' ? 'Business' : 'Person', { shouldDirty: true });
              }}
            />
            {editing && canDelete && (
              <div className={styles.formActions}>
                <Button variant="danger" onPress={() => setConfirmDelete(true)}>
                  <Trash2 aria-hidden="true" />
                  Delete name
                </Button>
              </div>
            )}
          </Form>
        ) : (
          <ReadView name={name} isPerson={isPerson} label={label} dob={dob} deceased={deceased} suffix={suffix} />
        )}

        <aside className={styles.side} aria-label="About this record">
          {/* Roadmap 1.13 PR 5a: the stored name's type and closed date, saved on their own under the lock (D2, D5). */}
          {name.nameType === 'Business' && (
            <OrganizationPanel
              name={name}
              editing={editing && !stale && !lock.takenOver}
              canWrite={canEdit}
              settings={settings}
              today={today}
              expectedVersion={baseVersion.current ?? name.version}
              onSaved={organizationSaved}
              onActivity={() => lock.noteActivity()}
            />
          )}
          {hasPermission(user, Permissions.recordsRead) && (
            <RecordPhotos
              owner={{ kind: 'name', id: name.id }}
              gallery={nameMugshotsQuery(name.id)}
              refreshes={[{ queryKey: ['names', 'list'] }]}
              headingId="name-photos"
              classes={{ card: styles.card, cardTitle: styles.cardTitle }}
              title={title}
              timeZoneId={settings.timeZoneId}
              canChange={
                hasPermission(user, Permissions.recordsWrite) &&
                hasPermission(user, Permissions.nameWrite) &&
                !merged &&
                !stale &&
                !lock.takenOver
              }
              editing={editing}
              onActivity={() => lock.noteActivity()}
            />
          )}
          <section className={styles.card} aria-labelledby="name-record">
            <h2 id="name-record" tabIndex={-1} className={styles.cardTitle}>
              Record
            </h2>
            <dl className={styles.facts}>
              <Fact label="Record number" mono>
                {String(name.recordNumber)}
              </Fact>
              <Fact label="Created">
                {when(name.createdAtUtc)}
                {holderNames?.[name.createdBy] && ` by ${holderNames[name.createdBy]}`}
              </Fact>
              <Fact label="Updated">
                {when(name.updatedAtUtc)}
                {name.modifiedBy && holderNames?.[name.modifiedBy] && ` by ${holderNames[name.modifiedBy]}`}
              </Fact>
            </dl>
          </section>
          {/* As the Blazor page: no merge while someone else holds the record's lock. */}
          {hasPermission(user, Permissions.nameMerge) && !merged && !heldByOther && (
            <MergeLink recordNumber={name.recordNumber} />
          )}
        </aside>
      </div>

      <div className={`${styles.column} ${styles.below}`}>
        <NameIndexDetail
          name={name}
          editing={editing}
          canWrite={canEdit && !stale}
          settings={settings}
          today={today}
          onActivity={() => lock.noteActivity()}
          onDescriptionRecorded={descriptionRecorded}
        />

        {/* Roadmap 1.13 PR 5b: the organization's contacts with their review, and its employees (D11 to D15). */}
        {name.nameType === 'Business' && (
          <OrganizationPeople
            name={name}
            editing={editing && !stale && !lock.takenOver}
            canWrite={canEdit}
            settings={settings}
            today={today}
            onActivity={() => lock.noteActivity()}
          />
        )}

        {/* This agency's files (roadmap 1.8 PR 6b): withheld, not shown empty, without records.read. A merged-away
          name holds none: they moved to the name it was merged into. */}
        {!merged && canReadNames && (
          <section className={styles.card} aria-labelledby="name-attachments">
            <h2 id="name-attachments" tabIndex={-1} className={styles.cardTitle}>
              Attachments
            </h2>
            <AttachmentsSection
              owner={indexAttachmentOwner('names', name.id, user, {
                heldByOther,
                onActivity: () => lock.noteActivity(),
                enabled: unlessDeleted(queryClient, name.id),
              })}
              user={user}
              settings={settings}
              headingId="name-attachments"
            />
          </section>
        )}

        <NameMergeHistory nameId={name.id} editing={editing || unsaved} when={when} />

        {/* As the Blazor page: for reviewers, and not on a name merged away (its records moved to the survivor). */}
        {hasPermission(user, Permissions.nameMerge) && !merged && (
          <NameLinks nameId={name.id} isOrganization={name.nameType === 'Business'} />
        )}
      </div>

      <SectionNav sections={withErrors(nameScreenSections(isPerson), formState.errors)} />

      {askingPrior && editing && !stale && !lock.takenOver && (
        <PriorNameDialog
          oldName={name.lastOrBusinessName}
          newName={askingPrior.values.lastOrBusinessName.trim()}
          today={today}
          onCancel={() => setAskingPrior(undefined)}
          onKeep={(until) => answerPriorName(until)}
          onDiscard={() => answerPriorName(null)}
          onActivity={() => lock.noteActivity()}
        />
      )}
      <ConfirmDialog
        isOpen={confirmBusiness}
        title="Change this name to an organization?"
        confirmLabel="Change to an organization"
        onCancel={() => setConfirmBusiness(false)}
        onConfirm={() => {
          setConfirmBusiness(false);
          form.setValue('nameType', 'Business', { shouldDirty: true });
        }}
      >
        Saving it as an organization clears the person-only details: names other than the organization’s name, date and
        place of birth, the physical description, identification and modus operandi.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmDelete}
        title={`Delete name No. ${name.recordNumber}?`}
        confirmLabel="Delete"
        onCancel={() => setConfirmDelete(false)}
        onConfirm={() => void remove()}
      >
        The name leaves the index and every search. The record itself is kept, so it can be restored, but no screen does
        that yet.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel={editing ? 'Discard and release' : 'Discard and show the newest version'}
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          if (stale) {
            // A take-over that landed meanwhile left the lock lost: end that too.
            if (lock.mode !== 'view') void lock.stopEditing().catch(() => undefined);
            // Not read: the changes and the message stay, with why.
            void showNewest().catch(setNewestError);
            return;
          }
          reset(defaults);
          setDuplicate(undefined);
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
        You have unsaved changes to this name. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

function ReadView({
  name,
  isPerson,
  label,
  dob,
  deceased,
  suffix,
}: {
  name: Name;
  isPerson: boolean;
  label: LabelOf;
  dob: string | undefined;
  deceased: string | undefined;
  suffix: string | undefined;
}) {
  return (
    <div className={styles.column}>
      <Card id="name-identity" title={isPerson ? 'Identity' : 'Organization'}>
        <Facts>
          <Fact label={isPerson ? 'Last name' : 'Organization name'}>{name.lastOrBusinessName}</Fact>
          {isPerson && (
            <>
              <Fact label="First name">{name.firstName}</Fact>
              <Fact label="Middle name">{name.middleName}</Fact>
              <Fact label="Suffix">{suffix}</Fact>
              <Fact label="Date of birth">{formatDate(dob)}</Fact>
              <Fact label="Place of birth">{name.placeOfBirth}</Fact>
              <Fact label="Deceased">{formatDate(deceased)}</Fact>
              <Fact label="US citizen">{name.isCitizen ? 'Yes' : 'No'}</Fact>
              <Fact label="Unidentified">{name.isUnidentified ? 'Yes (John or Jane Doe)' : 'No'}</Fact>
            </>
          )}
        </Facts>
      </Card>

      <Card id="name-phones" title="Phone numbers">
        <Facts>
          <Fact label="Primary">{phone(name.primaryPhone, name.primaryPhoneExtension)}</Fact>
          <Fact label={isPerson ? 'Work' : 'Secondary'}>{phone(name.workPhone, name.workPhoneExtension)}</Fact>
          <Fact label="Other">{phone(name.otherPhone, name.otherPhoneExtension)}</Fact>
        </Facts>
      </Card>

      {isPerson && (
        <>
          <Card id="name-description" title="Physical description">
            <Facts>
              <Fact label="Sex">{label(NamePicklists.sex, name.sexId)}</Fact>
              <Fact label="Race">{label(NamePicklists.race, name.raceId)}</Fact>
              <Fact label="Ethnicity">{label(NamePicklists.ethnicity, name.ethnicityId)}</Fact>
              <Fact label="Height">{formatHeight(name.heightInches)}</Fact>
              <Fact label="Weight">{name.weightLbs ? `${name.weightLbs} lb` : undefined}</Fact>
              <Fact label="Hair">{label(NamePicklists.hairColor, name.hairColorId)}</Fact>
              <Fact label="Eyes">{label(NamePicklists.eyeColor, name.eyeColorId)}</Fact>
              <Fact label="Skin tone">{label(NamePicklists.skinTone, name.skinToneId)}</Fact>
            </Facts>
          </Card>

          <Card id="name-identification" title="Identification">
            <Facts>
              <Fact label="SSN" mono>
                {name.socialSecurityNumber}
              </Fact>
              <Fact label="FBI number" mono>
                {name.fbiNumber}
              </Fact>
              <Fact label="Local number" mono>
                {name.localNumber}
              </Fact>
              <Fact label="Fingerprint class" mono>
                {name.fingerprintClassification}
              </Fact>
              <Fact label="Driver’s license" mono>
                {name.driversLicenseNumber}
              </Fact>
              <Fact label="License state">{label(NamePicklists.state, name.driversLicenseStateId)}</Fact>
            </Facts>
          </Card>

          <Card id="name-mo" title="Modus operandi">
            {name.modusOperandi ? (
              <p className={styles.prewrap}>{name.modusOperandi}</p>
            ) : (
              <p className={styles.empty}>None recorded.</p>
            )}
          </Card>
        </>
      )}

      <Addresses name={name} />
    </div>
  );
}

/** The merge screen with this name as the first of the two (classic retirement B9). */
function MergeLink({ recordNumber }: { recordNumber: number }) {
  return (
    <section className={styles.card} aria-labelledby="name-merge">
      <h2 id="name-merge" tabIndex={-1} className={styles.cardTitle}>
        Merge
      </h2>
      <p className={styles.muted}>Another record of the same person or business can be merged into this one.</p>
      <ul className={styles.linkList}>
        <li>
          <Link to="/names/merge" search={{ first: recordNumber }}>
            <GitMerge aria-hidden="true" />
            Merge with another name
          </Link>
        </li>
      </ul>
    </section>
  );
}

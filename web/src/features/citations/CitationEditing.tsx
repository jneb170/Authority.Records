// The citation's own details edited under its lock (Documents/specs/web-citations.md, "Record", "Editing", PR 3a), as
// the arrest record does: Modify, Save and Release with the shared lock and banner, the form refreshed from every newer
// read, the version the edit began from sent with the save. On an issued citation the action is "Correct issued
// citation…", never the plain Modify or its key: it says first that the defendant's copy does not change, because the
// server allows the edit under the lock but how an issued citation is corrected is the agency's procedure and the owner's
// decision (spec, "Decisions taken"). A correction asks why: required while the agency's CitationCorrectionReason setting
// says so (the owner's decision of 30 November 2026), the server's refusal shown on the field, and each saved one listed
// in the citation's corrections (CorrectionsSection.tsx). The defendant (PR 3b) is edited here too: another name chosen
// or created, or a fresh copy from the name record, is staged and done by the server on save; the snapshot's own fields
// are edited as the citation's record, never the name record's (DefendantSection.tsx). The vehicle, the violation and
// its flags, the court appearance, the officer, the acknowledgement and the state's form fields (PR 4) are edited here
// too (CitationParts.tsx); a part not changed goes back exactly as read (citationForm.ts). Charges and incidents (PR 5)
// are staged in their sections (CitationCharges.tsx, CitationIncidents.tsx) and sent in the same save, reconciled with
// the newest read of the links (citationLinks.ts); a refusal about one of them is shown on its section, all kept.
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useController, useForm, useWatch, type Control } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { restrictionKeys } from '../../api/restrictions';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  ErrorSummary,
  FormDateTimeField,
  FormTextField,
  applyServerErrors,
  fieldId,
  serverFieldKey,
} from '../../components/form';
import { LocationPicker } from '../../components/LocationPicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField } from '../../components/fields';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock, type RecordLockState } from '../../locks/useRecordLock';
import { otherZoneLabel, recordedInAnotherZone, resolveLocal } from '../../time/zonedTime';
import { picklistSettingQuery } from '../arrests/api';
import { PicklistField } from '../arrests/PicklistField';
import {
  CitationPicklists,
  citationChargesQuery,
  citationIncidentsQuery,
  citationKeys,
  citationLockRoutes,
  citationQuery,
  saveCitation,
  unlessDeleted,
  type Citation,
} from './api';
import { UnpickedTextDialog, useUnpickedText } from '../../components/unpickedText';
import { chargeSearchId, CitationCharges } from './CitationCharges';
import { CitationIncidents, incidentLinkCodes } from './CitationIncidents';
import {
  hasCitationLinkChanges,
  noCitationLinks,
  pruneCitationLinks,
  reconcileCitationLinks,
  type CitationLinkChanges,
  type StagedCitationLinks,
} from './citationLinks';
import { blankSnapshot, snapshotFields, type SnapshotField } from '../arrests/arrestForm';
import {
  citationFormSchema,
  citationLabels,
  citationNumMaxLength,
  citationServerFields,
  citationValues,
  correctionReasonMaxLength,
  courtDraftWarning,
  defendantMoved,
  descriptionMaxLength,
  issueDateChoices,
  loadedSnapshotOf,
  toUpdateCitationRequest,
  type CitationFormValues,
} from './citationForm';
import { useAnnouncement } from '../arrests/useAnnouncement';
import {
  DefendantSection,
  defendantCopyId,
  defendantRemoveId,
  defendantSearchId,
  keepDefendantId,
  keepRecordedId,
} from './DefendantSection';
import {
  AcknowledgementFields,
  CourtAppearanceFields,
  OfficerFields,
  StateFormFields,
  VehicleFields,
  ViolationFields,
  type PartsProps,
} from './CitationParts';
import { StopQuestion } from '../field-contacts/StopQuestion';
import styles from './citations.module.css';
import type { NibrsDraft } from '../nibrs/arrestee/ArresteeNibrsSection';
import { focusWhenPresent } from '../../components/focusAfterDialog';

export const citationFormId = 'citation';

export interface CitationEditing {
  editing: boolean;
  /** The plain Modify is on offer now (a pending citation this user may edit, not being edited): the narratives say so. */
  offersModify: boolean;
  /**
   * The fields are shown, not the record's facts: while editing, and after an edit ended unsaved (the lock lapsed or was
   * lost, or a version conflict), when they show the values typed, read only, so they can be copied or saved again.
   */
  showFields: boolean;
  /** The location on screen in the form (the typed one while `showFields`), for the Place section's read-only view. */
  locationId: string;
  /** Messages and the lock banner, for the record's header. */
  top: ReactNode;
  /** What a refused save asks to correct, with links to the fields. */
  errors: ReactNode;
  /** The Citation section's fields while editing. */
  details: ReactNode;
  /** The Place section's picker while editing. */
  place: ReactNode;
  /** The defendant and their snapshot, while the fields are shown. */
  defendant: ReactNode;
  /** The rest of the form's sections' fields, while the fields are shown (CitationParts.tsx). */
  parts: {
    vehicle: ReactNode;
    violation: ReactNode;
    court: ReactNode;
    officer: ReactNode;
    acknowledgement: ReactNode;
    stateForm: ReactNode;
    /** The Charges and Incidents sections, in read mode too: in Modify they stage changes sent with Save. */
    charges: ReactNode;
    incidents: ReactNode;
  };
  /** The confirmations. */
  dialogs: ReactNode;
  submit: (e?: React.BaseSyntheticEvent) => Promise<void>;
  /** The citation's lock, for Issue (sent under it) and Delete (which lets it go first). */
  lock: RecordLockState;
  /** Changes on screen not saved yet: typed, or a defendant, copy or link staged. */
  dirty: boolean;
  /** A charge typed and not chosen: Issue saves first for it too, which asks about it. */
  typedCharge: () => boolean;
  /**
   * Changes that leaving would lose and the leave prompt guards: `dirty` while editing, and after an edit that ended
   * unsaved (the lock lapsed or lost, a version conflict), while the values typed still show.
   */
  unsaved: boolean;
  /** A save is being sent. */
  saving: boolean;
  /** The save before an Issue, keeping the lock: true only when it was saved (CitationActions). */
  saveForIssue: () => Promise<boolean>;
  /** Drops what is on screen and staged, back to the record as read (before a delete the user confirmed). */
  discard: () => void;
}

export function useCitationEditing(
  citation: Citation,
  settings: AgencySettings,
  /** The lock holder's display name, as the record screen read it. */
  holderName: string | undefined,
  /** Formats a UTC instant in the agency's zone and clock, for the dates the link sections show. */
  when: (utc: string) => string,
  /** When the snapshot was last recorded, formatted, and by whom (a copy or a save of typed details). */
  lastRecorded?: string,
  /**
   * Something typed in the record's NIBRS section and not saved: `any` makes leaving ask first, as for the fields;
   * `fields` (the arrestee fields, which are saved under this lock) also keeps the edit open after Save and makes
   * Release ask.
   */
  otherDraft: NibrsDraft = { fields: false, any: false },
): CitationEditing {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  const modes = settings;
  const lock = useRecordLock(
    `citation:${citation.id}`,
    settings.lockTimeoutSeconds,
    citationLockRoutes(citation.id),
    // Returned so the lock flow waits for the newest read before it shows the values (frontend-conventions).
    () => queryClient.invalidateQueries({ queryKey: citationKeys.all }),
  );
  const editing = lock.mode === 'editing';

  const courtSetting = useQuery(picklistSettingQuery(CitationPicklists.court));
  // Where the agency requires a court, a pending citation is saved without one and the field warns; only an issued
  // citation's save needs one, as issuing does (usability item 7, "warn, don't block, on drafts").
  const courtRequired = courtSetting.data?.isRequired ?? false;
  const courtNeededToSave = courtRequired && citation.isIssued;
  // The agency's CitationCorrectionReason setting (GET /agency/settings); the save's validator decides in the end.
  const reasonRequired = settings.citationCorrectionReasonRequired;

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  // Someone else saved since this edit began (409 `concurrency`): the edit ends as a lost lock does, the values stay on
  // screen read only until the user shows the newest version.
  const [conflict, setConflict] = useState(false);
  const [failedSubmits, setFailedSubmits] = useState(0);
  // Another defendant chosen, or a fresh copy from the name record asked for: done by the server on save.
  const [stagedDefendant, setStagedDefendant] = useState<{ id: string; label: string }>();
  const [copyStaged, setCopyStaged] = useState(false);
  // "Remove the defendant" (the classic page's Clear Name): no name linked after the save, the details recorded kept.
  const [removeStaged, setRemoveStaged] = useState(false);
  // The defendant the user started from: a snapshot edited for one person never lands on another. A save that would
  // put it on another (someone else changed the defendant meanwhile) is not sent.
  const [startedDefendantId, setStartedDefendantId] = useState<string | null | undefined>(citation.defendantNameId);
  const [defendantChanged, setDefendantChanged] = useState(false);
  // The incidents and charges staged in Modify (citationLinks.ts), sent with Save, and a save's refusal about them,
  // shown on their section with everything staged kept.
  const [links, setLinks] = useState<StagedCitationLinks>(noCitationLinks);
  const [incidentRefusal, setIncidentRefusal] = useState<unknown>();
  const [chargeRefusal, setChargeRefusal] = useState<unknown>();
  // The links as last read (the sections read the same queries), so a staged change someone else already made no
  // longer counts as unsaved. Read only by a role that may (incident.read, charge.read).
  const mayReadIncidents = hasPermission(user, Permissions.incidentRead);
  const mayReadCharges = hasPermission(user, Permissions.chargeRead);
  const notDeleted = unlessDeleted(queryClient, citation.id);
  const linkedIncidents = useQuery({
    ...citationIncidentsQuery(citation.id),
    enabled: () => mayReadIncidents && notDeleted(),
  });
  const linkedCharges = useQuery({
    ...citationChargesQuery(citation.id),
    enabled: () => mayReadCharges && notDeleted(),
  });

  const defaults = useMemo(() => citationValues(citation, zone), [citation, zone]);
  const form = useForm<CitationFormValues>({
    // Built at each check, so "now" for the future check is the time of the press, and the rules follow the newest
    // read (the time and choice as loaded, whether it is issued) and the court setting.
    resolver: (values, context, options) =>
      zodResolver(
        citationFormSchema({
          zone,
          modes,
          now: Date.now(),
          courtRequired: courtNeededToSave,
          timeUnknown: citation.issuedAtTimeUnknown,
          isIssued: citation.isIssued,
          reasonRequired,
          loaded: { issueDate: defaults.issueDate, issueDateChoice: defaults.issueDateChoice },
          loadedSnapshot: loadedSnapshotOf(defaults),
        }),
      )(values, context, options),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset: resetForm, formState, watch } = form;
  const { field: location } = useController({ name: 'locationId', control });
  const typedCourt = useWatch({ control, name: 'courtId' });
  // Paused while this screen's own save is out: its answer lands in the cache first, and a refresh then would end the
  // form's submitting state and offer Save again (formRefresh.ts).
  const [saving, setSaving] = useState(false);
  useRefreshFromRead(form, defaults, { paused: saving });
  const staged = Boolean(stagedDefendant) || copyStaged || removeStaged;
  // Staging a defendant, a copy or a link is a change too: the version the edit began from stays from then on.
  const editBase = useEditBaseVersion(
    citation.version ?? undefined,
    formState.isDirty || staged || hasCitationLinkChanges(links),
  );
  // The defendant follows each read while nothing in the snapshot is typed and nothing is staged: the snapshot's
  // untouched fields follow the same read (useRefreshFromRead), so what the user then edits is the new defendant's.
  const snapshotTyped = snapshotFields.some((f) => formState.dirtyFields[f as SnapshotField]);
  useEffect(() => {
    if (snapshotTyped || staged) return;
    setStartedDefendantId(citation.defendantNameId);
  }, [snapshotTyped, staged, citation.defendantNameId]);
  const reset = useCallback(
    (values: CitationFormValues, version: string | null) => {
      resetForm(values);
      editBase.current = version ?? undefined;
    },
    [resetForm, editBase],
  );

  // Renew the lock on input. A typed time drops the choice made for the time before it.
  useEffect(() => {
    const subscription = watch((_, { name, type }) => {
      lock.noteActivity();
      if (name === 'issueDate' && type === 'change') form.setValue('issueDateChoice', undefined, { shouldDirty: true });
    });
    return () => subscription.unsubscribe();
  }, [watch, lock, form]);

  // [RequiresPermission(citation.write)] on the lock and the save. Pending or issued: there is no state in which the
  // server refuses the edit (no void), so it is offered on both, the issued one as a correction.
  const mayWrite = hasPermission(user, Permissions.citationWrite);
  const mayModify = mayWrite && !conflict;
  const correcting = citation.isIssued;
  const holder = citation.isLocked
    ? {
        isYou: citation.lockedByUserId === user.userId,
        // A refused Modify (409) names the holder too.
        name: lock.problem?.problem.lockedBy?.displayName ?? holderName,
        userId: citation.lockedByUserId,
      }
    : undefined;

  const savingNow = useRef(false);
  // Whether the last save sent was saved: Issue saves first and goes on only then.
  const lastSaveOk = useRef(false);
  const unpicked = useUnpickedText<{ values: CitationFormValues; keepLock: boolean }>();
  /** `keepLock`: the save before an Issue, which needs the lock it is under (the server issues only under it). */
  const save = async (values: CitationFormValues, keepLock = false) => {
    lastSaveOk.current = false;
    // Only under the lock: a question left open while the lock lapsed must not send the save without it.
    if (savingNow.current || conflict || lock.mode !== 'editing') return;
    if (unpicked.hold([{ id: chargeSearchId, label: 'Add a charge' }], { values, keepLock })) return;
    savingNow.current = true;
    setSaving(true);
    setSaveError(undefined);
    setUnplaced([]);
    setSaved(false);
    setIncidentRefusal(undefined);
    setChargeRefusal(undefined);
    try {
      // The newest read, so every part not edited here goes back as it is now, not as this screen loaded it, and with
      // it the links whose changes are staged, so those are reconciled with the same moment (never a cached read, or
      // an empty list from a first load that failed).
      const incidentsStaged = links.addIncidents.length > 0 || links.removeIncidentIds.length > 0;
      const chargesStaged = links.addCharges.length > 0 || links.removeChargeIds.length > 0;
      let latest: Citation;
      let linkChanges: CitationLinkChanges;
      try {
        const [fresh, incidents, charges] = await Promise.all([
          queryClient.fetchQuery({ ...citationQuery(citation.id), staleTime: 0 }),
          incidentsStaged
            ? queryClient.fetchQuery({ ...citationIncidentsQuery(citation.id), staleTime: 0 })
            : Promise.resolve(undefined),
          chargesStaged
            ? queryClient.fetchQuery({ ...citationChargesQuery(citation.id), staleTime: 0 })
            : Promise.resolve(undefined),
        ]);
        latest = fresh;
        linkChanges = reconcileCitationLinks(
          links,
          incidents?.map((l) => l.incidentId) ?? [],
          charges?.map((c) => c.chargeId) ?? [],
        );
      } catch (e) {
        setSaveError(e);
        return;
      }
      const changed = (f: keyof CitationFormValues) => Boolean(formState.dirtyFields[f]);
      const defendant = { stagedId: stagedDefendant?.id, refresh: copyStaged, remove: removeStaged };
      if (defendantMoved(latest, startedDefendantId, changed, defendant)) {
        setDefendantChanged(true);
        focusWhenPresent(() => document.getElementById('citation-defendant-changed'));
        return;
      }
      const body = toUpdateCitationRequest(
        values,
        latest,
        changed,
        { zone, modes, earlierHearingWaives: settings.citationMinimumWaivedOnEarlierHearingDemand },
        editBase.current ?? null,
        defendant,
        linkChanges,
      );
      try {
        const updated = await saveCitation(citation.id, body);
        if (updated) queryClient.setQueryData(citationKeys.detail(citation.id), updated);
        // Another person cited may be a juvenile, which marks the citation (Juvenile): the line at its top says so.
        void queryClient.invalidateQueries({ queryKey: restrictionKeys.marks('citations', citation.id) });
        // The issue checklist, charges and incidents are under the detail key: all read again.
        await queryClient.invalidateQueries({ queryKey: citationKeys.all });
        let savedVersion: string | null = updated?.version ?? null;
        if (!updated) {
          try {
            savedVersion =
              (await queryClient.fetchQuery({ ...citationQuery(citation.id), staleTime: 0 })).version ?? null;
          } catch {
            savedVersion = null;
          }
        }
        // The reason was this correction's: the next one gives its own. A 204 (a role that may save but not read) has no
        // masked copy to show: a typed SSN is not kept on screen, and after another defendant or a copy from the name
        // record the details on screen are no longer the ones recorded.
        const kept: CitationFormValues = updated
          ? citationValues(updated, zone)
          : body.defendantNameId !== (latest.defendantNameId ?? null) || body.refreshAtTimeOfName
            ? { ...values, ...blankSnapshot }
            : { ...values, sSsn: values.sSsnMode === 'replace' ? '' : values.sSsn };
        reset({ ...kept, correctionReason: '' }, savedVersion);
        setStartedDefendantId(updated ? (updated.defendantNameId ?? null) : body.defendantNameId);
        setStagedDefendant(undefined);
        setCopyStaged(false);
        setRemoveStaged(false);
        setDefendantChanged(false);
        setLinks(noCitationLinks);
        setSaved(true);
        lastSaveOk.current = true;
        // The edit is over once it is saved, as on the incident: nothing on the server needs the lock kept, and a
        // lock left held made the next Modify look like a resumed one ("Resume editing") with its warning again. The
        // save before an Issue keeps it: Issue is sent under it next. So does a save with the NIBRS fields still open:
        // they are saved by their own button, under this lock, and ending the edit would drop what was typed there.
        if (!keepLock && !otherDraft.fields) await lock.stopEditing().catch(() => undefined);
      } catch (e) {
        if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
          setConflict(true);
          void lock.stopEditing();
          void queryClient.invalidateQueries({ queryKey: citationKeys.all });
          focusWhenPresent(() => document.getElementById('citation-version-conflict'));
          return;
        }
        // A refusal about one of the links goes on its section, everything staged kept. Without the section (a role
        // that cannot read that type) it is the save's own error.
        if (e instanceof ApiProblem && e.code !== undefined) {
          if (mayReadIncidents && incidentLinkCodes.includes(e.code)) {
            setIncidentRefusal(e);
            focusWhenPresent(() => document.getElementById('citation-incidents-title'));
            return;
          }
          if (mayReadCharges && e.code === 'charge.not-in-effect') {
            setChargeRefusal(e);
            focusWhenPresent(() => document.getElementById('citation-charges-title'));
            return;
          }
        }
        const { handled, unplaced: rest } = applyServerErrors(
          e,
          form,
          (name) => citationServerFields[serverFieldKey(name)],
        );
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
        } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
          // A lock refusal is the banner's to show; it keeps the edits.
          setSaveError(e);
        }
      }
    } finally {
      savingNow.current = false;
      setSaving(false);
    }
  };

  const [confirmBlankNumber, setConfirmBlankNumber] = useState(false);
  // The question belongs to the edit that asked it: once the lock is let go, lapses or is lost, it is withdrawn, so it
  // never comes back by itself on the next Modify.
  useEffect(() => {
    if (!editing) setConfirmBlankNumber(false);
  }, [editing]);
  const checkThenSave = async (values: CitationFormValues, keepLock = false) => {
    // A date input left half filled reads as blank, which the save would send as a cleared value: it is refused here
    // instead, so a court appearance or affidavit date is never deleted by a slip of the keyboard. The defendant's date
    // of birth and the issue date are on this form too. A DateTimeField keeps a half-typed date only once it is left;
    // saved from the keyboard while still in it, its date part (the field's id) is still checked here.
    const partial = (['issueDate', 'fAppearance', 'fAffidavitDate', 'sDateOfBirth'] as const).filter(
      (f) => (document.getElementById(fieldId(citationFormId, f)) as HTMLInputElement | null)?.validity?.badInput,
    );
    if (partial.length > 0) {
      for (const f of partial)
        form.setError(f, {
          type: 'partial',
          message:
            f === 'fAffidavitDate' || f === 'sDateOfBirth'
              ? 'Enter the whole date, or clear the field.'
              : 'Enter the whole date and time, or clear the field.',
        });
      setFailedSubmits((n) => n + 1);
      return;
    }
    // A number is assigned only on create: a saved one cleared on a pending citation is not assigned again.
    if (citation.citationNum && !values.citationNum.trim() && formState.dirtyFields.citationNum) {
      setConfirmBlankNumber(true);
      return;
    }
    await save(values, keepLock);
  };
  const submit = handleSubmit(
    (values) => checkThenSave(values),
    () => setFailedSubmits((n) => n + 1),
  );
  /**
   * The save before an Issue, as Save does it (the form's rules, the half-typed dates, the cleared number asked about),
   * keeping the lock. True only when it was saved: a refusal, an invalid field or an open question stops the Issue,
   * with the save's own message shown and the edit kept.
   */
  const saveForIssue = async (): Promise<boolean> => {
    lastSaveOk.current = false;
    await handleSubmit(
      (values) => checkThenSave(values, true),
      () => setFailedSubmits((n) => n + 1),
    )();
    return lastSaveOk.current;
  };

  const linksChanged = hasCitationLinkChanges(
    links,
    linkedIncidents.data?.map((l) => l.incidentId),
    linkedCharges.data?.map((c) => c.chargeId),
  );
  const dirty = formState.isDirty || staged || linksChanged;
  // Once the edit has ended without saving (the lock lapsed, was lost or taken over, a version conflict), each staged
  // link change someone else has since made goes, as the newest read shows it: no longer this user's to do, it would
  // otherwise come back as still to do if they undid it. The changes still to do stay, as unsaved work.
  const incidentsData = linkedIncidents.data;
  const chargesData = linkedCharges.data;
  useEffect(() => {
    if (editing) return;
    setLinks((current) =>
      pruneCitationLinks(
        current,
        incidentsData?.map((l) => l.incidentId),
        chargesData?.map((c) => c.chargeId),
      ),
    );
  }, [editing, incidentsData, chargesData]);
  const [confirmRelease, setConfirmRelease] = useState(false);
  const clearStaged = () => {
    setStagedDefendant(undefined);
    setCopyStaged(false);
    setRemoveStaged(false);
    setDefendantChanged(false);
    setLinks(noCitationLinks);
    setIncidentRefusal(undefined);
    setChargeRefusal(undefined);
  };
  const release = async () => {
    // The NIBRS fields open with typed values count too: releasing drops them.
    if (dirty || otherDraft.fields) return setConfirmRelease(true);
    // Nothing that would still change the citation, but a staged link someone else has since made may remain: it
    // goes too, so read mode and the next Modify do not show it.
    clearStaged();
    await lock.stopEditing();
  };
  // Back to the record as read: also after a version conflict, so its notice and the withheld Modify go with the values.
  const discard = () => {
    reset(defaults, citation.version ?? null);
    clearStaged();
    setStartedDefendantId(citation.defendantNameId);
    setConflict(false);
  };
  const showNewest = () => {
    discard();
    focusWhenPresent(() => document.getElementById('citation-details-title'));
  };
  const [confirmNewest, setConfirmNewest] = useState(false);

  // Another defendant, or a copy from the name record: the server copies the details on save, so edits to the snapshot
  // on screen are discarded first, with the user's word when there are any.
  const snapshotDirty = snapshotTyped;
  const [pendingDefendant, setPendingDefendant] = useState<{ id: string; label: string }>();
  const [pendingCopy, setPendingCopy] = useState(false);
  const [pendingRemove, setPendingRemove] = useState(false);
  // The defendant section's screen-reader status, here so the discard dialog's choice is said through it too.
  const [announcement, say] = useAnnouncement();
  const discardSnapshotEdits = () => {
    for (const f of snapshotFields) form.resetField(f, { defaultValue: defaults[f] });
  };
  // A new choice answers the "defendant changed" message: it no longer describes what is on screen.
  const stageDefendant = (name: { id: string; label: string }) => {
    lock.noteActivity();
    setStagedDefendant(name);
    setCopyStaged(false);
    setRemoveStaged(false);
    setDefendantChanged(false);
  };
  const stageCopy = () => {
    setCopyStaged(true);
    setRemoveStaged(false);
    setDefendantChanged(false);
  };
  const stageRemove = () => {
    setRemoveStaged(true);
    setStagedDefendant(undefined);
    setCopyStaged(false);
    setDefendantChanged(false);
  };
  // The details typed for the current defendant are not sent with a removal (the server keeps those recorded), so they
  // are discarded first, with the user's word when there are any.
  const removeDefendant = (): 'staged' | 'asking' => {
    lock.noteActivity();
    if (snapshotDirty) {
      setPendingRemove(true);
      return 'asking';
    }
    stageRemove();
    return 'staged';
  };
  const chooseDefendant = (name: { id: string; label: string }): 'staged' | 'same' | 'asking' => {
    lock.noteActivity();
    if (name.id === citation.defendantNameId) {
      // The defendant as recorded: any staged change goes, a staged removal included.
      setStagedDefendant(undefined);
      setRemoveStaged(false);
      return 'same';
    }
    if (snapshotDirty) {
      setPendingDefendant(name);
      return 'asking';
    }
    stageDefendant(name);
    return 'staged';
  };
  const copyFromName = (): 'staged' | 'asking' => {
    lock.noteActivity();
    if (snapshotDirty) {
      setPendingCopy(true);
      return 'asking';
    }
    stageCopy();
    return 'staged';
  };

  // "Correct issued citation…" asks first; Modify on a pending one takes the lock at once.
  const [confirmCorrect, setConfirmCorrect] = useState(false);
  const modify = () => (correcting ? setConfirmCorrect(true) : void lock.startEditing());

  const bindings = useShortcuts({
    new: mayWrite && !editing ? () => void navigate({ to: '/citations/new', search: {} }) : undefined,
    // Never on an issued citation: its correction is a deliberate step, not a key.
    modify: mayModify && !correcting && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !formState.isSubmitting && !saving ? () => void submit() : undefined,
    release: editing && !formState.isSubmitting && !saving ? () => void release() : undefined,
  });

  const unsaved = dirty && (editing || lock.mode === 'lapsed' || lock.mode === 'lost' || conflict);
  // After an edit ended unsaved the values stay on screen, read only (the banners say so), not the record's facts.
  const showFields = editing || unsaved;
  const readOnly = !editing;
  const blocker = useUnsavedGuard(unsaved || otherDraft.any);

  const typed = form.watch('issueDate');
  // The issue date's date part, as typed while editing (the charge search's effectiveOn and the "not in effect"
  // warning); the record's otherwise, and while the typed one is incomplete.
  const issuedOn = /^\d{4}-\d{2}-\d{2}/.test(showFields ? typed : '')
    ? typed.slice(0, 10)
    : /^\d{4}-\d{2}-\d{2}/.test(citation.issueDate)
      ? citation.issueDate.slice(0, 10)
      : undefined;
  // Staging a link is the user's input too: it renews the lock, so a user who only searches and stages is not timed
  // out mid-work.
  const stageLinks = (next: StagedCitationLinks) => {
    lock.noteActivity();
    setLinks(next);
  };
  const repeated = typed ? resolveLocal(typed, zone)?.kind === 'ambiguous' : false;
  const askChoice =
    editing &&
    repeated &&
    (settings.ambiguousLocalTime ?? 'Ask') === 'Ask' &&
    (typed !== defaults.issueDate || defaults.issueDateChoice !== undefined);
  // The citation's time was entered in another zone than the agency's now: both are named, never one converted.
  const otherZone = citation.issuedAtTimeUnknown ? undefined : otherZoneLabel(citation.issuedAtZone, zone);
  const timeDescription = citation.issuedAtTimeUnknown
    ? 'Date only; time of day unknown. Enter a time to record it.'
    : otherZone
      ? recordedInAnotherZone(otherZone)
      : undefined;

  const top = (
    <>
      {saved && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
          Saved.
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not save the citation"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      {conflict && (
        <div id="citation-version-conflict" tabIndex={-1}>
          <StatusMessage kind="error" title="This citation changed since you began editing">
            It was saved again after you began editing, so your changes were not saved. They stay below, read only, so
            you can copy them.{' '}
            <Button variant="quiet" onPress={() => (dirty ? setConfirmNewest(true) : showNewest())}>
              Show the newest version
            </Button>
          </StatusMessage>
        </div>
      )}
      {defendantChanged && (
        <div id="citation-defendant-changed" tabIndex={-1}>
          <StatusMessage kind="error" title="The defendant changed while you were editing">
            Another user changed the name linked to this citation. Your changes to the defendant&rsquo;s details were
            made for the person you started with, so nothing was saved.{' '}
            <Button variant="quiet" onPress={() => (dirty ? setConfirmNewest(true) : showNewest())}>
              Show the newest version
            </Button>
          </StatusMessage>
        </div>
      )}
      {editing && correcting && (
        <StatusMessage kind="warning" title="Correcting an issued citation">
          The defendant holds the copy issued to them, and a change here does not change it. Correct it here only as
          your agency&rsquo;s procedure allows. Narratives can be changed too: each change is saved at once, asks for no
          reason and is not listed in the corrections, though the audit trail records it.
        </StatusMessage>
      )}
      {!mayWrite && <StatusMessage kind="info">You can read this citation but not edit it.</StatusMessage>}
      <LockBanner
        form={citationFormId}
        lock={lock}
        holder={holder}
        canEdit={mayModify}
        isSaving={formState.isSubmitting || saving}
        onRelease={() => void release()}
        onModify={modify}
        modifyLabel={correcting ? 'Correct issued citation…' : 'Modify'}
        shortcuts={{
          modify: correcting ? undefined : showBinding(bindings?.modify),
          save: showBinding(bindings?.save),
          release: showBinding(bindings?.release),
        }}
      />
    </>
  );
  const errors = (
    <ErrorSummary
      formId={citationFormId}
      errors={formState.errors}
      labels={citationLabels}
      other={unplaced}
      submitCount={failedSubmits}
    />
  );

  const details = (
    <div className={styles.grid}>
      {correcting && (
        <div className={styles.wide}>
          <FormTextField
            formId={citationFormId}
            control={control}
            name="correctionReason"
            label="Reason for the correction"
            multiline
            rows={2}
            maxLength={correctionReasonMaxLength}
            isRequired={reasonRequired}
            isReadOnly={readOnly}
            description={
              reasonRequired
                ? 'Why this issued citation is being changed. It is kept in the citation’s corrections and the audit trail.'
                : 'Why this issued citation is being changed, if you can say. It is kept in the citation’s corrections and the audit trail.'
            }
          />
        </div>
      )}
      <FormTextField
        formId={citationFormId}
        control={control}
        name="citationNum"
        label="Citation number"
        maxLength={citationNumMaxLength}
        mono
        isReadOnly={readOnly}
        description={
          citation.isIssued
            ? 'An issued citation keeps its citation number.'
            : 'A number is assigned only when a citation is created; a cleared one is not assigned again.'
        }
      />
      <FormDateTimeField
        formId={citationFormId}
        control={control}
        name="issueDate"
        label="Issue date and time"
        timeZone={zone}
        isRequired={!citation.issuedAtTimeUnknown}
        isReadOnly={readOnly}
        recordedIn={otherZone ? { value: defaults.issueDate, zone: otherZone } : undefined}
        description={timeDescription}
      />
      {askChoice && <ChoiceField control={control} />}
      <PicklistField
        formId={citationFormId}
        control={control}
        name="courtId"
        label="Court"
        picklist={CitationPicklists.court}
        isReadOnly={readOnly}
        loadedId={defaults.courtId}
        isRequired={courtNeededToSave}
        description={!readOnly && courtRequired && !citation.isIssued && !typedCourt ? courtDraftWarning : undefined}
      />
      <div className={styles.wide}>
        <FormTextField
          formId={citationFormId}
          control={control}
          name="description"
          label="Description"
          multiline
          rows={3}
          maxLength={descriptionMaxLength}
          isReadOnly={readOnly}
        />
      </div>
      <StopQuestion
        formId={citationFormId}
        control={control}
        name="fromMotorVehicleStop"
        isReadOnly={readOnly}
        className={styles.wide}
      />
    </div>
  );

  const place = (
    <LocationPicker
      id={fieldId(citationFormId, 'locationId')}
      value={location.value || null}
      onChange={(id) => {
        lock.noteActivity();
        location.onChange(id ?? '');
      }}
      canRead={hasPermission(user, Permissions.locationRead)}
      canCreate={hasPermission(user, Permissions.locationWrite)}
      canReadPicklists={hasPermission(user, Permissions.picklistRead)}
      agencyState={settings.state}
      error={formState.errors.locationId?.message}
      takesRecent={editing}
      saved={formState.defaultValues?.locationId}
    />
  );

  const canReadNames = hasPermission(user, Permissions.nameRead);
  const defendant = (
    <DefendantSection
      formId={citationFormId}
      control={control}
      editing={editing}
      loaded={defaults}
      snapshot={citation.atTimeOfName}
      defendant={{ id: citation.defendantNameId, recordNumber: citation.defendantNameRecordNumber }}
      lastRecorded={lastRecorded}
      announcement={announcement}
      say={say}
      staged={stagedDefendant}
      copyStaged={copyStaged}
      removeStaged={removeStaged}
      onRemove={removeDefendant}
      onUndoRemove={() => {
        lock.noteActivity();
        setRemoveStaged(false);
      }}
      onChoose={chooseDefendant}
      onUndo={() => {
        lock.noteActivity();
        setStagedDefendant(undefined);
      }}
      keepStaged={() => () => {
        lock.noteActivity();
        setStagedDefendant(stagedDefendant);
        setCopyStaged(copyStaged);
        setRemoveStaged(removeStaged);
      }}
      onCopy={copyFromName}
      onUndoCopy={() => {
        lock.noteActivity();
        setCopyStaged(false);
      }}
      onActivity={lock.noteActivity}
      canReadNames={canReadNames}
      canCreateNames={canReadNames && hasPermission(user, Permissions.nameWrite)}
      canReadLocations={hasPermission(user, Permissions.locationRead)}
    />
  );

  const partsProps: PartsProps = {
    formId: citationFormId,
    form,
    editing,
    loaded: defaults,
    citation,
    settings,
    canReadNames,
    canReadLocations: hasPermission(user, Permissions.locationRead),
    canCreateLocations: hasPermission(user, Permissions.locationWrite),
    canReadPicklists: hasPermission(user, Permissions.picklistRead),
    onActivity: lock.noteActivity,
  };
  const parts = {
    vehicle: <VehicleFields {...partsProps} />,
    violation: <ViolationFields {...partsProps} />,
    court: <CourtAppearanceFields {...partsProps} />,
    officer: <OfficerFields {...partsProps} />,
    acknowledgement: <AcknowledgementFields {...partsProps} />,
    stateForm: <StateFormFields {...partsProps} />,
    charges: (
      <CitationCharges
        citationId={citation.id}
        when={when}
        editing={editing}
        staged={links}
        onStage={(next) => {
          stageLinks(next);
          // A refusal was about what was staged then; once that changes it no longer describes the screen.
          setChargeRefusal(undefined);
        }}
        issuedOn={issuedOn}
        refusal={chargeRefusal}
        onActivity={lock.noteActivity}
      />
    ),
    incidents: (
      <CitationIncidents
        citationId={citation.id}
        when={when}
        editing={editing}
        staged={links}
        onStage={(next) => {
          stageLinks(next);
          setIncidentRefusal(undefined);
        }}
        refusal={incidentRefusal}
        onActivity={lock.noteActivity}
      />
    ),
  };

  const dialogs = (
    <>
      <UnpickedTextDialog
        unpicked={unpicked}
        confirmLabel="Save without it"
        onProceed={({ values, keepLock }) => void save(values, keepLock)}
      />
      <ConfirmDialog
        isOpen={pendingDefendant !== undefined || pendingCopy || pendingRemove}
        title="Discard your changes to the defendant's details?"
        confirmLabel="Discard them"
        onCancel={() => {
          // Back to the control that asked: the copy or remove button, or the search.
          const back = pendingCopy ? defendantCopyId : pendingRemove ? defendantRemoveId : defendantSearchId;
          setPendingDefendant(undefined);
          setPendingCopy(false);
          setPendingRemove(false);
          focusWhenPresent(() => document.getElementById(back));
        }}
        onConfirm={() => {
          discardSnapshotEdits();
          if (pendingDefendant) stageDefendant(pendingDefendant);
          else if (pendingRemove) stageRemove();
          else stageCopy();
          say(
            pendingDefendant
              ? `${pendingDefendant.label} will be the defendant on save.`
              : pendingRemove
                ? 'The defendant will be removed on save. The details recorded stay.'
                : 'The details will be copied from the name record on save.',
          );
          // The control that asked goes with the staged change: focus moves to what stays (the search) or undoes it.
          const next = pendingDefendant ? defendantSearchId : pendingRemove ? keepDefendantId : keepRecordedId;
          setPendingDefendant(undefined);
          setPendingCopy(false);
          setPendingRemove(false);
          focusWhenPresent(() => document.getElementById(next));
        }}
      >
        {pendingDefendant
          ? `The details of ${pendingDefendant.label} are copied from their name record when you save, so the changes typed for the current defendant are discarded.`
          : pendingRemove
            ? 'The defendant is removed when you save and the details recorded stay as they are, so the changes typed here are discarded. You can change the details after saving.'
            : 'The details are copied again from the name record when you save, so the changes typed here are discarded.'}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmCorrect}
        title="Correct this issued citation?"
        confirmLabel="Continue"
        onCancel={() => setConfirmCorrect(false)}
        onConfirm={() => {
          setConfirmCorrect(false);
          void lock.startEditing();
        }}
      >
        This citation has been issued. The defendant holds the copy issued to them, and a change here does not change
        it. Correct it here only as your agency&rsquo;s procedure allows. Its narratives can be changed while you
        correct it; those changes are saved at once, ask for no reason and are not listed in the corrections.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmBlankNumber && editing}
        title="Clear the citation number?"
        confirmLabel="Clear it and save"
        onCancel={() => setConfirmBlankNumber(false)}
        onConfirm={() => {
          setConfirmBlankNumber(false);
          void save(form.getValues());
        }}
      >
        A number is assigned only when a citation is created, so this citation will have none until one is entered.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Release without saving?"
        confirmLabel="Discard changes"
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults, citation.version ?? null);
          clearStaged();
          void lock.stopEditing();
        }}
      >
        {dirty
          ? 'Your changes to this citation have not been saved.'
          : 'The NIBRS fields typed on this citation have not been saved.'}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmNewest}
        title="Show the newest version?"
        confirmLabel="Discard my changes"
        onCancel={() => setConfirmNewest(false)}
        onConfirm={() => {
          setConfirmNewest(false);
          showNewest();
        }}
      >
        The changes still on screen will be discarded.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        {dirty
          ? 'Your changes to this citation have not been saved.'
          : 'The NIBRS fields typed on this citation have not been saved.'}
      </ConfirmDialog>
    </>
  );

  return {
    editing,
    offersModify: mayModify && !correcting && !editing && !lock.takenOver,
    showFields,
    locationId: location.value,
    top,
    errors,
    details,
    place,
    defendant,
    parts,
    dialogs,
    submit,
    lock,
    dirty,
    unsaved,
    saving: saving || formState.isSubmitting,
    typedCharge: () => {
      const box = document.getElementById(chargeSearchId);
      return box instanceof HTMLInputElement && box.value.trim() !== '';
    },
    saveForIssue,
    discard,
  };
}

function ChoiceField({ control }: { control: Control<CitationFormValues> }) {
  const { field, fieldState } = useController({ name: 'issueDateChoice', control });
  return (
    <SelectField
      id={fieldId(citationFormId, 'issueDateChoice')}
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

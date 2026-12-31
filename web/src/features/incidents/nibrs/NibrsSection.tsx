// The NIBRS section of the React incident (Documents/specs/web-incidents.md, PR 6), as IncidentNibrsSection.razor:
// what the FBI receives for the incident. Each Group A offense (with "Add from charges"), who it happened to and who did
// it, the administrative segment and the exceptional clearance, and the NIBRS check's findings with their source. It
// draws what the server's view contains (GET /incidents/{id}/nibrs) over the server's code lists and field rules (GET
// /nibrs/code-lists) and holds no NIBRS rule of its own: what is missing or wrong is the check's findings. The segments
// change while the report is edited under the user's lock, each saved at once by itself, as on the classic page; the
// exceptional clearance needs incident.clear and no lock. The property (roadmap 1.10N PR 7, D20) is here too: the
// Property (Segment 3) panel with the choice of the drug types reported first, and each property offense's "Property
// involved" with its answer None or Unknown, each sent by its own request (D16). And, from classic retirement B4, what
// was left on the classic page: the arrestees (read-only: they are corrected on their arrests and citations), the Texas
// DPS addendum for a Texas agency (the family violence indicator, the Segment 9 sexual assault lines and the Segment 8
// drug seizure, edited under the lock like the segments), and the report's status with the state, where a holder of
// nibrs.report records the state's acceptance or deletion (no lock, as the clearance).
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle, Pencil, Plus, Trash2, XCircle } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { unlessDeleted } from '../../../api/deletedRecords';
import { ApiProblem } from '../../../api/problems';
import { restrictionKeys } from '../../../api/restrictions';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { focusAfterDialog, focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { todayIn } from '../../names/nameDisplay';
import { incidentKeys, type Incident } from '../api';
import { incidentPersonsQuery } from '../people';
import { AdministrativePanel, clearanceRefusal } from './AdministrativePanel';
import {
  addOffender,
  addOffense,
  addOffensesFromCharges,
  addTexasSexOffense,
  addUnknownOffender,
  addVictim,
  incidentNibrsQuery,
  nibrsCodeListsQuery,
  nibrsKey,
  recordNibrsAcceptance,
  recordNibrsDeletion,
  removeClearance,
  removeOffender,
  removeOffense,
  removeTexasSexOffense,
  removeVictim,
  setCargoTheft,
  setClearance,
  setDrugPriority,
  setPropertyLoss,
  setTexasDrugSeizure,
  setTexasFamilyViolence,
  updateOffender,
  updateOffense,
  updateTexasSexOffense,
  updateVictim,
  type IncidentNibrs,
  type NibrsArrestee,
  type NibrsCodeLists,
  type NibrsFinding,
  type NibrsReportStatus,
} from './api';
import { nibrsKeys } from '../../nibrs/api';
import { ArresteesPanel, WithRecordLinks } from './ArresteesPanel';
import { arresteeOf, checkFindings } from './arrestees';
import { DrugSeizurePanel } from './DrugSeizurePanel';
import { FamilyViolencePanel } from './FamilyViolencePanel';
import { LastSubmissionBlock, saysMoreThanAccepted } from './LastSubmissionBlock';
import { needsItsSentence, ReportStatusPanel, reportStatusLine } from './ReportStatusPanel';
import { SexualAssaultPanel } from './SexualAssaultPanel';
import {
  isEmptySeizure,
  seizureSnapshot,
  sexOffenseLineSnapshot,
  toSeizure,
  toSexOffenseLine,
  type SeizureForm,
  type SexOffenseLineForm,
} from './texas';
import { OffenderEditor, OffenseEditor, VictimEditor } from './NibrsEditors';
import { ChangedMeanwhile, RemovedMeanwhile } from './NibrsFields';
import { NibrsPart, usePartOpening, type HoldReporter } from './NibrsPart';
import { OffensePropertyEditor, PropertyPanel, showsPropertyPanel } from './PropertyPanel';
import {
  drugLabel,
  expectsProperty,
  lossMeaning,
  propertyInvolvedText,
  takesDrugsNotSeized,
  usesProperty,
} from './property';
import {
  checkSummary,
  foundSummary,
  isChecked,
  meaningOf,
  newOffenderForm,
  newOffenseForm,
  newVictimForm,
  offenderFormFrom,
  offenseFormFrom,
  offenseLabel,
  personSummary,
  toOffenderDetails,
  toOffenseDetails,
  toVictimDetails,
  victimFormFrom,
  type OffenderForm,
  type OffenseForm,
  type VictimForm,
} from './forms';
import { checkedLine, isToCheck, marksOf, type MarkOf } from './filledAnswers';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';
import { Dd } from '../../../components/Value';

export interface NibrsSectionProps {
  incident: Incident;
  user: CurrentUser;
  settings: AgencySettings;
  /** Whether this user is editing the report under its lock. */
  editing: boolean;
  /** Whether the NIBRS segments may change while editing (incidentEditability's `sections.nibrs`). */
  canChange: boolean;
  /** The id of the section's heading, which it draws and which names the card. */
  headingId: string;
  onActivity: () => void;
  /** Whether an editor holds unsaved input: leaving asks first, and Submit waits for it. */
  onDraft?: (hasInput: boolean) => void;
  /**
   * After a change here was saved: the answers filled in from other entries follow it (E13). Told at once, with the reads
   * it waits for, so whatever is pressed while they are out waits for what follows them.
   */
  onChanged?: (read: Promise<unknown>) => Promise<unknown>;
  /** What followed that change, or why it could not. */
  followNotice?: ReactNode;
}

/**
 * The editor open, if any: `base` is the entry as it was opened (entrySnapshot), empty for a new one; `form` is the form
 * it opened with and `typed` what it holds now, kept here so an editor that moves (its entry removed meanwhile) keeps it.
 */
type Open =
  | { kind: 'offense'; key: string; base: string; form: OffenseForm; typed?: OffenseForm }
  | { kind: 'victim'; key: string; base: string; form: VictimForm; typed?: VictimForm }
  | { kind: 'offender'; key: string; base: string; form: OffenderForm; typed?: OffenderForm };

/** A segment as the view lists it, with the incident's version it was read with. */
type Entry = { id: string; details: unknown; offenseCode?: string; incidentVersion?: string | null };

/** What an entry's save replaces: its code and details, not the labels the view adds (a name's display can change). */
const entrySnapshot = (entry: Entry) => JSON.stringify([entry.offenseCode ?? null, entry.details]);

/**
 * A removal asked about: what the dialog names, its note, its button, what it sends, what it says after, where the focus
 * goes.
 */
type Removal = {
  title: string;
  note: string;
  confirm: string;
  send: () => Promise<unknown>;
  done: string;
  focusId: string;
};

export function NibrsSection({
  incident,
  user,
  settings,
  editing,
  canChange,
  headingId,
  onActivity,
  onDraft,
  onChanged,
  followNotice,
}: NibrsSectionProps) {
  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const view = useQuery({ ...incidentNibrsQuery(incident.id), enabled: () => notDeleted() });
  const lists = useQuery(nibrsCodeListsQuery());
  // The report's people, offered first where a victim or offender is linked to a person (usability item 6): read while
  // the segments can change, by a user who may read the report's people (records.read) and link a name (name.read).
  const offersReportPeople =
    editing && canChange && hasPermission(user, Permissions.recordsRead) && hasPermission(user, Permissions.nameRead);
  const persons = useQuery({
    ...incidentPersonsQuery(incident.id),
    enabled: () => offersReportPeople && notDeleted(),
  });
  const [open, setOpen] = useState<Open>();
  // Each message is a new one (`n`), so it takes the focus again when it says the same as the last.
  const [done, setDone] = useState<{ text: string; n: number }>();
  const [problem, setProblem] = useState<{ error: unknown; n: number }>();
  const [removal, setRemoval] = useState<Removal>();
  const [busy, setBusy] = useState(false);
  const [clearanceDraft, setClearanceDraft] = useState(false);
  // The panels' controls that hold input not saved: the property's (the drug choice, a 35A's drug types not seized),
  // the Texas editors and the report status's forms, each by its key.
  const [panelDrafts, setPanelDrafts] = useState<readonly string[]>([]);
  const onPropertyDraft = useCallback(
    (key: string, hasInput: boolean) => setPanelDrafts((d) => listedWhile(d, key, hasInput)),
    [],
  );
  // The panels that hold a form with nothing typed yet, an answer being sent, or a refusal: no draft, but nothing to close.
  const [panelHolds, setPanelHolds] = useState<readonly string[]>([]);
  const onPanelHold = useCallback(
    (key: string, holds: boolean) => setPanelHolds((h) => listedWhile(h, key, holds)),
    [],
  );
  // The Texas editor open, if any (one editor of the section at a time, as the segments' `open`).
  const [panelEditor, setPanelEditor] = useState<string>();
  const onLineEditor = useCallback(
    (isOpen: boolean, hasInput: boolean) => {
      setPanelEditor((e) => (isOpen ? 'texas-line' : e === 'texas-line' ? undefined : e));
      onPropertyDraft('texas-line', hasInput);
    },
    [onPropertyDraft],
  );
  const onSeizureEditor = useCallback(
    (isOpen: boolean, hasInput: boolean) => {
      setPanelEditor((e) => (isOpen ? 'texas-seizure' : e === 'texas-seizure' ? undefined : e));
      onPropertyDraft('texas-seizure', hasInput);
    },
    [onPropertyDraft],
  );
  const onStatusDraft = useCallback(
    (hasInput: boolean) => onPropertyDraft('report-status', hasInput),
    [onPropertyDraft],
  );
  const doneRef = useRef<HTMLDivElement>(null);
  const problemRef = useRef<HTMLDivElement>(null);
  const say = (text: string) => setDone((d) => ({ text, n: (d?.n ?? 0) + 1 }));
  const fail = (error: unknown) => setProblem((p) => ({ error, n: (p?.n ?? 0) + 1 }));

  const dirty = open?.typed !== undefined && JSON.stringify(open.typed) !== JSON.stringify(open.form);
  useEffect(() => {
    onDraft?.(dirty || clearanceDraft || panelDrafts.length > 0);
    return () => onDraft?.(false);
  }, [dirty, clearanceDraft, panelDrafts, onDraft]);
  // What is in the blocks and would go with them: the section stays open for it. Another reason goes in this list.
  const held =
    open !== undefined ||
    panelEditor !== undefined ||
    removal !== undefined ||
    busy ||
    clearanceDraft ||
    panelDrafts.length > 0 ||
    panelHolds.length > 0;
  // Until the check (submitting, or opening the report), what was filled in stays in front of whoever may change it (E14).
  const toCheck = view.data !== undefined && isToCheck(view.data, incident.status === 'Draft');
  const opening = usePartOpening({
    headingId,
    held: held || (toCheck && canChange),
    settled: (view.data !== undefined && lists.data !== undefined) || Boolean(view.error ?? lists.error),
  });
  const { shown } = opening;
  useEffect(() => {
    if (done) focusWhenPresent(() => doneRef.current);
  }, [done]);
  // A refused change says so where the focus goes: the button that was pressed may be gone or disabled.
  useEffect(() => {
    if (problem) focusWhenPresent(() => problemRef.current);
  }, [problem]);

  const canWrite = editing && canChange;
  const id = incident.id;

  /** The view after a change, and what it may change elsewhere on the screen (readiness and review count findings). */
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: nibrsKey(id) }),
      // An offender's age marks the report (Juvenile), which the line at its top says.
      queryClient.invalidateQueries({ queryKey: restrictionKeys.marks('incidents', id) }),
      queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(id) }),
      queryClient.invalidateQueries({ queryKey: incidentKeys.review(id) }),
      // An amendment's first change (the segments are under the review freeze) moves the report itself: its review
      // status and version, which the report's own save sends back. As PeopleSection does.
      ...(incident.reviewStatus === 'Approved'
        ? [queryClient.invalidateQueries({ queryKey: incidentKeys.detail(id), exact: true })]
        : []),
    ]);
  const refreshAndFollow = async () => {
    const read = refresh();
    const followed = onChanged?.(read);
    await read;
    await followed;
  };
  /**
   * After the state's answer is recorded: the view, and the work queue and submission lists that came here (the queue
   * opens an incident's row at this section), so going back does not show the report as still to resubmit or delete.
   */
  const answerRecorded = async () => {
    void queryClient.invalidateQueries({ queryKey: nibrsKeys.all });
    await refresh().catch(() => undefined);
  };
  /** A refusal while editing that concerns the lock is the lock banner's to show. */
  const isShown = (e: unknown) => !(editing && e instanceof ApiProblem && e.isLockConflict);

  /**
   * Sends a change and reads the view again; answers whether it was saved: false when refused, undefined when another
   * change was still being sent and this one was not sent, so a caller keeps what was picked.
   */
  const run = async (
    action: () => Promise<unknown>,
    message: (result: unknown) => string,
  ): Promise<boolean | undefined> => {
    if (busy) return undefined;
    setBusy(true);
    setProblem(undefined);
    setDone(undefined);
    // Saved once the action succeeds: a failed read afterwards is still shown, but the caller keeps what was sent.
    let sent = false;
    try {
      const result = await action();
      sent = true;
      await refreshAndFollow();
      say(message(result));
    } catch (e) {
      if (isShown(e)) fail(e);
      await refresh().catch(() => undefined);
    } finally {
      setBusy(false);
    }
    return sent;
  };

  const saved = async (text: string) => {
    await refreshAndFollow();
    setOpen(undefined);
    say(text);
  };
  /** A Texas editor's save: the view read again and the message said; the panel closes its own editor. */
  const panelSaved = async (text: string) => {
    await refresh();
    say(text);
  };

  /**
   * Before an entry's save replaces it: the entry as the server holds it now must be the one the editor opened on. An
   * editor keeps what was typed through a lapsed lock, so without this a save after Modify again could put the old
   * values over a change someone made meanwhile (frontend-conventions, "A save sends untouched fields from the newest
   * read"). The segments carry no version of their own, so the saved fields are compared. Answers the entry as read now:
   * its save sends its `incidentVersion` (roadmap 1.27 follow-up; an offense's too since 4.13, entry by type), a version at which the entry was
   * the one the editor opened on, so the server refuses the save if the incident moves on before it lands (a victim's
   * pseudonym withdrawn, which also changes the entry this check compares: no name id while it hid the person, theirs
   * after). The report's own save meanwhile leaves the entry as it was, so it does not refuse the editor.
   */
  const ensureUnchanged = async (kind: Open['kind'], entryId: string, base: string): Promise<Entry> => {
    const fresh = await queryClient.fetchQuery({ ...incidentNibrsQuery(id), staleTime: 0 });
    const entries: readonly Entry[] =
      kind === 'offense' ? fresh.offenses : kind === 'victim' ? fresh.victims : fresh.offenders;
    const now = entries.find((e) => e.id === entryId);
    if (!now)
      throw new ChangedMeanwhile(
        `This ${kind} was removed meanwhile, so it cannot be saved. Copy what you typed, then cancel.`,
      );
    if (entrySnapshot(now) !== base)
      throw new ChangedMeanwhile(
        `Someone changed this ${kind} since you opened it. Copy what you typed, cancel, and edit it again to start from the newest version.`,
      );
    return now;
  };

  /** As `ensureUnchanged`, for a Segment 9 line: the line as the server holds it now is the one the editor opened on. */
  const ensureLineUnchanged = async (lineId: string, base: string) => {
    const fresh = await queryClient.fetchQuery({ ...incidentNibrsQuery(id), staleTime: 0 });
    const now = fresh.texas?.sexualAssault.find((l) => l.id === lineId);
    if (!now)
      throw new ChangedMeanwhile(
        'This line was removed meanwhile, so it cannot be saved. Copy what you typed, then cancel.',
      );
    if (sexOffenseLineSnapshot(now) !== base)
      throw new ChangedMeanwhile(
        'Someone changed this line since you opened it. Copy what you typed, cancel, and edit it again to start from the newest version.',
      );
  };
  /** As `ensureUnchanged`, for the drug seizure: it is as the editor opened on it (none included). */
  const ensureSeizureUnchanged = async (base: string) => {
    const fresh = await queryClient.fetchQuery({ ...incidentNibrsQuery(id), staleTime: 0 });
    if (seizureSnapshot(fresh.texas?.drugSeizure) !== base)
      throw new ChangedMeanwhile(
        'Someone changed the drug seizure since you opened it. Copy what you typed, cancel, and edit it again to start from the newest version.',
      );
  };

  // A failed refetch keeps the data on screen, and with it an open editor and what was typed in it.
  if (!view.data || !lists.data) {
    const failed =
      view.error && !view.data ? (
        <ProblemMessage error={view.error} action="Could not load the NIBRS report" />
      ) : lists.error && !lists.data ? (
        <ProblemMessage error={lists.error} action="Could not load the NIBRS code lists" />
      ) : undefined;
    return (
      <NibrsPart
        headingId={headingId}
        opening={opening}
        canOpen={false}
        marks={!failed && <p aria-busy="true">Loading the NIBRS report…</p>}
      >
        {failed}
      </NibrsPart>
    );
  }
  const nibrs = view.data;
  const codes = lists.data;
  const hasUnknown = nibrs.offenders.some((o) => o.isUnknown);
  const editorProps = {
    nibrs,
    lists: codes,
    canSave: canWrite,
    hotkeys: settings.hotkeys,
    canSearchNames: hasPermission(user, Permissions.nameRead),
    canCreateNames: hasPermission(user, Permissions.nameRead) && hasPermission(user, Permissions.nameWrite),
    reportPeople: offersReportPeople ? persons.data : undefined,
    onActivity,
    onForm: (typed: unknown) => setOpen((o) => (o === undefined || o.typed === typed ? o : ({ ...o, typed } as Open))),
    onCancel: () => {
      const back = open ? `nibrs-${open.kind}s` : headingId;
      setOpen(undefined);
      focusWhenPresent(() => document.getElementById(back));
    },
  };
  const openEditor = (next: Open) => {
    setDone(undefined);
    setProblem(undefined);
    setOpen(next);
  };
  // While a change is being sent, the buttons stay where they are, disabled: the focus is not dropped from under them.
  const free = canWrite && !open && !panelEditor;
  const segmentRemoval = (
    kind: 'offense' | 'victim' | 'offender',
    entryId: string,
    label: string,
    note: string,
  ): Removal => ({
    title: `Remove ${label}?`,
    note,
    confirm: 'Remove',
    send: () => (kind === 'offense' ? removeOffense : kind === 'victim' ? removeVictim : removeOffender)(id, entryId),
    done: `Removed ${label}.`,
    focusId: `nibrs-${kind}s`,
  });
  const texasLists = codes.texas;
  const canClear =
    hasPermission(user, Permissions.incidentClear) &&
    !incident.isVoided &&
    !incident.isDeleted &&
    incident.status !== 'Archived';
  const caseNote = canClear ? clearanceRefusal(nibrs.administrative) : null;
  // The arrestees' findings stand in their rows, which a closed section does not draw: the check then lists every finding.
  const listedByCheck = shown ? checkFindings(nibrs) : nibrs.findings;
  const { reportStatus, filledAnswers } = nibrs;
  const mark = marksOf(filledAnswers, toCheck);
  const checked =
    filledAnswers && !toCheck ? checkedLine(filledAnswers, settings.timeZoneId, settings.timeDisplayFormat) : undefined;
  const last = reportStatus?.lastSubmission;

  return (
    <NibrsPart
      headingId={headingId}
      opening={opening}
      canOpen
      marks={
        <>
          <CheckTags nibrs={nibrs} />
          {!shown && reportStatus && <StatusOnLine status={reportStatus} />}
        </>
      }
    >
      {/* Never folded until the check (E14); after it, who checked, for whoever opens the part. */}
      {toCheck && <StatusMessage kind="info">Some of these were filled in from the type. Check them.</StatusMessage>}
      {shown && checked && <p className={styles.partNote}>{checked}</p>}
      {followNotice}
      {shown && (
        <p className={styles.muted}>
          What the FBI receives for this incident: each Group A offense, who it happened to and who did it. Missing
          fields are listed under "NIBRS check" and don't stop you saving.
          {canChange && !editing && ' Press Modify to add or change them.'}
        </p>
      )}
      {done && (
        <div ref={doneRef} tabIndex={-1}>
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done.text}
          </StatusMessage>
        </div>
      )}
      {problem && (
        <div ref={problemRef} tabIndex={-1}>
          <ProblemMessage
            error={problem.error}
            action="Could not change the NIBRS report"
            onDismiss={() => setProblem(undefined)}
          />
        </div>
      )}

      {free && (nibrs.unreportedChargeCodes?.length ?? 0) > 0 && (
        <StatusMessage
          kind="info"
          actions={
            <Button
              variant="primary"
              isDisabled={busy}
              onPress={() =>
                void run(
                  () => addOffensesFromCharges(id),
                  (r) => {
                    const added = (r as { added?: string[] } | undefined)?.added ?? [];
                    return added.length > 0
                      ? `Added ${added.map((c) => offenseLabel(codes, c)).join(', ')}.`
                      : 'No offense was added: the charges changed meanwhile.';
                  },
                )
              }
            >
              <Plus aria-hidden="true" />
              Add from charges
            </Button>
          }
        >
          The linked charges are reported as{' '}
          {(nibrs.unreportedChargeCodes ?? []).map((c) => offenseLabel(codes, c)).join(', ')}.
        </StatusMessage>
      )}
      {!(free && (nibrs.unreportedChargeCodes?.length ?? 0) > 0) && nibrs.chargesSuggestGroupA && (
        <p className={styles.muted}>
          A linked charge can be reported as a Group A offense. Choose the offense that fits what happened.
        </p>
      )}

      {shown && (
        <>
          <OffensesBlock
            nibrs={nibrs}
            mark={mark}
            codes={codes}
            canWrite={free}
            busy={busy}
            open={open}
            onPropertyDraft={onPropertyDraft}
            setPropertyAnswer={(o, loss, drugs) => {
              const label = offenseLabel(codes, o.offenseCode);
              return run(
                () => setPropertyLoss(id, o.id, loss, drugs, o.incidentVersion ?? null),
                () =>
                  drugs !== null && loss === '1' && o.propertyLoss === '1'
                    ? `Drug types not seized saved for ${label}.`
                    : `Property involved in ${label}: ${loss ? lossMeaning(codes, loss) : 'not answered'}.`,
              );
            }}
            editor={(o, moved) => (
              <OffenseEditor
                key={o.key}
                {...editorProps}
                focusOnOpen={!moved}
                initial={o.typed ?? o.form}
                onSave={async (form) => {
                  const details = toOffenseDetails(form, codes);
                  if (form.id) {
                    const now = await ensureUnchanged('offense', form.id, o.base);
                    await updateOffense(id, form.id, form.code, details, now.incidentVersion ?? null);
                  } else await addOffense(id, form.code, details);
                  await saved(`Offense ${offenseLabel(codes, form.code)} saved.`);
                }}
              />
            )}
            onAdd={() => openEditor({ kind: 'offense', key: 'new', base: '', form: newOffenseForm(nibrs, codes) })}
            onEdit={(o) => openEditor({ kind: 'offense', key: o.id, base: entrySnapshot(o), form: offenseFormFrom(o) })}
            onRemove={(o) =>
              setRemoval(
                segmentRemoval(
                  'offense',
                  o.id,
                  offenseLabel(codes, o.offenseCode),
                  'Its victims are disconnected from it.',
                ),
              )
            }
          />

          <VictimsBlock
            nibrs={nibrs}
            mark={mark}
            codes={codes}
            canWrite={free}
            busy={busy}
            open={open}
            editor={(o, moved) => (
              <VictimEditor
                key={o.key}
                {...editorProps}
                focusOnOpen={!moved}
                initial={o.typed ?? o.form}
                onSave={async (form) => {
                  const details = toVictimDetails(form, nibrs, codes);
                  if (form.id) {
                    const now = await ensureUnchanged('victim', form.id, o.base);
                    await updateVictim(id, form.id, details, form.openedNameId, now.incidentVersion ?? null);
                  } else await addVictim(id, details);
                  await saved('Victim saved.');
                }}
              />
            )}
            onAdd={() => openEditor({ kind: 'victim', key: 'new', base: '', form: newVictimForm(nibrs, codes) })}
            onEdit={(v) =>
              openEditor({ kind: 'victim', key: v.id, base: entrySnapshot(v), form: victimFormFrom(v, codes) })
            }
            onRemove={(v) => setRemoval(segmentRemoval('victim', v.id, `victim ${v.sequenceLabel}`, ''))}
          />

          <OffendersBlock
            nibrs={nibrs}
            mark={mark}
            codes={codes}
            canWrite={free}
            busy={busy}
            hasUnknown={hasUnknown}
            open={open}
            editor={(o, moved) => (
              <OffenderEditor
                key={o.key}
                {...editorProps}
                focusOnOpen={!moved}
                initial={o.typed ?? o.form}
                onSave={async (form) => {
                  const details = toOffenderDetails(form);
                  if (form.id) {
                    const now = await ensureUnchanged('offender', form.id, o.base);
                    await updateOffender(id, form.id, details, form.openedNameId, now.incidentVersion ?? null);
                  } else await addOffender(id, details);
                  await saved('Offender saved.');
                }}
              />
            )}
            onAdd={() => openEditor({ kind: 'offender', key: 'new', base: '', form: newOffenderForm() })}
            onUnknown={() =>
              void run(
                () => addUnknownOffender(id),
                () => 'Recorded that nothing is known about the offenders (00).',
              )
            }
            onEdit={(o) =>
              openEditor({ kind: 'offender', key: o.id, base: entrySnapshot(o), form: offenderFormFrom(o) })
            }
            onRemove={(o) =>
              setRemoval(
                segmentRemoval(
                  'offender',
                  o.id,
                  o.isUnknown ? 'offender 00 (nothing known)' : `offender ${o.sequenceLabel}`,
                  o.isUnknown ? '' : "Every victim's relationship to them is removed too.",
                ),
              )
            }
          />

          <section className={styles.block} aria-label="NIBRS administrative segment">
            <h3
              id="nibrs-administrative"
              tabIndex={-1}
              className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
            >
              Administrative
            </h3>
            <AdministrativePanel
              admin={nibrs.administrative}
              cargoMark={mark('2A', null)}
              lists={codes}
              canWrite={canWrite}
              canClear={canClear}
              canConfigure={hasPermission(user, Permissions.adminConfig)}
              editing={editing}
              today={todayIn(settings.timeZoneId)}
              setCargoTheft={async (value) => {
                try {
                  await setCargoTheft(id, value);
                } finally {
                  // A refused answer shows the stored one again, not the choice.
                  await refresh();
                }
              }}
              setClearance={async (code, date, conditionsConfirmed, reason) => {
                try {
                  await setClearance(id, { code, date, conditionsConfirmed, reason });
                  say('Exceptional clearance saved.');
                } finally {
                  // A refusal often means the incident or its case changed: the buttons should say what is allowed now.
                  await refresh();
                }
              }}
              removeClearance={async (reason) => {
                try {
                  await removeClearance(id, reason);
                  say('Exceptional clearance removed.');
                } finally {
                  await refresh();
                }
              }}
              onActivity={onActivity}
              hotkeys={settings.hotkeys}
              onDraft={setClearanceDraft}
              onHold={onPanelHold}
            />
          </section>

          {showsPropertyPanel(nibrs.property, expectsProperty(nibrs, codes)) && (
            <section className={styles.block} aria-labelledby="nibrs-property">
              <h3
                id="nibrs-property"
                tabIndex={-1}
                className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
              >
                Property (Segment 3)
              </h3>
              <PropertyPanel
                property={nibrs.property}
                lists={codes}
                expected={expectsProperty(nibrs, codes)}
                canWrite={free}
                busy={busy}
                onDraft={onPropertyDraft}
                setDrugPriority={(drugTypes) =>
                  run(
                    () => setDrugPriority(id, drugTypes),
                    () =>
                      drugTypes.length > 0
                        ? `Reported first: ${drugTypes.map((c) => drugLabel(codes, c)).join(', then ')}.`
                        : "The drug types reported first follow the agency's order.",
                  )
                }
              />
            </section>
          )}

          <ArresteesPanel nibrs={nibrs} />

          {nibrs.texas && texasLists && (
            <>
              <FamilyViolencePanel
                indicator={nibrs.texas.familyViolence}
                canWrite={canWrite}
                isDisabled={!free || busy}
                onHold={onPanelHold}
                setOverride={async (value) => {
                  // As `run`, with the refusal shown at the select rather than above the section.
                  if (busy) return;
                  setBusy(true);
                  setProblem(undefined);
                  setDone(undefined);
                  let sent = false;
                  try {
                    await setTexasFamilyViolence(id, value);
                    sent = true;
                    await refresh();
                    say(
                      value === null
                        ? 'Family violence follows the relationships again.'
                        : `Family violence set by hand: ${value ? 'Y = Yes' : 'N = No'}.`,
                    );
                  } catch (e) {
                    if (sent) {
                      if (isShown(e)) fail(e);
                    } else {
                      // A refused choice shows the stored one again.
                      await refresh().catch(() => undefined);
                      if (isShown(e)) throw e;
                    }
                  } finally {
                    setBusy(false);
                  }
                }}
              />
              <SexualAssaultPanel
                nibrs={nibrs}
                lists={codes}
                texas={texasLists}
                canWrite={canWrite}
                free={free && !busy}
                hotkeys={settings.hotkeys}
                onActivity={onActivity}
                onEditor={onLineEditor}
                saveLine={async (form: SexOffenseLineForm, base: string) => {
                  const line = toSexOffenseLine(form, codes, texasLists);
                  if (form.lineId) {
                    await ensureLineUnchanged(form.lineId, base);
                    await updateTexasSexOffense(id, form.lineId, line);
                  } else await addTexasSexOffense(id, line);
                  await panelSaved('Sexual assault line saved.');
                }}
                removeLine={(line) =>
                  setRemoval({
                    title: `Remove ${line.label}?`,
                    note: '',
                    confirm: 'Remove',
                    send: () => removeTexasSexOffense(id, line.id),
                    done: `Removed ${line.label}.`,
                    focusId: 'nibrs-texas-sexual-assault',
                  })
                }
              />
              <DrugSeizurePanel
                nibrs={nibrs}
                texas={texasLists}
                canWrite={canWrite}
                free={free && !busy}
                hotkeys={settings.hotkeys}
                onActivity={onActivity}
                onEditor={onSeizureEditor}
                saveSeizure={async (form: SeizureForm, base: string) => {
                  const seizure = toSeizure(form, texasLists);
                  await ensureSeizureUnchanged(base);
                  await setTexasDrugSeizure(id, seizure);
                  await panelSaved(isEmptySeizure(seizure) ? 'Drug seizure cleared.' : 'Drug seizure saved.');
                }}
                clearSeizure={() =>
                  setRemoval({
                    title: 'Clear the drug seizure?',
                    note: 'The fields and gardens, labs and precursor chemicals entered are removed.',
                    confirm: 'Clear',
                    send: () => setTexasDrugSeizure(id, { precursors: [] }),
                    done: 'Drug seizure cleared.',
                    focusId: 'nibrs-texas-drug-seizure',
                  })
                }
              />
            </>
          )}
        </>
      )}

      {/* What the closed line never hides (roadmap 4.13, D5): what the report's status asks for, every finding, that the
          report waits at the state or what the state answered, and why the case sets the clearance. */}
      {!shown && reportStatus && needsItsSentence(reportStatus) && (
        <p className={styles.partNote}>{reportStatusLine(reportStatus).text}</p>
      )}
      {(shown || listedByCheck.length > 0) && (
        <FindingsBlock
          findings={listedByCheck}
          arrestees={nibrs.arrestees}
          listedAbove={nibrs.findings.length - listedByCheck.length}
          checked={isChecked(nibrs)}
        />
      )}

      {shown && nibrs.reportStatus && (
        <ReportStatusPanel
          status={nibrs.reportStatus}
          canRecord={hasPermission(user, Permissions.nibrsReport)}
          today={todayIn(settings.timeZoneId)}
          hotkeys={settings.hotkeys}
          onDraft={onStatusDraft}
          onHold={onPanelHold}
          recordAcceptance={async (expectedFingerprint, acceptedOn, reference) => {
            await recordNibrsAcceptance(id, {
              // The report shown when the form opened: one changed since is refused, and the panel reads it again.
              expectedFingerprint,
              acceptedOn,
              reference,
            });
            // Recorded: a failed read afterwards is the view's to show, not a refusal of the answer.
            await answerRecorded();
          }}
          recordDeletion={async (deletedOn) => {
            await recordNibrsDeletion(id, deletedOn);
            await answerRecorded();
          }}
          reread={refresh}
          onRecorded={say}
        />
      )}

      {last && (shown || saysMoreThanAccepted(last)) && <LastSubmissionBlock last={last} />}
      {!shown && caseNote && <p className={styles.partNote}>{caseNote}</p>}

      <ConfirmDialog
        isOpen={removal !== undefined}
        title={removal?.title ?? ''}
        confirmLabel={removal?.confirm ?? 'Remove'}
        onCancel={() => setRemoval(undefined)}
        onConfirm={() => {
          const r = removal;
          setRemoval(undefined);
          if (!r) return;
          void run(r.send, () => r.done).then(() =>
            // The dialog gives the focus back to the Remove button, which may be gone: the outcome takes it, or the
            // block's heading where nothing is shown (a lock refusal is the banner's).
            focusAfterDialog(() => problemRef.current ?? doneRef.current ?? document.getElementById(r.focusId)),
          );
        }}
      >
        {removal?.note ? `${removal.note} ` : ''}This is saved at once.
      </ConfirmDialog>
    </NibrsPart>
  );
}

const listedWhile = (keys: readonly string[], key: string, listed: boolean) =>
  listed === keys.includes(key) ? keys : listed ? [...keys, key] : keys.filter((k) => k !== key);

const foundTone = (nibrs: IncidentNibrs) =>
  (nibrs.errorCount ?? 0) > 0
    ? styles.tagDanger
    : (nibrs.warningCount ?? 0) > 0
      ? styles.tagWarning
      : styles.tagSuccess;

/** What the check says, beside the heading. With no Group A offense a Texas line is still checked, which is said too. */
function CheckTags({ nibrs }: { nibrs: IncidentNibrs }) {
  const reported = nibrs.offenses.length > 0;
  const found = foundSummary(nibrs) ?? (isChecked(nibrs) ? 'Passes the NIBRS check' : undefined);
  return (
    <>
      <span className={[styles.tag, reported ? foundTone(nibrs) : ''].join(' ')}>{checkSummary(nibrs)}</span>
      {!reported && found && <span className={[styles.tag, foundTone(nibrs)].join(' ')}>{found}</span>}
    </>
  );
}

/** The report's status on the closed line, in the words of the panel that opens (ReportStatusPanel). */
function StatusOnLine({ status }: { status: NibrsReportStatus }) {
  const line = reportStatusLine(status);
  return (
    <p className={styles.partStatus}>
      <span className={styles.muted}>Report status:</span>
      {line.badge ? (
        <span className={[styles.tag, line.tone ?? ''].join(' ')}>{line.badge}</span>
      ) : (
        <span>{line.brief ?? line.text}</span>
      )}
    </p>
  );
}

// ---------------------------------------------------------------------------------------------------------------

interface BlockProps<TItem, TForm> {
  nibrs: IncidentNibrs;
  /** The mark of an answer that was filled in, or nothing. */
  mark: MarkOf;
  codes: NibrsCodeLists;
  canWrite: boolean;
  /** A change is being sent: the buttons stay, disabled. */
  busy: boolean;
  open: Open | undefined;
  /** The editor of `open`; `moved` when it is shown away from its entry (removed meanwhile), so it takes no focus. */
  editor: (open: Extract<Open, { form: TForm }>, moved?: boolean) => ReactNode;
  onAdd: () => void;
  onEdit: (item: TItem) => void;
  onRemove: (item: TItem) => void;
}

/**
 * The editor of an entry the view no longer holds (someone removed it meanwhile): kept on screen with what was typed,
 * to copy, since it can no longer be saved.
 */
function Orphan({
  open,
  kind,
  ids,
  editor,
}: {
  open: Open | undefined;
  kind: Open['kind'];
  ids: string[];
  editor: (o: Open, moved: boolean) => ReactNode;
}) {
  const orphaned = open !== undefined && open.kind === kind && open.key !== 'new' && !ids.includes(open.key);
  if (!orphaned) return null;
  return <RemovedMeanwhile what={kind}>{editor(open, true)}</RemovedMeanwhile>;
}

function BlockHead({ id, title, children }: { id: string; title: string; children?: ReactNode }) {
  return (
    <div className={styles.blockHead}>
      <h3 id={id} tabIndex={-1} className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}>
        {title}
      </h3>
      {children && <div className={styles.actions}>{children}</div>}
    </div>
  );
}

function EntryButtons({
  label,
  busy,
  onEdit,
  onRemove,
}: {
  label: string;
  busy: boolean;
  onEdit?: () => void;
  onRemove: () => void;
}) {
  return (
    <div className={styles.actions}>
      {onEdit && (
        <Button variant="quiet" onPress={onEdit} isDisabled={busy}>
          <Pencil aria-hidden="true" />
          Edit <span className="sr-only">{label}</span>
        </Button>
      )}
      <Button variant="quiet" onPress={onRemove} isDisabled={busy}>
        <Trash2 aria-hidden="true" />
        Remove <span className="sr-only">{label}</span>
      </Button>
    </div>
  );
}

function Fact({ term, children }: { term: string; children: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{term}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

type NibrsOffenseItem = IncidentNibrs['offenses'][number];
type NibrsVictimItem = IncidentNibrs['victims'][number];
type NibrsOffenderItem = IncidentNibrs['offenders'][number];

function OffensesBlock({
  nibrs,
  mark,
  codes,
  canWrite,
  busy,
  open,
  editor,
  onAdd,
  onEdit,
  onRemove,
  setPropertyAnswer,
  onPropertyDraft,
}: BlockProps<NibrsOffenseItem, OffenseForm> & {
  /** Whether a property control holds picks not saved (PropertyPanel). */
  onPropertyDraft: HoldReporter;
  /** Sends an offense's property answer by its own request (D16); resolves false when refused. */
  setPropertyAnswer: (
    offense: NibrsOffenseItem,
    loss: string | null,
    drugs: string[] | null,
  ) => Promise<boolean | undefined>;
}) {
  const adding = open?.kind === 'offense' && open.key === 'new' ? open : undefined;
  return (
    <section className={styles.block} aria-label="NIBRS offenses">
      <BlockHead id="nibrs-offenses" title="Offenses">
        {canWrite && nibrs.offenses.length < codes.rules.maxOffenses && (
          <Button onPress={onAdd} isDisabled={busy}>
            <Plus aria-hidden="true" />
            Add offense
          </Button>
        )}
      </BlockHead>
      {adding && editor(adding)}
      <Orphan
        open={open}
        kind="offense"
        ids={nibrs.offenses.map((o) => o.id)}
        editor={(o, moved) => editor(o as Extract<Open, { form: OffenseForm }>, moved)}
      />
      {nibrs.offenses.length === 0 && !adding ? (
        <p className={styles.muted}>No offense reported. An incident is sent to NIBRS when it has a Group A offense.</p>
      ) : (
        <ul className={styles.entries}>
          {nibrs.offenses.map((o) => {
            const d = o.details;
            const label = offenseLabel(codes, o.offenseCode);
            const editingThis = open?.kind === 'offense' && open.key === o.id ? open : undefined;
            return (
              <li key={o.id} className={styles.entry}>
                <div className={styles.entryHead}>
                  <h4 className={styles.entryTitle}>{label}</h4>
                  {mark('offense', o.id)}
                  <span className={styles.tag}>Against {o.crimeAgainst.toLowerCase()}</span>
                </div>
                <dl className={styles.facts}>
                  <Fact term="Attempted or completed">
                    {meaningOf(codes.attemptedCompleted, d.attemptedCompleted) || '—'}
                    {mark('7', o.id)}
                  </Fact>
                  <Fact term="Location">
                    {meaningOf(codes.locationType, d.locationType) || '—'}
                    {mark('9', o.id)}
                  </Fact>
                  <Fact term="Weapon or force">
                    {(d.weapons ?? []).length === 0
                      ? '—'
                      : (d.weapons ?? [])
                          .map((w) => meaningOf(codes.weaponForce, w.code) + (w.automatic ? ' (automatic)' : ''))
                          .join(', ')}
                    {mark('13', o.id)}
                  </Fact>
                  <Fact term="Offender suspected of using">
                    {(d.offenderSuspectedOfUsing ?? [])
                      .map((c) => meaningOf(codes.offenderSuspectedOfUsing, c))
                      .join(', ') || '—'}
                    {mark('8', o.id)}
                  </Fact>
                  <Fact term="Bias motivation">
                    {(d.biasMotivations ?? []).map((c) => meaningOf(codes.biasMotivation, c)).join(', ') || '—'}
                  </Fact>
                  {(d.criminalActivities ?? []).length > 0 && (
                    <Fact term="Criminal activity">
                      {(d.criminalActivities ?? []).map((c) => meaningOf(codes.criminalActivity, c)).join(', ')}
                    </Fact>
                  )}
                  {d.methodOfEntry && (
                    <Fact term="Method of entry">
                      {meaningOf(codes.methodOfEntry, d.methodOfEntry)}
                      {mark('11', o.id)}
                    </Fact>
                  )}
                  {d.premisesEntered != null && <Fact term="Rooms or units entered">{d.premisesEntered}</Fact>}
                  {usesProperty(codes, o.offenseCode) && (
                    <Fact term="Property involved">
                      {propertyInvolvedText(o, nibrs, codes)}
                      {mark('14', o.id)}
                    </Fact>
                  )}
                  {!canWrite && takesDrugsNotSeized(o, codes) && (
                    <Fact term="Drug types not seized">
                      {(o.drugTypesNotSeized ?? []).map((c) => drugLabel(codes, c)).join(', ') || 'None given'}
                    </Fact>
                  )}
                </dl>
                {canWrite && (
                  <OffensePropertyEditor
                    offense={o}
                    label={label}
                    lists={codes}
                    busy={busy}
                    setAnswer={(loss, drugs) => setPropertyAnswer(o, loss, drugs)}
                    onDraft={onPropertyDraft}
                  />
                )}
                {canWrite && (
                  <EntryButtons label={label} busy={busy} onEdit={() => onEdit(o)} onRemove={() => onRemove(o)} />
                )}
                {editingThis && editor(editingThis)}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

/**
 * The linked person's name. A victim with a pseudonym (roadmap 1.27) comes with no name id when the user may not see the
 * name, and the name is then the pseudonym, so it is not linked; for a user who may, the pseudonym is shown beside it.
 */
function NameOf({
  nameId,
  name,
  pseudonym,
}: {
  nameId: string | null | undefined;
  name: string | null | undefined;
  pseudonym?: string | null | undefined;
}) {
  if (!name) return null;
  const beside = pseudonym && nameId ? ` (pseudonym on file: use ${pseudonym} on anything that leaves)` : '';
  return nameId ? (
    <>
      <Link className="standaloneLink" to="/names/$nameId" params={{ nameId }}>
        {name}
      </Link>
      {beside}
    </>
  ) : (
    <span>{name}</span>
  );
}

function VictimsBlock({
  nibrs,
  mark,
  codes,
  canWrite,
  busy,
  open,
  editor,
  onAdd,
  onEdit,
  onRemove,
}: BlockProps<NibrsVictimItem, VictimForm>) {
  const adding = open?.kind === 'victim' && open.key === 'new' ? open : undefined;
  const offenderLabel = (seq: number) =>
    nibrs.offenders.find((o) => o.sequenceNumber === seq)?.sequenceLabel ?? String(seq);
  return (
    <section className={styles.block} aria-label="NIBRS victims">
      <BlockHead id="nibrs-victims" title="Victims">
        {canWrite && nibrs.offenses.length > 0 && nibrs.victims.length < codes.rules.maxVictims && (
          <Button onPress={onAdd} isDisabled={busy}>
            <Plus aria-hidden="true" />
            Add victim
          </Button>
        )}
      </BlockHead>
      {adding && editor(adding)}
      <Orphan
        open={open}
        kind="victim"
        ids={nibrs.victims.map((v) => v.id)}
        editor={(o, moved) => editor(o as Extract<Open, { form: VictimForm }>, moved)}
      />
      {nibrs.victims.length === 0 && !adding ? (
        <p className={styles.muted}>
          No victim entered. Every offense needs one; for a crime against society the victim is Society/Public.
          {canWrite && nibrs.offenses.length === 0 && ' Add an offense first.'}
        </p>
      ) : (
        <ul className={styles.entries}>
          {nibrs.victims.map((v) => {
            const d = v.details;
            const person = codes.rules.personVictimTypes.includes(d.victimType ?? '');
            const editingThis = open?.kind === 'victim' && open.key === v.id ? open : undefined;
            return (
              <li key={v.id} className={styles.entry}>
                <div className={styles.entryHead}>
                  <h4 className={styles.entryTitle}>Victim {v.sequenceLabel}</h4>
                  <span className={styles.tag}>{meaningOf(codes.victimType, d.victimType)}</span>
                  {mark('25', v.id)}
                  <NameOf nameId={d.nameId} name={v.nameDisplay} pseudonym={v.pseudonym} />
                </div>
                {person && <p>{personSummary(d, codes)}</p>}
                <dl className={styles.facts}>
                  <Fact term="Offenses">
                    {(d.offenseCodes ?? []).join(', ') || '—'}
                    {mark('24', v.id)}
                  </Fact>
                  {person && (
                    <Fact term="Injury">
                      {(d.injuries ?? []).map((c) => meaningOf(codes.injury, c)).join(', ') || '—'}
                      {mark('33', v.id)}
                    </Fact>
                  )}
                  {person && (
                    <Fact term="Relationship">
                      {(d.relationships ?? [])
                        .map(
                          (r) =>
                            `Offender ${offenderLabel(r.offenderSequenceNumber)}: ${meaningOf(codes.relationship, r.code)}`,
                        )
                        .join('; ') || '—'}
                      {mark('35', v.id)}
                    </Fact>
                  )}
                  {(d.circumstances ?? []).length > 0 && (
                    <Fact term="Circumstances">
                      {(d.circumstances ?? []).map((c) => meaningOf(codes.circumstances, c)).join(', ')}
                    </Fact>
                  )}
                </dl>
                {canWrite && (
                  <EntryButtons
                    label={`victim ${v.sequenceLabel}`}
                    busy={busy}
                    onEdit={() => onEdit(v)}
                    onRemove={() => onRemove(v)}
                  />
                )}
                {editingThis && editor(editingThis)}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

function OffendersBlock({
  nibrs,
  mark,
  codes,
  canWrite,
  busy,
  hasUnknown,
  open,
  editor,
  onAdd,
  onUnknown,
  onEdit,
  onRemove,
}: BlockProps<NibrsOffenderItem, OffenderForm> & { hasUnknown: boolean; onUnknown: () => void }) {
  const adding = open?.kind === 'offender' && open.key === 'new' ? open : undefined;
  return (
    <section className={styles.block} aria-label="NIBRS offenders">
      <BlockHead id="nibrs-offenders" title="Offenders">
        {canWrite && nibrs.offenders.length === 0 && (
          <Button onPress={onUnknown} isDisabled={busy}>
            Nothing known (00)
          </Button>
        )}
        {canWrite && !hasUnknown && nibrs.offenders.length < codes.rules.maxOffenders && (
          <Button onPress={onAdd} isDisabled={busy}>
            <Plus aria-hidden="true" />
            Add offender
          </Button>
        )}
      </BlockHead>
      {adding && editor(adding)}
      <Orphan
        open={open}
        kind="offender"
        ids={nibrs.offenders.map((o) => o.id)}
        editor={(o, moved) => editor(o as Extract<Open, { form: OffenderForm }>, moved)}
      />
      {nibrs.offenders.length === 0 && !adding ? (
        <p className={styles.muted}>
          No offender entered. Add each offender, even one who can't be described; if nothing at all is known, use
          "Nothing known (00)".
        </p>
      ) : (
        <ul className={styles.entries}>
          {nibrs.offenders.map((o) => {
            const editingThis = open?.kind === 'offender' && open.key === o.id ? open : undefined;
            const label = `offender ${o.sequenceLabel}`;
            return (
              <li key={o.id} className={styles.entry}>
                <div className={styles.entryHead}>
                  <h4 className={styles.entryTitle}>Offender {o.sequenceLabel}</h4>
                  {mark('36', o.id)}
                  {!o.isUnknown && <NameOf nameId={o.details.nameId} name={o.nameDisplay} pseudonym={o.pseudonym} />}
                </div>
                <p>{o.isUnknown ? 'Nothing is known about the offenders.' : personSummary(o.details, codes)}</p>
                {canWrite && (
                  <EntryButtons
                    label={label}
                    busy={busy}
                    onEdit={o.isUnknown ? undefined : () => onEdit(o)}
                    onRemove={() => onRemove(o)}
                  />
                )}
                {editingThis && editor(editingThis)}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

function FindingsBlock({
  findings,
  arrestees,
  listedAbove,
  checked,
}: {
  findings: NibrsFinding[];
  /** Whose findings link the arrest or citation they are fixed on. */
  arrestees: NibrsArrestee[];
  /** The findings listed under their arrestees instead, so "nothing to fix" is not said over them. */
  listedAbove: number;
  /** There was something to check (isChecked). */
  checked: boolean;
}) {
  return (
    <section className={styles.block} aria-labelledby="nibrs-findings">
      <h3 id="nibrs-findings" tabIndex={-1} className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}>
        NIBRS check
      </h3>
      {findings.length === 0 ? (
        <p className={styles.muted}>
          {listedAbove > 0
            ? 'The NIBRS check finds nothing else to fix: what it finds about the arrestees is listed under Arrestees.'
            : checked
              ? 'The NIBRS check finds nothing to fix.'
              : 'Nothing to check yet.'}
        </p>
      ) : (
        <ul className={styles.findings}>
          {findings.map((f, i) => {
            const error = f.severity === 'Error';
            const records = arresteeOf(f, arrestees)?.records ?? [];
            return (
              <li key={`${f.errorNumber}-${f.itemId ?? ''}-${i}`} className={styles.finding}>
                {error ? <XCircle aria-hidden="true" /> : <AlertTriangle aria-hidden="true" />}
                <div>
                  <p>
                    <span className={[styles.tag, error ? styles.tagDanger : styles.tagWarning].join(' ')}>
                      {error ? 'Error' : 'Warning'}
                    </span>{' '}
                    <strong>
                      <WithRecordLinks text={f.itemLabel} records={records} />
                    </strong>
                    : <WithRecordLinks text={f.message} records={records} />
                  </p>
                  <p className={styles.source}>{f.sourceLabel ?? f.errorNumber}</p>
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

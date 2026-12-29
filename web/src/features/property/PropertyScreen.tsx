// One property item: its details read and edited under its lock (as the names and locations screens do), the items in
// the index that may be the same item (cross-references, D8), and the reports of the user's agency it is on. Delete
// is offered while editing, to users who hold property.delete; the list then offers to restore it. Who entered the
// item is shown to the entering agency only, and nobody is shown who last changed it (D16).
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
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  crossReferencesQuery,
  deleteProperty,
  propertyKeys,
  propertyLockRoutes,
  propertyQuery,
  propertyReportsQuery,
  saveProperty,
  type PropertyItem,
  type PropertyMatchCandidate,
} from './api';
import { itemTitle } from './display';
import './notice';
import { PropertyFields } from './PropertyFields';
import { MatchCard } from './PropertyMatches';
import {
  propertyFormSchema,
  propertyLabels,
  propertyServerFields,
  toDetailsInput,
  valuesOf,
  type PropertyFormValues,
} from './propertyForm';
import { formId, propertyScreenSections } from './screenSections';
import { propertySummary } from './propertySummary';
import { calendarDate } from './reportFacts';
import styles from './property.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd } from '../../components/Value';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function PropertyScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const { data: item, error } = useQuery({ ...propertyQuery(id), refetchOnWindowFocus: true, enabled: valid });
  // The lock timeout, zone and clock are the agency's: the screen waits for them rather than guess.
  const { data: settings, error: settingsError } = useAgencySettings();
  // Once the item is on screen, a failed re-read (on focus, after a lock step) must not unmount the editor and lose
  // unsaved edits: it is shown above the form instead.
  if (item && settings) return <PropertyEditor key={item.id} item={item} settings={settings} refreshError={error} />;
  // Another agency's item that cannot be told apart, a deleted one, or none at all is a 404 (D6).
  if (!valid || isProblem(error, ProblemCodes.notFound)) return <PropertyNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the item" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the item…</p>;
}

function PropertyNotFound() {
  useEffect(() => {
    document.title = 'Property item not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Master Property Index"
        title="Property item not found"
        meta="There is no item at this address that you can open. It may have been deleted."
      />
      <OtherAgencyHint />
      <Link to="/property" search={{}}>
        Back to the property index
      </Link>
    </>
  );
}

function PropertyEditor({
  item,
  settings,
  refreshError,
}: {
  item: PropertyItem;
  settings: AgencySettings;
  refreshError: unknown;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  // Set once the item is deleted: the lock ending then must not read the deleted record again (a 404).
  const deleted = useRef(false);
  // The read again is returned, so that after a lock take-over editing starts from the newest read.
  const lock = useRecordLock(`property:${item.id}`, settings.lockTimeoutSeconds, propertyLockRoutes(item.id), () =>
    deleted.current ? undefined : queryClient.invalidateQueries({ queryKey: propertyKeys.detail(item.id) }),
  );
  const editing = lock.mode === 'editing';

  const defaults = useMemo(() => valuesOf(item), [item]);
  const form = useForm<PropertyFormValues>({
    resolver: zodResolver(propertyFormSchema),
    // Focus goes to the error summary, which links to each field, not straight to the first field.
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { control, handleSubmit, reset, formState, watch } = form;

  // A fresh read (after a save, on focus, after Modify) replaces every value the user has not edited and keeps the
  // edits, so a change another user saved while this user's lock had lapsed shows up and is not sent back as this
  // screen first loaded it (components/formRefresh.ts; toDetailsInput does the same for the save itself).
  // The screen's own "a save is under way", set before the first await and cleared once the save and its re-read are
  // done: no second Save and no Release go out while the first still waits for its answer, and reads arriving meanwhile
  // are held (`paused`) so they cannot reset the form mid-save; the save resets it itself when it is done.
  const [saving, setSaving] = useState(false);
  const savingNow = useRef(false);
  useRefreshFromRead(form, defaults, { paused: saving });
  // The version the edits on screen began from (#278), sent with the save: refused with `concurrency` if someone saved
  // the item meanwhile (after a lapse or a take-over), rather than undoing their work.
  const baseVersion = useEditBaseVersion(item.version, formState.isDirty);

  // Renew the lock on input, as the other record screens do.
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [saved, setSaved] = useState<{ changed: number; crossReferences: PropertyMatchCandidate[] | undefined }>();
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [confirmRelease, setConfirmRelease] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleteError, setDeleteError] = useState<unknown>();

  // From the new-item form or a restore: shown once, then the history entry's state is cleared so Back or a reload
  // does not say it again. It takes focus once shown, so a screen reader reads it.
  const noticeInState = useRouterState({ select: (s) => s.location.state.propertyNotice });
  const [notice, setNotice] = useState(noticeInState);
  const noticeRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (noticeInState !== undefined)
      void navigate({ to: '/property/$propertyId', params: { propertyId: item.id }, state: {}, replace: true }).then(
        () => noticeRef.current?.focus(),
      );
  }, [noticeInState, navigate, item.id]);

  // A new editing session starts clean: no "Saved." from the last one.
  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    if (editing) setSaved(undefined);
  }

  const canEdit = hasPermission(user, Permissions.propertyWrite);
  const canDelete = hasPermission(user, Permissions.propertyDelete);
  // Who holds the lock, by name, where the user may read display names (records.read).
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const heldByOther = item.isLocked && item.lockedByUserId !== user.userId;
  const holderIds = canReadNames && heldByOther && item.lockedByUserId ? [item.lockedByUserId] : [];
  const { data: holderNames } = useQuery({
    queryKey: ['users', 'display-names', holderIds],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids: holderIds } } })),
    staleTime: 5 * 60_000,
    enabled: holderIds.length > 0,
  });
  const holderName = item.lockedByUserId ? holderNames?.[item.lockedByUserId] : undefined;
  const holder = item.isLocked
    ? { isYou: item.lockedByUserId === user.userId, name: holderName, userId: item.lockedByUserId }
    : undefined;

  const submitForm = handleSubmit(
    async (values) => {
      setSaveError(undefined);
      setUnplaced([]);
      setSaved(undefined);
      try {
        const latest = queryClient.getQueryData<PropertyItem>(propertyKeys.detail(item.id)) ?? item;
        const result = await saveProperty(
          item.id,
          toDetailsInput(values, latest, (f) => Boolean(formState.dirtyFields[f])),
          baseVersion.current,
        );
        await queryClient.invalidateQueries({ queryKey: propertyKeys.detail(item.id) });
        await queryClient.invalidateQueries({ queryKey: ['property', 'list'] });
        const fresh = queryClient.getQueryData<PropertyItem>(propertyKeys.detail(item.id));
        reset(fresh ? valuesOf(fresh) : values);
        setSaved({ changed: result?.changedFields.length ?? 0, crossReferences: result?.crossReferences });
        // The save is done; a failed release only leaves the lock to lapse, and is not a failed save.
        await lock.stopEditing().catch(() => undefined);
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => propertyServerFields[serverFieldKey(n)]);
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

  const submit = async (e?: BaseSyntheticEvent) => {
    e?.preventDefault();
    if (savingNow.current) return;
    savingNow.current = true;
    setSaving(true);
    try {
      await submitForm(e);
    } finally {
      savingNow.current = false;
      setSaving(false);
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
      await deleteProperty(item.id);
      // The delete released the lock on the server: end it here without a release call or a read of the deleted
      // record, leave, then drop the record from the cache.
      deleted.current = true;
      lock.markReleased();
      reset(defaults);
      await navigate({
        to: '/property',
        search: {},
        state: { propertyDeleted: { id: item.id, recordNumber: item.recordNumber } },
      });
      queryClient.removeQueries({ queryKey: propertyKeys.detail(item.id) });
      await queryClient.invalidateQueries({ queryKey: ['property', 'list'] });
    } catch (e) {
      setDeleteError(e);
    }
  };

  const bindings = useShortcuts({
    new: canEdit && !editing ? () => void navigate({ to: '/property/new' }) : undefined,
    // Also on an item someone else holds: the refusal names them and says whether this user may take over.
    modify: canEdit && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !saving ? () => void submit() : undefined,
    release: editing && !saving ? () => void release() : undefined,
  });

  // Unsaved edits stay on screen and leaving asks first, whatever happened to the lock. Not once the item is deleted.
  const unsaved = formState.isDirty;
  const blocker = useUnsavedGuard(unsaved, {
    shouldBlock: () => unsaved && !deleted.current,
    beforeUnload: () => unsaved && !deleted.current,
  });

  const title = itemTitle(item);
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);
  const when = (utc: string) => formatInstant(utcInstant(utc), zone, clock);
  const stolenBy = item.reportedStolenBy ?? [];
  // The reports part's own read, by the same key and under the same permission: asked for once.
  const reports = useQuery({ ...propertyReportsQuery(item.id), enabled: canReadNames });

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/property" search={{}}>
              Property
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Property item"
        pin={{ recordType: 'PropertyItem', recordId: item.id }}
        title={`No. ${item.recordNumber}`}
        summary={propertySummary(item, {
          reports: sourceOf(reports, canReadNames),
          switchedOffModules: user.switchedOffModules?.map((m) => m.key),
          when,
        })}
        meta={
          <span className={styles.headerMeta}>
            <span className={styles.badge}>{item.isIdentifiable ? 'Shared index' : 'Your agency only'}</span>
            {item.isLocked && <LockBadge isYou={item.lockedByUserId === user.userId} holder={holderName} />}
          </span>
        }
        actions={
          canEdit && !editing ? (
            <Link className={styles.secondaryLink} to="/property/new">
              <Plus aria-hidden="true" />
              New item
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Link>
          ) : undefined
        }
        // Above the cells, at full size: a stolen notice and a lock are read before what the item is.
        notices={
          <>
            {refreshError !== null && refreshError !== undefined && (
              <ProblemMessage
                error={refreshError}
                action={
                  isProblem(refreshError, ProblemCodes.notFound)
                    ? 'This item is no longer in your index (deleted, or out of your reach). What is on screen is the last copy read'
                    : 'Could not refresh the item. What is on screen is the last copy read'
                }
              />
            )}
            {stolenBy.length > 0 && (
              <StatusMessage kind="warning" title="Reported stolen">
                {stolenBy.join(', ')} {stolenBy.length === 1 ? 'reports' : 'report'} this item stolen. Contact{' '}
                {stolenBy.length === 1 ? 'that agency' : 'those agencies'} before you act on it.
              </StatusMessage>
            )}
            <div ref={noticeRef} tabIndex={-1}>
              {notice?.kind === 'created' && !saved && (
                <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
                  Property item No. {item.recordNumber} added.
                  {notice.crossReferences.length > 0 &&
                    ` ${notice.crossReferences.length} ${notice.crossReferences.length === 1 ? 'item' : 'items'} in the index may be the same item: see the cross-references.`}
                </StatusMessage>
              )}
              {notice?.kind === 'restored' && (
                <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
                  Restored. While it was deleted the same item may have been entered again: check the cross-references.
                </StatusMessage>
              )}
            </div>
            {saved && !editing && (
              <StatusMessage kind="success" dismissible>
                Saved.
                {saved.crossReferences && saved.crossReferences.length > 0
                  ? ` ${saved.crossReferences.length} ${saved.crossReferences.length === 1 ? 'item' : 'items'} in the index may be the same item: see the cross-references.`
                  : ''}
              </StatusMessage>
            )}
            {saveError !== undefined && (
              <ProblemMessage
                error={saveError}
                action="Could not save the item"
                onDismiss={() => setSaveError(undefined)}
              />
            )}
            {deleteError !== undefined && (
              <ProblemMessage
                error={deleteError}
                action="Could not delete the item"
                onDismiss={() => setDeleteError(undefined)}
              />
            )}
            {!canEdit && <StatusMessage kind="info">You can read this item but not change it.</StatusMessage>}

            {/* Modify again failed (someone else took the lock): the lock banner says why; the changes stay until discarded. */}
            {unsaved && !editing && lock.mode !== 'lapsed' && lock.mode !== 'lost' && (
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
              canEdit={canEdit}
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
        labels={propertyLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={styles.layout}>
        <div className={styles.column}>
          <Form
            id={formId}
            label="Property item details"
            // Read only (the lock lapsed, was lost or not got back), Enter in a field must not send without the lock.
            onSubmit={(e) => {
              if (editing) void submit(e);
              else e.preventDefault();
            }}
            className={styles.column}
          >
            <PropertyFields
              formId={formId}
              control={control}
              isReadOnly={!editing}
              loaded={defaults}
              labels={{
                propertyDescriptionCode: item.propertyDescriptionLabel,
                articleTypeCode: item.articleTypeLabel,
                gunTypeCode: item.gunTypeLabel,
                gunMakeCode: item.gunMakeLabel,
              }}
            />
            {editing && canDelete && (
              <div className={styles.formActions}>
                <Button variant="danger" onPress={() => setConfirmDelete(true)}>
                  <Trash2 aria-hidden="true" />
                  Delete item
                </Button>
              </div>
            )}
          </Form>
          <CrossReferences id={item.id} />
          {/* The reports query needs records.read as well; without it the list is withheld, not shown empty. */}
          {canReadNames && <Reports id={item.id} />}
          {/* This agency's files (roadmap 1.8 PR 6b): withheld, not shown empty, without records.read. */}
          {canReadNames && (
            <section className={styles.card} aria-labelledby="property-attachments">
              <h2 id="property-attachments" tabIndex={-1} className={styles.cardTitle}>
                Attachments
              </h2>
              <AttachmentsSection
                owner={indexAttachmentOwner('property', item.id, user, {
                  heldByOther,
                  onActivity: () => lock.noteActivity(),
                })}
                user={user}
                settings={settings}
                headingId="property-attachments"
              />
            </section>
          )}
        </div>

        <aside className={styles.side} aria-label="About this record">
          <section className={styles.card} aria-labelledby="property-record">
            <h2 id="property-record" tabIndex={-1} className={styles.cardTitle}>
              Record
            </h2>
            <dl className={styles.facts}>
              <div className={styles.fact}>
                <dt>Record number</dt>
                <Dd className={styles.mono}>{item.recordNumber}</Dd>
              </div>
              <div className={styles.fact}>
                <dt>Index</dt>
                <Dd>
                  {item.isIdentifiable
                    ? 'Shared with the agencies of your jurisdiction'
                    : 'Your agency only: it cannot be told apart from others like it'}
                </Dd>
              </div>
              <div className={styles.fact}>
                <dt>Entered</dt>
                <Dd>
                  {item.enteredByYourAgency
                    ? item.createdAtUtc
                      ? `${when(item.createdAtUtc)}${item.createdBy ? (item.createdBy === user.userId ? ' by you' : ' by your agency') : ''}`
                      : 'By your agency'
                    : 'By another agency in your jurisdiction'}
                </Dd>
              </div>
            </dl>
          </section>
        </aside>
      </div>

      <SectionNav sections={withErrors(propertyScreenSections, formState.errors)} />

      <ConfirmDialog
        isOpen={confirmDelete}
        title={`Delete property item No. ${item.recordNumber}?`}
        confirmLabel="Delete"
        onCancel={() => setConfirmDelete(false)}
        onConfirm={() => void remove()}
      >
        The item leaves the index and every search. It is kept, so it can be restored. An item on any agency's report
        cannot be deleted.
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
        You have unsaved changes to this item. Leaving discards them and releases the lock.
      </ConfirmDialog>
    </>
  );
}

/** The items in the index that may be the same item, worked out now (D8): best first, with the evidence. */
function CrossReferences({ id }: { id: string }) {
  const { data, error } = useQuery(crossReferencesQuery(id));
  return (
    <section className={styles.card} aria-labelledby="property-cross-references">
      <h2 id="property-cross-references" tabIndex={-1} className={styles.cardTitle}>
        Cross-references
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the cross-references" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>No other item in the index matches this one by serial or owner-applied number.</p>
      ) : (
        <>
          <p className={styles.muted}>
            {data.length} {data.length === 1 ? 'item' : 'items'} in the index may be the same item, best first.
          </p>
          <ul className={styles.matches}>
            {data.map((c) => (
              <MatchCard key={c.propertyItemId} candidate={c} />
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/**
 * The reports of the user's agency the item is on, newest first, with its role on each. A report type the user cannot
 * read is withheld: the server names it and the card says so, and why (the agency switched its module off, or the
 * user's roles do not read it), rather than let the list pass for all there is (#515).
 */
function Reports({ id }: { id: string }) {
  const { data, error } = useQuery(propertyReportsQuery(id));
  const user = useCurrentUser();
  const reports = data?.involvements;
  const withheld = data
    ? withheldReportsText(
        data.withheldReportTypes,
        user?.switchedOffModules?.map((m) => m.key),
      )
    : undefined;
  return (
    <section className={styles.card} aria-labelledby="property-reports">
      <h2 id="property-reports" tabIndex={-1} className={styles.cardTitle}>
        Your agency’s reports
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the reports" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      ) : !reports ? null : reports.length === 0 ? (
        <p className={styles.muted}>Not on any report you can open.</p>
      ) : (
        <ul className={styles.entryList}>
          {reports.map((r) => {
            const label = reportLabel(r);
            const date = calendarDate(r.involvedOn);
            return (
              <li key={r.id} className={styles.entryRow}>
                {r.ownerType === 'Incident' ? (
                  <Link to="/incidents/$incidentId" params={{ incidentId: r.ownerId }}>
                    {label}
                  </Link>
                ) : r.ownerType === 'Arrest' ? (
                  <Link to="/arrests/$arrestId" params={{ arrestId: r.ownerId }}>
                    {label}
                  </Link>
                ) : r.ownerType === 'Citation' ? (
                  <Link to="/citations/$citationId" params={{ citationId: r.ownerId }}>
                    {label}
                  </Link>
                ) : (
                  <span>{label}</span>
                )}
                <span className={styles.badge}>{r.roleLabel ?? 'Role not in your list'}</span>
                {date && <span className={styles.muted}>{date}</span>}
              </li>
            );
          })}
        </ul>
      )}
      {withheld && <p className={styles.muted}>{withheld}</p>}
    </section>
  );
}

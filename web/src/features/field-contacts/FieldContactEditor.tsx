// Changing a field contact under its record lock (roadmap 1.17, PR 8a): Modify takes the lock, the form replaces what the
// page shows, and Save sends the contact and the stop's answers, each only where it changed, with the version the edit
// began from: what someone saved meanwhile is refused, never written over. A reviewed contact's change needs a reason.
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useForm, type FieldPath } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors, fieldId } from '../../components/form';
import { TextField } from '../../components/fields';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { OfficersSection } from '../incidents/OfficersSection';
import { fieldContactOfficerParts, type StagedOfficer } from '../incidents/officers';
import { displayNamesQuery } from '../locations/api';
import {
  contactCalls,
  contactsChanged,
  fieldContactKeys,
  fieldContactLockRoutes,
  fieldContactQuery,
  type FieldContact,
  type FieldContactOptions,
} from './api';
import { FieldContactFields } from './FieldContactFields';
import {
  contactLabels,
  contactValues,
  fieldContactSchema,
  limits,
  lineErrors,
  officersOf,
  serverField,
  toDetails,
  type FieldContactValues,
  type FormContext,
} from './fieldContactForm';
import { noStopAnswers, stopErrors, stopSummary, stopValues, toAnswers, type StopValues } from './stopData';
import { StopDataFields } from './StopDataFields';
import styles from './field-contacts.module.css';

const formId = 'contact-edit';

export function FieldContactEditor({
  contact,
  settings,
  options,
  header,
  lead,
  view,
}: {
  contact: FieldContact;
  settings: AgencySettings;
  options: FieldContactOptions;
  /** The page's header, given this edit's lock and messages: they stand in it, above what the contact says (roadmap 4.13). */
  header: (notices: ReactNode) => ReactNode;
  /** Shown under the header, whether the form is or not. */
  lead?: ReactNode;
  /** What the page shows whenever the form does not. */
  view: ReactNode;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const lock = useRecordLock(
    `field-contact:${contact.id}`,
    settings.lockTimeoutSeconds,
    fieldContactLockRoutes(contact.id),
    // Returned, so that after a take-over editing starts from the newest read.
    () => queryClient.invalidateQueries({ queryKey: fieldContactKeys.all }),
  );
  const editing = lock.mode === 'editing';
  const stopData = options.stopData ?? null;

  const context: FormContext = useMemo(
    () => ({
      zone: contact.timeZoneId,
      modes: settings,
      stopHasOwnReason: stopData !== null,
      locationHidden: contact.locationHidden ?? false,
    }),
    [contact.timeZoneId, contact.locationHidden, settings, stopData],
  );
  const defaults = useMemo(() => contactValues(contact), [contact]);
  const schema = useMemo(() => fieldContactSchema(context), [context]);
  const form = useForm<FieldContactValues>({
    resolver: zodResolver(schema),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { handleSubmit, reset, formState, watch } = form;
  const isStop = watch('kind') === 'MotorVehicleStop';

  // The stop's answers and the officers as changed here; undefined while they are as the contact has them.
  const [stop, setStop] = useState<StopValues>();
  const [officers, setOfficers] = useState<StagedOfficer[]>();
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string>();
  const storedStop = useMemo(
    () => (contact.stopData ? stopValues(contact.stopData.answers, contact.stopData.offenseCharge) : noStopAnswers),
    [contact.stopData],
  );
  const shownStop = stop ?? storedStop;
  const stopWithheld = contact.stopData?.textWithheld ?? false;

  const [sending, setSending] = useState(false);
  const dirty = formState.isDirty || stop !== undefined || officers !== undefined;
  useRefreshFromRead(form, defaults, { paused: sending });
  const baseVersion = useEditBaseVersion(contact.version, dirty);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [stopRefused, setStopRefused] = useState<Partial<Record<keyof StopValues, string>>>({});
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [saved, setSaved] = useState(false);
  // The first of the two requests was saved and the second refused.
  const [half, setHalf] = useState(false);
  // Someone saved after this edit began (409): what was typed stays, read only, until the newest version is asked for.
  const [outdated, setOutdated] = useState(false);

  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    if (editing) {
      setSaved(false);
      setSaveError(undefined);
    }
  }

  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  const change = contact.steps.change;
  const canEdit = Boolean(change?.allowed) && !outdated;
  const { data: names } = useQuery({
    ...displayNamesQuery([contact.lockedByUserId]),
    enabled: hasPermission(user, Permissions.recordsRead) && Boolean(contact.lockedByUserId),
  });
  const holder = contact.isLocked
    ? {
        isYou: contact.lockedByUserId === user.userId,
        name:
          lock.problem?.problem.lockedBy?.displayName ??
          (contact.lockedByUserId ? names?.[contact.lockedByUserId] : undefined) ??
          undefined,
        userId: contact.lockedByUserId,
      }
    : undefined;

  const discard = (to: FieldContactValues) => {
    reset(to);
    setStop(undefined);
    setOfficers(undefined);
    setReason('');
    setReasonError(undefined);
    setStopRefused({});
    setUnplaced([]);
    setHalf(false);
  };

  const sendingRef = useRef(false);
  const submit = () => {
    const why = change?.needsReason ? reason.trim() : null;
    setReasonError(why === '' ? 'Say why the reviewed contact changes.' : undefined);
    return handleSubmit(
      async (values) => {
        if (why === '') {
          setFailedSubmits((n) => n + 1);
          return;
        }
        if (sendingRef.current) return;
        sendingRef.current = true;
        setSending(true);
        setSaveError(undefined);
        setUnplaced([]);
        setStopRefused({});
        setSaved(false);
        setHalf(false);

        const from = baseVersion.current;
        const contactChanged = formState.isDirty || officers !== undefined;
        const stopChanged = isStop && stopData !== null && stop !== undefined;
        // Both go on the version the edit began from, then on the one the step before answered.
        const saveContact = async (sent = values) => {
          const s = await contactCalls.save(
            contact.id,
            toDetails(sent, context, { stored: contact, officers: officers ?? null }),
            baseVersion.current ?? null,
            why,
          );
          baseVersion.current = s.version;
        };
        const saveStop = async () => {
          if (!stopData || !stop) return;
          const s = await contactCalls.saveStopData(
            contact.id,
            toAnswers(stop, stopData),
            baseVersion.current ?? null,
            why,
          );
          baseVersion.current = s.version;
        };
        try {
          if (contactChanged && stopChanged) {
            // A submitted stop is never left incomplete (field-contact.incomplete), and one half may need the other: a
            // search action needs the answer that a search was made, and that answer may need the legal basis. So the
            // contact goes first, else the answers, else the contact without its new actions, the answers and the rest.
            const orders = [
              [saveContact, saveStop],
              [saveStop, saveContact],
              [() => saveContact({ ...values, actions: defaults.actions }), saveStop, saveContact],
            ];
            for (const [i, order] of orders.entries()) {
              try {
                for (const step of order) await step();
                break;
              } catch (e) {
                const incomplete = e instanceof ApiProblem && e.code === 'field-contact.incomplete';
                // Once a step is saved, what the next one is refused for is the user's to correct.
                if (!incomplete || baseVersion.current !== from || i === orders.length - 1) throw e;
              }
            }
          } else if (contactChanged) await saveContact();
          else if (stopChanged) await saveStop();

          // All is saved: a read that fails now is the page's to say, not a refusal.
          const updated = await queryClient
            .fetchQuery({ ...fieldContactQuery(contact.id), staleTime: 0 })
            .catch(() => undefined);
          discard(updated ? contactValues(updated) : values);
          setSaved(true);
          await lock.stopEditing().catch(() => undefined);
          await contactsChanged(queryClient);
        } catch (e) {
          if (baseVersion.current !== from) {
            setHalf(true);
            await contactsChanged(queryClient);
          }
          const answers = stopErrors(e);
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<FieldContactValues> | undefined,
          );
          if (handled) {
            setStopRefused(answers.errors);
            const placed = new Set(Object.values(answers.errors));
            setUnplaced(rest.filter((m) => !placed.has(m)));
            setFailedSubmits((n) => n + 1);
          } else if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
            setOutdated(true);
            await lock.stopEditing().catch(() => undefined);
          } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
            // A lock refusal is the banner's to show, with the edits kept.
            setSaveError(e);
          }
        } finally {
          sendingRef.current = false;
          setSending(false);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();
  };

  const showNewest = async () => {
    const newest = await queryClient.fetchQuery({ ...fieldContactQuery(contact.id), staleTime: 0 });
    discard(contactValues(newest));
    setOutdated(false);
  };

  const [confirmRelease, setConfirmRelease] = useState(false);
  const release = async () => {
    if (dirty) setConfirmRelease(true);
    else await lock.stopEditing();
  };
  const bindings = useShortcuts({
    modify: canEdit && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !sending ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const ended = outdated || lock.mode === 'lapsed' || lock.mode === 'lost';
  const blocker = useUnsavedGuard(dirty && (editing || ended));
  // The form stays on screen, read only, after an edit that ended unsaved, so nothing typed is lost unseen.
  const showForm = editing || (dirty && ended);

  const lines = lineErrors(formState.errors);
  const questions = stopSummary(stopRefused);
  const labels: Record<string, string> = {
    ...contactLabels,
    ...lines.labels,
    ...questions.labels,
    changeReason: 'Reason for the change',
  };
  const touched = () => lock.noteActivity();

  return (
    <>
      {header(
        <>
          <LockBanner
            form={formId}
            lock={lock}
            holder={holder}
            canEdit={canEdit}
            isSaving={sending}
            onRelease={() => void release()}
            shortcuts={{
              modify: showBinding(bindings?.modify),
              save: showBinding(bindings?.save),
              release: showBinding(bindings?.release),
            }}
          />
          {saved && (
            <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
              Changes saved.
            </StatusMessage>
          )}
          {half && (
            <StatusMessage kind="warning">
              Part of your changes was saved and part refused. Correct what is named below and save again.
            </StatusMessage>
          )}
          {outdated && (
            <StatusMessage kind="warning">
              Someone saved this field contact after your edit began, so your changes were not all saved. They are
              below, read only, to copy.{' '}
              <Button variant="quiet" onPress={() => void showNewest()}>
                Show the newest version
              </Button>
            </StatusMessage>
          )}
          {saveError !== undefined && (
            <ProblemMessage
              error={saveError}
              action="Could not save the field contact"
              onDismiss={() => setSaveError(undefined)}
            />
          )}
        </>,
      )}
      <div className={styles.stack}>
        {lead}
        {showForm ? (
          <>
            <ErrorSummary
              formId={formId}
              errors={
                {
                  ...formState.errors,
                  ...lines.errors,
                  ...questions.errors,
                  ...(reasonError ? { changeReason: { message: reasonError } } : {}),
                } as typeof formState.errors
              }
              labels={labels}
              other={unplaced}
              submitCount={failedSubmits}
            />
            <Form
              id={formId}
              label="Change the field contact"
              className={styles.stack}
              onSubmit={(e) => {
                e.preventDefault();
                if (editing && !sending) void submit();
              }}
            >
              {change?.needsReason && (
                <section className={styles.card} aria-labelledby={`${formId}-reason`}>
                  <h2 id={`${formId}-reason`} className={styles.cardTitle}>
                    Why it changes
                  </h2>
                  <TextField
                    id={fieldId(formId, 'changeReason')}
                    label="Reason for the change"
                    description="This contact is reviewed: its history keeps the reason."
                    isRequired
                    isReadOnly={!editing}
                    maxLength={limits.reason}
                    value={reason}
                    onChange={(v) => {
                      setReason(v);
                      touched();
                    }}
                    error={reasonError}
                  />
                </section>
              )}
              <FieldContactFields
                form={form}
                formId={formId}
                options={options}
                settings={settings}
                context={context}
                isReadOnly={!editing}
                stored={contact}
                stopSection={
                  stopData && (
                    <section className={styles.card} aria-labelledby={`${formId}-stop`}>
                      <h2 id={`${formId}-stop`} className={styles.cardTitle}>
                        Stop data
                      </h2>
                      <StopDataFields
                        formId={formId}
                        options={stopData}
                        value={shownStop}
                        onChange={(c) => {
                          setStop({ ...shownStop, ...c });
                          touched();
                        }}
                        errors={stopRefused}
                        isReadOnly={!editing}
                        withheld={{
                          contrabandDescription: stopWithheld && storedStop.contrabandDescription !== '',
                          offenseText: stopWithheld && storedStop.offenseText !== '',
                        }}
                        canReadCharges={hasPermission(user, Permissions.chargeRead)}
                        onDay={watch('contactedAt').slice(0, 10) || undefined}
                      />
                    </section>
                  )
                }
              />
              <OfficersSection
                officers={officers ?? officersOf(contact)}
                editing={editing}
                me={{ userId: user.userId, name: user.displayName ?? 'You' }}
                onChange={(next) => {
                  setOfficers(next);
                  touched();
                }}
                parts={fieldContactOfficerParts(contact.steps.nameReportingOfficer ?? false)}
              />
            </Form>
          </>
        ) : (
          view
        )}
      </div>
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel="Discard and release"
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          discard(defaults);
          void lock.stopEditing();
        }}
      >
        Your changes are not saved. Releasing the lock discards them.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        Your changes are not saved. Leaving discards them.
      </ConfirmDialog>
    </>
  );
}

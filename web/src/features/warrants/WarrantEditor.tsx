// Correcting a warrant under the record lock (D26), on its page: Modify takes the lock, the form replaces the read-only
// facts, and Save sends every field with the version the edit began from (PUT /api/v1/warrants/{id} with
// expectedVersion), so a correction someone saved meanwhile is refused, never overwritten. Only the facts wait on the
// lock: what happens to the warrant (its history) is recorded without it, while someone edits. A closing recorded
// meanwhile freezes the facts: the form then leaves only the notes and the paper's location editable, and a save that
// still changes a fact is refused with the server's reason (warrant.closed), the edits kept on screen (D5, D26). The
// lock banner shows who holds the lock and offers the take-over the server allows.
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useForm, type FieldPath } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useBlocker } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors } from '../../components/form';
import { useEditBaseVersion, useRefreshFromRead } from '../../components/formRefresh';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { LockBanner } from '../../locks/LockBanner';
import { useRecordLock } from '../../locks/useRecordLock';
import { displayNamesQuery } from '../locations/api';
import { saveWarrant, warrantKeys, warrantLockRoutes, type Warrant, type WarrantOptions } from './api';
import { WarrantFields } from './WarrantFields';
import {
  chargeLineErrors,
  serverField,
  toDetails,
  warrantLabels,
  warrantSchema,
  warrantValues,
  type WarrantFormValues,
} from './warrantForm';

const formId = 'warrant-edit';

export function WarrantEditor({
  warrant,
  settings,
  options,
  view,
}: {
  warrant: Warrant;
  settings: AgencySettings;
  options: WarrantOptions;
  /** The read-only facts, shown whenever the form is not. */
  view: ReactNode;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const lock = useRecordLock(
    `warrant:${warrant.id}`,
    settings.lockTimeoutSeconds,
    warrantLockRoutes(warrant.id),
    // Returned, so that after a lock take-over editing starts from the newest read.
    () => queryClient.invalidateQueries({ queryKey: warrantKeys.all }),
  );
  const editing = lock.mode === 'editing';

  const defaults = useMemo(() => warrantValues(warrant), [warrant]);
  const schema = useMemo(() => warrantSchema(options), [options]);
  const form = useForm<WarrantFormValues>({
    resolver: zodResolver(schema),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { handleSubmit, reset, formState, watch } = form;
  // The screen's own save is out: a read landing meanwhile waits for it (formRefresh, "Not while a save is out").
  const [sending, setSending] = useState(false);
  // Untouched fields follow each newer read; the version the edit began from stays once the user has typed.
  useRefreshFromRead(form, defaults, { paused: sending });
  const baseVersion = useEditBaseVersion(warrant.version, formState.isDirty);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [saved, setSaved] = useState<string[] | false>(false);
  // Someone saved after this edit began (409 concurrency): what was typed stays, read only, until the newest version is
  // asked for. Modify is not offered meanwhile: it would start from stale values.
  const [outdated, setOutdated] = useState(false);

  // A new editing session starts clean: no "Correction saved." from the last one, no error from a save it did not send.
  const [wasEditing, setWasEditing] = useState(editing);
  if (editing !== wasEditing) {
    setWasEditing(editing);
    if (editing) {
      setSaved(false);
      setSaveError(undefined);
    }
  }

  // Renew the lock on input (the skill: on the user's input, never on a timer).
  useEffect(() => {
    const subscription = watch(() => lock.noteActivity());
    return () => subscription.unsubscribe();
  }, [watch, lock]);

  // Mirrors [RequiresPermission(warrant.write)] on the lock and the save, and the save's need of name.read for the
  // subject; a closed warrant opens with only its notes and the paper's location editable (Warrant.Update). The server
  // decides.
  const canEdit =
    hasPermission(user, Permissions.warrantWrite) && hasPermission(user, Permissions.nameRead) && !outdated;
  const { data: names } = useQuery({
    ...displayNamesQuery([warrant.lockedByUserId]),
    enabled: hasPermission(user, Permissions.recordsRead) && Boolean(warrant.lockedByUserId),
  });
  const holder = warrant.isLocked
    ? {
        isYou: warrant.lockedByUserId === user.userId,
        name:
          lock.problem?.problem.lockedBy?.displayName ??
          (warrant.lockedByUserId ? names?.[warrant.lockedByUserId] : undefined) ??
          undefined,
        userId: warrant.lockedByUserId,
      }
    : undefined;

  const sendingRef = useRef(false);
  const submit = () =>
    handleSubmit(
      async (values) => {
        if (sendingRef.current) return;
        sendingRef.current = true;
        setSending(true);
        setSaveError(undefined);
        setUnplaced([]);
        setSaved(false);
        try {
          const updated = await saveWarrant(warrant.id, toDetails(values), baseVersion.current);
          queryClient.setQueryData(warrantKeys.detail(warrant.id), updated);
          // The save's answer is the warrant read back (one view in the access audit); reading it again would be another.
          await queryClient.invalidateQueries({
            queryKey: warrantKeys.all,
            predicate: (q) => !(q.queryKey[1] === 'detail' && q.queryKey[2] === warrant.id),
          });
          reset(warrantValues(updated));
          setSaved(updated.advisories.map((a) => a.message));
          await lock.stopEditing().catch(() => undefined);
        } catch (e) {
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<WarrantFormValues> | undefined,
          );
          if (handled) {
            setUnplaced(rest);
            setFailedSubmits((n) => n + 1);
          } else if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
            setOutdated(true);
            await lock.stopEditing().catch(() => undefined);
          } else if (!(e instanceof ApiProblem && e.isLockConflict)) {
            // A lock refusal is the banner's to show: who took the lock, when and why, with the edits kept.
            setSaveError(e);
          }
        } finally {
          sendingRef.current = false;
          setSending(false);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  const showNewest = async () => {
    await queryClient.invalidateQueries({ queryKey: warrantKeys.detail(warrant.id) });
    const newest = queryClient.getQueryData<Warrant>(warrantKeys.detail(warrant.id));
    reset(newest ? warrantValues(newest) : defaults);
    setOutdated(false);
  };

  const [confirmRelease, setConfirmRelease] = useState(false);
  const release = async () => {
    if (formState.isDirty) setConfirmRelease(true);
    else await lock.stopEditing();
  };

  const bindings = useShortcuts({
    modify: canEdit && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !sending ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const unsaved = formState.isDirty && (editing || outdated || lock.mode === 'lapsed' || lock.mode === 'lost');
  const blocker = useBlocker({
    shouldBlockFn: () => unsaved,
    enableBeforeUnload: () => unsaved,
    withResolver: true,
  });

  // The form stays on screen, read only, after an edit that ended unsaved, so nothing typed is lost unseen.
  const showForm = editing || (formState.isDirty && (outdated || lock.mode === 'lapsed' || lock.mode === 'lost'));

  // A charge line's errors, as links in the summary.
  const lines = chargeLineErrors(formState.errors);

  return (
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
          Correction saved.{saved.length > 0 && ` Check: ${saved.join(' ')}`}
        </StatusMessage>
      )}
      {outdated && (
        <StatusMessage kind="warning">
          Someone saved this warrant, or recorded what closed it, after your edit began, so your changes were not saved.
          They are below, read only, to copy.{' '}
          <Button variant="quiet" onPress={() => void showNewest()}>
            Show the newest version
          </Button>
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not save the correction"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      {showForm ? (
        <>
          <ErrorSummary
            formId={formId}
            errors={{ ...formState.errors, ...lines.errors } as typeof formState.errors}
            labels={{ ...warrantLabels, ...lines.labels }}
            other={unplaced}
            submitCount={failedSubmits}
          />
          <Form
            id={formId}
            label="Correct the warrant"
            onSubmit={(e) => {
              e.preventDefault();
              if (editing && !sending) void submit();
            }}
          >
            <WarrantFields
              form={form}
              formId={formId}
              options={options}
              isReadOnly={!editing}
              closed={warrant.status !== 'Active'}
              onActivity={() => lock.noteActivity()}
            />
          </Form>
        </>
      ) : (
        view
      )}
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel="Discard and release"
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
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
        Your corrections are not saved. Leaving discards them.
      </ConfirmDialog>
    </>
  );
}

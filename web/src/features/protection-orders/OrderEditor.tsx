// Correcting an order under the record lock (D22), on its page: Modify takes the lock, the form replaces the read-only
// facts, parties, conditions and places, and Save sends every field with the version the edit began from
// (PUT /api/v1/protection-orders/{id} with expectedVersion), so a correction someone else saved meanwhile is refused,
// never overwritten. The lock banner shows who holds the lock and offers the take-over the server allows. The expiry
// and the history change through their own entries; the confidential details, for their holders, through their own
// section under the same lock (ConfidentialDetails.tsx), which the correction's Save, Release and leaving wait for.
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useForm, type FieldPath } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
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
import {
  protectionOrderKeys,
  protectionOrderLockRoutes,
  protectionOrderOptionsQuery,
  saveProtectionOrder,
  type ProtectionOrder,
} from './api';
import { ConfidentialDetails } from './ConfidentialDetails';
import { OrderFields } from './OrderFields';
import { orderFormSchema, orderValues, serverField, toDetails, type OrderFormValues } from './orderForm';
import { orderLabels } from './orderLabels';

const formId = 'protection-order-edit';

export function OrderEditor({
  order,
  settings,
  view,
}: {
  order: ProtectionOrder;
  settings: AgencySettings;
  /** The read-only facts, parties, conditions and places, shown whenever the form is not. */
  view: ReactNode;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: options, error: optionsError } = useQuery(protectionOrderOptionsQuery());
  const lock = useRecordLock(
    `protection-order:${order.id}`,
    settings.lockTimeoutSeconds,
    protectionOrderLockRoutes(order.id),
    // Returned, so that after a lock take-over editing starts from the newest read.
    () => queryClient.invalidateQueries({ queryKey: protectionOrderKeys.all }),
  );
  const editing = lock.mode === 'editing';

  const defaults = useMemo(() => orderValues(order), [order]);
  const form = useForm<OrderFormValues>({
    resolver: zodResolver(orderFormSchema),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { handleSubmit, reset, formState, watch } = form;
  // Untouched fields follow each newer read; the version the edit began from stays once the user has typed.
  useRefreshFromRead(form, defaults);
  const pending = formState.isDirty;
  const baseVersion = useEditBaseVersion(order.version, pending);

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [saved, setSaved] = useState(false);
  // Someone saved after this edit began (409 concurrency): what was typed stays, read only, until the newest
  // version is asked for. Modify is not offered meanwhile: it would start from stale values.
  const [outdated, setOutdated] = useState(false);
  const leaving = useRef(false);
  const canSeeConfidential = hasPermission(user, Permissions.protectionOrderConfidential);
  const [confidentialDirty, setConfidentialDirty] = useState(false);
  const confidential = useRef<{ discard: () => void }>(null);
  const noteActivity = useCallback(() => lock.noteActivity(), [lock]);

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

  // Mirrors [RequiresPermission(protection-order.write)] on the lock's take-over and the save, and the save's own need
  // of name.read for the parties (ProtectionOrderRules.ResolveAsync); the server decides.
  const canEdit =
    hasPermission(user, Permissions.protectionOrderWrite) && hasPermission(user, Permissions.nameRead) && !outdated;
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const { data: names } = useQuery({
    ...displayNamesQuery([order.lockedByUserId]),
    enabled: canReadNames && Boolean(order.lockedByUserId),
  });
  const holder = order.isLocked
    ? {
        isYou: order.lockedByUserId === user.userId,
        name:
          lock.problem?.problem.lockedBy?.displayName ??
          (order.lockedByUserId ? names?.[order.lockedByUserId] : undefined) ??
          undefined,
        userId: order.lockedByUserId,
      }
    : undefined;

  const submit = () => {
    // The confidential details are saved apart; their typing would be lost when this Save releases the lock.
    if (confidentialDirty) {
      setUnplaced(['Save or cancel the confidential details first.']);
      setFailedSubmits((n) => n + 1);
      return Promise.resolve();
    }
    return handleSubmit(
      async (values) => {
        setSaveError(undefined);
        setUnplaced([]);
        setSaved(false);
        try {
          const updated = await saveProtectionOrder(
            order.id,
            toDetails(
              values,
              order.restrainedAddressWithheld || order.restrainedJuvenileDetailsWithheld,
              order.restrainedAddress,
            ),
            baseVersion.current,
          );
          const readBack = updated && typeof updated === 'object' && 'id' in updated;
          if (readBack) queryClient.setQueryData(protectionOrderKeys.detail(order.id), updated);
          // The save's answer is the order read back (one view in the access audit); reading it again would be another.
          await queryClient.invalidateQueries({
            queryKey: protectionOrderKeys.all,
            predicate: (q) => !(readBack && q.queryKey[1] === 'detail' && q.queryKey[2] === order.id),
          });
          reset(updated && typeof updated === 'object' && 'id' in updated ? orderValues(updated) : values);
          setSaved(true);
          await lock.stopEditing().catch(() => undefined);
        } catch (e) {
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<OrderFormValues> | undefined,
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
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();
  };

  const showNewest = async () => {
    await queryClient.invalidateQueries({ queryKey: protectionOrderKeys.detail(order.id) });
    const newest = queryClient.getQueryData<ProtectionOrder>(protectionOrderKeys.detail(order.id));
    reset(newest ? orderValues(newest) : defaults);
    setOutdated(false);
  };

  const [confirmRelease, setConfirmRelease] = useState(false);
  const release = async () => {
    if (formState.isDirty || confidentialDirty) setConfirmRelease(true);
    else await lock.stopEditing();
  };

  const bindings = useShortcuts({
    modify: canEdit && !editing && !lock.takenOver ? () => void lock.startEditing() : undefined,
    save: editing && !formState.isSubmitting && !confidentialDirty ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const unsaved =
    confidentialDirty || (formState.isDirty && (editing || outdated || lock.mode === 'lapsed' || lock.mode === 'lost'));
  const blocker = useUnsavedGuard(unsaved, { shouldBlock: () => unsaved && !leaving.current });

  // The form stays on screen, read only, after an edit that ended unsaved, so nothing typed is lost unseen.
  const showForm = editing || (formState.isDirty && (outdated || lock.mode === 'lapsed' || lock.mode === 'lost'));

  return (
    <>
      <LockBanner
        form={formId}
        lock={lock}
        holder={holder}
        canEdit={canEdit}
        isSaving={formState.isSubmitting}
        onRelease={() => void release()}
        // The confidential details are saved apart, under this lock: Save waits for them (roadmap 1.23, question 4).
        saveBlocked={
          confidentialDirty ? 'Save or cancel the confidential details first: saving ends your edit.' : undefined
        }
        shortcuts={{
          modify: showBinding(bindings?.modify),
          save: showBinding(bindings?.save),
          release: showBinding(bindings?.release),
        }}
      />
      {saved && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
          Correction saved.
        </StatusMessage>
      )}
      {outdated && (
        <StatusMessage kind="warning">
          Someone saved this order after your edit began, so your changes were not saved. They are below, read only, to
          copy.{' '}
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
      {optionsError ? <ProblemMessage error={optionsError} action="Could not load the order's lists" /> : null}
      {showForm && options ? (
        <>
          <ErrorSummary
            formId={formId}
            errors={formState.errors}
            labels={orderLabels}
            other={unplaced}
            submitCount={failedSubmits}
          />
          <Form
            id={formId}
            label="Correct the protection order"
            onSubmit={(e) => {
              e.preventDefault();
              if (editing && !formState.isSubmitting) void submit();
            }}
          >
            <OrderFields
              form={form}
              formId={formId}
              options={options}
              isReadOnly={!editing}
              isCreate={false}
              restrainedAddressWithheld={order.restrainedAddressWithheld}
              restrainedJuvenileDetailsWithheld={order.restrainedJuvenileDetailsWithheld}
              onActivity={() => lock.noteActivity()}
            />
          </Form>
        </>
      ) : (
        view
      )}
      {canSeeConfidential && (
        <ConfidentialDetails
          order={order}
          editing={editing}
          onActivity={noteActivity}
          onDirtyChange={setConfidentialDirty}
          controlRef={confidential}
        />
      )}
      <ConfirmDialog
        isOpen={confirmRelease}
        title="Discard your changes?"
        confirmLabel="Discard and release"
        onCancel={() => setConfirmRelease(false)}
        onConfirm={() => {
          setConfirmRelease(false);
          reset(defaults);
          confidential.current?.discard();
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

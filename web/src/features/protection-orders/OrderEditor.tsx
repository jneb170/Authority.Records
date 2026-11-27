// Correcting an order under the record lock (D22), on its page: Modify takes the lock, the form replaces the read-only
// facts, parties, conditions and places, and Save sends every field with the version the edit began from
// (PUT /api/v1/protection-orders/{id} with expectedVersion), so a correction someone else saved meanwhile is refused,
// never overwritten. The lock banner shows who holds the lock and offers the take-over the server allows. The expiry
// and the history change through their own entries. A holder of protection-order.confidential who has asked to see the
// confidential details edits them here too (ConfidentialDetails.tsx): Save sends the correction, then those details
// (PUT .../confidential, which replaces them all), each only when changed.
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
import {
  protectionOrderConfidentialKey,
  protectionOrderConfidentialQuery,
  protectionOrderKeys,
  protectionOrderLockRoutes,
  protectionOrderOptionsQuery,
  saveProtectionOrder,
  saveProtectionOrderConfidential,
  type ProtectionOrder,
} from './api';
import { ConfidentialDetails } from './ConfidentialDetails';
import {
  confidentialFormSchema,
  confidentialServerField,
  confidentialValues,
  toConfidentialBody,
  type ConfidentialFormValues,
} from './confidentialForm';
import { OrderFields } from './OrderFields';
import { orderFormSchema, orderValues, serverField, toDetails, type OrderFormValues } from './orderForm';
import { orderLabels } from './orderLabels';

const formId = 'protection-order-edit';
const confidentialFormId = 'protection-order-confidential';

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
    // Returned, so that after a lock take-over editing starts from the newest read: the confidential details too, when
    // they are shown (a read the holder asked for by editing with them on screen).
    () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: protectionOrderKeys.all }),
        queryClient.invalidateQueries({ queryKey: protectionOrderConfidentialKey(order.id) }),
      ]),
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

  // The confidential details: read only when a holder asks (each read is audited), and dropped when hidden.
  const canSeeConfidential = hasPermission(user, Permissions.protectionOrderConfidential);
  const [confidentialShown, setConfidentialShown] = useState(false);
  const confidential = useQuery({
    ...protectionOrderConfidentialQuery(order.id),
    enabled: canSeeConfidential && confidentialShown,
  });
  const confidentialDefaults = useMemo(() => confidentialValues(order, confidential.data), [order, confidential.data]);
  const confidentialForm = useForm<ConfidentialFormValues>({
    resolver: zodResolver(confidentialFormSchema),
    shouldFocusError: false,
    defaultValues: confidentialDefaults,
  });
  useRefreshFromRead(confidentialForm, confidentialDefaults);
  const confidentialDirty = confidentialForm.formState.isDirty;
  const hideConfidential = () => {
    setConfidentialShown(false);
    queryClient.removeQueries({ queryKey: protectionOrderConfidentialKey(order.id) });
    confidentialForm.reset(confidentialValues(order, undefined));
  };

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [saved, setSaved] = useState(false);
  // Someone else saved after this edit began (409 concurrency): what was typed stays, read only, until the newest
  // version is asked for. Modify is not offered meanwhile: it would start from stale values.
  const [outdated, setOutdated] = useState(false);
  const leaving = useRef(false);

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
  const watchConfidential = confidentialForm.watch;
  useEffect(() => {
    const subscriptions = [watch(() => lock.noteActivity()), watchConfidential(() => lock.noteActivity())];
    return () => subscriptions.forEach((x) => x.unsubscribe());
  }, [watch, watchConfidential, lock]);

  // Mirrors [RequiresPermission(protection-order.write)] on the lock's take-over and the save, and the save's own need
  // of name.read for the parties (ProtectionOrderRules.ResolveAsync); the server decides.
  const canEdit =
    hasPermission(user, Permissions.protectionOrderWrite) && hasPermission(user, Permissions.nameRead) && !outdated;
  // The confidential details are fields while the order is being corrected and they were read.
  const confidentialEditing = editing && canSeeConfidential && confidentialShown && Boolean(confidential.data);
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

  /** The confidential details, when changed: after the correction, for the order as it now stands. */
  const saveConfidential = async (current: ProtectionOrder) => {
    try {
      await saveProtectionOrderConfidential(order.id, toConfidentialBody(confidentialForm.getValues(), current));
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(
        e,
        confidentialForm,
        (name) => confidentialServerField(name) as FieldPath<ConfidentialFormValues> | undefined,
      );
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else if (!(e instanceof ApiProblem && e.isLockConflict)) setSaveError(e);
      return false;
    }
    // Read back as saved (one view, the holder's own save); the form follows it.
    await queryClient.invalidateQueries({ queryKey: protectionOrderConfidentialKey(order.id) });
    return true;
  };

  const submit = async () => {
    // The confidential fields are checked first: nothing is sent while either form has an error.
    const sendConfidential = confidentialEditing && confidentialDirty;
    if (sendConfidential && !(await confidentialForm.trigger())) {
      setUnplaced(['A confidential detail needs correcting: see the fields marked in the confidential details.']);
      setFailedSubmits((n) => n + 1);
      return;
    }
    await handleSubmit(
      async (values) => {
        setSaveError(undefined);
        setUnplaced([]);
        setSaved(false);
        try {
          let current = order;
          // The correction is sent when changed, or when nothing is (Save as before); a change to the confidential
          // details alone sends those only.
          if (formState.isDirty || !sendConfidential) {
            const updated = await saveProtectionOrder(
              order.id,
              toDetails(values, order.restrainedAddressWithheld, order.restrainedAddress),
              baseVersion.current,
            );
            const readBack = updated && typeof updated === 'object' && 'id' in updated;
            if (readBack) queryClient.setQueryData(protectionOrderKeys.detail(order.id), updated);
            // The save's answer is the order read back (one view in the access audit); reading it again would be
            // another.
            await queryClient.invalidateQueries({
              queryKey: protectionOrderKeys.all,
              predicate: (q) => !(readBack && q.queryKey[1] === 'detail' && q.queryKey[2] === order.id),
            });
            if (readBack) current = updated;
            reset(readBack ? orderValues(updated) : values);
          }
          // Saved apart, under the same lock: when it fails the correction stands, the lock stays, and the confidential
          // fields stay as typed, to correct and Save again.
          if (sendConfidential && !(await saveConfidential(current))) return;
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
    save: editing && !formState.isSubmitting ? () => void submit() : undefined,
    release: editing ? () => void release() : undefined,
  });

  const unsaved =
    (formState.isDirty || confidentialDirty) && (editing || outdated || lock.mode === 'lapsed' || lock.mode === 'lost');
  const blocker = useBlocker({
    shouldBlockFn: () => unsaved && !leaving.current,
    enableBeforeUnload: () => unsaved,
    withResolver: true,
  });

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
          Someone else saved this order after your edit began, so your changes were not saved. They are below, read
          only, to copy.{' '}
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
          shown={confidentialShown}
          onShow={() => setConfidentialShown(true)}
          onHide={hideConfidential}
          details={confidential.data}
          error={confidential.error}
          isLoading={confidential.isFetching && !confidential.data}
          // What was typed stays on screen, read only, after an edit that ended unsaved.
          editing={confidentialEditing || (confidentialShown && confidentialDirty)}
          isReadOnly={!confidentialEditing}
          form={confidentialForm}
          formId={confidentialFormId}
          onSubmit={() => {
            if (editing && !formState.isSubmitting) void submit();
          }}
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
          confidentialForm.reset(confidentialDefaults);
          void lock.stopEditing();
        }}
      >
        Your corrections are not saved. Releasing the lock discards them.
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

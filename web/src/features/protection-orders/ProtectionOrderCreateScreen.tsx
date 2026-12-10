// Entering a protection order from the court's document (Documents/specs/1.18-protection-orders.md, "Screens"):
// POST /api/v1/protection-orders, then the order's page. The server checks everything again: the type offered for the
// agency's state, the parties in the name index, the dates, the advisories of the type's rule. The confidential
// details are added afterwards on the order's page, by those who may (D11).
import { useEffect, useMemo, useRef, useState } from 'react';
import { useForm, type FieldPath } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Save, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { toLocalInput } from '../../time/zonedTime';
import {
  createProtectionOrder,
  createdOrderId,
  protectionOrderKeys,
  protectionOrderOptionsQuery,
  type ProtectionOrderOptions,
} from './api';
import { OrderFields } from './OrderFields';
import { emptyOrder, orderFormSchema, serverField, toCreateBody, type OrderFormValues } from './orderForm';
import { orderLabels } from './orderLabels';
import styles from './protectionOrders.module.css';

const formId = 'new-protection-order';

export function ProtectionOrderCreateScreen() {
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(protectionOrderOptionsQuery());
  useEffect(() => {
    document.title = 'New protection order — Authority Records';
  }, []);
  // A failed read again keeps the form and what was typed in it; only a first load shows the error (as the warrant page does).
  if (settingsError && !settings)
    return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError && !options)
    return <ProblemMessage error={optionsError} action="Could not load the order's lists" />;
  // The agency's today, never the browser's: the date received defaults to it.
  if (!settings || !options) return <p aria-busy="true">Loading…</p>;
  return <CreateForm timeZoneId={settings.timeZoneId} options={options} />;
}

function CreateForm({ timeZoneId, options }: { timeZoneId: string; options: ProtectionOrderOptions }) {
  const [today] = useState(() => toLocalInput(Date.now(), timeZoneId).slice(0, 10));
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const defaults = useMemo(() => emptyOrder(today), [today]);
  const form = useForm<OrderFormValues>({
    resolver: zodResolver(orderFormSchema),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { handleSubmit, formState } = form;
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [created, setCreated] = useState<number>();
  const leaving = useRef(false);

  // Built when it is called (Save, Enter, the shortcut), never during render.
  const submit = () =>
    handleSubmit(
      async (values) => {
        setSaveError(undefined);
        setUnplaced([]);
        try {
          const result = await createProtectionOrder(toCreateBody(values));
          await queryClient.invalidateQueries({ queryKey: protectionOrderKeys.all });
          // A role that may enter orders but not read them gets the record number only, and stays here.
          const id = createdOrderId(result);
          if (id) {
            leaving.current = true;
            await navigate({ to: '/protection-orders/$orderId', params: { orderId: id } });
          } else {
            form.reset(defaults);
            setCreated(result.recordNumber);
          }
        } catch (e) {
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<OrderFormValues> | undefined,
          );
          if (handled) {
            setUnplaced(rest);
            setFailedSubmits((n) => n + 1);
          } else setSaveError(e);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  const cancel = () => void navigate({ to: '/protection-orders', search: {} });
  const bindings = useShortcuts({
    save: formState.isSubmitting ? undefined : () => void submit(),
    release: cancel,
  });
  const entered = formState.isDirty;
  const blocker = useUnsavedGuard(entered, {
    shouldBlock: () => entered && !leaving.current,
    beforeUnload: () => entered && !leaving.current,
  });

  return (
    <>
      <PageHeader
        eyebrow="Protection orders"
        title="New protection order"
        meta="As the court's document states it. The protected people's contact details and the places' descriptions are added afterwards, with the confidential details."
      />
      {created !== undefined && (
        <StatusMessage kind="success" dismissible onDismiss={() => setCreated(undefined)}>
          Protection order #{created} entered.
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not enter the order"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={orderLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      <Form
        id={formId}
        label="New protection order"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <OrderFields form={form} formId={formId} options={options} isReadOnly={false} isCreate />
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isDisabled={formState.isSubmitting}>
            <Save aria-hidden="true" />
            Enter the order
            {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
          </Button>
          <Button variant="quiet" onPress={cancel}>
            <X aria-hidden="true" />
            Cancel
          </Button>
          <Link to="/protection-orders" search={{}}>
            Back to the list
          </Link>
        </div>
      </Form>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The order you have entered is not saved. Leaving discards it.
      </ConfirmDialog>
    </>
  );
}

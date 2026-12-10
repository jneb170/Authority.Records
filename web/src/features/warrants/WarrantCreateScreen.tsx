// Entering a warrant from the court's paper (Documents/specs/1.16-warrants.md, "Screens"): POST /api/v1/warrants,
// then the warrant's page. The server checks everything again: the type offered for the agency's state, the subject in
// the name index, the charges, the dates, and a possible duplicate (the same warrant and court number), which it
// answers as an advisory the page shows.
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
  createWarrant,
  createdAdvisoriesKey,
  createdWarrantId,
  warrantKeys,
  warrantOptionsQuery,
  type WarrantOptions,
} from './api';
import { WarrantFields } from './WarrantFields';
import {
  chargeLineErrors,
  emptyWarrant,
  serverField,
  toDetails,
  warrantLabels,
  warrantSchema,
  type WarrantFormValues,
} from './warrantForm';
import styles from './warrants.module.css';

const formId = 'new-warrant';

export function WarrantCreateScreen() {
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(warrantOptionsQuery());
  useEffect(() => {
    document.title = 'New warrant — Authority Records';
  }, []);
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError) return <ProblemMessage error={optionsError} action="Could not load the warrant's lists" />;
  // The agency's today, never the browser's: the date received defaults to it.
  if (!settings || !options) return <p aria-busy="true">Loading…</p>;
  return <CreateForm timeZoneId={settings.timeZoneId} options={options} />;
}

function CreateForm({ timeZoneId, options }: { timeZoneId: string; options: WarrantOptions }) {
  const [today] = useState(() => toLocalInput(Date.now(), timeZoneId).slice(0, 10));
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const defaults = useMemo(() => emptyWarrant(today), [today]);
  const schema = useMemo(() => warrantSchema(options), [options]);
  const form = useForm<WarrantFormValues>({
    resolver: zodResolver(schema),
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
          const result = await createWarrant(toDetails(values));
          await queryClient.invalidateQueries({ queryKey: warrantKeys.all });
          // A role that may enter warrants but not read them gets the record number only, and stays here.
          const id = createdWarrantId(result);
          if (id) {
            leaving.current = true;
            // The advisories (a possible duplicate) are shown on the page the warrant opens on.
            const advisories = 'advisories' in result ? result.advisories : [];
            if (advisories.length > 0) queryClient.setQueryData(createdAdvisoriesKey(id), advisories);
            await navigate({ to: '/warrants/$warrantId', params: { warrantId: id } });
          } else {
            form.reset(defaults);
            setCreated(result.recordNumber);
          }
        } catch (e) {
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<WarrantFormValues> | undefined,
          );
          if (handled) {
            setUnplaced(rest);
            setFailedSubmits((n) => n + 1);
          } else setSaveError(e);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  const cancel = () => void navigate({ to: '/warrants', search: {} });
  const bindings = useShortcuts({
    save: formState.isSubmitting ? undefined : () => void submit(),
    release: cancel,
  });
  const entered = formState.isDirty;
  const blocker = useUnsavedGuard(entered, {
    shouldBlock: () => entered && !leaving.current,
    beforeUnload: () => entered && !leaving.current,
  });

  // A charge line's errors, as links in the summary.
  const lines = chargeLineErrors(formState.errors);

  return (
    <>
      <PageHeader
        eyebrow="Warrants"
        title="New warrant"
        meta="As the court's paper states it. Choose the wanted person from the name index; their description stays on their name record."
      />
      {created !== undefined && (
        <StatusMessage kind="success" dismissible onDismiss={() => setCreated(undefined)}>
          Warrant #{created} entered.
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not enter the warrant"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={{ ...formState.errors, ...lines.errors } as typeof formState.errors}
        labels={{ ...warrantLabels, ...lines.labels }}
        other={unplaced}
        submitCount={failedSubmits}
      />
      <Form
        id={formId}
        label="New warrant"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <WarrantFields form={form} formId={formId} options={options} isReadOnly={false} isCreate />
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isDisabled={formState.isSubmitting}>
            <Save aria-hidden="true" />
            Enter the warrant
            {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
          </Button>
          <Button variant="quiet" onPress={cancel}>
            <X aria-hidden="true" />
            Cancel
          </Button>
          <Link to="/warrants" search={{}}>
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
        The warrant you have entered is not saved. Leaving discards it.
      </ConfirmDialog>
    </>
  );
}

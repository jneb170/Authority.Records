// Logging a public information request (Documents/specs/1.19-records-release.md, "UI": /app/release/new). The server
// works out the statutory dates on the agency's calendar and stores them; the request opens once logged.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { zodResolver } from '@hookform/resolvers/zod';
import { useForm } from 'react-hook-form';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { applyServerErrors, ErrorSummary, Form } from '../../components/form';
import { logRequest, releaseKeys } from './api';
import { RequestFields } from './RequestFields';
import {
  emptyRequest,
  fieldLabels,
  requestSchema,
  serverField,
  toLogBody,
  type RequestFormValues,
} from './requestForm';
import styles from './release.module.css';

const formId = 'log-request';

export function LogRequestScreen() {
  const settings = useAgencySettings();
  useEffect(() => {
    document.title = 'Log a request — Authority Records';
  }, []);
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!settings.data) return <p role="status">Loading…</p>;
  return <LogRequestForm timeZone={settings.data.timeZoneId} />;
}

function LogRequestForm({ timeZone }: { timeZone: string }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const schema = useMemo(() => requestSchema(timeZone), [timeZone]);
  const form = useForm<RequestFormValues>({
    resolver: zodResolver(schema),
    defaultValues: emptyRequest(timeZone),
    shouldFocusError: false,
  });
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  // Set before the navigation away once logged, so the leave guard lets it go (read when the navigation asks).
  const leaving = useRef(false);

  // Leaving with typed details asks first (closing the tab included).
  const blocker = useUnsavedGuard(form.formState.isDirty, {
    shouldBlock: () => form.formState.isDirty && !leaving.current,
    beforeUnload: () => form.formState.isDirty && !leaving.current,
  });

  const submit = () =>
    form.handleSubmit(async (values) => {
      setProblem(undefined);
      setUnplaced([]);
      try {
        const logged = await logRequest(toLogBody(values, timeZone));
        leaving.current = true;
        await queryClient.invalidateQueries({ queryKey: releaseKeys.all });
        await navigate({ to: '/release/$requestId', params: { requestId: logged.id } });
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, serverField);
        if (handled) setUnplaced(rest);
        else setProblem(e);
      }
    })();

  return (
    <>
      <PageHeader eyebrow="Records release" title="Log a request" meta="A public information request, as it arrived" />
      <Form
        id={formId}
        label="Log a request"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <div className={styles.stack}>
          <ErrorSummary
            formId={formId}
            errors={form.formState.errors}
            labels={fieldLabels}
            other={unplaced}
            submitCount={form.formState.submitCount}
          />
          {problem !== undefined && <ProblemMessage error={problem} action="Could not log the request" />}
          <RequestFields
            formId={formId}
            control={form.control}
            zoneLabel={timeZone}
            canPickIncidents={hasPermission(user, Permissions.incidentRead)}
          />
          <div className={styles.formActions}>
            <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
              Log the request
            </Button>
            <Button variant="quiet" onPress={() => void navigate({ to: '/release' })}>
              Cancel
            </Button>
          </div>
        </div>
      </Form>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without logging the request?"
        confirmLabel="Leave"
        cancelLabel="Stay"
        onConfirm={() => blocker.proceed?.()}
        onCancel={() => blocker.reset?.()}
      >
        What you typed is not saved.
      </ConfirmDialog>
    </>
  );
}

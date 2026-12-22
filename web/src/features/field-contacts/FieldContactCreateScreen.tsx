// Recording a field contact (roadmap 1.17, PR 8a): the contact, and for a motor vehicle stop the state's questions, on
// one page with one press to submit. The server takes them one after the other: the contact is created (POST
// /field-contacts), then under its lock the stop's answers are saved and it is submitted. A step refused after the first
// leaves a draft that this page goes on from (it never creates a second), or the contact's own page once all that is
// left is the submit: that page lists what is missing.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useForm, type FieldPath } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Save, Send, X } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { toLocalInput } from '../../time/zonedTime';
import { OfficersSection } from '../incidents/OfficersSection';
import { fieldContactOfficerParts, OfficerRoles, type StagedOfficer } from '../incidents/officers';
import {
  arrivalKey,
  contactCalls,
  contactsChanged,
  fieldContactOptionsQuery,
  underLock,
  type Arrival,
  type FieldContactOptions,
  type FieldContactSaved,
} from './api';
import { FieldContactFields } from './FieldContactFields';
import {
  contactLabels,
  emptyContact,
  fieldContactSchema,
  lineErrors,
  serverField,
  toDetails,
  type FieldContactValues,
  type FormContext,
} from './fieldContactForm';
import { anyAnswer, noStopAnswers, stopErrors, stopSummary, toAnswers, type StopValues } from './stopData';
import { StopDataFields } from './StopDataFields';
import styles from './field-contacts.module.css';

const formId = 'new-contact';

export function FieldContactCreateScreen() {
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(fieldContactOptionsQuery());
  useEffect(() => {
    document.title = 'New field contact — Authority Records';
  }, []);
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError) return <ProblemMessage error={optionsError} action="Could not load the field contact's lists" />;
  if (!settings || !options) return <p aria-busy="true">Loading…</p>;
  return <CreateForm settings={settings} options={options} />;
}

function CreateForm({ settings, options }: { settings: AgencySettings; options: FieldContactOptions }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const stopData = options.stopData ?? null;
  const context: FormContext = useMemo(
    () => ({
      zone: settings.timeZoneId,
      modes: settings,
      stopHasOwnReason: stopData !== null,
      locationHidden: false,
    }),
    [settings, stopData],
  );
  const [defaults] = useState(() => emptyContact(toLocalInput(Date.now(), settings.timeZoneId)));
  const schema = useMemo(() => fieldContactSchema(context), [context]);
  const form = useForm<FieldContactValues>({
    resolver: zodResolver(schema),
    shouldFocusError: false,
    defaultValues: defaults,
  });
  const { handleSubmit, formState, watch } = form;
  const isStop = watch('kind') === 'MotorVehicleStop';
  const [stop, setStop] = useState<StopValues>(noStopAnswers);
  const [stopRefused, setStopRefused] = useState<Partial<Record<keyof StopValues, string>>>({});
  const me: StagedOfficer = {
    role: OfficerRoles.reporting,
    userId: user.userId,
    name: user.displayName ?? 'You',
  };
  const [officers, setOfficers] = useState<StagedOfficer[]>();

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  // The draft an earlier press created before a later step was refused: the next press goes on from it.
  const [draft, setDraft] = useState<FieldContactSaved>();
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const leaving = useRef(false);

  const open = async (id: string, arrival: Arrival) => {
    leaving.current = true;
    queryClient.setQueryData(arrivalKey(id), arrival);
    await contactsChanged(queryClient);
    await navigate({ to: '/field-contacts/$contactId', params: { contactId: id } });
  };

  const save = (andSubmit: boolean) =>
    handleSubmit(
      async (values) => {
        if (sendingRef.current) return;
        sendingRef.current = true;
        setSending(true);
        setSaveError(undefined);
        setUnplaced([]);
        setStopRefused({});
        const details = toDetails(values, context, { officers: officers ?? null });
        const answers = isStop && stopData && anyAnswer(stop) ? toAnswers(stop, stopData) : undefined;
        let saved = draft;
        try {
          const fresh = !draft;
          if (!saved) {
            saved = await contactCalls.create(details);
            setDraft(saved);
          }
          const id = saved.id;
          const arrival: Arrival = { message: `Field contact #${saved.recordNumber} saved as a draft.` };
          if (!fresh || answers || andSubmit)
            await underLock(id, false, async () => {
              let now = saved as FieldContactSaved;
              // Kept after each step, so that a next press goes on from the version of the last one saved.
              const kept = (s: FieldContactSaved) => {
                now = s;
                setDraft(s);
              };
              if (!fresh) kept(await contactCalls.save(id, details, now.version, null));
              if (answers) kept(await contactCalls.saveStopData(id, answers, now.version, null));
              if (!andSubmit) return;
              try {
                await contactCalls.submit(id, now.version);
                arrival.message = `Field contact #${now.recordNumber} submitted.`;
              } catch (e) {
                // Everything entered is saved: the contact's page says what is missing, and submits it.
                arrival.message = `Field contact #${now.recordNumber} is saved as a draft and not submitted.`;
                arrival.refused = e;
              }
            });
          await open(id, arrival);
        } catch (e) {
          const refusedAnswers = stopErrors(e);
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (name) => serverField(name) as FieldPath<FieldContactValues> | undefined,
          );
          if (handled) {
            setStopRefused(refusedAnswers.errors);
            const placed = new Set(Object.values(refusedAnswers.errors));
            setUnplaced(rest.filter((m) => !placed.has(m)));
            setFailedSubmits((n) => n + 1);
          } else setSaveError(e);
        } finally {
          sendingRef.current = false;
          setSending(false);
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  const cancel = () => void navigate({ to: '/field-contacts', search: {} });
  const bindings = useShortcuts({ save: sending ? undefined : () => void save(false), release: cancel });
  const entered = formState.isDirty || anyAnswer(stop) || officers !== undefined;
  const blocker = useUnsavedGuard(entered, {
    shouldBlock: () => entered && !leaving.current,
    beforeUnload: () => entered && !leaving.current,
  });

  const lines = lineErrors(formState.errors);
  const questions = stopSummary(stopRefused);

  return (
    <>
      <PageHeader
        eyebrow="Field contacts"
        title="New field contact"
        meta="A stop, a detention or a talk on the street, whether or not a report follows."
      />
      {draft && !sending && (
        <StatusMessage kind="warning">
          Field contact #{draft.recordNumber} is saved as a draft, but not all of it. Correct what is named below and
          save again: it goes on with the same contact.
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not save the field contact"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={{ ...formState.errors, ...lines.errors, ...questions.errors } as typeof formState.errors}
        labels={{ ...contactLabels, ...lines.labels, ...questions.labels }}
        other={unplaced}
        submitCount={failedSubmits}
      />
      <Form
        id={formId}
        label="New field contact"
        onSubmit={(e) => {
          e.preventDefault();
          void save(false);
        }}
      >
        <FieldContactFields
          form={form}
          formId={formId}
          options={options}
          settings={settings}
          context={context}
          isReadOnly={false}
          stopSection={
            stopData && (
              <section className={styles.card} aria-labelledby={`${formId}-stop`}>
                <h2 id={`${formId}-stop`} className={styles.cardTitle}>
                  Stop data
                </h2>
                <StopDataFields
                  formId={formId}
                  options={stopData}
                  value={stop}
                  onChange={(change) => setStop((v) => ({ ...v, ...change }))}
                  errors={stopRefused}
                  canReadCharges={hasPermission(user, Permissions.chargeRead)}
                  onDay={watch('contactedAt').slice(0, 10) || undefined}
                />
              </section>
            )
          }
        />
        <div className={styles.after}>
          <OfficersSection
            officers={officers ?? [me]}
            editing
            me={{ userId: user.userId, name: user.displayName ?? 'You' }}
            onChange={setOfficers}
            parts={fieldContactOfficerParts(false)}
          />
        </div>
        <div className={styles.actions}>
          <Button variant="primary" onPress={() => void save(true)} isDisabled={sending}>
            <Send aria-hidden="true" />
            Save and submit
          </Button>
          <Button type="submit" isDisabled={sending}>
            <Save aria-hidden="true" />
            Save as draft
            {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
          </Button>
          <Button variant="quiet" onPress={cancel}>
            <X aria-hidden="true" />
            Cancel
          </Button>
        </div>
      </Form>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        {draft
          ? `Field contact #${draft.recordNumber} stays as a draft. What you changed since is not saved.`
          : 'The field contact you have entered is not saved. Leaving discards it.'}
      </ConfirmDialog>
    </>
  );
}

// The request page's steps, each a modal form (Documents/specs/1.19-records-release.md, D6 to D8 and D13): a dated
// step, closing with a disposition, reopening, and a pseudonym's duty. Each sends the version the dialog opened with,
// answers with the request read back (or, for a duty, nothing: the caller reads the pseudonyms again), and shows a
// refusal in the server's words with the form kept. The server decides every rule; the forms check only what needs
// no server (RecordReleaseRequestStepValidator, CloseReleaseRequestValidator and the domain's ReleaseRequest).
import { useState, type ReactNode } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch, type Control, type FieldValues, type Path } from 'react-hook-form';
import { z } from 'zod';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { CheckboxField, SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import type { RecordStepBody, ReleaseRequest } from './api';
import {
  clarificationMethods,
  dispositions,
  dutyLabel,
  stepKinds,
  stepLabel,
  stepNeeds,
  type Choice,
  type StepKind,
} from './labels';
import styles from './release.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

export const date = /^\d{4}-\d{2}-\d{2}$/;

export function ControlledSelect<T extends FieldValues>({
  formId,
  name,
  control,
  label,
  options,
  description,
}: {
  formId: string;
  name: Path<T>;
  control: Control<T>;
  label: string;
  options: Choice[];
  description?: ReactNode;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      options={options}
      isRequired
      description={description}
      selectedKey={(field.value as string) || undefined}
      onSelectionChange={field.onChange}
      error={fieldState.error?.message}
      placeholder="Choose…"
    />
  );
}

/** The shell every dialog shares: the error summary, the server's refusal, and the buttons. */
export function DialogForm({
  formId,
  label,
  onSubmit,
  problem,
  errors,
  unplaced,
  submitCount,
  labels,
  submitLabel,
  isPending,
  onCancel,
  children,
}: {
  formId: string;
  label: string;
  onSubmit: () => void;
  problem: unknown;
  errors: Record<string, unknown>;
  unplaced: string[];
  submitCount: number;
  labels: Record<string, string>;
  submitLabel: string;
  isPending: boolean;
  onCancel: () => void;
  children: ReactNode;
}) {
  return (
    <Form id={formId} label={label} onSubmit={(e) => (e.preventDefault(), onSubmit())} className={styles.dialogForm}>
      <ErrorSummary
        formId={formId}
        errors={errors as never}
        labels={labels}
        other={unplaced}
        submitCount={submitCount}
      />
      {problem !== undefined && <ProblemMessage error={problem} action={`Could not ${submitLabel.toLowerCase()}`} />}
      {children}
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isPending={isPending}>
          {submitLabel}
        </Button>
        <Button variant="quiet" onPress={onCancel}>
          Cancel
        </Button>
      </div>
    </Form>
  );
}

/** Sends, and on a refusal puts the validator's errors on their fields or keeps the problem for the dialog. */
export function useSend<T extends FieldValues>(
  form: ReturnType<typeof useForm<T>>,
  fieldFor: (name: string) => Path<T> | undefined,
) {
  // Typed input counts as unsaved (classic B0, D17), with no prompt on leaving: these dialogs never had one.
  useReportUnsaved(form.formState.isDirty);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const send = async (action: () => Promise<unknown>, done: () => void) => {
    setProblem(undefined);
    setUnplaced([]);
    try {
      await action();
      done();
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, fieldFor);
      if (handled) setUnplaced(rest);
      else setProblem(e);
    }
  };
  return { problem, unplaced, send };
}

// ----- A dated step ---------------------------------------------------------------------------------------------------

const stepSchema = z
  .object({
    kind: z.string().min(1, 'Choose the step.'),
    onDate: z.string(),
    note: z.string().trim().max(1000, 'At most 1,000 characters.'), // ReleaseRequests.EntryNoteMaxLength
    method: z.string(),
    consequenceStated: z.boolean(),
    restartClock: z.boolean(),
  })
  .superRefine((v, ctx) => {
    const kind = v.kind as StepKind;
    const needs = stepNeeds(kind);
    // RecordReleaseRequestStepValidator: the clarification and ruling steps take a date; a certified production date too.
    const dated = ['ClarificationSent', 'ClarificationAnswered', 'RulingRequested', 'ProductionDateCertified'].includes(
      kind,
    );
    if ((dated && !v.onDate) || (v.onDate && !date.test(v.onDate)))
      ctx.addIssue({ code: 'custom', path: ['onDate'], message: 'Enter the date.' });
    if (needs.method && !v.method) ctx.addIssue({ code: 'custom', path: ['method'], message: 'Say how it was sent.' });
    if (needs.noteRequired && !v.note)
      ctx.addIssue({
        code: 'custom',
        path: ['note'],
        message: kind === 'PreviousDetermination' ? 'Name the previous determination.' : 'Write the note.',
      });
    // Only a clarification answer restarts the deadlines: a box ticked before the step changed is hidden and not sent.
    if (needs.restart && v.restartClock && !v.note)
      ctx.addIssue({ code: 'custom', path: ['note'], message: 'Say why the deadlines count again from the answer.' });
  });

type StepValues = z.infer<typeof stepSchema>;

const stepLabels: Record<keyof StepValues, string> = {
  kind: 'Step',
  onDate: 'Date',
  note: 'Note',
  method: 'How it was sent',
  consequenceStated: 'Consequence stated',
  restartClock: 'Restart the deadlines',
};

export function RecordStepDialog({
  request,
  closed,
  today,
  onSend,
  onClose,
}: {
  request: ReleaseRequest;
  /** A closed request takes a note only (ReleaseRequest.RecordStep). */
  closed: boolean;
  /** The agency's today ("2026-12-05"), the default date. */
  today: string;
  onSend: (body: RecordStepBody) => Promise<unknown>;
  onClose: () => void;
}) {
  const formId = 'release-step';
  // The version the step began with (a later read never makes it stale).
  const [version] = useState(request.version);
  const form = useForm<StepValues>({
    resolver: zodResolver(stepSchema),
    defaultValues: {
      kind: closed ? 'Note' : '',
      onDate: today,
      note: '',
      method: '',
      consequenceStated: false,
      restartClock: false,
    },
    shouldFocusError: false,
  });
  const kind = useWatch({ control: form.control, name: 'kind' }) as StepKind | '';
  const needs = kind ? stepNeeds(kind) : undefined;
  const { problem, unplaced, send } = useSend(form, (name) => {
    const key = serverFieldKey(name);
    return (Object.keys(stepLabels) as (keyof StepValues)[]).find((k) => k.toLowerCase() === key);
  });
  // Which steps the request's status allows: the clarification answer only while one is awaited; the others while open.
  const awaiting = request.status === 'AwaitingClarification';
  const rulingAsked = request.status === 'RulingRequested';
  const options = stepKinds
    .filter((k) =>
      closed
        ? k === 'Note'
        : k === 'ClarificationAnswered'
          ? awaiting
          : k === 'ClarificationSent'
            ? !awaiting
            : k === 'RulingRequested'
              ? !rulingAsked
              : true,
    )
    .map((k) => ({ id: k, label: stepLabel(k) }));
  const submit = form.handleSubmit((v) =>
    send(
      () =>
        onSend({
          kind: v.kind,
          onDate: v.onDate || undefined,
          note: v.note || undefined,
          method: needs?.method ? v.method : undefined,
          consequenceStated: needs?.method ? v.consequenceStated : false,
          restartClock: needs?.restart ? v.restartClock : false,
          expectedVersion: version,
        }),
      onClose,
    ),
  );
  return (
    <FormDialog isOpen title={closed ? 'Add a note' : 'Record a step'} onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Record a step"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={stepLabels}
        submitLabel="Record the step"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <ControlledSelect formId={formId} name="kind" control={form.control} label="Step" options={options} />
        {needs && (
          <FormTextField formId={formId} name="onDate" control={form.control} label={needs.dateLabel} type="date" />
        )}
        {needs?.method && (
          <>
            <ControlledSelect
              formId={formId}
              name="method"
              control={form.control}
              label="How it was sent"
              options={clarificationMethods}
              description={
                // Texas's rule (Gov't Code 552.222(e) to (g)); a state with no such rule never lets a request lapse.
                request.lawName
                  ? 'The request counts as withdrawn for want of an answer only when it went by certified mail, or by e-mail for a request that came by e-mail, and said so.'
                  : undefined
              }
            />
            <BoolField
              control={form.control}
              name="consequenceStated"
              label="The written request said the request is withdrawn if no answer arrives in time"
            />
          </>
        )}
        {needs?.restart && (
          <BoolField
            control={form.control}
            name="restartClock"
            label="Count the deadlines again from the answer's date (the original dates are kept beside the new ones)"
          />
        )}
        {needs && (
          <FormTextField
            formId={formId}
            name="note"
            control={form.control}
            label={needs.noteLabel}
            isRequired={needs.noteRequired}
            multiline
            rows={3}
            maxLength={1000}
          />
        )}
      </DialogForm>
    </FormDialog>
  );
}

export function BoolField<T extends FieldValues>({
  control,
  name,
  label,
}: {
  control: Control<T>;
  name: Path<T>;
  label: string;
}) {
  const { field } = useController({ name, control });
  return <CheckboxField label={label} isSelected={Boolean(field.value)} onChange={field.onChange} />;
}

// ----- Closing and reopening ------------------------------------------------------------------------------------------

const closeSchema = z.object({
  disposition: z.string().min(1, 'Choose the disposition.'),
  // ReleaseRequests.SummaryMaxLength.
  summary: z
    .string()
    .trim()
    .min(1, 'Summarize what was released, including anything released outside the system.')
    .max(2000, 'At most 2,000 characters.'),
});

export function CloseDialog({
  request,
  onSend,
  onClose,
}: {
  request: ReleaseRequest;
  onSend: (body: { disposition: string; summary: string; expectedVersion: string }) => Promise<unknown>;
  onClose: () => void;
}) {
  const formId = 'release-close';
  const [version] = useState(request.version);
  const form = useForm<z.infer<typeof closeSchema>>({
    resolver: zodResolver(closeSchema),
    defaultValues: { disposition: '', summary: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) => {
    const key = serverFieldKey(name);
    return key === 'disposition' ? 'disposition' : key === 'summary' ? 'summary' : undefined;
  });
  const submit = form.handleSubmit((v) => send(() => onSend({ ...v, expectedVersion: version }), onClose));
  return (
    <FormDialog isOpen title="Close the request" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Close the request"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ disposition: 'Disposition', summary: 'What was released' }}
        submitLabel="Close the request"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        {request.rulingNeeded && (
          <p className={styles.refusal}>
            {request.rulingNeeded} Until one is requested or a previous determination is recorded, the request closes
            only as withdrawn.
          </p>
        )}
        {(request.letters ?? []).some((l) => l.notSent) && (
          <p className={styles.refusal}>
            A final letter on this request is not marked sent. If it went out, mark it sent first, so its step and date
            are recorded; if it did not, throw it away. Closing does neither.
          </p>
        )}
        <ControlledSelect
          formId={formId}
          name="disposition"
          control={form.control}
          label="Disposition"
          options={dispositions}
        />
        <FormTextField
          formId={formId}
          name="summary"
          control={form.control}
          label="What was released"
          description="Include anything released outside the system, such as video or 911 audio."
          isRequired
          multiline
          rows={4}
          maxLength={2000}
        />
      </DialogForm>
    </FormDialog>
  );
}

const reasonSchema = z.object({
  // ReleaseRequests.ReasonMaxLength.
  reason: z.string().trim().min(1, 'Give the reason.').max(500, 'At most 500 characters.'),
});

export function ReasonDialog({
  title,
  label,
  submitLabel,
  description,
  version: openedWith,
  onSend,
  onClose,
}: {
  title: string;
  label: string;
  submitLabel: string;
  description?: string;
  version: string;
  onSend: (body: { reason: string; expectedVersion: string }) => Promise<unknown>;
  onClose: () => void;
}) {
  const formId = 'release-reason';
  const [version] = useState(openedWith);
  const form = useForm<z.infer<typeof reasonSchema>>({
    resolver: zodResolver(reasonSchema),
    defaultValues: { reason: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) =>
    serverFieldKey(name) === 'reason' ? 'reason' : undefined,
  );
  const submit = form.handleSubmit((v) => send(() => onSend({ reason: v.reason, expectedVersion: version }), onClose));
  return (
    <FormDialog isOpen title={title} onCancel={onClose}>
      <DialogForm
        formId={formId}
        label={title}
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ reason: label }}
        submitLabel={submitLabel}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <FormTextField
          formId={formId}
          name="reason"
          control={form.control}
          label={label}
          description={description}
          isRequired
          multiline
          rows={3}
          maxLength={500}
          // The dialog opens to ask for the reason: focus starts there (WAI-ARIA APG dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
      </DialogForm>
    </FormDialog>
  );
}

// ----- A pseudonym's duty ---------------------------------------------------------------------------------------------

const dutySchema = z.object({
  duty: z.string().min(1, 'Choose the duty.'),
  onDate: z.string().regex(date, 'Enter the day it was done.'),
  note: z.string().trim().max(500, 'At most 500 characters.'), // VictimPseudonyms.ReasonMaxLength
});

export function DutyDialog({
  pseudonym,
  outstanding,
  version: openedWith,
  today,
  onSend,
  onClose,
}: {
  pseudonym: string;
  outstanding: string[];
  version: string;
  today: string;
  onSend: (body: { duty: string; onDate: string; note?: string; expectedVersion: string }) => Promise<unknown>;
  onClose: () => void;
}) {
  const formId = 'release-duty';
  const [version] = useState(openedWith);
  const form = useForm<z.infer<typeof dutySchema>>({
    resolver: zodResolver(dutySchema),
    defaultValues: { duty: outstanding.length === 1 ? (outstanding[0] ?? '') : '', onDate: today, note: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) => {
    const key = serverFieldKey(name);
    return key === 'duty' ? 'duty' : key === 'ondate' ? 'onDate' : key === 'note' ? 'note' : undefined;
  });
  const submit = form.handleSubmit((v) =>
    send(
      () => onSend({ duty: v.duty, onDate: v.onDate, note: v.note || undefined, expectedVersion: version }),
      onClose,
    ),
  );
  return (
    <FormDialog isOpen title={`Record a duty for the pseudonym ${pseudonym}`} onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Record a duty"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ duty: 'Duty', onDate: 'Done on', note: 'Note' }}
        submitLabel="Record the duty"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <ControlledSelect
          formId={formId}
          name="duty"
          control={form.control}
          label="Duty"
          options={outstanding.map((d) => ({ id: d, label: dutyLabel(d) }))}
        />
        <FormTextField
          formId={formId}
          name="onDate"
          control={form.control}
          label="Done on"
          type="date"
          isRequired
          description="On or after the day the form arrived, and not later than today."
        />
        <FormTextField
          formId={formId}
          name="note"
          control={form.control}
          label="Note (optional)"
          multiline
          rows={2}
          maxLength={500}
        />
      </DialogForm>
    </FormDialog>
  );
}

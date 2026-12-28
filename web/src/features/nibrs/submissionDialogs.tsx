// The dialogs of the NIBRS submissions screens (roadmap 1.15 PR 8; Documents/specs/1.15-nibrs-submission.md, "Screens
// (PR 8)"): prepare a month, record the file as sent, discard, load a response, accept the rest, an item's outcome by hand,
// and "The state holds a copy". Each sends one request and shows the server's refusal as it words it (problem details by
// code, validation errors on their fields): the server holds every NIBRS rule, and a dialog only asks what its request
// needs. Dates are the agency's days, the agency's today by default.
import { useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch, type FieldValues, type Path, type UseFormReturn } from 'react-hook-form';
import { FileTrigger } from 'react-aria-components';
import { Paperclip } from 'lucide-react';
import { z } from 'zod';
import { ApiProblem } from '../../api/problems';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatWallDate } from '../../time/wallClock';
import {
  acceptRemainingNibrsItems,
  discardNibrsSubmission,
  loadNibrsResponse,
  nibrsDueQuery,
  prepareNibrsSubmission,
  recordNibrsItemOutcome,
  recordNibrsStateCopy,
  recordNibrsSubmissionSent,
  type NibrsAcceptance,
  type NibrsReportSourceRequest,
  type NibrsResponseLoaded,
} from './api';
import { itemName, manualOutcomesFrom, monthName, outcomeLabels, type ManualOutcome } from './labels';
import type { NibrsSubmissionItem } from './api';
import styles from './nibrs.module.css';
import { Dd } from '../../components/Value';

/** The problem code a response that also fits another submission of the month is refused with, until confirmed. */
export const responseAmbiguous = 'nibrs.submission.response-ambiguous';

const isoDate = /^\d{4}-\d{2}-\d{2}$/;

// ----- Shared ----------------------------------------------------------------------------------------------------------

function DialogForm({
  formId,
  label,
  submitLabel,
  failure,
  onSubmit,
  problem,
  errors,
  unplaced,
  submitCount,
  labels,
  isPending,
  onCancel,
  children,
}: {
  formId: string;
  label: string;
  submitLabel: string;
  /** What failed, for the refusal's title: "Could not record it as sent". */
  failure: string;
  onSubmit: () => void;
  problem: unknown;
  errors: Record<string, unknown>;
  unplaced: string[];
  submitCount: number;
  labels: Record<string, string>;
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
      {problem !== undefined && <ProblemMessage error={problem} action={failure} />}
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
function useSend<T extends FieldValues>(form: UseFormReturn<T>, fieldFor: (name: string) => Path<T> | undefined) {
  useReportUnsaved(form.formState.isDirty);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const send = async (action: () => Promise<unknown>) => {
    setProblem(undefined);
    setUnplaced([]);
    try {
      await action();
      return true;
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, fieldFor);
      if (handled) setUnplaced(rest);
      else setProblem(e);
      return false;
    }
  };
  return { problem, setProblem, unplaced, send };
}

/** A server property's form field, by the last segment of its name, when the form has it. */
const fieldsNamed =
  <T extends FieldValues>(names: Record<string, Path<T>>) =>
  (serverName: string): Path<T> | undefined =>
    names[serverFieldKey(serverName)];

/** A date the agency's day: the API's date fields are refused when after today or before the step they follow. */
const dateField = (message: string) => z.string().regex(isoDate, message);

// ----- Prepare -----------------------------------------------------------------------------------------------------------

export interface PrepareRequest {
  year: number;
  month: number;
  /** Reports the last preparation listed rather than took, added by name ("Prepare again with these"). */
  include?: NibrsReportSourceRequest[];
  /** An earlier sent submission whose rejected reports are all added (D3 (f): a file refused whole). */
  includeRejectedFrom?: string;
  /** The zero report choice to start from (a failed preparation's, asked again). */
  zeroReport?: boolean;
}

/**
 * Asks for a month's submission, showing what it would take, counted now (GET /nibrs/due), and the zero report choice.
 * The counts are a guide, not the file: the preparation builds and checks every report and may hold some.
 */
export function PrepareDialog({
  request,
  onPrepared,
  onClose,
}: {
  request: PrepareRequest;
  onPrepared: (id: string) => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-prepare';
  const { year, month, include, includeRejectedFrom } = request;
  const due = useQuery(nibrsDueQuery(year, month));
  const [zeroReport, setZeroReport] = useState(request.zeroReport ?? false);
  const [problem, setProblem] = useState<unknown>();
  const [pending, setPending] = useState(false);
  const title = include?.length ? `Prepare ${monthName(year, month)} again` : `Prepare ${monthName(year, month)}`;
  const submit = async () => {
    setProblem(undefined);
    setPending(true);
    try {
      const created = await prepareNibrsSubmission({
        year,
        month,
        zeroReport,
        ...(include?.length ? { include } : {}),
        ...(includeRejectedFrom ? { includeRejectedFrom } : {}),
      });
      onPrepared(created.id);
    } catch (e) {
      setProblem(e);
    } finally {
      setPending(false);
    }
  };
  const counts = due.data;
  return (
    <FormDialog isOpen title={title} onCancel={onClose}>
      <Form
        id={formId}
        label={title}
        onSubmit={(e) => (e.preventDefault(), void submit())}
        className={styles.dialogForm}
      >
        {problem !== undefined && <ProblemMessage error={problem} action="Could not prepare the submission" />}
        {due.error ? (
          <ProblemMessage error={due.error} action="Could not count what the month would take" />
        ) : !counts ? (
          <p role="status">Counting what the month would take…</p>
        ) : (
          <>
            <p className={styles.note}>
              Counted now, among the records you may open. The preparation builds and checks every report, and holds
              those with errors, so the file may carry fewer. Due by {formatWallDate(counts.dueOn)}.
            </p>
            <dl className={styles.facts} aria-label={`What ${monthName(year, month)} would take`}>
              <Fact label="New incident reports (Group A)" value={counts.newGroupA} />
              <Fact label="New arrest reports (Group B)" value={counts.newGroupB} />
              <Fact label="Replacements of accepted reports" value={counts.changed} />
              <Fact label="Deletions at the state" value={counts.deletionNeeded} />
              <Fact label="Incidents before the first NIBRS month (not sent)" value={counts.beforeStartMonth} />
            </dl>
          </>
        )}
        {includeRejectedFrom ? (
          <p className={styles.note}>Adds every report the state rejected in the earlier submission.</p>
        ) : null}
        {include?.length ? (
          <p className={styles.note}>
            Adds the {include.length === 1 ? 'report' : `${include.length} reports`} you chose from the last
            preparation's list.
          </p>
        ) : null}
        <CheckboxField
          label="Send a zero report if nothing happened in the month"
          description="Only for a month with no incident or arrest to report: the server refuses it otherwise."
          isSelected={zeroReport}
          onChange={setZeroReport}
        />
        <p className={styles.note}>
          A submission prepared but never downloaded, of any month, and one of this month that failed, are discarded by
          this one.
        </p>
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isPending={pending}>
            Prepare
          </Button>
          <Button variant="quiet" onPress={onClose}>
            Cancel
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}

function Fact({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <Dd>{typeof value === 'number' ? value.toLocaleString() : value}</Dd>
    </div>
  );
}

// ----- Record as sent ----------------------------------------------------------------------------------------------------

const sentSchema = z.object({
  sentOn: dateField('Enter the day it was sent.'),
  stateReference: z.string().trim().max(50, 'At most 50 characters.'), // RecordNibrsSubmissionSentValidator
});
type SentValues = z.infer<typeof sentSchema>;

export function RecordSentDialog({
  submissionId,
  today,
  onDone,
  onClose,
}: {
  submissionId: string;
  today: string;
  onDone: () => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-sent';
  const form = useForm<SentValues>({
    resolver: zodResolver(sentSchema),
    defaultValues: { sentOn: today, stateReference: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(
    form,
    fieldsNamed<SentValues>({ senton: 'sentOn', statereference: 'stateReference' }),
  );
  const submit = form.handleSubmit(async (v) => {
    if (await send(() => recordNibrsSubmissionSent(submissionId, v.sentOn, v.stateReference || null))) onDone();
  });
  return (
    <FormDialog isOpen title="Record as sent" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Record as sent"
        submitLabel="Record as sent"
        failure="Could not record it as sent"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ sentOn: 'Sent on', stateReference: "State's reference" }}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p className={styles.note}>
          Record it once you have uploaded the file in the state program's portal: the submission is then fixed, and
          every report in it waits for the state's answer.
        </p>
        <FormTextField
          formId={formId}
          name="sentOn"
          control={form.control}
          type="date"
          label="Sent on"
          description="The agency's date you uploaded it."
          isRequired
          // The dialog opens to ask for the date: focus starts there (WAI-ARIA APG dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
        <FormTextField
          formId={formId}
          name="stateReference"
          control={form.control}
          label="State's reference"
          description="The batch reference the portal gave, if any."
          maxLength={50}
          mono
        />
      </DialogForm>
    </FormDialog>
  );
}

// ----- Discard -----------------------------------------------------------------------------------------------------------

/**
 * Discards a prepared or failed submission: its reports are due again. Once its file was downloaded, the clerk confirms
 * it was not uploaded to the state (the server refuses otherwise, nibrs.submission.unsent-file-downloaded).
 */
export function DiscardDialog({
  submissionId,
  downloaded,
  onDone,
  onClose,
}: {
  submissionId: string;
  downloaded: boolean;
  onDone: () => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-discard';
  const [notUploaded, setNotUploaded] = useState(false);
  const [missing, setMissing] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [pending, setPending] = useState(false);
  const submit = async () => {
    setProblem(undefined);
    if (downloaded && !notUploaded) {
      setMissing(true);
      return;
    }
    setPending(true);
    try {
      await discardNibrsSubmission(submissionId, notUploaded);
      onDone();
    } catch (e) {
      setProblem(e);
    } finally {
      setPending(false);
    }
  };
  return (
    <FormDialog isOpen title="Discard this submission?" onCancel={onClose}>
      <Form
        id={formId}
        label="Discard this submission"
        onSubmit={(e) => (e.preventDefault(), void submit())}
        className={styles.dialogForm}
      >
        {problem !== undefined && <ProblemMessage error={problem} action="Could not discard the submission" />}
        <p className={styles.note}>
          Its reports are due again and go into the month's next preparation. A discarded submission is kept, marked
          discarded.
        </p>
        {downloaded && (
          <CheckboxField
            id={fieldId(formId, 'notUploaded')}
            label="The file was not uploaded to the state"
            description="Its file was downloaded. If it was uploaded, record it as sent instead."
            isSelected={notUploaded}
            onChange={(v) => {
              setNotUploaded(v);
              setMissing(false);
            }}
            error={missing ? 'Confirm the file was not uploaded, or cancel and record it as sent.' : undefined}
          />
        )}
        <div className={styles.formActions}>
          {/* Cancel first and focused: Enter never discards by accident (as ConfirmDialog). */}
          {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
          <Button autoFocus onPress={onClose}>
            Cancel
          </Button>
          <Button type="submit" variant="danger" isPending={pending}>
            Discard
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}

// ----- Load a response ---------------------------------------------------------------------------------------------------

/**
 * Loads a response file the state returned. The file goes as it is, byte for byte, as the request body. A response that
 * also fits another sent submission of the month is refused until the clerk confirms it is this one's.
 */
export function LoadResponseDialog({
  submissionId,
  today,
  onLoaded,
  onClose,
}: {
  submissionId: string;
  today: string;
  onLoaded: (result: NibrsResponseLoaded, fileName: string) => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-response';
  const [file, setFile] = useState<File>();
  const [receivedOn, setReceivedOn] = useState(today);
  const [ambiguous, setAmbiguous] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  const [errors, setErrors] = useState<{ file?: string; receivedOn?: string }>({});
  const [problem, setProblem] = useState<unknown>();
  const [pending, setPending] = useState(false);
  useReportUnsaved(file !== undefined);
  const submit = async () => {
    setProblem(undefined);
    const next: typeof errors = {};
    if (!file) next.file = 'Choose the response file.';
    if (receivedOn && !isoDate.test(receivedOn)) next.receivedOn = 'Enter the day the state answered.';
    setErrors(next);
    if (!file || next.receivedOn) return;
    setPending(true);
    try {
      const loaded = await loadNibrsResponse(submissionId, file, {
        fileName: file.name,
        receivedOn: receivedOn || undefined,
        thisSubmissionConfirmed: ambiguous && confirmed,
      });
      onLoaded(loaded, file.name);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === responseAmbiguous) setAmbiguous(true);
      setProblem(e);
    } finally {
      setPending(false);
    }
  };
  return (
    <FormDialog isOpen title="Load a response" onCancel={onClose}>
      <Form
        id={formId}
        label="Load a response"
        onSubmit={(e) => (e.preventDefault(), void submit())}
        className={styles.dialogForm}
      >
        <ErrorSummary
          formId={formId}
          errors={Object.fromEntries(Object.entries(errors).map(([k, v]) => [k, { message: v }])) as never}
          labels={{ file: 'Response file', receivedOn: 'Received on' }}
          submitCount={Object.keys(errors).length ? 1 : 0}
        />
        {problem !== undefined && <ProblemMessage error={problem} action="Could not load the response" />}
        <p className={styles.note}>
          The Error Data Set or Warning Data Set the state returned, as you downloaded it. A file in neither layout is
          kept, and you record the outcomes by hand.
        </p>
        <div className={styles.fileField}>
          <span className={styles.fileLabel} id={fieldId(formId, 'file-label')}>
            Response file<span aria-hidden="true"> *</span>
            <span className="sr-only">&nbsp;(required)</span>
          </span>
          <FileTrigger
            acceptedFileTypes={['text/plain', '.txt', '.dat', '.eds', '.wds']}
            onSelect={(files) => {
              const chosen = files?.[0];
              if (chosen) {
                setFile(chosen);
                setAmbiguous(false);
                setConfirmed(false);
                setErrors((e) => ({ ...e, file: undefined }));
              }
            }}
          >
            {/* The dialog opens to ask for the file: focus starts there (WAI-ARIA APG dialog pattern). */}
            <Button
              // eslint-disable-next-line jsx-a11y/no-autofocus
              autoFocus
              id={fieldId(formId, 'file')}
              aria-describedby={`${fieldId(formId, 'file-label')} ${fieldId(formId, 'file-chosen')}`}
            >
              <Paperclip aria-hidden="true" />
              {file ? 'Choose another file' : 'Choose the file'}
            </Button>
          </FileTrigger>
          <span id={fieldId(formId, 'file-chosen')} className={styles.muted} role="status">
            {file ? `Chosen: ${file.name}` : 'No file chosen.'}
          </span>
          {errors.file && <span className={styles.fieldError}>{errors.file}</span>}
        </div>
        <TextField
          id={fieldId(formId, 'receivedOn')}
          type="date"
          label="Received on"
          description="The agency's date the state answered; today when left empty."
          value={receivedOn}
          onChange={setReceivedOn}
          error={errors.receivedOn}
        />
        {ambiguous && (
          <CheckboxField
            label="This response is this submission's"
            description="It also fits another submission of the month sent to the state: confirm it answers this one."
            isSelected={confirmed}
            onChange={setConfirmed}
          />
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isPending={pending}>
            Load response
          </Button>
          <Button variant="quiet" onPress={onClose}>
            Cancel
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}

// ----- Accept the rest -----------------------------------------------------------------------------------------------

const acceptSchema = z.object({
  acceptedOn: dateField('Enter the day the state accepted them.'),
  nothingElse: z.boolean(),
});
type AcceptValues = z.infer<typeof acceptSchema>;

/**
 * Accepts every report still awaiting the state with no error, once the Error Data Set's ending record is loaded. For the
 * Texas format the clerk also confirms DPS reported nothing else: its T- errors do not fit the EDS (the server refuses
 * without it, nibrs.submission.confirm-nothing-else).
 */
export function AcceptRestDialog({
  submissionId,
  texas,
  pending,
  today,
  onDone,
  onClose,
}: {
  submissionId: string;
  /** The submission is in the Texas DPS format. */
  texas: boolean;
  /** How many of its reports await the state. */
  pending: number;
  today: string;
  onDone: (result: NibrsAcceptance) => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-accept';
  const form = useForm<AcceptValues>({
    resolver: zodResolver(
      acceptSchema.refine((v) => !texas || v.nothingElse, {
        path: ['nothingElse'],
        message: 'Confirm DPS reported nothing else.',
      }),
    ),
    defaultValues: { acceptedOn: today, nothingElse: false },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(
    form,
    fieldsNamed<AcceptValues>({ acceptedon: 'acceptedOn', nothingelsereported: 'nothingElse' }),
  );
  const nothingElse = useWatch({ control: form.control, name: 'nothingElse' });
  const submit = form.handleSubmit(async (v) => {
    let result: NibrsAcceptance | undefined;
    await send(async () => {
      result = await acceptRemainingNibrsItems(submissionId, v.acceptedOn, v.nothingElse);
    });
    if (result) onDone(result);
  });
  return (
    <FormDialog isOpen title="Accept the rest" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Accept the rest"
        submitLabel="Accept the rest"
        failure="Could not accept the rest"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ acceptedOn: 'Accepted on', nothingElse: 'DPS reported nothing else' }}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p className={styles.note}>
          Accepts the {pending === 1 ? 'report' : `${pending.toLocaleString()} reports`} awaiting the state that no
          loaded response names with an error; one a warning names is accepted with warnings. A replacement left for
          you, and a report an unmatched error may be about, stay awaiting the state.
        </p>
        <FormTextField
          formId={formId}
          name="acceptedOn"
          control={form.control}
          type="date"
          label="Accepted on"
          description="The agency's date the state accepted them."
          isRequired
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
        {texas && (
          <CheckboxField
            id={fieldId(formId, 'nothingElse')}
            label="DPS reported nothing else"
            description="Texas DPS's own T- errors are not in the FBI's Error Data Set: confirm DPS reported no other error for this file."
            isSelected={nothingElse}
            onChange={(v) =>
              form.setValue('nothingElse', v, { shouldDirty: true, shouldValidate: form.formState.isSubmitted })
            }
            error={form.formState.errors.nothingElse?.message}
          />
        )}
      </DialogForm>
    </FormDialog>
  );
}

// ----- An item's outcome by hand ---------------------------------------------------------------------------------------

const errorNumber = /^[A-Za-z0-9-]{1,10}$/;

const outcomeSchema = z
  .object({
    outcome: z.string().min(1, 'Choose the outcome.'),
    errors: z.string(),
    answeredOn: dateField('Enter the day the state answered.'),
  })
  .superRefine((v, ctx) => {
    if (v.outcome !== 'Rejected') return;
    const numbers = splitErrors(v.errors);
    if (numbers.length === 0)
      ctx.addIssue({ code: 'custom', path: ['errors'], message: "Enter the state's error numbers." });
    else if (numbers.length > 20)
      ctx.addIssue({ code: 'custom', path: ['errors'], message: 'At most 20 error numbers.' });
    else if (numbers.some((n) => !errorNumber.test(n)))
      ctx.addIssue({
        code: 'custom',
        path: ['errors'],
        message: 'Error numbers are letters, digits and hyphens, such as 056.',
      });
  });
type OutcomeValues = z.infer<typeof outcomeSchema>;

/** "056, T-840 404" → ["056", "T-840", "404"]. */
export function splitErrors(text: string): string[] {
  return text
    .split(/[\s,;]+/)
    .map((n) => n.trim())
    .filter(Boolean);
}

/**
 * Records one written report's outcome by hand: for a response not in the FBI's layout, one not received electronically,
 * or a replacement whose response cannot say which half failed; and "Resolved" for an error the state passed on after
 * accepting the report.
 */
export function OutcomeDialog({
  submissionId,
  item,
  today,
  onDone,
  onClose,
}: {
  submissionId: string;
  item: NibrsSubmissionItem;
  today: string;
  onDone: () => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-outcome';
  const title = `Record the outcome of ${itemName(item)}`;
  const form = useForm<OutcomeValues>({
    resolver: zodResolver(outcomeSchema),
    defaultValues: { outcome: '', errors: '', answeredOn: today },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(
    form,
    fieldsNamed<OutcomeValues>({ outcome: 'outcome', errors: 'errors', answeredon: 'answeredOn' }),
  );
  const { field: outcomeField } = useController({ control: form.control, name: 'outcome' });
  const outcome = outcomeField.value;
  const submit = form.handleSubmit(async (v) => {
    const body = {
      outcome: v.outcome as ManualOutcome,
      errors: v.outcome === 'Rejected' ? splitErrors(v.errors) : [],
      answeredOn: v.answeredOn,
    };
    if (await send(() => recordNibrsItemOutcome(submissionId, item.itemId, body))) onDone();
  });
  return (
    <FormDialog isOpen title={title} onCancel={onClose}>
      <DialogForm
        formId={formId}
        label={title}
        submitLabel="Record outcome"
        failure="Could not record the outcome"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ outcome: 'Outcome', errors: "State's error numbers", answeredOn: 'Answered on' }}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <SelectField
          id={fieldId(formId, 'outcome')}
          label="Outcome"
          isRequired
          placeholder="Choose the outcome"
          options={manualOutcomesFrom(item.outcome).map((o) => ({ id: o, label: outcomeLabels[o] }))}
          selectedKey={outcome || undefined}
          onSelectionChange={outcomeField.onChange}
          error={form.formState.errors.outcome?.message}
          help="Rejected again adds error numbers not recorded yet; on a report the state accepted, it records an error the state passed on afterwards. Resolved marks a rejection as dealt with, with nothing to send again."
        />
        {outcome === 'Rejected' && (
          <FormTextField
            formId={formId}
            name="errors"
            control={form.control}
            label="State's error numbers"
            help="As the state gave them, separated by commas or spaces."
            placeholder="056, 404"
            isRequired
            mono
          />
        )}
        <FormTextField
          formId={formId}
          name="answeredOn"
          control={form.control}
          type="date"
          label="Answered on"
          description="The agency's date the state answered."
          isRequired
        />
      </DialogForm>
    </FormDialog>
  );
}

// ----- The state holds a copy -------------------------------------------------------------------------------------------

const copySchema = z.object({ receivedOn: dateField("Enter the day the state's answer was received.") });
type CopyValues = z.infer<typeof copySchema>;

/**
 * Records that the state already holds a report under this number that the agency did not record (errors 056 and 759):
 * the next submission then replaces the state's copy with a delete and the whole report.
 */
export function StateCopyDialog({
  submissionId,
  item,
  today,
  onDone,
  onClose,
}: {
  submissionId: string;
  item: NibrsSubmissionItem;
  today: string;
  onDone: () => void;
  onClose: () => void;
}) {
  const formId = 'nibrs-state-copy';
  const form = useForm<CopyValues>({
    resolver: zodResolver(copySchema),
    defaultValues: { receivedOn: today },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, fieldsNamed<CopyValues>({ receivedon: 'receivedOn' }));
  const submit = form.handleSubmit(async (v) => {
    if (await send(() => recordNibrsStateCopy(submissionId, item.itemId, v.receivedOn))) onDone();
  });
  return (
    <FormDialog isOpen title="The state holds a copy" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="The state holds a copy"
        submitLabel="Record the state's copy"
        failure="Could not record the state's copy"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ receivedOn: 'Received on' }}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p className={styles.note}>
          The state refused {itemName(item)} as a duplicate: it already holds a report under this number that this
          agency did not record (a file that arrived after all, the previous system, an entry in the portal). The next
          submission replaces the state's copy: it sends a delete and the whole report.
        </p>
        <FormTextField
          formId={formId}
          name="receivedOn"
          control={form.control}
          type="date"
          label="Received on"
          description="The agency's date the state's answer was received."
          isRequired
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
        />
      </DialogForm>
    </FormDialog>
  );
}

// The dated steps and the money entries on what a request costs, each a modal form (Documents/specs/3.4-letters-and-fees.md,
// part "Fees"). Each sends the version the dialog opened with, where there is one, and shows a refusal in the server's
// words with the form kept. No field takes a card or account number, and a text that holds one is refused by the server.
import { useState, type ReactNode } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import {
  useForm,
  useWatch,
  type DefaultValues,
  type FieldValues,
  type Path,
  type UseFormReturn,
} from 'react-hook-form';
import { z } from 'zod';
import { FormDialog } from '../../components/FormDialog';
import { FormDateTimeField, FormTextField, serverFieldKey } from '../../components/form';
import { toLocalInput } from '../../time/zonedTime';
import type { RecordPaymentBody, ReleaseFeeStatement } from './api';
import { dollars, money, toCents } from './feeForm';
import { feeAnswers, paymentMethods, receivedVia, sentMethods, waiverGrounds } from './labels';
import { BoolField, ControlledSelect, date, DialogForm, useSend } from './RequestDialogs';
import { receivedIso } from './requestForm';

const amount = z.string().refine((v) => (toCents(v) ?? 0) > 0, 'Give dollars and cents, such as 60.00.');
const day = (what: string) => z.string().regex(date, what);
const longText = (what: string) => z.string().trim().min(1, what).max(500, 'At most 500 characters.');

/** The amounts travel in cents under their own names. */
const serverNames: Record<string, string> = { amountcents: 'amount', tocents: 'amount' };

function StepDialog<T extends FieldValues>({
  formId,
  title,
  submitLabel,
  schema,
  defaults,
  labels,
  onSend,
  onClose,
  children,
}: {
  formId: string;
  title: string;
  submitLabel: string;
  schema: z.ZodType<T, T>;
  defaults: DefaultValues<T>;
  labels: Record<string, string>;
  onSend: (values: T) => Promise<unknown>;
  onClose: () => void;
  children: (form: UseFormReturn<T>) => ReactNode;
}) {
  const form = useForm<T>({ resolver: zodResolver(schema), defaultValues: defaults, shouldFocusError: false });
  const { problem, unplaced, send } = useSend(form as never, (name) => {
    const key = serverFieldKey(name);
    return Object.keys(labels).find((k) => k.toLowerCase() === (serverNames[key] ?? key)) as Path<FieldValues>;
  });
  const submit = form.handleSubmit((v) => send(() => onSend(v as T), onClose));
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
        labels={labels}
        submitLabel={submitLabel}
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        {children(form as UseFormReturn<T>)}
      </DialogForm>
    </FormDialog>
  );
}

interface StepProps<B> {
  statement: ReleaseFeeStatement;
  today: string;
  onSend: (body: B & { expectedVersion: string }) => Promise<unknown>;
  onClose: () => void;
}

/** The requester was told of a charge that needs no letter. */
export function ToldDialog({ statement, today, onSend, onClose }: StepProps<{ sentOn: string; method: string }>) {
  const [version] = useState(statement.version);
  const formId = 'fee-told';
  return (
    <StepDialog
      formId={formId}
      title={`Tell the requester: ${money(statement.dueCents)}`}
      submitLabel="Record it"
      schema={z.object({ sentOn: day('Enter the date.'), method: z.string().min(1, 'Say how they were told.') })}
      defaults={{ sentOn: today, method: '' }}
      labels={{ sentOn: 'Told on', method: 'How' }}
      onSend={(v) => onSend({ ...v, expectedVersion: version })}
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <FormTextField formId={formId} name="sentOn" control={control} label="Told on" type="date" isRequired />
          <ControlledSelect formId={formId} name="method" control={control} label="How" options={sentMethods} />
        </>
      )}
    </StepDialog>
  );
}

/** What the requester wrote back to a statement of estimated charges. */
export function AnswerDialog({ statement, today, onSend, onClose }: StepProps<{ answer: string; answeredOn: string }>) {
  const [version] = useState(statement.version);
  const formId = 'fee-answer';
  return (
    <StepDialog
      formId={formId}
      title={`The written answer to ${statement.number}`}
      submitLabel="Record the answer"
      schema={z.object({
        answer: z.string().min(1, 'Choose the answer.'),
        answeredOn: day('Enter the day it was sent.'),
      })}
      defaults={{ answer: '', answeredOn: today }}
      labels={{ answer: 'Answer', answeredOn: 'Answered on' }}
      onSend={(v) => onSend({ ...v, expectedVersion: version })}
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <ControlledSelect formId={formId} name="answer" control={control} label="Answer" options={feeAnswers} />
          <FormTextField
            formId={formId}
            name="answeredOn"
            control={control}
            label="Answered on"
            help="The day it was mailed (the postmark), e-mailed, faxed or handed over. That day counts against the last day to answer."
            type="date"
            isRequired
          />
        </>
      )}
    </StepDialog>
  );
}

export function DepositDialog({
  statement,
  today,
  onSend,
  onClose,
}: StepProps<{ amountCents: number; askedOn: string }>) {
  const [version] = useState(statement.version);
  const formId = 'fee-deposit';
  return (
    <StepDialog
      formId={formId}
      title={`Ask for a deposit on ${statement.number}`}
      submitLabel="Record the deposit asked for"
      schema={z.object({ amount, askedOn: day('Enter the date.') })}
      defaults={{ amount: '', askedOn: today }}
      labels={{ amount: 'Amount', askedOn: 'Asked on' }}
      onSend={(v) => onSend({ amountCents: toCents(v.amount) ?? 0, askedOn: v.askedOn, expectedVersion: version })}
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <FormTextField
            formId={formId}
            name="amount"
            control={control}
            label="Amount ($)"
            description={`The estimate is ${money(statement.totalCents)}${
              statement.depositMostCents != null && statement.depositMostCents < statement.totalCents
                ? `, of which deposits already cover all but ${money(statement.depositMostCents)}`
                : ''
            }.`}
            inputMode="decimal"
            isRequired
          />
          <FormTextField formId={formId} name="askedOn" control={control} label="Asked on" type="date" isRequired />
        </>
      )}
    </StepDialog>
  );
}

/** A deposit for what this requester left unpaid on earlier requests: no estimate, an amount and what it is for. */
export function EarlierUnpaidDialog({
  requestVersion,
  today,
  onSend,
  onClose,
}: {
  requestVersion: string;
  today: string;
  onSend: (body: {
    amountCents: number;
    reason: string;
    askedOn: string;
    statementsAccepted: boolean;
    expectedVersion: string;
  }) => Promise<unknown>;
  onClose: () => void;
}) {
  const [version] = useState(requestVersion);
  const formId = 'fee-earlier';
  return (
    <StepDialog
      formId={formId}
      title="Ask for a deposit for earlier unpaid amounts"
      submitLabel="Record the deposit asked for"
      schema={z.object({
        amount,
        reason: longText('Name the earlier requests.'),
        askedOn: day('Enter the date.'),
        statementsAccepted: z
          .boolean()
          .refine((v) => v, 'It may be asked for only when the requester accepted those statements.'),
      })}
      defaults={{ amount: '', reason: '', askedOn: today, statementsAccepted: false }}
      labels={{
        amount: 'Amount',
        reason: 'Earlier requests',
        askedOn: 'Asked on',
        statementsAccepted: 'Statements accepted',
      }}
      onSend={(v) =>
        onSend({
          amountCents: toCents(v.amount) ?? 0,
          reason: v.reason,
          askedOn: v.askedOn,
          statementsAccepted: v.statementsAccepted,
          expectedVersion: version,
        })
      }
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <FormTextField
            formId={formId}
            name="amount"
            control={control}
            label="Amount left unpaid ($)"
            inputMode="decimal"
            isRequired
          />
          <FormTextField
            formId={formId}
            name="reason"
            control={control}
            label="Earlier requests"
            placeholder="R-2026-000012, R-2026-000015"
            isRequired
            maxLength={500}
          />
          <FormTextField formId={formId} name="askedOn" control={control} label="Asked on" type="date" isRequired />
          <BoolField
            control={control}
            name="statementsAccepted"
            label="Itemized statements were sent for these amounts, and the requester accepted them"
          />
        </>
      )}
    </StepDialog>
  );
}

export function WaiveDialog({
  statement,
  onSend,
  onClose,
}: Omit<StepProps<{ ground: string; toCents: number; reason: string }>, 'today'>) {
  const [version] = useState(statement.version);
  const formId = 'fee-waive';
  return (
    <StepDialog
      formId={formId}
      title={`Waive or reduce ${money(statement.totalCents)}`}
      submitLabel="Record the waiver"
      schema={z.object({
        amount: z.string().refine((v) => toCents(v) !== undefined, 'Give what is still due: 0 waives it all.'),
        ground: z.string().min(1, 'Choose the ground.'),
        reason: longText('Give the reason.'),
      })}
      defaults={{ amount: '0.00', ground: '', reason: '' }}
      labels={{ amount: 'Still due', ground: 'Ground', reason: 'Reason' }}
      onSend={(v) =>
        onSend({ ground: v.ground, toCents: toCents(v.amount) ?? 0, reason: v.reason, expectedVersion: version })
      }
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <FormTextField
            formId={formId}
            name="amount"
            control={control}
            label="Still due ($)"
            description="0.00 waives the whole charge."
            inputMode="decimal"
            isRequired
          />
          <ControlledSelect formId={formId} name="ground" control={control} label="Ground" options={waiverGrounds} />
          <FormTextField
            formId={formId}
            name="reason"
            control={control}
            label="Reason"
            isRequired
            multiline
            rows={2}
            maxLength={500}
          />
        </>
      )}
    </StepDialog>
  );
}

const paymentKinds = [
  { id: 'Payment', label: 'Payment' },
  { id: 'Refund', label: 'Refund to the requester' },
];

/** Money that came in or went back, written down: the system takes none itself. A deposit names the statement it was asked on. */
/** The request's version of when the dialog opened goes with it, so an entry sent twice is not written down twice. */
export function PaymentDialog({
  requestVersion,
  deposit,
  balanceCents,
  today,
  onSend,
  onClose,
}: {
  requestVersion: string;
  deposit?: ReleaseFeeStatement | undefined;
  balanceCents: number;
  today: string;
  onSend: (body: RecordPaymentBody) => Promise<unknown>;
  onClose: () => void;
}) {
  const [version] = useState(requestVersion);
  const formId = 'fee-payment';
  const refund = !deposit && balanceCents < 0;
  const due = deposit ? (deposit.depositCents ?? 0) : Math.abs(balanceCents);
  return (
    <StepDialog
      formId={formId}
      title={deposit ? `The deposit on ${deposit.number}` : 'Write down a payment'}
      submitLabel={deposit ? 'Record the deposit' : 'Write it down'}
      schema={z.object({
        kind: z.string(),
        amount,
        paidOn: day('Enter the date.'),
        method: z.string().min(1, 'Say how it was paid.'),
        receiptNumber: z.string().trim().max(40, 'At most 40 characters.'),
        payerName: z.string().trim().max(200, 'At most 200 characters.'),
        note: z.string().trim().max(500, 'At most 500 characters.'),
      })}
      defaults={{
        kind: deposit ? 'Deposit' : refund ? 'Refund' : 'Payment',
        amount: due > 0 ? dollars(due) : '',
        paidOn: today,
        method: '',
        receiptNumber: '',
        payerName: '',
        note: '',
      }}
      labels={{
        kind: 'Entry',
        amount: 'Amount',
        paidOn: 'Date',
        method: 'How',
        receiptNumber: 'Receipt number',
        payerName: 'Paid by',
        note: 'Note',
      }}
      onSend={(v) =>
        onSend({
          kind: v.kind,
          amountCents: toCents(v.amount) ?? 0,
          paidOn: v.paidOn,
          method: v.method,
          statementId: deposit?.id,
          receiptNumber: v.receiptNumber || undefined,
          payerName: v.payerName || undefined,
          note: v.note || undefined,
          expectedVersion: version,
        })
      }
      onClose={onClose}
    >
      {({ control }) => <PaymentFields control={control} formId={formId} isDeposit={deposit !== undefined} />}
    </StepDialog>
  );
}

type PaymentValues = {
  kind: string;
  amount: string;
  paidOn: string;
  method: string;
  receiptNumber: string;
  payerName: string;
  note: string;
};

function PaymentFields({
  control,
  formId,
  isDeposit,
}: {
  control: UseFormReturn<PaymentValues>['control'];
  formId: string;
  isDeposit: boolean;
}) {
  const refund = useWatch({ control, name: 'kind' }) === 'Refund';
  return (
    <>
      {!isDeposit && (
        <ControlledSelect formId={formId} name="kind" control={control} label="Entry" options={paymentKinds} />
      )}
      <FormTextField
        formId={formId}
        name="amount"
        control={control}
        label="Amount ($)"
        help={isDeposit ? 'The whole deposit asked for. Write down a part of it as a payment.' : undefined}
        inputMode="decimal"
        isRequired
      />
      <FormTextField
        formId={formId}
        name="paidOn"
        control={control}
        label={refund ? 'Given back on' : 'Received on'}
        type="date"
        isRequired
      />
      <ControlledSelect formId={formId} name="method" control={control} label="How" options={paymentMethods} />
      <FormTextField
        formId={formId}
        name="receiptNumber"
        control={control}
        label="Receipt number"
        description="Never a card or account number."
        maxLength={40}
      />
      {!refund && (
        <FormTextField
          formId={formId}
          name="payerName"
          control={control}
          label="Paid by"
          placeholder="If not the requester"
          maxLength={200}
        />
      )}
      <FormTextField formId={formId} name="note" control={control} label="Note" maxLength={500} />
    </>
  );
}

/** A request changed in writing after a deposit was asked for counts as a new one: this one closes by hand. */
export function ChangedRequestDialog({
  requestVersion,
  description,
  timeZone,
  onSend,
  onClose,
}: {
  requestVersion: string;
  description: string;
  /** The agency's, for the time it arrived. */
  timeZone: string;
  onSend: (body: {
    description: string;
    receivedVia: string;
    receivedAt: string | undefined;
    expectedVersion: string;
  }) => Promise<unknown>;
  onClose: () => void;
}) {
  const [version] = useState(requestVersion);
  const formId = 'fee-changed';
  const [now] = useState(() => toLocalInput(Date.now(), timeZone));
  return (
    <StepDialog
      formId={formId}
      title="The requester changed the request"
      submitLabel="Log the new request"
      schema={z.object({
        description: z.string().trim().min(1, 'Write what is asked for now.').max(4000, 'At most 4,000 characters.'),
        receivedVia: z.string().min(1, 'Say how it arrived.'),
        receivedAt: z
          .string()
          .refine((v) => receivedIso(v, timeZone) !== undefined, 'Enter the date and time it arrived.'),
      })}
      defaults={{ description, receivedVia: '', receivedAt: now }}
      labels={{ description: 'What is asked for now', receivedVia: 'How it arrived', receivedAt: 'Received at' }}
      onSend={(v) => onSend({ ...v, receivedAt: receivedIso(v.receivedAt, timeZone), expectedVersion: version })}
      onClose={onClose}
    >
      {({ control }) => (
        <>
          <p>
            A change in writing after a deposit was asked for counts as a new request, received the day it arrived. It
            is logged for the same requester.
          </p>
          <FormTextField
            formId={formId}
            name="description"
            control={control}
            label="What is asked for now"
            isRequired
            multiline
            rows={4}
            maxLength={4000}
          />
          <ControlledSelect
            formId={formId}
            name="receivedVia"
            control={control}
            label="How it arrived"
            options={receivedVia}
          />
          <FormDateTimeField
            formId={formId}
            name="receivedAt"
            control={control}
            label="Received at"
            timeZone={timeZone}
            isRequired
            help="Its date is the day the new request's deadlines count from."
          />
        </>
      )}
    </StepDialog>
  );
}

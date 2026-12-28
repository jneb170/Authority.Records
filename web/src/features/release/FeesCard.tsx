// What a request costs, on its page (Documents/specs/3.4-letters-and-fees.md, part "Fees"): the estimates and the final
// charge with where each stands, the money that came in, and the balance. The server says which steps a statement takes
// now (`allowed`) and what the law attaches to the dates (`notices`); the card adds only who may take them. A request
// with nothing charged is one line. The system takes no money: a payment is written down.
import { Fragment, useState, type ReactNode } from 'react';
import { useMutation } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Calculator, MailPlus, Receipt } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { InfoTip } from '../../components/InfoTip';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { Dd } from '../../components/Value';
import { formatWallDate } from '../../time/wallClock';
import {
  askDeposit,
  askEarlierUnpaidDeposit,
  discardFeeStatement,
  logChangedRequest,
  recordFeeAnswer,
  recordPayment,
  reversePayment,
  saveFeeStatement,
  startFeeLetter,
  startFeeStatement,
  tellFee,
  waiveFee,
  type ReleaseFees,
  type ReleaseFeeStatement,
  type ReleasePayment,
  type ReleaseRequest,
} from './api';
import {
  AnswerDialog,
  ChangedRequestDialog,
  DepositDialog,
  EarlierUnpaidDialog,
  PaymentDialog,
  ToldDialog,
  WaiveDialog,
} from './FeeDialogs';
import { money } from './feeForm';
import { FeeStatementForm } from './FeeStatementForm';
import { feeStatementLabel, feeStatusLabel, labelOf, sentMethods, waiverGrounds } from './labels';
import { ReasonDialog } from './RequestDialogs';
import styles from './release.module.css';
import fees from './fees.module.css';

/** The step whose dialog is open, or the statement being written. */
type Open =
  | { step: 'new'; kind: 'Estimate' | 'FinalCharge' }
  | { step: 'earlier' }
  | { step: 'pay'; deposit?: ReleaseFeeStatement }
  | { step: 'reverse'; payment: ReleasePayment }
  | {
      step: 'edit' | 'told' | 'answer' | 'deposit' | 'waive' | 'changed' | 'discard';
      statement: ReleaseFeeStatement;
    };

export function FeesCard({
  request,
  cost: f,
  today,
  timeZone,
  canWrite,
  canIssue,
  sending,
  onChanged,
}: {
  request: ReleaseRequest;
  /** The request's own `fees`. */
  cost: ReleaseFees;
  /** The agency's today ("2026-12-05"), the dialogs' default date. */
  today: string;
  /** The agency's, for the time a changed request arrived. */
  timeZone: string;
  /** release.write. What a closed request still takes (money that came in) the server's `allowed` says. */
  canWrite: boolean;
  /** release.issue: waiving a charge and reversing an entry. */
  canIssue: boolean;
  /** Runs a step and, when it is refused as stale, has the request read again before the refusal shows. */
  sending: <T>(send: (body: T) => Promise<void>) => (body: T) => Promise<void>;
  /** The request read back, with what to say about it. */
  onChanged: (next: unknown, notice: string) => Promise<void>;
}) {
  const navigate = useNavigate();
  const [open, setOpen] = useState<Open>();
  const [shown, setShown] = useState<ReadonlySet<string>>(new Set());
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const closed = request.status === 'Closed';
  const close = () => setOpen(undefined);
  const letter = useMutation({
    mutationFn: (s: ReleaseFeeStatement) => startFeeLetter(request.id, s.id, s.version),
    onMutate: () => setProblem(undefined),
    onSuccess: async (created) => {
      await onChanged(undefined, '');
      await navigate({
        to: '/release/$requestId/letters/$letterId',
        params: { requestId: request.id, letterId: created.id },
      });
    },
    onError: async (error) => {
      await sending(() => Promise.reject(error))(undefined).catch(() => undefined); // read again when it was stale
      setProblem({ error, action: 'Could not start the letter' });
    },
  });
  const { statements, payments } = f;
  const estimates = statements.filter((s) => s.kind === 'Estimate');
  const lastEstimate = estimates.at(-1);
  // A final charge takes the place of the one before, so it starts from its lines.
  const lastCharge = statements.filter((s) => s.kind === 'FinalCharge').at(-1) ?? lastEstimate;
  // Until a charge is told, what came in is a deposit the office holds: nothing is due, and nothing goes back.
  const settled = f.chargeTold || closed;
  const empty = statements.length === 0 && payments.length === 0;
  // While one is being written the others show where they stand, and their steps wait.
  const writing = open?.step === 'new' || open?.step === 'edit';
  const canStart = canWrite && !closed && f.ratesConfirmed && !writing;
  // Over the most the law lets it be: the server refuses to tell it, so the draft says so before.
  const over = (s: ReleaseFeeStatement) =>
    s.kind === 'FinalCharge' &&
    s.status === 'Draft' &&
    typeof f.finalChargeMaxCents === 'number' &&
    s.dueCents > f.finalChargeMaxCents;
  const toggle = (id: string) =>
    setShown((was) => {
      const next = new Set(was);
      if (!next.delete(id)) next.add(id);
      return next;
    });

  return (
    <section className={styles.card} aria-labelledby="release-fees">
      <div className={fees.head}>
        <div className={fees.titleRow}>
          <h2 id="release-fees">What it costs</h2>
          {f.reminders.length > 0 && (
            <InfoTip label="What it costs">
              {f.reminders.map((r) => (
                <p key={r}>{r}</p>
              ))}
            </InfoTip>
          )}
        </div>
        {canWrite && !writing && (
          <div className={styles.actions}>
            {canStart && (
              <>
                <Button onPress={() => setOpen({ step: 'new', kind: 'Estimate' })}>
                  <Calculator aria-hidden="true" />
                  {lastEstimate ? 'Estimate again' : 'Estimate the cost'}
                </Button>
                <Button onPress={() => setOpen({ step: 'new', kind: 'FinalCharge' })}>Final charge</Button>
              </>
            )}
            <Button variant={empty ? 'quiet' : 'secondary'} onPress={() => setOpen({ step: 'pay' })}>
              <Receipt aria-hidden="true" />
              Write down a payment
            </Button>
            {f.hasRules && !closed && (
              <Button variant="quiet" onPress={() => setOpen({ step: 'earlier' })}>
                Earlier unpaid amounts
              </Button>
            )}
          </div>
        )}
      </div>

      {problem && (
        <div className={fees.messages}>
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        </div>
      )}
      {!f.ratesConfirmed && canWrite && !closed && (
        <p className={fees.state}>
          No estimate yet: an administrator confirms the agency&apos;s rates first, in{' '}
          <a href="/admin/configurations#area-recordsrelease">the settings, under Records release</a>.
        </p>
      )}
      {empty && f.ratesConfirmed && open?.step !== 'new' && <p className={fees.state}>Nothing charged yet.</p>}
      {(f.chargedCents > 0 || payments.length > 0) && (
        <dl className={fees.money}>
          {settled && <Money term="Charged" cents={f.chargedCents} />}
          <Money term={settled ? 'Received' : 'Received before the final charge'} cents={f.receivedCents} />
          {settled && (
            <Money term={f.balanceCents < 0 ? 'To give back' : 'Still due'} cents={Math.abs(f.balanceCents)} />
          )}
          {f.receivedForEarlierCents > 0 && <Money term="For earlier requests" cents={f.receivedForEarlierCents} />}
        </dl>
      )}
      {f.notices.length > 0 && (
        <div className={fees.messages}>
          {f.notices.map((n) => (
            <StatusMessage
              key={`${n.kind}-${n.date}-${n.text}`}
              kind={n.kind === 'Withdrawn' || n.kind === 'Late' ? 'warning' : 'info'}
            >
              {n.text}
            </StatusMessage>
          ))}
        </div>
      )}

      {open?.step === 'new' && (
        <>
          <h3 className={styles.subTitle}>{open.kind === 'Estimate' ? 'Estimate' : 'Final charge'}</h3>
          <FeeStatementForm
            request={f}
            from={open.kind === 'Estimate' ? lastEstimate : lastCharge}
            kind={open.kind}
            submitLabel="Work it out"
            onSend={sending(async (body) => {
              const made = await startFeeStatement(request.id, { ...body, kind: open.kind });
              setShown((was) => new Set(was).add(made.id));
              await onChanged(
                undefined,
                `${open.kind === 'Estimate' ? 'The estimate' : 'The final charge'} comes to ${money(made.totalCents)}.`,
              );
            })}
            onDone={close}
            onCancel={close}
          />
        </>
      )}

      {statements.length > 0 && (
        <ul className={fees.statements} aria-label="Estimates and charges">
          {statements.map((s) => (
            <li key={s.id} className={fees.statement}>
              <div className={fees.statementHead}>
                <h3>{feeStatementLabel(s.kind)}</h3>
                <span className={fees.total}>
                  {s.waivedCents > 0 && (
                    <>
                      <span className={fees.before}>
                        <span className="sr-only">was </span>
                        {money(s.totalCents)}
                      </span>{' '}
                    </>
                  )}
                  {money(s.kind === 'EarlierUnpaid' ? (s.depositCents ?? 0) : s.dueCents)}
                </span>
                <span className={`${styles.badge} ${s.status === 'Draft' ? styles.attention : styles.included}`}>
                  {feeStatusLabel(s.status)}
                </span>
                <span className={styles.muted}>{s.number}</span>
              </div>
              <Standing statement={s} statements={statements} />
              {over(s) && (
                <div className={fees.messages}>
                  <StatusMessage kind="warning">
                    {f.finalChargeLimit} Estimate again first if it costs more, or reduce the charge.
                  </StatusMessage>
                </div>
              )}
              {open?.step === 'edit' && open.statement.id === s.id ? (
                <FeeStatementForm
                  request={f}
                  from={open.statement}
                  kind={s.kind === 'FinalCharge' ? 'FinalCharge' : 'Estimate'}
                  submitLabel="Work it out again"
                  onSend={sending(async (body) => {
                    const next = await saveFeeStatement(request.id, s.id, {
                      ...body,
                      expectedVersion: open.statement.version,
                    });
                    setShown((was) => new Set(was).add(s.id));
                    await onChanged(next, 'Worked out again.');
                  })}
                  onDone={close}
                  onCancel={close}
                />
              ) : writing ? null : (
                <>
                  {s.lines.length > 0 && (shown.has(s.id) || s.status === 'Draft') && <Lines statement={s} />}
                  <div className={fees.steps}>
                    <Steps
                      statement={s}
                      canWrite={canWrite}
                      canIssue={canIssue}
                      overLimit={over(s)}
                      startingLetter={letter.isPending && letter.variables.id === s.id}
                      onLetter={() => letter.mutate(s)}
                      onOpen={setOpen}
                    />
                    {s.letterId && (
                      <Link
                        className={styles.secondaryLink}
                        to="/release/$requestId/letters/$letterId"
                        params={{ requestId: request.id, letterId: s.letterId }}
                      >
                        {s.status === 'Draft' ? 'Finish the statement letter' : 'Open the letter'}
                      </Link>
                    )}
                    {s.lines.length > 0 && s.status !== 'Draft' && (
                      <Button variant="quiet" aria-expanded={shown.has(s.id)} onPress={() => toggle(s.id)}>
                        {shown.has(s.id) ? 'Hide the lines' : 'Show the lines'}
                      </Button>
                    )}
                  </div>
                </>
              )}
            </li>
          ))}
        </ul>
      )}

      {payments.length > 0 && (
        <ul className={fees.payments} aria-label="Payments">
          {payments.map((p) => (
            <li key={p.id} className={fees.payment}>
              <span>
                <span className={fees.total}>{p.reversed ? <s>{money(p.amountCents)}</s> : money(p.amountCents)}</span>{' '}
                {p.kind}, {formatWallDate(p.paidOn)}{' '}
                <span className={styles.muted}>
                  {[
                    p.methodLabel,
                    p.receiptNumber && `receipt ${p.receiptNumber}`,
                    p.payerName && `paid by ${p.payerName}`,
                    p.note,
                    `written down by ${p.byName ?? 'a user with no name set'}`,
                    p.reversed && `reversed: ${p.reversalReason ?? ''}`,
                  ]
                    .filter(Boolean)
                    .join(', ')}
                </span>
              </span>
              {canIssue && !p.reversed && (
                <Button
                  variant="quiet"
                  aria-label={`Reverse the ${p.kind.toLowerCase()} of ${money(p.amountCents)}`}
                  onPress={() => setOpen({ step: 'reverse', payment: p })}
                >
                  Reverse
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}

      {open?.step === 'pay' && (
        <PaymentDialog
          requestVersion={request.version}
          deposit={open.deposit}
          balanceCents={settled ? f.balanceCents : 0}
          today={today}
          onSend={sending(async (body) =>
            onChanged(await recordPayment(request.id, body), `${money(body.amountCents)} is written down.`),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'earlier' && (
        <EarlierUnpaidDialog
          requestVersion={request.version}
          today={today}
          onSend={sending(async (body) =>
            onChanged(await askEarlierUnpaidDeposit(request.id, body), 'The deposit asked for is recorded.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'reverse' && (
        <ReasonDialog
          title={`Reverse the ${open.payment.kind.toLowerCase()} of ${money(open.payment.amountCents)}`}
          label="Why it is reversed"
          submitLabel="Reverse it"
          description="The entry stays on the request, marked as reversed, and counts no longer."
          version=""
          onSend={sending(async (body: { reason: string }) =>
            onChanged(await reversePayment(request.id, open.payment.id, body.reason), 'The entry is reversed.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'told' && (
        <ToldDialog
          statement={open.statement}
          today={today}
          onSend={sending(async (body) =>
            onChanged(await tellFee(request.id, open.statement.id, body), 'Recorded: the requester was told.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'answer' && (
        <AnswerDialog
          statement={open.statement}
          today={today}
          onSend={sending(async (body) =>
            onChanged(await recordFeeAnswer(request.id, open.statement.id, body), 'The answer is recorded.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'deposit' && (
        <DepositDialog
          statement={open.statement}
          today={today}
          onSend={sending(async (body) =>
            onChanged(await askDeposit(request.id, open.statement.id, body), 'The deposit asked for is recorded.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'waive' && (
        <WaiveDialog
          statement={open.statement}
          onSend={sending(async (body) =>
            onChanged(await waiveFee(request.id, open.statement.id, body), 'The waiver is recorded.'),
          )}
          onClose={close}
        />
      )}
      {open?.step === 'changed' && (
        <ChangedRequestDialog
          requestVersion={request.version}
          description={request.description}
          timeZone={timeZone}
          onSend={sending(async (body) => {
            const logged = await logChangedRequest(request.id, open.statement.id, body);
            await onChanged(undefined, '');
            await navigate({ to: '/release/$requestId', params: { requestId: logged.id } });
          })}
          onClose={close}
        />
      )}
      {open?.step === 'discard' && (
        <ConfirmDialog
          isOpen
          title={`Throw away the ${feeStatementLabel(open.statement.kind).toLowerCase()} of ${money(open.statement.dueCents)}?`}
          confirmLabel="Throw it away"
          onConfirm={() => {
            const { id, version } = open.statement;
            close();
            setProblem(undefined);
            void sending(async () =>
              onChanged(await discardFeeStatement(request.id, id, version), 'It is thrown away.'),
            )(undefined).catch((error: unknown) => setProblem({ error, action: 'Could not throw it away' }));
          }}
          onCancel={close}
        >
          The requester was not told of it.
        </ConfirmDialog>
      )}
    </section>
  );
}

function Money({ term, cents }: { term: string; cents: number }) {
  return (
    <div>
      <dt>{term}</dt>
      <Dd>{money(cents)}</Dd>
    </div>
  );
}

/** Where a statement stands, in one short line: each part only once it is so. */
function Standing({
  statement: s,
  statements,
}: {
  statement: ReleaseFeeStatement;
  statements: readonly ReleaseFeeStatement[];
}) {
  const day = (d: string | null | undefined) => (d ? formatWallDate(d) : '');
  const parts: ReactNode[] = [
    s.needsLetter && 'goes out as a statement letter',
    s.replaced && 'a later one took its place',
    s.replacesNumber && `${s.kind === 'FinalCharge' ? 'takes the place of' : 'updates'} ${s.replacesNumber}`,
    s.sentOn && `told ${day(s.sentOn)}${s.sentMethod ? ` by ${labelOf(sentMethods, s.sentMethod).toLowerCase()}` : ''}`,
    s.answerDueOn && !s.answer && !s.replaced && `written answer due by ${day(s.answerDueOn)}`,
    s.answerLabel && `${s.answerLabel.toLowerCase()} ${day(s.answeredOn)}`,
    s.kind !== 'EarlierUnpaid' &&
      s.depositCents != null &&
      `deposit of ${money(s.depositCents)} asked for ${day(s.depositAskedOn)}`,
    s.kind === 'EarlierUnpaid' && s.depositAskedOn && `asked for ${day(s.depositAskedOn)}`,
    s.depositReceivedOn
      ? `received ${day(s.depositReceivedOn)}`
      : s.depositDueBefore && !s.replaced && `due before ${day(s.depositDueBefore)}`,
    s.payByOn && !s.replaced && `to be paid by ${day(s.payByOn)}`,
    s.combinedRequestIds.length > 0 && `counts ${s.combinedRequestIds.length + 1} requests together`,
    s.reason,
    s.waiverGround && `${labelOf(waiverGrounds, s.waiverGround).toLowerCase()} (${s.waiverReason ?? ''})`,
  ].filter(Boolean);
  // A deposit that may not be asked for is worth a word only on the statement a clerk would ask it on.
  const refused = s === statements.filter((x) => x.kind === 'Estimate').at(-1) ? s.allowed.depositRefused : undefined;
  if (parts.length === 0 && !refused) return null;
  return (
    <p className={fees.state}>
      {parts.map((part, i) => (
        <Fragment key={i}>
          {i > 0 && ' · '}
          {i === 0 && typeof part === 'string' ? part.charAt(0).toUpperCase() + part.slice(1) : part}
        </Fragment>
      ))}
      {refused && (
        <>
          {parts.length > 0 && <br />}
          {refused}
        </>
      )}
    </p>
  );
}

/** The steps a statement takes now: the one that moves it on first. */
function Steps({
  statement: s,
  canWrite,
  canIssue,
  overLimit,
  startingLetter,
  onLetter,
  onOpen,
}: {
  statement: ReleaseFeeStatement;
  canWrite: boolean;
  canIssue: boolean;
  overLimit: boolean;
  startingLetter: boolean;
  onLetter: () => void;
  onOpen: (open: Open) => void;
}) {
  const can = s.allowed;
  return (
    <>
      {canWrite && can.startLetter && (
        <Button variant="primary" isPending={startingLetter} onPress={onLetter}>
          <MailPlus aria-hidden="true" />
          Write the statement letter
        </Button>
      )}
      {canWrite && can.tell && !overLimit && (
        <Button variant="primary" onPress={() => onOpen({ step: 'told', statement: s })}>
          Requester told
        </Button>
      )}
      {canWrite && can.answer && (
        <Button variant="primary" onPress={() => onOpen({ step: 'answer', statement: s })}>
          Record the answer
        </Button>
      )}
      {canWrite && can.recordDeposit && (
        <Button variant="primary" onPress={() => onOpen({ step: 'pay', deposit: s })}>
          Deposit received
        </Button>
      )}
      {canWrite && can.askDeposit && (
        <Button onPress={() => onOpen({ step: 'deposit', statement: s })}>Ask for a deposit</Button>
      )}
      {canWrite && can.logChangedRequest && (
        <Button onPress={() => onOpen({ step: 'changed', statement: s })}>Request was changed</Button>
      )}
      {canWrite && can.edit && <Button onPress={() => onOpen({ step: 'edit', statement: s })}>Change the lines</Button>}
      {canIssue && can.waive && (
        <Button variant="quiet" onPress={() => onOpen({ step: 'waive', statement: s })}>
          Waive or reduce
        </Button>
      )}
      {canWrite && can.discard && (
        <Button variant="quiet" onPress={() => onOpen({ step: 'discard', statement: s })}>
          Throw away
        </Button>
      )}
    </>
  );
}

/** The lines as worked out, with the rule that changed one under it. */
function Lines({ statement }: { statement: ReleaseFeeStatement }) {
  return (
    <table className={fees.table}>
      <caption className="sr-only">Lines of {statement.number}</caption>
      <thead>
        <tr>
          <th scope="col">What</th>
          <th scope="col" className={fees.number}>
            How many
          </th>
          <th scope="col" className={`${fees.number} ${fees.rate}`}>
            Rate
          </th>
          <th scope="col" className={fees.number}>
            Amount
          </th>
        </tr>
      </thead>
      <tbody>
        {statement.lines.map((l, i) => (
          <tr key={i}>
            <td>
              {l.label}
              {l.note && <span className={fees.rule}>{l.note}</span>}
              {l.rule && <span className={fees.rule}>{l.rule}</span>}
            </td>
            <td className={fees.number}>{l.quantityText}</td>
            <td className={`${fees.number} ${fees.rate}`}>{l.rateText}</td>
            <td className={`${fees.number} ${fees.amount}`}>{money(l.amountCents)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

// What a request costs, with the API replaced: one line while nothing is charged; an estimate worked out from what was
// typed; the step that moves each statement on, offered only where the server allows it and the user may take it; the
// money that came in; and the month's file. The amounts and every rule are the server's.
import type { ComponentProps, ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { formatWallDate } from '../../time/wallClock';
import type { ReleaseFees } from './api';
import { testFees, testPayment, testRequest, testStatement } from './testRelease';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params ?? {}).reduce((t, [k, v]) => t.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
  useNavigate: () => navigate,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['release.read', 'records.export'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
const sent = vi.hoisted(() => ({
  startFeeStatement: vi.fn(),
  saveFeeStatement: vi.fn(),
  startFeeLetter: vi.fn(),
  tellFee: vi.fn(),
  recordFeeAnswer: vi.fn(),
  askDeposit: vi.fn(),
  waiveFee: vi.fn(),
  recordPayment: vi.fn(),
  reversePayment: vi.fn(),
  discardFeeStatement: vi.fn(),
  logChangedRequest: vi.fn(),
  askEarlierUnpaidDeposit: vi.fn(),
}));
vi.mock('./api', async (original) => ({ ...(await original<typeof import('./api')>()), ...sent }));

const { FeesCard } = await import('./FeesCard');
const { MonthPaymentsDialog, recentMonths } = await import('./MonthPaymentsDialog');

const request = testRequest();
const onChanged = vi.fn(() => Promise.resolve());
const show = (cost: ReleaseFees, over: Partial<ComponentProps<typeof FeesCard>> = {}) =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FeesCard
        request={request}
        cost={cost}
        today="2026-12-05"
        timeZone="America/Chicago"
        canWrite
        canIssue
        sending={(send) => send}
        onChanged={onChanged}
        {...over}
      />
    </QueryClientProvider>,
  );
const button = (name: string | RegExp) => screen.getByRole('button', { name });

beforeEach(() => {
  navigate.mockClear();
  onChanged.mockClear();
  for (const fn of Object.values(sent)) fn.mockReset().mockResolvedValue({ id: 'read-back' });
});

describe('nothing charged', () => {
  it('is one line, and an estimate starts with the lines nearly every request has', async () => {
    const user = userEvent.setup();
    sent.startFeeStatement.mockResolvedValue({ id: 'c1', totalCents: 128_00 });
    const { container } = show(testFees());
    expect(screen.getByText('Nothing charged yet.')).toBeInTheDocument();
    expect(screen.queryByText('Still due')).toBeNull();

    await user.click(button('Estimate the cost'));
    await user.type(screen.getByLabelText(/^Pages/), '1,100');
    await user.type(screen.getByLabelText(/^Hours/), '1');
    expect((await axe(container)).violations).toEqual([]);
    await user.click(button('Work it out'));
    await waitFor(() => expect(onChanged).toHaveBeenCalledWith(undefined, 'The estimate comes to $128.00.'));
    expect(sent.startFeeStatement).toHaveBeenCalledWith(
      request.id,
      expect.objectContaining({
        kind: 'Estimate',
        lines: [
          { kind: 'StandardPage', quantity: 1100 },
          { kind: 'Labor', quantity: 4, purpose: 'LocateAndCopy' },
        ],
      }),
    );
  });

  it('says who confirms the rates before an estimate can be made', () => {
    show(testFees({ ratesConfirmed: false }));
    expect(screen.queryByRole('button', { name: 'Estimate the cost' })).toBeNull();
    expect(screen.getByRole('link', { name: /under Records release/ })).toHaveAttribute(
      'href',
      '/admin/configurations#area-recordsrelease',
    );
  });

  it('gives a reader nothing to press', () => {
    show(testFees(), { canWrite: false, canIssue: false });
    expect(screen.queryAllByRole('button', { name: /Estimate|payment|Final/ })).toEqual([]);
  });

  it('names no Texas matter to an agency whose state has no rules on file', async () => {
    const user = userEvent.setup();
    show(testFees({ hasRules: false, reminders: [], pagesWithoutLabor: null }));
    expect(screen.queryByRole('button', { name: 'Earlier unpaid amounts' })).toBeNull();
    await user.click(button('Estimate the cost'));
    expect(screen.queryByRole('checkbox', { name: /separate buildings/ })).toBeNull();
  });
});

describe('a statement', () => {
  it('over the amount goes out as its letter, with the rule beside the line it changed', async () => {
    const user = userEvent.setup();
    const s = testStatement();
    const lines = s.lines.map((l) => (l.kind === 'Labor' ? { ...l, rule: 'Not charged: 50 pages or fewer.' } : l));
    const { container } = show(testFees({ statements: [{ ...s, lines }] }));
    const table = screen.getByRole('table', { name: 'Lines of R-2026-000003-C1' });
    expect(within(table).getByText('Not charged: 50 pages or fewer.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Requester told' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
    sent.startFeeLetter.mockResolvedValue({ id: 'letter-1' });
    await user.click(button('Write the statement letter'));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({
        to: '/release/$requestId/letters/$letterId',
        params: { requestId: request.id, letterId: 'letter-1' },
      }),
    );
    expect(sent.startFeeLetter).toHaveBeenCalledWith(request.id, s.id, 'version-1');
  });

  it('sent says by when the answer is due, takes it, and folds its lines', async () => {
    const user = userEvent.setup();
    const s = testStatement({
      status: 'Sent',
      sentOn: '2026-12-01',
      sentMethod: 'Email',
      needsLetter: false,
      itemized: true,
      answerDueOn: '2026-12-15',
      allowed: { answer: true, askDeposit: true },
    });
    show(testFees({ statements: [s] }));
    expect(screen.getByRole('list', { name: 'Estimates and charges' })).toHaveTextContent(
      `Told ${formatWallDate('2026-12-01')} by e-mail · written answer due by ${formatWallDate('2026-12-15')}`,
    );
    expect(screen.queryByRole('table')).toBeNull();
    await user.click(button('Show the lines'));
    expect(screen.getByRole('table')).toBeInTheDocument();

    await user.click(button('Record the answer'));
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: /Answer\(required\)/ }));
    await user.click(await screen.findByRole('option', { name: 'Accepted the estimated charges' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Record the answer' }));
    await waitFor(() =>
      expect(sent.recordFeeAnswer).toHaveBeenCalledWith(request.id, s.id, {
        answer: 'Accepted',
        answeredOn: '2026-12-05',
        expectedVersion: 'version-1',
      }),
    );
  });

  it('over the most the law lets it be says so, and is not told', () => {
    const over = testStatement({ kind: 'FinalCharge', needsLetter: false, allowed: { edit: true, tell: true } });
    show(testFees({ statements: [over] }));
    expect(screen.getByText(/the charge may not exceed \$40\.00/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Requester told' })).toBeNull();
  });

  it("changed in writing is logged as a new request, with the time it arrived in the agency's zone", async () => {
    const user = userEvent.setup();
    const s = testStatement({ status: 'Sent', needsLetter: false, allowed: { logChangedRequest: true } });
    show(testFees({ statements: [s] }));
    await user.click(button(/changed/));
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: /How it arrived\(required\)/ }));
    await user.click(await screen.findByRole('option', { name: 'E-mail' }));
    fireEvent.change(within(dialog).getByLabelText('Received at, date'), { target: { value: '2026-12-04' } });
    const time = within(dialog).getByLabelText('Received at, time');
    await user.clear(time);
    await user.type(time, '1630');
    await user.tab();
    await user.click(button('Log the new request'));
    await waitFor(() =>
      expect(sent.logChangedRequest).toHaveBeenCalledWith(request.id, s.id, {
        description: request.description,
        receivedVia: 'Email',
        receivedAt: '2026-12-04T16:30:00-06:00',
        expectedVersion: request.version,
      }),
    );
  });

  it('is waived only by who may issue, with a ground and a reason', async () => {
    const user = userEvent.setup();
    const charge = testStatement({
      kind: 'FinalCharge',
      status: 'Sent',
      totalCents: 30_00,
      dueCents: 30_00,
      needsLetter: false,
      allowed: { waive: true },
    });
    const { unmount } = show(testFees({ statements: [charge] }), { canIssue: false });
    expect(screen.queryByRole('button', { name: 'Waive or reduce' })).toBeNull();
    unmount();
    show(testFees({ statements: [charge] }));
    await user.click(button('Waive or reduce'));
    await user.click(button('Record the waiver'));
    expect(sent.waiveFee).not.toHaveBeenCalled();
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: /Ground\(required\)/ }));
    await user.click(await screen.findByRole('option', { name: /In the public interest/ }));
    await user.type(screen.getByRole('textbox', { name: /^Reason/ }), 'For the safety meeting');
    await user.click(button('Record the waiver'));
    await waitFor(() =>
      expect(sent.waiveFee).toHaveBeenCalledWith(request.id, charge.id, {
        ground: 'PublicInterest',
        toCents: 0,
        reason: 'For the safety meeting',
        expectedVersion: 'version-1',
      }),
    );
  });
});

describe('the money', () => {
  const deposit = testStatement({
    status: 'Sent',
    needsLetter: false,
    depositCents: 60_00,
    depositAskedOn: '2026-12-02',
    depositDueBefore: '2026-12-16',
    allowed: { recordDeposit: true },
  });

  it("offers the deposit asked for with its amount filled in, and keeps the server's refusal in the dialog", async () => {
    const user = userEvent.setup();
    show(testFees({ statements: [deposit] }));
    await user.click(button('Deposit received'));
    expect(screen.getByRole('textbox', { name: /^Amount/ })).toHaveValue('60.00');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: /How\(required\)/ }));
    await user.click(await screen.findByRole('option', { name: 'Card at the counter' }));
    await user.type(screen.getByRole('textbox', { name: /^Receipt number/ }), '4111 1111 1111 1111');
    const refusal = 'That looks like a card number. The system never keeps one.';
    sent.recordPayment.mockRejectedValueOnce(
      new ApiProblem(422, { code: 'release.payment.card-number', detail: refusal }),
    );
    await user.click(button('Record the deposit'));
    expect(await screen.findByText(refusal)).toBeInTheDocument();
    expect(sent.recordPayment).toHaveBeenCalledWith(
      request.id,
      expect.objectContaining({
        kind: 'Deposit',
        statementId: deposit.id,
        amountCents: 60_00,
        method: 'CardAtCounter',
        expectedVersion: request.version,
      }),
    );
    expect(onChanged).not.toHaveBeenCalled();
  });

  it('shows what is still due or to give back, keeps a reversed entry, and reverses only for who may issue', async () => {
    const user = userEvent.setup();
    const cost = testFees({
      chargedCents: 50_00,
      receivedCents: 60_00,
      balanceCents: -10_00,
      chargeTold: true,
      payments: [testPayment(), testPayment({ id: 'p2', reversed: true, reversalReason: 'Entered twice' })],
    });
    show(cost);
    expect(screen.getByText('To give back').nextElementSibling).toHaveTextContent('$10.00');
    const entries = within(screen.getByRole('list', { name: 'Payments' })).getAllByRole('listitem');
    expect(entries[1]).toHaveTextContent('reversed: Entered twice');
    // The one still counted has the button; the reversed one has none.
    await user.click(screen.getByRole('button', { name: 'Reverse the payment of $60.00' }));
    await user.type(screen.getByRole('textbox', { name: /^Why it is reversed/ }), 'Entered twice');
    await user.click(button('Reverse it'));
    await waitFor(() =>
      expect(sent.reversePayment).toHaveBeenCalledWith(request.id, testPayment().id, 'Entered twice'),
    );
  });

  it('holds a deposit until a charge is told: nothing is due and nothing goes back', () => {
    show(
      testFees({
        receivedCents: 60_00,
        balanceCents: -60_00,
        receivedForEarlierCents: 25_00,
        payments: [testPayment()],
      }),
    );
    expect(screen.getByText('Received before the final charge').nextElementSibling).toHaveTextContent('$60.00');
    expect(screen.getByText('For earlier requests').nextElementSibling).toHaveTextContent('$25.00');
    expect(screen.queryByText('To give back')).toBeNull();
    expect(screen.queryByText('Charged')).toBeNull();
  });

  it('says a later charge took the place of the one before, and starts the next from its lines', async () => {
    const user = userEvent.setup();
    const told = {
      kind: 'FinalCharge',
      status: 'Sent',
      needsLetter: false,
      sentOn: '2026-12-03',
      sentMethod: 'Email',
    } as const;
    show(
      testFees({
        chargeTold: true,
        chargedCents: 20_00,
        balanceCents: 20_00,
        statements: [
          testStatement({
            ...told,
            id: 'f1',
            number: 'R-2026-000003-F1',
            dueCents: 30_00,
            replaced: true,
            allowed: {},
          }),
          testStatement({
            ...told,
            id: 'f2',
            number: 'R-2026-000003-F2',
            dueCents: 20_00,
            replacesNumber: 'R-2026-000003-F1',
            lines: testStatement().lines.slice(0, 1),
            allowed: {},
          }),
        ],
      }),
    );
    const [first, second] = within(screen.getByRole('list', { name: 'Estimates and charges' })).getAllByRole(
      'listitem',
    );
    expect(first).toHaveTextContent('A later one took its place');
    expect(second).toHaveTextContent('Takes the place of R-2026-000003-F1');
    await user.click(button('Final charge'));
    expect(screen.getByLabelText(/^Pages/)).toHaveValue('1100');
    expect(screen.queryByLabelText(/^Hours/)).toBeNull();
  });

  it('writes down a refund where too much was paid', async () => {
    const user = userEvent.setup();
    show(testFees({ balanceCents: -10_00, chargeTold: true, payments: [testPayment()] }));
    await user.click(button('Write down a payment'));
    expect(within(screen.getByRole('dialog')).getByRole('button', { name: /Entry\(required\)/ })).toHaveTextContent(
      'Refund',
    );
    expect(screen.getByRole('textbox', { name: /^Amount/ })).toHaveValue('10.00');
  });
});

describe("a month's payments", () => {
  it('offers the month that ended first', () => {
    expect(recentMonths('2026-01-31').slice(0, 3)).toEqual([
      { id: '2026-01', label: 'January 2026' },
      { id: '2025-12', label: 'December 2025' },
      { id: '2025-11', label: 'November 2025' },
    ]);
    render(<MonthPaymentsDialog onClose={() => undefined} />);
    const last = recentMonths(new Date().toLocaleDateString('en-CA', { timeZone: 'America/Chicago' }))[1];
    expect(screen.getByRole('button', { name: /Month$/ })).toHaveTextContent(last?.label ?? 'a month');
    expect(screen.getByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
  });
});

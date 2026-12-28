// "Check what was sent" (roadmap 1G.0 PR 15b) with the router and the API replaced: the most pressing difference first, each with what to do; a
// comparison made only when asked for, because each is recorded; and "Send again" where sending mends it, for who may.
import { useEffect, useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { Deliveries } from './deliveries';
import type { SentAgainstDue, SentDifference } from './ledger';
import type { SentAgainstDueSearch } from './listSearch';
import { aCadConnection } from './testConnection';

let setSearch: (search: SentAgainstDueSearch) => void = () => undefined;
const navigate = vi.fn(({ search }: { search: SentAgainstDueSearch }) => {
  setSearch(search);
  return Promise.resolve();
});
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to, params = {} }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params).reduce((p, [k, v]) => p.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
  useNavigate: () => navigate,
}));
const custodian = ['interface.audit', 'interface.read', 'interface.replay'];
let permissions = custodian;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));

const connection = aCadConnection({ status: 'Live', name: 'County jail' });
const record = (n: number, change: Partial<SentDifference> = {}): SentDifference => ({
  difference: 'OutOfDate',
  recordType: 'Arrest',
  recordId: `0f0f0f0f-0000-4000-8000-0000000000c${n}`,
  recordNumber: `A-26-000${n}`,
  recordVoided: false,
  toldItIsOff: false,
  fields: ['Charges', 'Weight'],
  reasons: [],
  sentUtc: '2026-12-21T18:00:00',
  mayHaveIt: false,
  standing: 'NothingDue',
  failedBecause: null,
  ...change,
});
const heldBack = record(1, {
  difference: 'HeldBackNow',
  fields: [],
  reasons: [{ reason: 'RestrictedByAgency', label: 'Marked sensitive or internal' }],
});
const outOfDate = record(2);
const waiting = record(3, { standing: 'Waiting', fields: null });
const never = record(4, {
  difference: 'NeverSent',
  fields: [],
  sentUtc: null,
  mayHaveIt: true,
  standing: 'Failed',
  failedBecause: 'Not one of our codes.',
});
const name = record(5, { difference: 'NameRecordDiffers', fields: ['Last name'] });
const found = (...records: SentDifference[]): SentAgainstDue => ({
  from: '2026-11-25',
  to: '2026-12-24',
  ruleNumber: 2,
  ruleLiveSinceUtc: '2026-12-01T15:00:00',
  compared: 12,
  asSent: 12 - records.length,
  heldBack: 0,
  notForIt: 0,
  changedMeanwhile: 0,
  differences: (['HeldBackNow', 'OutOfDate', 'NeverSent', 'NoLongerSent', 'NameRecordDiffers'] as const)
    .map((difference) => ({ difference, records: records.filter((r) => r.difference === difference).length }))
    .filter((d) => d.records > 0),
  records,
  notListed: 0,
  closedLeftOut: false,
});

let answer: SentAgainstDue | ApiProblem;
let refusal: string | null;
const compare = vi.fn();
const post = vi.fn();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init: { params: { query?: unknown } }) => {
      if (path.endsWith('/sent-against-due')) {
        compare(init.params.query);
        return answer instanceof ApiProblem ? Promise.reject(answer) : Promise.resolve({ data: answer });
      }
      if (path.endsWith('/interfaces/deliveries')) {
        const data: Deliveries = {
          connections: [
            {
              connectionId: connection.id,
              connectionName: connection.name,
              status: 'Live',
              problem: null,
              waiting: 0,
              late: 0,
              failures: [],
              lastSentUtc: null,
              sendAgainRefusal: refusal,
              needs: [],
            },
          ],
          courtOrdersLeftOut: false,
          mayListRecords: true,
          allHeldUpSinceUtc: null,
        };
        return Promise.resolve({ data });
      }
      return Promise.resolve({ data: connection });
    },
    POST: async (path: string, init: { body: unknown }) => ({ data: (await post(path, init.body)) as unknown }),
  },
}));

const { SentAgainstDueScreen } = await import('./SentAgainstDueScreen');
const { sentAgainstDueSearch } = await import('./listSearch');

function Host({ start }: { start: SentAgainstDueSearch }) {
  const [search, set] = useState(start);
  useEffect(() => {
    setSearch = set;
  }, []);
  return <SentAgainstDueScreen connectionId={connection.id} search={search} />;
}
const open = (start: SentAgainstDueSearch = { from: '2026-11-25', to: '2026-12-24' }) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Host start={start} />
    </QueryClientProvider>,
  );
const rowOf = async (number: string | RegExp) =>
  (await screen.findByText(number)).closest('[role="row"]') as HTMLElement;

beforeEach(() => {
  permissions = custodian;
  answer = found(heldBack, outOfDate, waiting, never, name);
  refusal = null;
  vi.clearAllMocks();
  post.mockResolvedValue({ records: 1, left: 0 });
});

it('puts the most pressing first, each with what to do about it, and is accessible', async () => {
  const { container } = open();
  expect(await screen.findByText('5 of 12 arrests are not as they should be at County jail')).toBeInTheDocument();
  expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual([
    'County jail has it, and it may not leave now: 1',
    'County jail has it as it was before: 2',
    'County jail never got it: 1',
    'The person’s name record says something else: 1',
  ]);
  expect(await rowOf('A-26-0001')).toHaveTextContent('Marked sensitive or internal');
  expect(await rowOf('A-26-0002')).toHaveTextContent('Charges, Weight');
  expect(await rowOf('A-26-0002')).toHaveTextContent('Dec 21, 2026, 12:00 CST');
  expect(await rowOf('A-26-0003')).toHaveTextContent('Not known: what was sent is no longer kept');
  expect(await rowOf('A-26-0004')).toHaveTextContent('Never, as far as is known; they may have one');
  expect(await rowOf('A-26-0004')).toHaveTextContent('Failed. Not one of our codes.');
  expect(screen.getByText(/correct the arrest, and it goes by itself/)).toBeInTheDocument();
  expect(
    screen.getByText(/One from before the rule went live, Dec 1, 2026, 09:00 CST, goes by itself only once it changes/),
  ).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('leaves out a column that would say the same nothing of every line', async () => {
  answer = found({ ...never, mayHaveIt: false, standing: 'NothingDue', failedBecause: null }, name);
  open();
  await rowOf('A-26-0004');
  expect(screen.queryByRole('columnheader', { name: 'Under way' })).toBeNull();
  expect(screen.getAllByRole('columnheader', { name: 'Arrived' })).toHaveLength(1);
});

it('says of a voided arrest that it was voided, and offers to say so again where that failed', async () => {
  answer = found(
    record(6, { recordVoided: true, fields: null, standing: 'Failed', failedBecause: 'They refused it.' }),
    record(7, { recordVoided: true, fields: null, standing: 'Waiting' }),
  );
  open();
  const refused = await rowOf(/^A-26-0006/);
  expect(refused).toHaveTextContent('It was voided');
  expect(refused).not.toHaveTextContent('no longer kept');
  expect(await within(refused).findByRole('button', { name: 'Send again: A-26-0006' })).toBeInTheDocument();
  expect(within(await rowOf(/^A-26-0007/)).queryByRole('button', { name: /Send again/ })).toBeNull();
});

it('sends again only what sending mends, asked first, and marks it without comparing again', async () => {
  open();
  const row = await rowOf('A-26-0002');
  await waitFor(() => expect(screen.getAllByRole('button', { name: /^Send again: / })).toHaveLength(2));
  await userEvent.click(within(row).getByRole('button', { name: 'Send again: A-26-0002' }));
  const question = await screen.findByRole('alertdialog', { name: 'Send A-26-0002 to County jail again?' });
  expect(post).not.toHaveBeenCalled();
  await userEvent.click(within(question).getByRole('button', { name: 'Send again' }));
  expect(await screen.findByText('A-26-0002 is sent again')).toBeInTheDocument();
  expect(post).toHaveBeenCalledExactlyOnceWith('/api/v1/interfaces/connections/{id}/send-again/record', {
    recordType: 'Arrest',
    recordId: outOfDate.recordId,
  });
  expect(await rowOf('A-26-0002')).toHaveTextContent('Asked for');
  expect(compare).toHaveBeenCalledTimes(1);

  await userEvent.click(screen.getByRole('button', { name: 'Send again: A-26-0004' }));
  expect(await screen.findByRole('alertdialog')).toHaveTextContent('County jail may have it already');
});

it('offers no sending to who may not, or where nothing can go', async () => {
  permissions = ['interface.audit', 'interface.read'];
  const { unmount } = open();
  await rowOf('A-26-0002');
  expect(screen.queryByRole('button', { name: /Send again/ })).toBeNull();
  expect(screen.queryByText(/Nothing can be sent again now/)).toBeNull();
  expect(screen.getAllByText(/Sending it again takes the permission interface\.replay\./)).toHaveLength(2);
  unmount();

  permissions = custodian;
  refusal = 'The connection is paused.';
  open();
  expect(await screen.findByText('Nothing can be sent again now. The connection is paused.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Send again/ })).toBeNull();
});

it('compares the days asked for, and the same days again only when asked', async () => {
  answer = found();
  open();
  expect(await screen.findByText('County jail has what it should')).toBeInTheDocument();
  expect(screen.queryByRole('heading', { level: 2 })).toBeNull();
  expect(compare).toHaveBeenLastCalledWith({ from: '2026-11-25', to: '2026-12-24' });
  await userEvent.click(screen.getByRole('button', { name: 'Check these days' }));
  await waitFor(() => expect(compare).toHaveBeenCalledTimes(2));
  expect(navigate).not.toHaveBeenCalled();
  const from = screen.getByLabelText('From');
  await userEvent.clear(from);
  await userEvent.type(from, '2026-12-20');
  await userEvent.click(screen.getByRole('button', { name: 'Check these days' }));
  await waitFor(() => expect(compare).toHaveBeenLastCalledWith({ from: '2026-12-20', to: '2026-12-24' }));
  expect(sentAgainstDueSearch.parse({ from: '12/1', to: '2026-12-24' })).toEqual({ to: '2026-12-24' });
});

it('says what it leaves out, and what it could not compare', async () => {
  answer = { ...found(outOfDate), notListed: 2, changedMeanwhile: 1, closedLeftOut: true };
  const { unmount } = open();
  expect(await screen.findByText(/^2 more are counted and not listed/)).toBeInTheDocument();
  expect(screen.getByText(/^1 was being changed as this was made/)).toBeInTheDocument();
  expect(
    screen.getByText(/court mark closes them to you are left out of all of this, whether or not there are any/),
  ).toBeInTheDocument();
  unmount();

  answer = { ...found(), ruleNumber: null, compared: 0 };
  open();
  expect(await screen.findByText('No rule is live, so nothing is due to go to County jail')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'See what is sent' })).toBeInTheDocument();
});

it('tells who may not know of court orders why, in the server’s words, with nothing to try again', async () => {
  const detail = 'Only for who carries court orders out and reads the register of them.';
  answer = new ApiProblem(403, { status: 403, code: 'forbidden', title: 'No', detail });
  open();
  expect(await screen.findByText(detail)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
});

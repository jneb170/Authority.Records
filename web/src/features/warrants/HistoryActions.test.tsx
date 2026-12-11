// Recording what happened to a warrant: which actions each role is offered (mirroring D23, and the server decides), what
// a dialog sends, and what the screen checks first. The API and the session are replaced; the server's own rules are
// tested in WarrantApiTests and the application tests.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
}));
const user = { userId: 'me', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
const calls = {
  confirmation: vi.fn(),
  attempt: vi.fn(),
  locate: vi.fn(),
  service: vi.fn(),
  status: vi.fn(),
  check: vi.fn(),
  validation: vi.fn(),
  stateFile: vi.fn(),
  links: vi.fn(),
  seal: vi.fn(),
  unseal: vi.fn(),
  remove: vi.fn(),
  withdraw: vi.fn(),
};
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  historyCalls: calls,
}));

const { HistoryActions, availableActions, hasHistory, forTests } = await import('./HistoryActions');
const { aWarrant, options } = await import('./testWarrant');

function show(permissions: string[], warrant = aWarrant()) {
  user.permissions = permissions;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      {/* A repeated hour is taken as its first: the dialogs' default "now" never waits on a question, whatever the date. */}
      <HistoryActions
        warrant={warrant}
        options={options}
        timeZoneId="America/Chicago"
        timeModes={{ ambiguousLocalTime: 'AssumeDaylight', nonexistentLocalTime: 'ShiftForward' }}
      />
    </QueryClientProvider>,
  );
}

const officer = ['warrant.read', 'warrant.serve'];
const dispatcher = ['warrant.read', 'warrant.recall'];
const clerk = ['warrant.read', 'warrant.serve', 'warrant.recall', 'warrant.write', 'warrant.validate', 'incident.read'];
const may = (permissions: string[]) => (p: string) => permissions.includes(p);

beforeEach(() => Object.values(calls).forEach((c) => c.mockReset().mockResolvedValue({ id: 'new', reminder: null })));

describe('what each role may record', () => {
  it('offers an officer the service steps, a dispatcher a confirmation and a recall, a reader nothing', () => {
    expect(availableActions(aWarrant(), may(officer))).toEqual(['confirmation', 'attempt', 'locate', 'service']);
    expect(availableActions(aWarrant(), may(dispatcher))).toEqual(['confirmation', 'status']);
    expect(availableActions(aWarrant(), may(['warrant.read']))).toEqual([]);
  });

  it('offers a clerk the check while it is pending, validation for its own entries, and no delete once anything is recorded', () => {
    const actions = availableActions(aWarrant(), may([...clerk, 'warrant.delete', 'warrant.confidential']));
    expect(actions).toEqual(expect.arrayContaining(['check', 'validation', 'stateFile', 'links', 'withdraw', 'seal']));
    expect(actions).not.toContain('delete');
    expect(hasHistory(aWarrant())).toBe(true);
    const another = aWarrant({ stateFileOwner: 'OtherAgency', attention: [] });
    expect(availableActions(another, may(clerk))).not.toContain('validation');
    expect(availableActions(another, may(clerk))).not.toContain('check');
  });

  it('offers only a late recall on a served warrant, and nothing to serve', () => {
    const served = aWarrant({ status: 'Served', attention: [] });
    expect(availableActions(served, may([...officer, ...dispatcher]))).toEqual(['confirmation', 'status']);
  });

  it('offers the links only to a writer who can read something to link: case.read counts only with incident.read', () => {
    const writer = ['warrant.read', 'warrant.write'];
    expect(availableActions(aWarrant(), may([...writer, 'case.read']))).not.toContain('links');
    expect(availableActions(aWarrant(), may([...writer, 'case.read', 'incident.read']))).toContain('links');
  });

  it('offers no closing once a late recall stands, and no links or seal while another user edits the facts', () => {
    const lateRecall = aWarrant({ status: 'Served', attention: ['served-after-recall'] });
    expect(availableActions(lateRecall, may([...officer, ...dispatcher]))).toEqual(['confirmation']);
    const everything = may([...clerk, 'warrant.confidential']);
    const editing = aWarrant({ isLocked: true, lockedByUserId: 'someone-else' });
    expect(availableActions(editing, everything, 'me')).not.toEqual(expect.arrayContaining(['links']));
    expect(availableActions(editing, everything, 'me')).not.toContain('seal');
    const fresh = aWarrant({ isLocked: true, lockedByUserId: 'someone-else' });
    fresh.history = { ...fresh.history, confirmations: [], attempts: [] };
    expect(availableActions(fresh, may(['warrant.read', 'warrant.delete']), 'me')).not.toContain('delete');
    expect(availableActions(aWarrant({ isLocked: true, lockedByUserId: 'me' }), everything, 'me')).toEqual(
      expect.arrayContaining(['links', 'seal']),
    );
  });

  it('offers a state file "Entered" only where this agency keeps the entry (D32)', async () => {
    show(clerk, aWarrant({ stateFileOwner: 'OtherAgency', ownerAgencyName: 'Ridgeway County' }));
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record a state file entry' }));
    await screen.findByRole('dialog', { name: 'Record a state file entry' });
    await u.click(screen.getByRole('button', { name: /^Choose what was done/ }));
    const offered = (await screen.findAllByRole('option')).map((o) => o.textContent);
    expect(offered).not.toContain('Entered');
    expect(offered).not.toContain('Modified');
    expect(offered).toContain('Located');
  });

  it('offers the case field in the links dialog only with case.read and incident.read', async () => {
    const writer = ['warrant.read', 'warrant.write', 'citation.read'];
    const open = async (permissions: string[]) => {
      const view = show(permissions);
      const u = userEvent.setup();
      await u.click(screen.getByRole('button', { name: 'Link an incident, citation or case' }));
      await screen.findByRole('dialog', { name: 'Link an incident, citation or case' });
      return view;
    };
    const withoutIncident = await open([...writer, 'case.read']);
    expect(screen.getByRole('textbox', { name: /Citation #/ })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Link the case of incident/ })).toBeNull();
    withoutIncident.unmount();
    await open([...writer, 'case.read', 'incident.read']);
    expect(screen.getByRole('textbox', { name: /Link the case of incident/ })).toBeInTheDocument();
  });

  it('offers no second locate while one stands (D33)', () => {
    const located = aWarrant();
    located.history = {
      ...located.history,
      locates: [
        {
          id: 'l1',
          holdingAgency: 'County jail',
          heldSince: '2026-11-29',
          holdingReference: null,
          pickup: null,
          recordedByUserId: 'u2',
          recordedAtUtc: '2026-11-29T10:00:00',
          withdrawal: null,
        },
      ],
    };
    expect(availableActions(located, may(officer))).toEqual(['confirmation', 'attempt', 'service']);
  });

  it('offers a delete only before anything is recorded (D25)', () => {
    const fresh = aWarrant();
    fresh.history = { ...fresh.history, confirmations: [], attempts: [] };
    expect(availableActions(fresh, may(['warrant.read', 'warrant.delete']))).toEqual(['delete']);
  });
});

describe('the dialogs', () => {
  it('records a confirmation as an instant with its offset, in the agency’s zone', async () => {
    const view = show(officer);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record a confirmation' }));
    await screen.findByRole('dialog', { name: 'Record a confirmation' });
    expect((await axe(view.baseElement)).violations).toEqual([]);
    await u.click(screen.getAllByRole('button', { name: 'Record a confirmation' }).at(-1) as HTMLElement);
    await waitFor(() => expect(calls.confirmation).toHaveBeenCalledTimes(1));
    const [id, body] = calls.confirmation.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe('w1');
    expect(body).toMatchObject({ with: 'Court', outcome: 'Confirmed', withWhom: null });
    expect(body.confirmedAt).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:00[-+]\d{2}:\d{2}$/);
    expect(await screen.findByText('Confirmation recorded.')).toBeInTheDocument();
  });

  it('asks for how it was served and the arrest before sending anything', async () => {
    show(officer);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record service' }));
    await screen.findByRole('dialog', { name: 'Record service' });
    await u.click(screen.getByRole('checkbox', { name: /I served it/ }));
    await u.click(screen.getAllByRole('button', { name: 'Record service' }).at(-1) as HTMLElement);
    expect(await screen.findByText('Choose how it was served.')).toBeInTheDocument();
    expect(screen.getByText('Say who, or tick that it was you.')).toBeInTheDocument();
    expect(calls.service).not.toHaveBeenCalled();
  });

  it('offers a dispatcher only a recall or a quash, and says the state file reminder the server answers', async () => {
    calls.status.mockResolvedValue({
      entryId: 'e1',
      stateFileClearPending: true,
      reminder: 'Recorded as entered in the state file and NCIC: cancel it there now, and record the cancel here.',
    });
    show(dispatcher);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record a recall or other closing' }));
    await screen.findByRole('dialog', { name: 'Record a recall or other closing' });
    await u.click(screen.getByRole('button', { name: /^Choose what happened/ }));
    const offered = (await screen.findAllByRole('option')).map((o) => o.textContent);
    expect(offered).toEqual(['Choose what happened', 'Recalled by the court', 'Quashed']);
    await u.click(screen.getByRole('option', { name: 'Recalled by the court' }));
    await u.click(screen.getAllByRole('button', { name: 'Record a recall or other closing' }).at(-1) as HTMLElement);
    await waitFor(() => expect(calls.status).toHaveBeenCalledTimes(1));
    expect(calls.status.mock.calls[0]?.[1]).toMatchObject({
      kind: 'Recalled',
      learnedFrom: 'Court',
      cancelReason: null,
    });
    expect(await screen.findByText(/Closing recorded\. Recorded as entered in the state file/)).toBeInTheDocument();
  });

  it('withdraws an entry by its own route with the reason given', async () => {
    show(clerk);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Withdraw an entry' }));
    await screen.findByRole('dialog', { name: 'Withdraw an entry' });
    await u.click(screen.getByRole('button', { name: /^Choose the entry/ }));
    await u.click(await screen.findByRole('option', { name: /^Service attempt: No answer/ }));
    await u.type(screen.getByRole('textbox', { name: /^Why it is withdrawn/ }), 'Wrong warrant');
    await u.click(screen.getAllByRole('button', { name: 'Withdraw an entry' }).at(-1) as HTMLElement);
    await waitFor(() => expect(calls.withdraw).toHaveBeenCalledWith('w1', 'attempts', 'a1', 'Wrong warrant'));
  });
});

describe('instants typed in the agency’s zone', () => {
  const zone = 'America/Chicago';
  it('sends the offset of the zone at that date', () => {
    expect(forTests.instantOf('2026-07-01T09:30', zone, 'x')).toBe('2026-07-01T09:30:00-05:00');
    expect(forTests.instantOf('2026-12-01T09:30', zone, 'x')).toBe('2026-12-01T09:30:00-06:00');
  });

  it('follows the agency’s setting for the hour the clocks skip: refused by default, or moved past the gap', () => {
    expect(() => forTests.instantOf('2026-03-08T02:30', zone, 'x')).toThrow(/clocks went forward/);
    expect(forTests.instantOf('2026-03-08T02:30', zone, 'x', { nonexistentLocalTime: 'ShiftForward' })).toBe(
      '2026-03-08T03:30:00-05:00',
    );
  });

  it('follows the agency’s setting for the hour the clocks repeat: asked by default, or the one it assumes', () => {
    expect(() => forTests.instantOf('2026-11-01T01:30', zone, 'x')).toThrow(/which of the two/);
    expect(forTests.instantOf('2026-11-01T01:30', zone, 'x', {}, 'later')).toBe('2026-11-01T01:30:00-06:00');
    expect(forTests.instantOf('2026-11-01T01:30', zone, 'x', { ambiguousLocalTime: 'AssumeStandard' })).toBe(
      '2026-11-01T01:30:00-06:00',
    );
    expect(forTests.instantOf('2026-11-01T01:30', zone, 'x', { ambiguousLocalTime: 'AssumeDaylight' })).toBe(
      '2026-11-01T01:30:00-05:00',
    );
  });
});

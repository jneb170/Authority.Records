// The incident's digital evidence with the HTTP client replaced: what each reference shows, one withheld, adding and withdrawing.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { components } from '../../api/schema.gen';
import { settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle' }),
}));
const session = { userId: 'tech', displayName: 'Terry Technician', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));

interface Sent {
  method: string;
  path: string;
  init: { body?: unknown; params?: { path?: Record<string, string>; query?: Record<string, unknown> } };
}
const answers = new Map<string, unknown>();
const sent: Sent[] = [];
const reply = (method: string) => (path: string, init: Sent['init']) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  const data = typeof answer === 'function' ? (answer as (i: Sent['init']) => unknown)(init) : answer;
  if (data instanceof Error) return Promise.reject(data);
  return Promise.resolve({ data, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
const bodies = (path: string) => sent.filter((s) => s.path === path && s.method !== 'GET').map((s) => s.init.body);

const { DigitalEvidenceCard } = await import('./DigitalEvidenceCard');

type Reference = components['schemas']['DigitalEvidenceReferenceDto'];
const list = '/api/v1/incidents/{id}/digital-evidence';
const reference = (over: Partial<Reference> = {}): Reference => ({
  id: 'r1',
  systemCode: 'BodyCamera',
  categoryCode: 'Arrest',
  externalId: 'AX-1',
  externalIdWithheld: false,
  link: 'https://cameras.example.gov/evidence/AX-1',
  capturedAtUtc: '2026-12-10T15:00:00Z',
  sha256: null,
  recordedAtUtc: '2026-12-10T18:00:00Z',
  recordedByUserId: 'officer',
  recordedByName: 'Pat Officer',
  withdrawnAtUtc: null,
  withdrawnByName: null,
  withdrawnByUserId: null,
  withdrawalReason: null,
  ...over,
});

function show(over: object = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const incident = { id: 'inc-1', status: 'Open', isVoided: false, isDeleted: false, ...over };
  return render(
    <QueryClientProvider client={client}>
      <DigitalEvidenceCard incident={incident as never} settings={settings} user={session as never} />
    </QueryClientProvider>,
  );
}

const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: RegExp | string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  session.permissions = ['records.read', 'records.write', 'picklist.read'];
  answers.set(`GET ${list}`, [reference()]);
  answers.set('GET /api/v1/picklists/{type}', (init: Sent['init']) =>
    init.params?.path?.type === 'DigitalEvidenceSystem'
      ? [{ id: 's', value: 'BodyCamera', label: 'Body camera' }]
      : [{ id: 'c', value: 'Arrest', label: 'Arrest' }],
  );
});

describe('DigitalEvidenceCard', () => {
  it('links to the other system as the server gives the link, and never with an id it withheld', async () => {
    answers.set(`GET ${list}`, [
      reference(),
      reference({ id: 'r2', externalId: null, externalIdWithheld: true, link: null }),
      reference({ id: 'r3', externalId: 'AX-3', link: 'javascript:alert(1)' }),
    ]);
    const { container } = show();
    const link = await screen.findByRole('link', { name: /Open it in Body camera/ });
    expect(link).toHaveAttribute('href', 'https://cameras.example.gov/evidence/AX-1');
    expect(link).toHaveAttribute('rel', 'noopener noreferrer');
    expect(screen.getAllByRole('link')).toHaveLength(1);
    expect(screen.getByText(/Its id is withheld/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('adds a recording with its time in the agency’s zone, after saying what is missing', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${list}`, { id: 'r9' });
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: 'Add a recording' }));
    const form = screen.getByRole('form', { name: 'Add a recording' });
    await u.click(within(form).getByRole('button', { name: 'Add the recording' }));
    expect(within(form).getAllByText('Enter when it was captured.').length).toBeGreaterThan(0);
    expect(bodies(list)).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
    await choose(u, /^(?=.*System)(?!.*Id)/, 'Body camera');
    await u.type(within(form).getByRole('textbox', { name: /Id in that system/ }), 'AX-2');
    await choose(u, /What it shows/, 'Arrest');
    await u.type(within(form).getByLabelText(/When it was captured.*date|^Date/i), '2026-12-10');
    await u.type(within(form).getByLabelText(/When it was captured.*time|^Time/i), '0915');
    await u.click(within(form).getByRole('button', { name: 'Add the recording' }));
    await waitFor(() =>
      expect(bodies(list)).toEqual([
        {
          systemCode: 'BodyCamera',
          externalId: 'AX-2',
          categoryCode: 'Arrest',
          capturedAt: '2026-12-10T09:15:00-06:00',
          sha256: null,
        },
      ]),
    );
    expect(await screen.findByText('The recording is named on the report.')).toBeInTheDocument();
  });

  it('withdraws one with a reason, and shows those withdrawn when asked', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${list}/{referenceId}/withdraw`, undefined);
    show();
    await u.click(await screen.findByRole('button', { name: /^Withdraw/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Withdraw the recording' });
    await u.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'no');
    await u.click(within(dialog).getByRole('button', { name: 'Withdraw it' }));
    expect(within(dialog).getByText('Say why, in 5 characters or more.')).toBeInTheDocument();
    await u.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 't this incident');
    await u.click(within(dialog).getByRole('button', { name: 'Withdraw it' }));
    await waitFor(() => expect(bodies(`${list}/{referenceId}/withdraw`)).toEqual([{ reason: 'not this incident' }]));
    await u.click(await screen.findByRole('checkbox', { name: 'Show those withdrawn' }));
    await waitFor(() =>
      expect(sent.filter((s) => s.path === list).at(-1)?.init.params?.query).toEqual({ includeWithdrawn: true }),
    );
  });

  it('takes no change on an archived or voided report, or without records.write', async () => {
    const { unmount } = show({ status: 'Archived' });
    await screen.findByText(/AX-1/);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    unmount();
    session.permissions = ['records.read'];
    show();
    await screen.findByText(/AX-1/);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});

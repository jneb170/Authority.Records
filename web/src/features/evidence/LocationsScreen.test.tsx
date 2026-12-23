// The storage locations with the session and the HTTP client replaced: the tree, a location's details saved against the version
// the form started from, someone else's change kept beside what was typed, a move, and an empty agency's starter locations.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { locations, settings } from './testEvidence';

const navigate = vi.fn();
const blocker = { status: 'idle', proceed: vi.fn(), reset: vi.fn() };
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useBlocker: () => blocker,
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

const { ApiProblem } = await import('../../api/problems');
const { LocationsScreen } = await import('./LocationsScreen');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <LocationsScreen />
    </QueryClientProvider>,
  );
}

const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: RegExp | string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

const one = '/api/v1/evidence-locations/{id}';

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  blocker.status = 'idle';
  session.permissions = ['evidence.read', 'evidence.manage', 'records.print'];
  answers.set('GET /api/v1/evidence-locations', locations);
});

describe('LocationsScreen', () => {
  it('shows the tree, each level in the one above it, and only the details to who may not manage it', async () => {
    session.permissions = ['evidence.read'];
    const u = userEvent.setup();
    const { container } = show();
    const room = await screen.findByRole('button', { name: /Main property room/ });
    const inside = within(room.closest('li') as HTMLElement).getByRole('list');
    expect(within(inside).getByRole('button', { name: /Drop lockers.*Drop locker/ })).toBeInTheDocument();
    expect(screen.getByText('3 locations in use')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /General shelving/ }));
    expect(screen.getByRole('heading', { level: 2, name: 'General shelving (MAIN-GEN)' })).toBeInTheDocument();
    expect(screen.getByText('Main property room / General shelving (MAIN-GEN)')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Save|Move|Add|Print/ })).not.toBeInTheDocument();
    expect(sent[0]?.init.params?.query).toEqual({ includeInactive: true });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves a location’s details against the version its form started from', async () => {
    const u = userEvent.setup();
    answers.set(`PUT ${one}`, { version: 2 });
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    const name = screen.getByRole('textbox', { name: /^Name/ });
    await u.clear(name);
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    expect(screen.getAllByText('Give the location a name.').length).toBeGreaterThan(0);
    expect(bodies(one)).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
    await u.type(name, 'East shelving');
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    expect(await screen.findByText('East shelving (MAIN-GEN) is saved.')).toBeInTheDocument();
    expect(bodies(one)).toEqual([
      {
        code: 'MAIN-GEN',
        name: 'East shelving',
        kind: 4,
        isTemporary: false,
        address: null,
        sortOrder: 0,
        expectedVersion: 1,
      },
    ]);
  });

  it('keeps what was typed when someone else saved first, and takes their change of the rest', async () => {
    const u = userEvent.setup();
    let version = 1;
    answers.set('GET /api/v1/evidence-locations', () =>
      locations.map((l) => (l.id === 'loc-gen' && version > 1 ? { ...l, version, name: 'Shelving', sortOrder: 7 } : l)),
    );
    answers.set(`PUT ${one}`, () => {
      if (version > 1) return { version: 3 };
      version = 2;
      // As the server answers a stale version of a location: its code is no other than any refusal's.
      return new ApiProblem(422, { code: 'refused', detail: 'Someone else changed it. Read it again.' });
    });
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    const name = screen.getByRole('textbox', { name: /^Name/ });
    await u.clear(name);
    await u.type(name, 'East shelving');
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    expect(await screen.findByText(/Someone else changed it/)).toBeInTheDocument();
    expect(name).toHaveValue('East shelving');
    expect(screen.getByRole('textbox', { name: /^Order/ })).toHaveValue('7');
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    await waitFor(() => expect(bodies(one)).toHaveLength(2));
    expect(bodies(one)[1]).toMatchObject({ name: 'East shelving', sortOrder: 7, expectedVersion: 2 });
  });

  it('saves what was typed after the user moved the location themselves', async () => {
    const u = userEvent.setup();
    let moved = false;
    answers.set('GET /api/v1/evidence-locations', () =>
      locations.map((l) => (l.id === 'loc-gen' && moved ? { ...l, version: 2, parentId: null, depth: 0 } : l)),
    );
    answers.set(`POST ${one}/move`, () => {
      moved = true;
      return { version: 2 };
    });
    answers.set(`PUT ${one}`, { version: 3 });
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    const name = screen.getByRole('textbox', { name: /^Name/ });
    await u.clear(name);
    await u.type(name, 'East shelving');
    await choose(u, /Move to/, 'The top, inside no other location');
    await u.click(screen.getByRole('button', { name: 'Move it' }));
    expect(await screen.findByText(/^Moved: it is now/)).toBeInTheDocument();
    expect(name).toHaveValue('East shelving');
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    await waitFor(() => expect(bodies(one)).toHaveLength(1));
    expect(bodies(one)[0]).toMatchObject({ name: 'East shelving', expectedVersion: 2 });
  });

  it('is refused first when someone else changed the details before the user took it out of use', async () => {
    const u = userEvent.setup();
    let theirs = false;
    answers.set('GET /api/v1/evidence-locations', () =>
      locations.map((l) => (l.id === 'loc-gen' && theirs ? { ...l, version: 3, name: 'North', isActive: false } : l)),
    );
    answers.set(`POST ${one}/deactivate`, () => {
      theirs = true;
      return undefined;
    });
    answers.set(`PUT ${one}`, new ApiProblem(422, { code: 'refused', detail: 'Someone else changed it.' }));
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    const name = screen.getByRole('textbox', { name: /^Name/ });
    await u.clear(name);
    await u.type(name, 'East shelving');
    await u.click(screen.getByRole('button', { name: 'Take it out of use' }));
    const ask = await screen.findByRole('alertdialog');
    await u.click(within(ask).getByRole('button', { name: 'Take it out of use' }));
    await screen.findByText(/is no longer in use\./);
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    expect(await screen.findByText(/Someone else changed it/)).toBeInTheDocument();
    expect(bodies(one)[0]).toMatchObject({ name: 'East shelving', expectedVersion: 1 });
    expect(name).toHaveValue('East shelving');
  });

  it('keeps what is typed of a new location when the same one is asked for again', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Add at the top' }));
    await u.type(screen.getByRole('textbox', { name: /^Name/ }), 'Annex');
    await u.click(screen.getByRole('button', { name: 'Add at the top' }));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveValue('Annex');
  });

  it('asks before another page is opened over what was typed', async () => {
    const u = userEvent.setup();
    blocker.status = 'blocked';
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    const ask = await screen.findByRole('alertdialog', { name: 'Leave without saving?' });
    await u.click(within(ask).getByRole('button', { name: 'Discard what I typed' }));
    expect(blocker.proceed).toHaveBeenCalled();
  });

  it('puts the refusal of a used code on the code', async () => {
    const u = userEvent.setup();
    answers.set(
      `PUT ${one}`,
      new ApiProblem(422, { code: 'evidence-location.code-used', detail: 'The code MAIN-GEN is on a label.' }),
    );
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    await u.type(screen.getByRole('textbox', { name: /^Code/ }), '2');
    await u.click(screen.getByRole('button', { name: 'Save the location' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Code/ })).toBeInvalid());
    expect(screen.getAllByText('The code MAIN-GEN is on a label.').length).toBeGreaterThan(0);
  });

  it('adds one inside another, moves one to the top, and asks before it drops what was typed', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence-locations', { id: 'loc-new' });
    answers.set(`POST ${one}/move`, { version: 2 });
    show();
    await u.click(await screen.findByRole('button', { name: /Main property room/ }));
    await u.click(screen.getByRole('button', { name: 'Add one inside it' }));
    expect(screen.getByText('Inside Main property room (MAIN).')).toBeInTheDocument();
    await u.type(screen.getByRole('textbox', { name: /^Code/ }), 'main-frz');
    // Another location chosen now would drop the code typed.
    await u.click(screen.getByRole('button', { name: /General shelving/ }));
    const ask = await screen.findByRole('alertdialog', { name: 'Leave without saving?' });
    await u.click(within(ask).getByRole('button', { name: 'Keep editing' }));
    await u.type(screen.getByRole('textbox', { name: /^Name/ }), 'Freezer');
    await choose(u, /Kind/, 'Freezer');
    await u.click(screen.getByRole('button', { name: 'Add the location' }));
    expect(await screen.findByText('Freezer (MAIN-FRZ) is added.')).toBeInTheDocument();
    expect(bodies('/api/v1/evidence-locations')).toEqual([
      {
        code: 'MAIN-FRZ',
        name: 'Freezer',
        kind: 7,
        isTemporary: false,
        address: null,
        sortOrder: 0,
        parentId: 'loc-main',
      },
    ]);

    await u.click(screen.getByRole('button', { name: /General shelving/ }));
    await choose(u, /Move to/, 'The top, inside no other location');
    await u.click(screen.getByRole('button', { name: 'Move it' }));
    await waitFor(() => expect(bodies(`${one}/move`)).toEqual([{ parentId: null, expectedVersion: 1 }]));
  });

  it('takes a location out of use after asking, and shows why not when it is refused', async () => {
    const u = userEvent.setup();
    answers.set(
      `POST ${one}/deactivate`,
      new ApiProblem(422, { code: 'evidence-location.holds-items', detail: 'Move the items in it first.' }),
    );
    show();
    await u.click(await screen.findByRole('button', { name: /General shelving/ }));
    await u.click(screen.getByRole('button', { name: 'Take it out of use' }));
    const ask = await screen.findByRole('alertdialog');
    await u.click(within(ask).getByRole('button', { name: 'Take it out of use' }));
    expect(await screen.findByText(/Move the items in it first/)).toBeInTheDocument();
  });

  it('gives an agency with none the starter locations', async () => {
    const u = userEvent.setup();
    let seeded = false;
    answers.set('GET /api/v1/evidence-locations', () => (seeded ? locations : []));
    answers.set('POST /api/v1/evidence-defaults', () => {
      seeded = true;
      return { locationsCreated: 3, picklistsSeeded: [] };
    });
    show();
    await u.click(await screen.findByRole('button', { name: 'Add the starter locations' }));
    expect(await screen.findByText(/3 starter locations added/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /General shelving/ })).toBeInTheDocument();
  });
});

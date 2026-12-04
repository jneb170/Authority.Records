// The code groups screen with the API replaced: the groups by Mine, Shared with me and the agency's others, each with
// its codes and sharing; Change and Share only where the group says `mayChange`, Make private and Delete where it says
// `mayUnshareOrDelete`; a new group's codes read as NIBRS codes in capitals, and a refused code shown on its field.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { CodeGroup, SaveCodeGroupRequest } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, className }: { children: ReactNode; className?: string }) => (
    <a href="/app/reports" className={className}>
      {children}
    </a>
  ),
}));
let permissions: string[] = [];
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));

const group = (id: string, name: string, over: Partial<CodeGroup> = {}): CodeGroup => ({
  id,
  name,
  kind: 'Nibrs',
  codes: ['13A', '13B'],
  ownerUserId: 'me',
  isMine: true,
  sharing: 'Private',
  sharedUnitIds: [],
  lastChangedUtc: '2026-12-01T10:00:00',
  version: 'v1',
  mayChange: true,
  mayUnshareOrDelete: true,
  ...over,
});

let groups = { mine: [] as CodeGroup[], sharedWithMe: [] as CodeGroup[], others: [] as CodeGroup[] };
const created: SaveCodeGroupRequest[] = [];
let reads = 0;
let createFailure: unknown;
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  reportCatalogQuery: {
    queryKey: ['reports', 'catalog'],
    queryFn: () => Promise.resolve({ standard: [], measures: [], sources: [] }),
  },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  codeGroupsQuery: {
    queryKey: ['reports', 'code-groups'],
    queryFn: () => {
      reads += 1;
      return Promise.resolve(groups);
    },
  },
  shareCodeGroup: () => Promise.reject(new ApiProblem(409, { code: 'concurrency', detail: 'Changed meanwhile.' })),
  updateCodeGroup: () =>
    Promise.reject(
      new ApiProblem(400, {
        code: 'validation',
        title: 'Validation failed',
        detail: 'One or more fields are not valid.',
        errors: { Kind: ['DPS offense code groups are offered only to a Texas agency.'] },
      }),
    ),
  createCodeGroup: (body: SaveCodeGroupRequest) => {
    created.push(body);
    return createFailure ? Promise.reject(createFailure) : Promise.resolve(group('g9', body.name));
  },
}));

const { CodeGroupsScreen } = await import('./CodeGroupsScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <CodeGroupsScreen />
    </QueryClientProvider>,
  );

beforeEach(() => {
  permissions = ['reports.run', 'reports.build'];
  groups = { mine: [], sharedWithMe: [], others: [] };
  created.length = 0;
  reads = 0;
  createFailure = undefined;
});

it('lists the groups with what each reader may do to them', async () => {
  groups = {
    mine: [group('g1', 'Our Part 1', { sharing: 'Agency' })],
    sharedWithMe: [group('g2', 'Quality of life', { isMine: false, mayChange: false, mayUnshareOrDelete: false })],
    others: [],
  };
  const { container } = mount();
  const mine = await screen.findByRole('region', { name: 'Mine (1)' });
  expect(within(mine).getByText('13A, 13B')).toBeInTheDocument();
  expect(within(mine).getByText(/NIBRS offense codes · Shared with the agency/)).toBeInTheDocument();
  expect(within(mine).getByRole('button', { name: 'Change Our Part 1' })).toBeInTheDocument();
  expect(within(mine).getByRole('button', { name: 'Share Our Part 1' })).toBeInTheDocument();
  const shared = screen.getByRole('region', { name: 'Shared with me (1)' });
  expect(within(shared).queryByRole('button')).toBeNull();
  expect((await axe(container)).violations).toEqual([]);
});

it("offers an administrator only to make another's group private or delete it", async () => {
  groups = {
    mine: [],
    sharedWithMe: [],
    others: [group('g3', 'Left behind', { isMine: false, mayChange: false, sharing: 'Units', sharedUnitIds: ['u1'] })],
  };
  mount();
  const others = await screen.findByRole('region', { name: "The agency's other groups (1)" });
  expect(within(others).queryByRole('button', { name: /Change/ })).toBeNull();
  expect(within(others).getByRole('button', { name: 'Make private Left behind' })).toBeInTheDocument();
  expect(within(others).getByRole('button', { name: 'Delete Left behind' })).toBeInTheDocument();
});

it('saves a new group of NIBRS codes, and shows a refused code on its field', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByText('There are no code groups you may use yet.');
  await user.click(screen.getByRole('button', { name: 'New code group' }));
  const dialog = await screen.findByRole('dialog', { name: 'New code group' });
  await user.type(within(dialog).getByRole('textbox', { name: /Name/ }), 'Assaults');
  await user.type(within(dialog).getByRole('textbox', { name: /Codes/ }), '13a, 13b, 99Z');
  createFailure = new ApiProblem(400, {
    code: 'validation',
    title: 'Validation failed',
    errors: { Codes: ['Not a NIBRS offense code: 99Z.'] },
  });
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  expect(await within(dialog).findByText('Not a NIBRS offense code: 99Z.')).toBeInTheDocument();
  expect(created[0]).toEqual({ name: 'Assaults', kind: 'Nibrs', codes: ['13A', '13B', '99Z'], expectedVersion: null });
  createFailure = undefined;
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('"Assaults" is saved.')).toBeInTheDocument();
});

it('offers no new group without reports.build', async () => {
  permissions = ['reports.run'];
  mount();
  await screen.findByText('There are no code groups you may use yet.');
  expect(screen.queryByRole('button', { name: 'New code group' })).toBeNull();
});

it('reads the list again when a group changed meanwhile, and says so', async () => {
  groups = { mine: [group('g1', 'Our Part 1')], sharedWithMe: [], others: [] };
  const user = userEvent.setup();
  mount();
  const mine = await screen.findByRole('region', { name: 'Mine (1)' });
  await user.click(within(mine).getByRole('button', { name: 'Share Our Part 1' }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Save sharing' }));
  expect(await screen.findByText('Someone saved this record meanwhile')).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(reads).toBe(2);
});

it('reads codes one to a line as well as separated by commas', async () => {
  const user = userEvent.setup();
  mount();
  await screen.findByText('There are no code groups you may use yet.');
  await user.click(screen.getByRole('button', { name: 'New code group' }));
  const dialog = await screen.findByRole('dialog', { name: 'New code group' });
  await user.type(within(dialog).getByRole('textbox', { name: /Name/ }), 'Assaults');
  await user.type(within(dialog).getByRole('textbox', { name: /Codes/ }), '13a{Enter}13b');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await vi.waitFor(() => expect(created[0]?.codes).toEqual(['13A', '13B']));
});

it('says a refusal of the kind when changing a group whose kind is not offered here', async () => {
  groups = {
    mine: [group('g1', 'Our DPS codes', { kind: 'DpsOffense', codes: ['13150008'] })],
    sharedWithMe: [],
    others: [],
  };
  const user = userEvent.setup();
  mount();
  const mine = await screen.findByRole('region', { name: 'Mine (1)' });
  await user.click(within(mine).getByRole('button', { name: 'Change Our DPS codes' }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  expect(
    await within(dialog).findByText('DPS offense code groups are offered only to a Texas agency.'),
  ).toBeInTheDocument();
});

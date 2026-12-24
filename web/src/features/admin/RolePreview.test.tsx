// The preview beside the editor (roadmap 1.3R PR 6, R7): the server's own sentences, asked for once the ticking pauses, and what
// the editor could not save said only of changes not yet saved.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { AgencyRole, RoleGrant, RolePreview as Preview } from './api';
import { entry, preview, role } from './roleTestData';

const mock = vi.hoisted(() => ({ preview: vi.fn<(...args: unknown[]) => Promise<Preview>>() }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  rolePreviewQuery: (...args: unknown[]) => ({ queryKey: ['preview', ...args], queryFn: () => mock.preview(...args) }),
}));
const { RolePreview } = await import('./RolePreview');

const catalog = [entry('incident.read'), entry('incident.write'), entry('case.read'), entry('sealed.read')];
const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
const view = (of: AgencyRole, grants: RoleGrant[] | null, queries = client()) => (
  <QueryClientProvider client={queries}>
    <RolePreview role={of} grants={grants} catalog={catalog} />
  </QueryClientProvider>
);
const officer = role('Officer', { version: 3 });
const grants = [{ permission: 'case.read', scope: 'agency' }];
const line = (permission: string, over: Partial<Preview['modules'][number]['lines'][number]> = {}) => ({
  permission,
  text: `Can ${permission}`,
  scope: 'agency',
  scopeText: 'every record of the agency',
  notHeldBecause: null,
  note: null,
  ...over,
});
const full = preview({
  modules: [
    { module: 'incidents', name: 'Incidents', state: 'on', note: null, limits: [], lines: [line('incident.read')] },
    {
      module: 'cases',
      name: 'Cases',
      state: 'off',
      note: 'Cases is switched off for this agency.',
      limits: [],
      lines: [
        line('case.read', {
          notHeldBecause: 'Cases is switched off for this agency.',
          note: 'It reaches only what the role reads.',
        }),
        line('case.write', { notHeldBecause: 'It needs case.close, which the role does not hold.' }),
      ],
    },
  ],
  restricted: [{ permission: 'sealed.read', category: 'Sealed', text: 'Sealed records are kept from everyone else.' }],
  requirementsMissing: [{ permission: 'case.read', needs: ['incident.read'] }],
  separation: [{ rule: 'approve', title: 'Approving one’s own', text: 'The agency lists this as a conflict: both.', mode: 'Warn' }],
  cannotGrant: [{ permission: 'case.read', scope: 'agency', youHold: 'assigned' }],
});

beforeEach(() => {
  mock.preview.mockReset().mockResolvedValue(full);
});

describe('the preview of a role', () => {
  it('says in the server’s words what the role reaches, what stops it and what it opens, and passes axe', async () => {
    const { container } = render(view(officer, grants));
    const section = await screen.findByRole('region', { name: 'What this role lets somebody do' });
    await within(section).findByRole('heading', { name: 'Cases' });
    expect(mock.preview).toHaveBeenCalledWith('Officer', 3, grants);
    expect(section).toHaveTextContent('With the changes not saved yet.');
    expect(section).toHaveTextContent('a unit’s or a division’s records are the whole agency’s');
    expect(section).toHaveTextContent('Can incident.read' + 'every record of the agency');
    // The module's own note once, not again under each of its lines.
    expect(within(section).getAllByText('Cases is switched off for this agency.')).toHaveLength(1);
    expect(section).toHaveTextContent('It needs case.close, which the role does not hold.');
    expect(section).toHaveTextContent('It reaches only what the role reads.');
    expect(section).toHaveTextContent('Do sealed.read' + 'Sealed records are kept from everyone else.');
    expect(section).toHaveTextContent('Do case.read: needs “Do incident.read”');
    expect(section).toHaveTextContent('Approving one’s own. The agency lists this as a conflict: both.');
    expect(section).toHaveTextContent('Do case.read: you hold it for records assigned to them only');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('of a role as saved never says what the editor could not save', async () => {
    render(view(officer, null));
    await screen.findByRole('heading', { name: 'Cases' });
    expect(mock.preview).toHaveBeenCalledWith('Officer', 3, null);
    expect(screen.queryByText(/You cannot save this/)).toBeNull();
    expect(screen.queryByText(/not saved yet/)).toBeNull();
  });

  it('of a retired role does not repeat on each line that it is retired', async () => {
    const reason = 'The role is retired: it grants nothing until it is reinstated.';
    mock.preview.mockResolvedValue(
      preview({
        isRetired: true,
        modules: [
          { module: 'cases', name: 'Cases', state: 'on', note: null, limits: [], lines: [line('case.read', { notHeldBecause: reason })] },
        ],
      }),
    );
    render(view(role('Officer', { isRetired: true }), null));
    expect(await screen.findByText('Can case.read')).toBeInTheDocument();
    expect(screen.queryByText(reason)).toBeNull();
  });

  it('is asked for again only once the ticking pauses, the last answer staying meanwhile', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const queries = client();
      const { rerender } = render(view(officer, null, queries));
      await screen.findByRole('heading', { name: 'Cases' });
      expect(mock.preview).toHaveBeenCalledTimes(1);
      for (const scope of ['own', 'unit', 'agency']) {
        rerender(view(officer, [{ permission: 'case.read', scope }], queries));
        await act(() => vi.advanceTimersByTimeAsync(200));
      }
      expect(mock.preview).toHaveBeenCalledTimes(1);
      expect(screen.getByText('Updating…')).toBeInTheDocument();
      expect(screen.getByRole('heading', { name: 'Cases' })).toBeInTheDocument();
      await act(() => vi.advanceTimersByTimeAsync(700));
      expect(mock.preview).toHaveBeenCalledTimes(2);
      expect(mock.preview).toHaveBeenLastCalledWith('Officer', 3, [{ permission: 'case.read', scope: 'agency' }]);
      await waitFor(() => expect(screen.queryByText('Updating…')).toBeNull());
    } finally {
      vi.useRealTimers();
    }
  });

  it('never says of the role as saved, still shown while the first change is worked out, that it cannot be saved', async () => {
    const queries = client();
    let answer: (preview: Preview) => void = () => undefined;
    mock.preview.mockImplementation((_role, _version, of) =>
      of === null ? Promise.resolve(full) : new Promise((resolve) => (answer = resolve)),
    );
    const { rerender } = render(view(officer, null, queries));
    await screen.findByRole('heading', { name: 'Cases' });
    rerender(view(officer, grants, queries));
    await waitFor(() => expect(mock.preview).toHaveBeenCalledTimes(2), { timeout: 3000 });
    expect(screen.getByRole('heading', { name: 'Cases' })).toBeInTheDocument();
    expect(screen.queryByText(/You cannot save this|not saved yet/)).toBeNull();
    act(() => answer(preview({ ...full })));
    expect(await screen.findByText(/You cannot save this/)).toBeInTheDocument();
  });

  it('shows why there is none', async () => {
    mock.preview.mockRejectedValue(new ApiProblem(404, { status: 404, code: 'not-found', detail: 'Role not found.' }));
    render(view(officer, null));
    expect(await screen.findByRole('alert')).toHaveTextContent('Role not found.');
  });
});

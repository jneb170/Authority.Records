// The contact list: its filters are codes and choices in the address, and a line names one person (D9).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { api } from '../../api/client';
import { exportContactList } from './api';
import type { FieldContactListItem, FieldContactListParams, FieldContactOptions } from './api';
import { fieldContactListSearch, toSearch, withDefaults } from './listSearch';
import { contactOptions } from './testData';

const navigate = vi.fn();
let permissions: string[] = [];
let options: FieldContactOptions = contactOptions();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/field-contacts/new">{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', hotkeys: {} } }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  fieldContactListQuery: (params: FieldContactListParams) => ({
    queryKey: ['field-contacts', 'list', params],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
  fieldContactOptionsQuery: () => ({
    queryKey: ['field-contacts', 'options'],
    queryFn: () => Promise.resolve(options),
  }),
}));

const { FieldContactListScreen } = await import('./FieldContactListScreen');
const { contactColumns } = await import('./contactColumns');

const show = (params = withDefaults({})) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FieldContactListScreen params={params} />
    </QueryClientProvider>,
  );

beforeEach(() => {
  navigate.mockReset();
  permissions = ['fieldcontact.read'];
  options = contactOptions();
});

describe('the filters', () => {
  it('go into the address, from the first page, without the choices not made', async () => {
    show({ ...withDefaults({}), page: 3 });
    await userEvent.click(await screen.findByText('Stops without stop data'));
    await userEvent.click(screen.getByText('Reported by me'));
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(navigate).toHaveBeenCalledTimes(1);
    const { search } = navigate.mock.calls[0]?.[0] as { search: Record<string, unknown> };
    expect(JSON.parse(JSON.stringify(search))).toEqual({ mine: true, noStopData: true });
  });

  it('offer the state’s reasons and the missing stop data only where the state asks for them', async () => {
    const asks = show();
    expect(await screen.findByText('Stops without stop data')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Reason for the stop/ })).toBeInTheDocument();
    asks.unmount();
    options = contactOptions(null);
    show();
    await screen.findByText('Reported by me');
    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByText('Stops without stop data')).toBeNull();
    expect(screen.queryByRole('button', { name: /Reason for the stop/ })).toBeNull();
  });

  it('offer the deleted ones, and a new contact, to those who may', async () => {
    const reader = show();
    await screen.findByText('Reported by me');
    expect(screen.queryByText('Deleted contacts')).toBeNull();
    expect(screen.queryByRole('link', { name: /New contact/ })).toBeNull();
    reader.unmount();
    permissions = ['fieldcontact.read', 'fieldcontact.write', 'fieldcontact.delete', 'location.read'];
    show();
    expect(await screen.findByText('Deleted contacts')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /New contact/ })).toBeInTheDocument();
  });
});

describe('the export', () => {
  it('is offered to those who may export, and takes the list’s own filters', async () => {
    const reader = show();
    await screen.findByText('Reported by me');
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).toBeNull();
    reader.unmount();
    permissions = ['fieldcontact.read', 'records.export'];
    show();
    expect(await screen.findByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();

    const post = vi.spyOn(api as { POST: (...sent: unknown[]) => unknown }, 'POST').mockResolvedValue({});
    await exportContactList({ ...withDefaults({ kind: 'Detention', mine: true, noStopData: true }), page: 3 }, 'me')();
    expect(post.mock.calls[0]?.[0]).toBe('/api/v1/field-contacts/export');
    expect((post.mock.calls[0]?.[1] as { body: object } | undefined)?.body).toMatchObject({
      kind: ['Detention'],
      reportingOfficerUserId: 'me',
      hasStopData: false,
      awaitingReview: null,
    });
    post.mockRestore();
  });
});

describe('the address', () => {
  it('falls back to the default for a value it does not know, and leaves a default out', () => {
    const read = fieldContactListSearch.parse({
      kind: 'Detention',
      status: 'Reviewed',
      reasonId: 'x',
      from: '2026-1-1',
      mine: 'yes',
      page: 0,
      size: 7,
    });
    expect(withDefaults(read)).toMatchObject({ kind: 'Detention', status: undefined, mine: false, page: 1, size: 50 });
    expect(JSON.parse(JSON.stringify(toSearch(withDefaults(read))))).toEqual({ kind: 'Detention' });
  });
});

describe('a line', () => {
  const cell = (person: Partial<NonNullable<FieldContactListItem['person']>> | null) => {
    const column = contactColumns(contactOptions(), String).find((c) => c.id === 'person');
    return render(<div>{column?.cell({ person } as FieldContactListItem)}</div>).container.textContent;
  };
  it('names the one person the server gives it, by their part', () => {
    expect(cell({ name: 'Doe, Jo', role: 'Driver' })).toBe('Doe, Jo Driver');
    expect(cell({ name: null, role: 'Contacted' })).toBe('Unidentified Person contacted');
    expect(cell(null)).toBe('Vehicle only');
  });
});

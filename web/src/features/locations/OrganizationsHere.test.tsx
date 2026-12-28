// "Organizations here" mounted with the API replaced (roadmap 1.13 PR 5b, D16): the organizations at a location with
// their key holders, emergency contacts and phones, a contact due for review marked.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { LocationOrganization } from './OrganizationsHere';

const get = vi.fn();
let organizations: LocationOrganization[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, params }: { children: ReactNode; params?: { nameId?: string } }) => (
    <a href={`/app/names/${params?.nameId ?? ''}`}>{children}</a>
  ),
}));
vi.mock('../../api/client', () => ({
  api: {
    GET: (...args: unknown[]) => {
      get(...args);
      return Promise.resolve({
        data: { items: organizations, totalCount: organizations.length, pageNumber: 1, pageSize: 25 },
      });
    },
  },
  unwrap: (call: () => Promise<{ data: unknown }>) => call().then((r) => r.data),
}));

const { OrganizationsHere } = await import('./OrganizationsHere');

const walgreens: LocationOrganization = {
  nameId: 'o1',
  name: 'Walgreens #4412',
  recordNumber: 30001,
  organizationType: 'Business',
  organizationTypeLabel: 'Business',
  phone: '972-555-0000',
  contacts: [
    {
      contactItemId: 'c1',
      nameId: 'p1',
      nameType: 'Person',
      recordNumber: 10001,
      lastOrBusinessName: 'Ybarra',
      firstName: 'Marisol',
      middleName: null,
      role: 'KeyHolder',
      roleLabel: 'Key holder',
      phone: '972-555-0100',
      namePhone: '972-555-0111',
      reviewedOn: '2026-01-15T00:00:00',
      dueForReviewSince: null,
    },
    {
      contactItemId: 'c2',
      nameId: 'p2',
      nameType: 'Person',
      recordNumber: 10002,
      lastOrBusinessName: 'Hutchins',
      firstName: 'Glen',
      middleName: null,
      role: 'EmergencyContact',
      roleLabel: 'Emergency contact',
      phone: null,
      namePhone: '972-555-0122',
      reviewedOn: null,
      dueForReviewSince: '2025-12-01T00:00:00',
    },
  ],
};

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <OrganizationsHere locationId="l1" />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  get.mockReset();
  organizations = [walgreens];
});

describe('OrganizationsHere', () => {
  it('lists each organization with whom to call after hours', async () => {
    const { container } = show();
    const section = await screen.findByRole('region', { name: /Organizations here/ });
    expect(await within(section).findByRole('link', { name: 'Walgreens #4412' })).toHaveAttribute(
      'href',
      '/app/names/o1',
    );
    expect(get).toHaveBeenCalledWith('/api/v1/locations/{id}/organizations', {
      signal: expect.any(AbortSignal) as AbortSignal,
      params: { path: { id: 'l1' }, query: { page: 1, pageSize: 25 } },
    });
    const contacts = within(section).getByRole('list', {
      name: 'Key holders and emergency contacts of Walgreens #4412',
    });
    // The after-hours number when one is recorded, else the contact's own.
    expect(within(contacts).getByText('972-555-0100')).toBeInTheDocument();
    expect(within(contacts).queryByText('972-555-0111')).toBeNull();
    expect(within(contacts).getByText('972-555-0122')).toBeInTheDocument();
    expect(within(contacts).getByText(/Due for review since/)).toBeInTheDocument();
    expect(within(contacts).getByRole('link', { name: 'Hutchins, Glen' })).toHaveAttribute('href', '/app/names/p2');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says so when no organization has its premises here', async () => {
    organizations = [];
    show();
    expect(await screen.findByText('No open organization has its premises here.')).toBeInTheDocument();
  });
});

// The field contact's page with the API and its sections replaced: the restrictions line in its header is the contact's own
// (roadmap 1.3R PR 10), and is not asked for once the contact is deleted.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { FieldContact } from './api';
import { contact, contactOptions } from './testData';

let answer: FieldContact = contact();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => false,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  fieldContactQuery: (id: string) => ({
    queryKey: ['field-contacts', 'detail', id],
    queryFn: () => Promise.resolve(answer),
  }),
  fieldContactOptionsQuery: () => ({
    queryKey: ['field-contacts', 'options'],
    queryFn: () => Promise.resolve(contactOptions()),
  }),
}));
vi.mock('./FieldContactEditor', () => ({ FieldContactEditor: () => null }));
// The restrictions line is the shared panel's, tested on its own (components/RestrictionsPanel.test.tsx).
vi.mock('../../components/RestrictionsPanel', () => ({
  RestrictionsPanel: (props: object) => <span data-testid="restrictions">{JSON.stringify(props)}</span>,
}));

const { FieldContactScreen } = await import('./FieldContactScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FieldContactScreen id="c1" />
    </QueryClientProvider>,
  );

describe('the field contact’s page', () => {
  it('shows the contact’s restrictions in its header, and none for a deleted one', async () => {
    const shown = mount();
    expect(JSON.parse((await screen.findByTestId('restrictions')).textContent)).toEqual({
      type: 'field-contacts',
      id: 'c1',
      noun: 'field contact',
      recordKey: ['field-contacts', 'detail', 'c1'],
    });
    shown.unmount();

    answer = contact({ isDeleted: true });
    mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'Field contact #70001' })).toBeInTheDocument();
    expect(screen.queryByTestId('restrictions')).toBeNull();
  });
});

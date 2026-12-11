// /app for a user who can read none of its screens. A Super user (no agency's permissions, by design) is pointed at the
// menu, whose entries open the classic pages; a session that works in no agency is told why it has nothing, as the
// classic layout's banner told it. Neither is offered a link to the site's root, which redirects back here (classic
// retirement A1b) or, for a Super user, to the Super pages.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { sessionQuery, type CurrentUser } from '../auth/session';
import { NoScreensScreen } from './NoScreensScreen';

function show(user: Partial<CurrentUser>) {
  const client = new QueryClient();
  client.setQueryData(sessionQuery.queryKey, {
    userId: 'u',
    email: 'u@example.com',
    permissions: [],
    roles: [],
    agencies: [],
    agencyId: null,
    homeAgencyId: null,
    isDemoUser: false,
    ...user,
  } as unknown as CurrentUser);
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  render(<NoScreensScreen />, { wrapper });
}

describe('NoScreensScreen', () => {
  it('points a Super user at the menu, with no link to the site root', () => {
    show({ roles: ['Super'] });
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
    expect(screen.getByText('Open them from the menu.')).toBeInTheDocument();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });

  it('tells a session in no agency whose account has a home agency that its pages are unavailable', () => {
    show({ roles: ['Supervisor'], homeAgencyId: 'home' });
    expect(screen.getByRole('heading', { level: 1, name: 'No active agency' })).toBeInTheDocument();
    expect(
      screen.getByText(/so its pages are unavailable until an administrator restores your agency access/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Open them from the menu.')).toBeNull();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });

  it('tells a session in no agency whose account has none that record creation waits for one', () => {
    show({ roles: ['Admin'] });
    expect(screen.getByRole('heading', { level: 1, name: 'No active agency' })).toBeInTheDocument();
    expect(
      screen.getByText(/Record creation is disabled until an administrator assigns you a default agency/),
    ).toBeInTheDocument();
  });

  it('keeps the menu pointer for a user in an agency who reads no screen here', () => {
    show({ roles: ['Clerk'], agencyId: 'a1' });
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
  });
});

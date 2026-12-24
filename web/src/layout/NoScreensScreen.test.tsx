// /app for a user who can read none of its screens and is not sent to the Super pages. A session that works in no agency
// gets a page naming that state, whose reason the shell's banner gives (NoAgencyBanner), not repeated here; anyone else is
// pointed at the menu, whose entries open the classic pages. Neither is offered a link to the site's root, which
// redirects back here (classic retirement A1b) or, for a Super user, to the Super pages.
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
    roleNames: [],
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
  // The home route sends a holder of super.jurisdictions to the Super pages first (homeBeforeLoad); were this page shown
  // to a Super user, it would point at the menu, as for any role in no agency's screens.
  it('points a Super user at the menu, with no link to the site root', () => {
    show({ roles: ['Super'], permissions: ['super.jurisdictions'] });
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
    expect(screen.getByText('Open them from the menu.')).toBeInTheDocument();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });

  it('names the state for a session in no agency whose account has a home agency, the banner giving the reason', () => {
    show({ roles: ['Supervisor'], homeAgencyId: 'home' });
    expect(screen.getByRole('heading', { level: 1, name: 'No active agency' })).toBeInTheDocument();
    expect(screen.queryByText(/No active agency is available for this session/)).toBeNull();
    expect(screen.queryByText('Open them from the menu.')).toBeNull();
    expect(screen.queryAllByRole('link')).toEqual([]);
  });

  it('names the state for a session in no agency whose account has none', () => {
    show({ roles: ['Admin'] });
    expect(screen.getByRole('heading', { level: 1, name: 'No active agency' })).toBeInTheDocument();
    expect(screen.queryByText(/No active agency is available for this session/)).toBeNull();
    expect(screen.queryByText('Open them from the menu.')).toBeNull();
  });

  it('keeps the menu pointer for a user in an agency who reads no screen here', () => {
    show({ roles: ['Clerk'], agencyId: 'a1', permissions: ['config.read', 'audit.read'] });
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
    expect(screen.getByText('Open them from the menu.')).toBeInTheDocument();
  });

  // Their menu holds My settings alone, which is no area of work (roadmap 3.11 PR 9a).
  it('says whom to ask where the role opens nothing', () => {
    show({ roles: ['Clerk'], agencyId: 'a1', permissions: ['config.read'] });
    expect(screen.getByRole('heading', { level: 1, name: 'Nothing here for your role yet' })).toBeInTheDocument();
    expect(screen.getByText('Ask your agency’s administrator if you expected some.')).toBeInTheDocument();
    expect(screen.queryByText('Open them from the menu.')).toBeNull();
  });
});

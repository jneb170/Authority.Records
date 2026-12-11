// A session that works in no agency: which sessions it is, and the classic agency banner's message for each, word for
// word as MainLayout.razor's AgencyBannerMessage (ActiveAgencyApiTests pins the classic text on the server's side).
import { render, screen } from '@testing-library/react';
import { axe } from 'vitest-axe';
import type { CurrentUser } from '../auth/session';
import { NoAgencyBanner } from './NoAgencyBanner';
import { noAgencyMessage, worksInAgency } from './noAgency';

const session = (user: Partial<CurrentUser>) =>
  ({ userId: 'u', permissions: [], roles: [], agencyId: null, homeAgencyId: null, ...user }) as unknown as CurrentUser;

const lost =
  'No active agency is available for this session, so its pages are unavailable until an administrator restores your agency access.';
const none =
  'No active agency is available for this session. Record creation is disabled until an administrator assigns you a default agency and agency access.';

describe('worksInAgency', () => {
  it('is true only for a session /auth/me names an agency for', () => {
    expect(worksInAgency(session({ agencyId: 'a1' }))).toBe(true);
    expect(worksInAgency(session({ homeAgencyId: 'a1' }))).toBe(false);
    expect(worksInAgency(session({ roles: ['Super'] }))).toBe(false);
    expect(worksInAgency(undefined)).toBe(false);
  });
});

describe('noAgencyMessage', () => {
  it("gives the classic banner's message for each session in no agency, and none in an agency or to a Super user", () => {
    // An account whose agency was deactivated or taken away: it holds no agency's permission (HoldsNoAgencyPermission).
    expect(noAgencyMessage(session({ roles: ['Supervisor'], homeAgencyId: 'home' }))).toBe(lost);
    // A jurisdiction administrator (no home agency) while no agency of the jurisdiction is active.
    expect(noAgencyMessage(session({ roles: ['Admin'] }))).toBe(none);
    expect(noAgencyMessage(session({ roles: ['Super'] }))).toBeUndefined();
    expect(noAgencyMessage(session({ roles: ['Supervisor'], agencyId: 'a1', homeAgencyId: 'a1' }))).toBeUndefined();
    expect(noAgencyMessage(undefined)).toBeUndefined();
  });
});

describe('NoAgencyBanner', () => {
  it('shows the message as a status, with no accessibility violations', async () => {
    const { container } = render(<NoAgencyBanner user={session({ roles: ['Clerk'], homeAgencyId: 'home' })} />);
    expect(screen.getByRole('status')).toHaveTextContent(lost);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows nothing in an agency or to a Super user', () => {
    const { container, rerender } = render(<NoAgencyBanner user={session({ roles: ['Clerk'], agencyId: 'a1' })} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<NoAgencyBanner user={session({ roles: ['Super'] })} />);
    expect(container).toBeEmptyDOMElement();
  });
});

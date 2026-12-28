import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { MaintenanceBanner } from './MaintenanceBanner';
import { dismissedKeys, maintenanceNoticeQuery, noticeId, type MaintenanceNotice } from './maintenanceNotice';

function mount(notice: MaintenanceNotice | null) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(maintenanceNoticeQuery.queryKey, notice);
  return render(
    <QueryClientProvider client={client}>
      <MaintenanceBanner />
    </QueryClientProvider>,
  );
}

const inAnHour = (): MaintenanceNotice => ({
  message: 'The system restarts for an update; save your work.',
  atUtc: new Date(Date.now() + 3_600_000).toISOString(),
});

describe('MaintenanceBanner', () => {
  beforeEach(() => window.sessionStorage.clear());

  it('shows the message until the maintenance time, with no accessibility violations', async () => {
    const { container } = mount(inAnHour());
    expect(screen.getByRole('status')).toHaveTextContent('The system restarts for an update; save your work.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows nothing without a notice or after its time has passed', () => {
    const { unmount } = mount(null);
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    unmount();
    mount({ message: 'Too late', atUtc: new Date(Date.now() - 60_000).toISOString() });
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
  });

  it('is dismissed for the session, and a rescheduled notice shows again', async () => {
    const notice = inAnHour();
    const { unmount } = mount(notice);
    await userEvent.click(screen.getByRole('button', { name: 'Dismiss the maintenance notice' }));
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    unmount();

    // A reload in the same session: still dismissed.
    const again = mount(notice);
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    again.unmount();

    // A new time is a new notice.
    mount({ ...notice, atUtc: new Date(Date.now() + 7_200_000).toISOString() });
    expect(screen.getByTestId('maintenance-banner')).toBeInTheDocument();
  });

  it('writes the dismissal id the classic pages read (MaintenanceBannerTests asserts the same literal)', () => {
    expect(noticeId({ message: 'Restart for an update.', atUtc: '2026-12-07T09:07:00Z' })).toBe(
      '2026-12-07T09:07:00Z|Restart for an update.',
    );
    expect(dismissedKeys).toEqual({
      agency: 'authority.maintenanceNotice.dismissed',
      installation: 'authority.installationNotice.dismissed',
    });
  });
});

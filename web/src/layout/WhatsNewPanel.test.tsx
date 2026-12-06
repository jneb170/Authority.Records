import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { WhatsNewPanel } from './WhatsNewPanel';
import { lastSeenVersion, releaseNotesQuery, type ReleaseNotes } from './releaseNotes';

const notes: ReleaseNotes = {
  releases: [
    { version: '2026-12-06', date: '2026-12-06', title: 'Newest release', items: ['Something new'] },
    { version: '2026-11-29', date: '2026-11-29', title: 'Older release', items: ['Something older'] },
  ],
};

function mount(userId = 'u1', data: ReleaseNotes = notes) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(releaseNotesQuery.queryKey, data);
  return render(
    <QueryClientProvider client={client}>
      <WhatsNewPanel userId={userId} />
    </QueryClientProvider>,
  );
}

describe('WhatsNewPanel', () => {
  beforeEach(() => window.localStorage.clear());

  const seenOld = (userId = 'u1') => window.localStorage.setItem(`authority.releaseNotes.seen.${userId}`, '2026-11-29');

  it('records the newest version without opening for a browser that has none saved', () => {
    mount();
    expect(screen.queryByTestId('whats-new')).toBeNull();
    expect(lastSeenVersion('u1')).toBe('2026-12-06');
  });

  it('opens for a user who has not seen the newest version, listing releases newest first', () => {
    seenOld();
    mount();
    const panel = screen.getByTestId('whats-new');
    const headings = Array.from(panel.querySelectorAll('h3')).map((h) => h.textContent);
    expect(headings).toEqual(['Newest release', 'Older release']);
  });

  it('closing remembers the version for that user only, and it does not open again', async () => {
    seenOld();
    seenOld('u2');
    const { unmount } = mount('u1');
    await userEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByTestId('whats-new')).toBeNull();
    expect(lastSeenVersion('u1')).toBe('2026-12-06');
    unmount();

    mount('u1');
    expect(screen.queryByTestId('whats-new')).toBeNull();
    // Another user in the same browser has not seen it.
    document.body.innerHTML = '';
    mount('u2');
    expect(screen.getByTestId('whats-new')).toBeInTheDocument();
  });

  it('does not open for an older release than the one already seen (a rollback)', () => {
    window.localStorage.setItem('authority.releaseNotes.seen.u1', '2026-12-20');
    mount('u1');
    expect(screen.queryByTestId('whats-new')).toBeNull();
  });

  it('stays closed with no release notes', () => {
    mount('u1', { releases: [] });
    expect(screen.queryByTestId('whats-new')).toBeNull();
  });
});

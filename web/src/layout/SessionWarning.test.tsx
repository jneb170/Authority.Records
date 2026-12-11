// The session's warnings (roadmap 1.5 PR 3b): before the idle lock, and before the absolute limit; each announced once.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { agencySettingsQuery } from '../api/agency';
import { sessionEvents } from '../auth/sessionEvents';
import { startSessionLock, unlockSession, type SessionStatus } from '../auth/sessionLock';
import { flush, harness, minute, serverStart, status } from '../test/sessionLockHarness';
import { TestChannel } from '../test/testChannel';
import { SessionWarning } from './SessionWarning';

vi.stubGlobal('BroadcastChannel', TestChannel);

const stops: (() => void)[] = [];
afterEach(() => {
  sessionEvents.setUser(undefined);
  stops.splice(0).forEach((stop) => stop());
});

async function mount(answers: SessionStatus[], { withSettings = true } = {}) {
  sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
  sessionEvents.setUser(undefined);
  sessionEvents.setUser('user-a', 'agency-a');
  const h = harness(answers);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  if (withSettings)
    client.setQueryData(agencySettingsQuery.queryKey, {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
    } as never);
  const view = render(
    <QueryClientProvider client={client}>
      <SessionWarning inAgency />
    </QueryClientProvider>,
  );
  stops.push(startSessionLock(h.deps));
  await act(flush);
  return { h, ...view };
}

describe('SessionWarning', () => {
  it('warns two minutes before the lock in a region already on the page, and "Stay signed in" is activity', async () => {
    const { h, container } = await mount([status(10 * minute)]);
    // The live regions are there, empty, before any warning: a warning's text arriving in one is announced.
    const [lockRegion] = screen.getAllByRole('status');
    expect(lockRegion).toBeEmptyDOMElement();

    h.deps.readStatus.mockResolvedValue(status(10 * minute, 'active', serverStart + 8 * minute));
    await act(async () => {
      h.advance(8 * minute);
      await flush();
    });
    expect(lockRegion).toHaveTextContent('Your session will lock in 2 minutes.');
    expect((await axe(container)).violations).toEqual([]);

    // A minute on, the page asks nothing and the text stays as it was announced.
    await act(async () => {
      h.advance(minute);
      await flush();
    });
    expect(lockRegion).toHaveTextContent('Your session will lock in 2 minutes.');

    h.deps.readStatus.mockResolvedValue(status(40 * minute, 'active', serverStart + 9 * minute));
    await userEvent.click(within(lockRegion as HTMLElement).getByRole('button', { name: 'Stay signed in' }));
    await act(flush);
    expect(h.deps.reportActivity).toHaveBeenCalled();
    expect(lockRegion).toBeEmptyDOMElement();
  });

  it("warns 15 and 5 minutes before the end, in the agency's time zone and clock, each once", async () => {
    // The lock is moved on each read, as by the user's activity, so only the end warnings are due.
    const { h } = await mount([]);
    const endRegion = screen.getAllByRole('status')[1] as HTMLElement;
    const at = (offset: number) => status(offset + 30 * minute, 'active', serverStart + offset);

    h.deps.readStatus.mockResolvedValue(at(12 * 60 * minute - 15 * minute));
    await act(async () => {
      h.sleep(12 * 60 * minute - 15 * minute);
      window.dispatchEvent(new Event('focus'));
      await flush();
    });
    // 22:00 UTC is 16:00 in Chicago, on the agency's 24-hour clock.
    expect(endRegion).toHaveTextContent('Your session ends at 16:00 CST, in 15 minutes. Save your work.');
    const fifteen = endRegion.firstElementChild;

    h.deps.readStatus.mockResolvedValue(at(12 * 60 * minute - 8 * minute));
    await act(async () => {
      h.sleep(7 * minute);
      window.dispatchEvent(new Event('focus'));
      await flush();
    });
    // Asked again meanwhile, the warning is the same one, not announced again.
    expect(endRegion.firstElementChild).toBe(fifteen);
    expect(endRegion).toHaveTextContent('in 15 minutes');

    h.deps.readStatus.mockResolvedValue(at(12 * 60 * minute - 5 * minute));
    await act(async () => {
      h.sleep(3 * minute);
      window.dispatchEvent(new Event('focus'));
      await flush();
    });
    expect(endRegion).toHaveTextContent('Your session ends at 16:00 CST, in 5 minutes. Save your work.');
    // The end warning has no "Stay signed in": nothing extends the absolute limit (owner decision 2).
    expect(within(endRegion).queryByRole('button')).toBeNull();
  });

  it('holds an end warning that comes while locked until the unlock, so it is announced then', async () => {
    const { h } = await mount([status(0, 'locked', serverStart + 12 * 60 * minute - 10 * minute)]);
    const endRegion = screen.getAllByRole('status')[1] as HTMLElement;
    expect(endRegion).toBeEmptyDOMElement();

    h.deps.reauthenticate.mockResolvedValue(
      status(12 * 60 * minute + 20 * minute, 'active', serverStart + 12 * 60 * minute - 10 * minute),
    );
    await act(() => unlockSession('the password', null));
    expect(endRegion).toHaveTextContent('Your session ends at 16:00 CST, in 10 minutes. Save your work.');
  });

  it("gives the minutes only, never a guessed zone, without the agency's settings", async () => {
    const { h } = await mount([], { withSettings: false });
    const endRegion = screen.getAllByRole('status')[1] as HTMLElement;
    h.deps.readStatus.mockResolvedValue(
      status(12 * 60 * minute + 20 * minute, 'active', serverStart + 12 * 60 * minute - 5 * minute),
    );
    await act(async () => {
      h.sleep(12 * 60 * minute);
      window.dispatchEvent(new Event('focus'));
      await flush();
    });
    expect(endRegion).toHaveTextContent('Your session ends in 5 minutes. Save your work.');
  });
});

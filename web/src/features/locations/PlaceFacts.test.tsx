// The line under a location's heading: the areas it is in, whether it was checked, and Verify.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import type { Location } from './api';

const verifyLocation = vi.fn();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  locationAreasQuery: (id: string) => ({
    queryKey: ['locations', 'areas', id],
    queryFn: () =>
      Promise.resolve([{ layerId: 'b', layerKind: 'Beat', layerName: 'Beats', areaCode: '11', areaName: 'Downtown' }]),
  }),
  verifyLocation: (...args: unknown[]) => verifyLocation(...args) as unknown,
}));
const { PlaceFacts } = await import('./PlaceFacts');

const location = { id: 'loc', recordNumber: 5, verificationStatus: 'Unverified', version: 'v1' } as Location;
const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
const mount = (canVerify: boolean, over: Partial<Location> = {}) =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <PlaceFacts location={{ ...location, ...over }} settings={settings} userId="me" canVerify={canVerify} />
    </QueryClientProvider>,
  );

it('says the beat and that nobody has verified it; a reader has no button', async () => {
  const { container } = mount(false);
  expect(await screen.findByText('11 (Downtown)')).toBeInTheDocument();
  expect(screen.getByText('Not verified')).toBeInTheDocument();
  expect(screen.queryByRole('button')).not.toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('verifies the record as it was read, and says when a verified one was checked and not by whom', async () => {
  verifyLocation.mockResolvedValue(undefined);
  const first = mount(true);
  await userEvent.click(screen.getByRole('button', { name: 'Verify' }));
  expect(verifyLocation).toHaveBeenCalledWith(location, 'me');
  expect(await screen.findByText('Location verified.')).toBeInTheDocument();
  first.unmount();
  mount(true, { verificationStatus: 'Verified', verifiedAtUtc: '2026-12-26T18:00:00' });
  expect(screen.getByText(/Dec 26, 2026, 12:00 CST/)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Verify again' })).toBeInTheDocument();
});

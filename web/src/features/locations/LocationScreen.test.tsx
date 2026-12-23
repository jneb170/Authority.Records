// The location editor with the record lock replaced by one the test drives, as in NameEditor.test.tsx: a newer read
// that lands while the user edits, and Delete while editing. The router, the session, the map and the API are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { LockMode } from '../../locks/useRecordLock';
import type { Location } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const user = { userId: 'me', permissions: ['location.read', 'location.write', 'location.delete', 'records.read'] };
// The leave guard the screen asked for, last render.
const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };
// What happened, in order: lock steps and API calls.
const steps: string[] = [];
let record: Location;
// While set, a read of the record waits for it: the re-read after a save on a slow connection.
let readHeld: Promise<void> | undefined;

const saveLocation = vi.fn();
const deleteLocation = vi.fn();
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/locations">{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
// The files card is the shared section's, tested on its own (components/AttachmentsSection.test.tsx).
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: ({ owner }: { owner: { route: string; id: string; isEditing: boolean } }) => (
    <p>
      Files of {owner.route} {owner.id}, {owner.isEditing ? 'changeable' : 'read only'}
    </p>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./map/LocationMap', () => ({ LocationMapSection: () => null }));
vi.mock('../../locks/useRecordLock', async () => {
  const { useState } = await import('react');
  return {
    useRecordLock: () => {
      const [mode, setMode] = useState<LockMode>('view');
      return {
        mode,
        secondsLeft: 600,
        expiring: false,
        problem: undefined,
        takenOver: undefined,
        startEditing: () => {
          steps.push('lock');
          setMode('editing');
          return Promise.resolve(true);
        },
        stopEditing: () => {
          steps.push('release');
          setMode('view');
          return Promise.resolve();
        },
        noteActivity: () => {},
        keepEditing: () => Promise.resolve(),
        markReleased: () => setMode('view'),
      };
    },
  };
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', 'detail', id],
    queryFn: async () => {
      await readHeld;
      return record;
    },
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve({}),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  saveLocation: (...args: unknown[]) => saveLocation(...args) as unknown,
  deleteLocation: (...args: unknown[]) => deleteLocation(...args) as unknown,
}));

const { LocationScreen } = await import('./LocationScreen');

const base = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 5000,
  jurisdictionId: 'j',
  agencyId: 'a',
  kind: 'Address',
  streetNumber: '100',
  streetAddress: 'Main',
  city: 'Austin',
  commonPlaceName: 'City Hall',
  isLocked: false,
  lockedByUserId: null,
  createdBy: 'u',
  modifiedBy: null,
  createdAtUtc: '2026-01-01T12:00:00',
  updatedAtUtc: '2026-01-02T12:00:00',
  version: 'aaaaaaaa-0000-4000-8000-000000000001',
} as unknown as Location;
const detail = ['locations', 'detail', base.id];

function show(location: Location) {
  record = location;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <LocationScreen id={location.id} />
    </QueryClientProvider>,
  );
  return client;
}

beforeEach(() => {
  steps.length = 0;
  readHeld = undefined;
  saveLocation.mockReset();
  deleteLocation.mockReset();
  navigate.mockClear();
});

describe('LocationScreen', () => {
  it('offers the related records, and no classic view: the classic location page is gone (classic retirement A4)', async () => {
    show(base);
    expect(await screen.findByRole('link', { name: 'Related records' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /classic view/ })).not.toBeInTheDocument();
  });

  it('shows the files outside Modify too, unchangeable while another user holds the lock, and not without records.read (1.8 PR 6b)', async () => {
    show(base);
    const files = await screen.findByRole('region', { name: 'Attachments' });
    expect(files).toHaveTextContent(`Files of locations ${base.id}, changeable`);
    cleanup();
    show({ ...base, isLocked: true, lockedByUserId: 'someone-else' } as Location);
    expect(await screen.findByText(/^Files of locations .*, read only$/)).toBeInTheDocument();
    cleanup();
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      show(base);
      await screen.findByRole('heading', { level: 1 });
      expect(screen.queryByRole('region', { name: 'Attachments' })).toBeNull();
    } finally {
      user.permissions = saved;
    }
  });

  it('does not offer to modify a location of a kind the form cannot save (1.12 PR 2)', async () => {
    show({ ...base, kind: 'Intersection' } as Location);
    expect(await screen.findByText(/not a street address, so it cannot be edited here yet/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Modify/ })).not.toBeInTheDocument();
  });

  it('keeps what was typed, the leave guard and the version the edit began from when a newer read lands', async () => {
    const client = show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    const street = screen.getByRole('textbox', { name: /Street name/ });
    await userEvent.clear(street);
    await userEvent.type(street, 'Main Street');
    expect(blocker.shouldBlock()).toBe(true);

    // Someone else saved meanwhile (the user's own lock had lapsed): the re-read on focus brings a newer version.
    const newer = {
      ...base,
      commonPlaceName: 'Municipal Building',
      version: 'aaaaaaaa-0000-4000-8000-000000000002',
    } as Location;
    act(() => client.setQueryData(detail, newer));

    expect(street).toHaveValue('Main Street');
    // The field the user did not touch shows what the other user saved.
    await waitFor(() =>
      expect(screen.getByRole('textbox', { name: /Common place name/ })).toHaveValue('Municipal Building'),
    );
    expect(blocker.shouldBlock()).toBe(true);

    saveLocation.mockResolvedValue({ ...newer, streetAddress: 'Main Street', version: 'v3' });
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    const [id, body] = saveLocation.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe(base.id);
    // The edit's base, so the server refuses this save over the newer version instead of overwriting it.
    expect(body.expectedVersion).toBe(base.version);
    expect(body.streetAddress).toBe('Main Street');
    // A field the user did not touch goes back as the newest read has it.
    expect(body.commonPlaceName).toBe('Municipal Building');
  });

  it('follows a newer read while nothing is changed', async () => {
    const client = show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    const newer = { ...base, streetAddress: 'Main Avenue', version: 'aaaaaaaa-0000-4000-8000-000000000002' };
    act(() => client.setQueryData(detail, newer));
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Main Avenue'));
    expect(blocker.shouldBlock()).toBe(false);

    await userEvent.type(screen.getByRole('textbox', { name: /Common place name/ }), ' annex');
    saveLocation.mockResolvedValue(newer);
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    expect((saveLocation.mock.calls[0] as [string, Record<string, unknown>])[1].expectedVersion).toBe(newer.version);
  });

  it('offers no second Save while the save waits for its re-read', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Street name/ }), ' Street');
    const updated = { ...base, streetAddress: 'Main Street', version: 'aaaaaaaa-0000-4000-8000-000000000002' };
    saveLocation.mockResolvedValue(updated);
    let letReadThrough = () => {};
    readHeld = new Promise((resolve) => (letReadThrough = resolve));
    record = updated;

    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    // The save's answer is on screen (the form was reset from it), and the re-read of the list and record still waits.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Main Street'));
    expect(screen.getByRole('button', { name: /Saving/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Delete location/ })).toBeDisabled();
    await userEvent.keyboard('{Alt>}s{/Alt}');
    expect(saveLocation).toHaveBeenCalledTimes(1);

    act(() => letReadThrough());
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(saveLocation).toHaveBeenCalledTimes(1);
  });

  // The order only: that the delete also waits for the lock's hold on other writes to end (an effect cleanup, which
  // act() flushes here before any await resumes) is the e2e test's, 'deleting a location returns to the list'.
  it('deletes while editing only once the lock is released, then leaves for the list', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Street name/ }), ' Street');
    deleteLocation.mockImplementation(() => {
      steps.push('delete');
      return Promise.resolve();
    });
    await userEvent.click(screen.getByRole('button', { name: /Delete location/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith({ to: '/locations', search: {} }));
    expect(steps).toEqual(['lock', 'release', 'delete']);
    expect(saveLocation).not.toHaveBeenCalled();
  });
});
